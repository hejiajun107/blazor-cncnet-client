using System;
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
public sealed class GameLaunchService : IDisposable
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
