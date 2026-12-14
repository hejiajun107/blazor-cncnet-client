using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using BlazorCncnetClient.Infrastructure.Online;
using CnCNetClient.Contracts;
using CnCNetClient.Core;
using CnCNetClient.Domain;
using CnCNetClient.Domain.Multiplayer;
using CnCNetClient.Integration;
using CnCNetClient.Integration.Threading;
using CnCNetClient.Tools;
using InfiniFrame;
using Microsoft.AspNetCore.Components;

namespace BlazorCncnetClient.Infrastructure;

/// <summary>
/// 游戏启动协调服务（M3.7 spec §5.3）：
/// 订阅 <see cref="GameRoomService.GameStartRequested"/>，生成 spawn.ini / spawnmap.ini，
/// 导航至加载等待页 /online/loading，调用 <see cref="GameProcessLogic"/> 启动游戏进程；
/// 启动后按设置最小化宿主窗口，游戏退出 / 启动失败后恢复窗口并回到房间页。
/// 迁移自原版 GameLoadingLobby + GameProcessLogic 的窗口管理语义。
/// </summary>
/// <remarks>
/// 在线开局适配器接管时，本服务只提供「准备 → 提交」两步（<see cref="IOnlineRoomLauncher"/>）：
/// 准备阶段写盘但不导航/不启动，提交阶段复用准备好的文件启动一次。
/// </remarks>
public sealed class GameLaunchService : IOnlineRoomLauncher, IDisposable
{
    private readonly IInfiniFrameWindow _window;
    private readonly NavigationManager _nav;
    private readonly GameRoomService _room;
    private readonly MessageBoxService _messageBox;
    private readonly IDispatcher _dispatcher;
    private readonly ISpawnMapPatcher _spawnMapPatcher;
    private readonly IGameLauncher _launcher;

    /// <summary>一次对局是否正在启动/运行（用于过滤游戏进程退出时的重复/无关回调）。</summary>
    private bool _launchInProgress;

    public GameLaunchService(
        IInfiniFrameWindow window,
        NavigationManager nav,
        GameRoomService room,
        MessageBoxService messageBox,
        IDispatcher dispatcher,
        ISpawnMapPatcher spawnMapPatcher,
        IGameLauncher launcher)
    {
        _window = window;
        _nav = nav;
        _room = room;
        _messageBox = messageBox;
        _dispatcher = dispatcher;
        _spawnMapPatcher = spawnMapPatcher;
        _launcher = launcher;

        _room.GameStartRequested += OnGameStartRequested;
        _room.AttachOnlineLauncher(this);
        _launcher.GameProcessStarted += OnGameProcessStarted;
        _launcher.GameProcessExited += OnGameProcessExited;
        _launcher.GameProcessLaunchFailed += OnGameProcessLaunchFailed;
    }

    /// <summary>房主/加入者收到 START 后触发：生成配置 → 加载页 → 启动游戏。</summary>
    private void OnGameStartRequested()
    {
        var players = _room.GetPlayerInfos();
        var gameModeMap = _room.SelectedMap;
        if (gameModeMap is null)
            return; // StartGame 已校验，防御性返回

        try
        {
            // 1. 生成 spawn.ini + spawnmap.ini（游戏以 -SPAWN 启动时读取；多人局写入 [Tunnel] 隧道信息；
            //    房主添加的 AI 玩家经 aiPlayers 写入 [HouseHandicaps]/[HouseCountries]，无端口/隧道；
            //    gameOptions 写入 [Settings] 并应用自定义地图代码，随 GO 广播与房主一致）
            // 房间内保留“随机”选项（SideId/ColorId 的上游索引语义），开局时按共享随机种子
            // 在各客户端本地解析为具体阵营/颜色（对齐上游 GameLobbyBase.Randomize）
            var roster = MultiplayerOptionResolver.Resolve(
                players, _room.AIPlayers, _room.SideCount, _room.RandomSeed, gameModeMap);

            SpawnIniGenerator.WriteSpawnIni(
                roster.Players, gameModeMap, _room.RandomSeed, _room.SideCount,
                _room.UniqueGameId, _room.IsHost,
                _room.TunnelAddress, _room.TunnelPort,
                roster.AIPlayers,
                teamStartMappings: _room.GetActiveTeamStartMappings(),
                gameOptions: _room.GameOptions);
            SpawnIniGenerator.WriteMap(roster.Players, gameModeMap, _room.GameOptions,
                roster.AIPlayers.Count, _spawnMapPatcher);

            // 2. 标记对局进行中并跳转加载等待页
            _launchInProgress = true;
            _nav.NavigateTo("/online/loading");

            // 3. 启动游戏进程（内部触发 GameProcessStarted / GameProcessExited / GameProcessLaunchFailed）
            _launcher.StartGameProcess();
        }
        catch (Exception ex)
        {
            _launchInProgress = false;
            _nav.NavigateTo("/online/game");
            _ = _messageBox.ShowAsync(UiText.T("Launch.ConfigErrorTitle", "Failed to generate game configuration"), ex.Message,
                MessageBoxButtons.Ok, MessageBoxKind.Error);
        }
    }

