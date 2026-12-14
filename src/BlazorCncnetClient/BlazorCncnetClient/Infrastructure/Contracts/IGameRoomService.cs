using CnCNetClient.Domain.Multiplayer;
using CnCNetClient.Domain.Multiplayer.CnCNet;
using CnCNetClient.Online;

namespace BlazorCncnetClient.Infrastructure;

/// <summary>
/// 游戏房间服务契约：建房/加入/离开、房间协议与选项同步、开始游戏。
/// </summary>
/// <remarks>
/// 由 <see cref="GameRoomService"/> 实现并以别名注册；UI 注入接口，插件可注册同接口替换。
/// 保持具体类型可解析，老插件不受影响。
/// </remarks>
public interface IGameRoomService
{
    event Action? Changed;
    event Action? GameStartRequested;
    event Action? HostInactiveWarningRequested;
    event Action<string>? UiSoundRequested;
    event Action? PlayerExtraOptionsChanged;

    int UniqueGameId { get; }
    string TunnelAddress { get; }
    int TunnelPort { get; }
    bool TunnelErrorMode { get; }
    IReadOnlyList<CnCNetTunnel> Tunnels { get; }
    CnCNetTunnel? CurrentTunnel { get; }
    string? MissingMapSHA1 { get; }
    string? MissingMapName { get; }
    MapDownloadState DownloadState { get; }
    CnCNetGame? LocalGame { get; }
    bool IsInGameRoom { get; }
    bool IsHost { get; }

    /// <summary>是否有进行中的在线开局尝试（适配器接管的房间在准备期间应禁用「开始」按钮）。</summary>
    bool IsOnlineLaunchBusy => false;

    /// <summary>发行包要求该游戏必须有在线开局适配器，但当前缺失（应禁用「开始」按钮）。</summary>
    bool IsOnlineAdapterMissing => false;

    bool IsJoined { get; }
    string RoomName { get; }
    int MaxPlayers { get; }
    bool IsCustomPassword { get; }
    bool Locked { get; }
    int SkillLevel { get; }
    GameModeMap? SelectedMap { get; }
    string HostName { get; }
    Channel? GameChannel { get; }
    IReadOnlyCollection<RoomPlayerState> Players { get; }
    IReadOnlyList<PlayerInfo> AIPlayers { get; }
    IReadOnlyList<GameSessionOption> GameOptions { get; }
    PlayerExtraOptions ExtraOptions { get; }
    IReadOnlyList<TeamStartMappingPreset> TeamStartMappingPresets { get; }
    bool TeamStartMappingsAllowed { get; }
    bool StartLocationSelectionDisabled { get; }
    HashSet<int> AllowedTeamStartMappingLocations { get; }
    int SpectatorSideIndex { get; }
    int TotalSlots { get; }
    int RandomSeed { get; }
    int SideCount { get; }

    List<TeamStartMapping> GetActiveTeamStartMappings();
    void SetForceRandomSides(bool value);
    void SetForceRandomColors(bool value);
    void SetForceRandomStarts(bool value);
    void SetForceNoTeams(bool value);
    void SetUseTeamStartMappings(bool use);
    void ApplyTeamStartMappingPreset(int presetIndex);
    void SetTeamStartMapping(int start, string team);
    void CreateGame(string roomName, int maxPlayers, string password = "", CnCNetTunnel? tunnel = null);
    void JoinGame(LobbyGameItem game, string? password);
    void InvitePlayer(string playerName);
    void LeaveGame();
    void SendRoomChat(string text);
    void ToggleReady();
    void ChangeOwnOptions(int side, int color, int start, int team);
    void AddAI();
    void RemoveAI(PlayerInfo ai);
    void SetAIOption(PlayerInfo ai, int side, int color, int start, int team);
    void SetAILevel(PlayerInfo ai, int level);
    void DownloadMissingMap();
    void ChangeMap(GameModeMap gameModeMap);
    void ChangeRoomSettings(string roomName, int maxPlayers, int skillLevel);
    void ToggleLock();
    void SetRoomPassword(string password);
    void KickPlayer(string playerName);
    void BanPlayer(string playerName);
    string GetPlayerIdent(string playerName);
    bool IsGameOptionForced(GameSessionOption option);
    void SetCheckBoxOption(GameSessionCheckBoxOption option, bool isChecked);
    void SetDropDownOption(GameSessionDropDownOption option, int selectedIndex);
    void BroadcastGameOptionsRefresh();
    void StartGame();
    void ResetHostActivity();
    void SelectTunnel(CnCNetTunnel tunnel);
    List<PlayerInfo> GetPlayerInfos();
    List<SpawnPointState> GetSpawnPointStates();
}