    // ── 在线开局适配器：准备 / 提交（IOnlineRoomLauncher） ──

    /// <summary>
    /// 按适配器给出的计划写 spawn.ini / spawnmap.ini（数据来自 TryBegin 时冻结的房间快照）。
    /// </summary>
    /// <remarks>
    /// 写盘顺序**必须**用 <see cref="OnlineSpawnPlan.SourceOrder"/>：出生存点由
    /// <c>PlayerHouseInfo.RandomizeStart</c> 按传入顺序消耗共享随机数分配，
    /// 若按各端不同的 MultiOrder 写入，各端会算出不同的出生点。
    /// MultiOrder 只用于 MultiN 映射（<c>SpawnWritePolicy</c>）。
    /// </remarks>
    PreparedSpawn IOnlineRoomLauncher.Prepare(RoomLaunchData data, OnlineSpawnPlan plan, int gameId, Guid attemptId)
    {
        GameModeMap gameModeMap = data.Map;

        var peers = new Dictionary<string, SpawnPeer>(StringComparer.OrdinalIgnoreCase);
        foreach (SpawnPeer peer in plan.Peers)
            peers[peer.Name] = peer;

        // 1. 按 SourceOrder 排好再解析随机阵营/颜色：各端同一顺序 + 同一随机种子 → 结果一致
        var sourceOrdered = new List<PlayerInfo>(plan.SourceOrder.Length);
        foreach (string name in plan.SourceOrder)
        {
            PlayerInfo frozen = data.Find(name)
                ?? throw new InvalidOperationException(string.Format(
                    UiText.T("Room.PlayerLeftBeforeLaunch", "Player \"{0}\" is no longer in the room."), name));
            peers.TryGetValue(name, out SpawnPeer? peer);
            sourceOrdered.Add(ToPlayerInfo(frozen, peer));
        }

        var roster = MultiplayerOptionResolver.Resolve(
            sourceOrdered, data.AIPlayers, data.SideCount, data.RandomSeed, gameModeMap);

        // 2. SourceOrder 必须是本批真人的无重复全排列，Peers 必须逐人覆盖（避免静默漏人或写成 0 端口）
        if (roster.Players.Count != plan.SourceOrder.Length)
            throw new InvalidOperationException(UiText.T("Room.RosterChanged",
                "The player list changed while preparing the launch; please try again."));
        foreach (PlayerInfo player in roster.Players)
        {
            if (plan.MultiOrder.Length > 0 && !ContainsName(plan.MultiOrder, player.Name))
                throw new InvalidOperationException(UiText.T("Room.RosterChanged",
                    "The player list changed while preparing the launch; please try again."));
            if (!peers.ContainsKey(player.Name))
                throw new InvalidOperationException(string.Format(
                    UiText.T("Room.SpawnPeerMissing", "Missing tunnel endpoint for player \"{0}\"."), player.Name));
        }

        var policy = new SpawnWritePolicy(plan.SourceOrder, plan.MultiOrder, plan.WriteSourceIndex);

        SpawnIniGenerator.WriteSpawnIni(
            roster.Players, gameModeMap, data.RandomSeed, data.SideCount,
            gameId, data.IsHost,
            plan.Tunnel?.Address ?? string.Empty, plan.Tunnel?.UdpPort ?? 0,
            roster.AIPlayers,
            teamStartMappings: data.TeamStartMappings,
            gameOptions: data.GameOptions,
            policy: policy);

        SpawnIniGenerator.WriteMap(roster.Players, gameModeMap, data.GameOptions,
            roster.AIPlayers.Count, _spawnMapPatcher);

        return new PreparedSpawn(
            ProgramConstants.GamePath,
            SafePath.CombineFilePath(ProgramConstants.GamePath, ProgramConstants.SPAWNER_SETTINGS),
            SafePath.CombineFilePath(ProgramConstants.GamePath, ProgramConstants.SPAWNMAP_INI));
    }

    private static bool ContainsName(ImmutableArray<string> names, string name)
    {
        foreach (string item in names)
        {
            if (string.Equals(item, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>复用已写好的 spawn 文件启动游戏（导航到加载页 + 启动进程），只启动一次。</summary>
    public bool Commit(Guid attemptId)
    {
        bool started = false;
        try
        {
            // 适配器在自己的线程上调用：导航与进程启动统一切回 UI 线程执行
            _dispatcher.InvokeAsync(() =>
            {
                _launchInProgress = true;
                _nav.NavigateTo("/online/loading");
                _launcher.StartGameProcess();
                started = true;
            }).GetAwaiter().GetResult();
            return started;
        }
        catch (Exception ex)
        {
            _launchInProgress = false;
            _dispatcher.Post(() =>
            {
                _nav.NavigateTo("/online/game");
                _ = _messageBox.ShowAsync(UiText.T("Launch.ConfigErrorTitle", "Failed to generate game configuration"), ex.Message,
                    MessageBoxButtons.Ok, MessageBoxKind.Error);
            });
            return false;
        }
    }

    private static PlayerInfo ToPlayerInfo(PlayerInfo frozen, SpawnPeer? peer)
    {
        return new PlayerInfo
        {
            Name = frozen.Name,
            SideId = frozen.SideId,
            ColorId = frozen.ColorId,
            StartingLocation = frozen.StartingLocation,
            TeamId = frozen.TeamId,
            Ready = frozen.Ready,
            IPAddress = peer?.Ip ?? "0.0.0.0",
            Port = peer?.Port ?? frozen.Port
        };
    }

    private void OnGameProcessStarted()
    {
        // 游戏窗口已出现：按用户设置最小化宿主窗口（原版 MinimizeWindowsOnGameStart）
        if (UserINISettings.Instance.MinimizeWindowsOnGameStart.Value)
            _window.Features.State.SetMinimized(true);
    }

    private void OnGameProcessExited()
    {
        // Process.Exited 在后台线程触发，调度回 UI 线程操作窗口/导航
        _dispatcher.Post(() =>
        {
            if (!_launchInProgress)
                return;
            _launchInProgress = false;

            // 在线开局适配器：通知本局结束并回收资源（无本局尝试时为空操作）
            _room.NotifyOnlineProcessExited(GameProcessLogic.LastExitCode);

            // 对局结束后按数量/容量上限清理旧回放。
            ReplayManager.Prune();

            if (UserINISettings.Instance.MinimizeWindowsOnGameStart.Value)
                _window.Features.State.SetMinimized(false);

            _nav.NavigateTo("/online/game");
        });
    }

    private void OnGameProcessLaunchFailed(string title, string message)
    {
        // 启动失败：恢复窗口、弹错误框并回到房间（GameProcessExited 随之触发，
        // 但 _launchInProgress 已置 false，OnGameProcessExited 会直接返回避免重复导航）
        _dispatcher.Post(() =>
        {
            _launchInProgress = false;
            _room.NotifyOnlineProcessExited(-1);

            if (UserINISettings.Instance.MinimizeWindowsOnGameStart.Value)
                _window.Features.State.SetMinimized(false);

            _nav.NavigateTo("/online/game");
            _ = _messageBox.ShowAsync(title, message, MessageBoxButtons.Ok, MessageBoxKind.Error);
        });
    }

    public void Dispose()
    {
        _room.GameStartRequested -= OnGameStartRequested;
        _launcher.GameProcessStarted -= OnGameProcessStarted;
        _launcher.GameProcessExited -= OnGameProcessExited;
        _launcher.GameProcessLaunchFailed -= OnGameProcessLaunchFailed;
    }
}
