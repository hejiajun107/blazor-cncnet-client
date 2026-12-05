using CnCNetClient.Domain.Multiplayer.CnCNet;
using CnCNetClient.Online;

namespace BlazorCncnetClient.Infrastructure;

/// <summary>
/// 大厅服务契约：频道/聊天/房间列表/玩家状态/私聊。
/// </summary>
/// <remarks>
/// 由 <see cref="LobbyService"/> 实现并以别名注册；UI 注入接口，插件在 RegisterServices 中
/// 注册同接口即可替换（解析时取最后一个注册，见 docs/service-di-plan.md §5.2）。
/// 保持具体类型 <see cref="LobbyService"/> 可解析，老插件不受影响。
/// </remarks>
public interface ILobbyService
{
    event Action? Changed;

    /// <summary>私聊会话存储变化。</summary>
    event Action? PmChanged;

    /// <summary>收到新私聊消息（发送者昵称）。</summary>
    event Action<string>? PmReceived;

    /// <summary>收到游戏邀请。</summary>
    event Action<GameInvitation>? GameInvitationReceived;

    /// <summary>邀请未被送达（被邀请者昵称）。</summary>
    event Action<string>? InvitationFailed;

    /// <summary>请求播放界面音效（gamecreated/pm）。</summary>
    event Action<string>? UiSoundRequested;

    /// <summary>请求打开私聊中心。</summary>
    event Action? PmCenterRequested;

    CnCNetGame? LocalGame { get; }
    Channel? CurrentChannel { get; }
    bool IsConnected { get; }
    IReadOnlyList<Channel> Channels { get; }
    IReadOnlyList<LobbyGameItem> Games { get; }
    IReadOnlyList<PmSession> PmSessions { get; }
    int PmUnreadTotal { get; }
    IReadOnlyList<ChannelCommand> ChannelCommands { get; }
    bool IsCurrentChannelAdmin { get; }
    bool CanInvite { get; }
    IReadOnlyList<IRCUser> OnlineUsers { get; }
    IReadOnlyList<RecentPlayer> RecentPlayers { get; }

    void RequestPmCenter();
    bool ConsumePmCenterRequest();
    void Initialize();
    void Logout();
    void SwitchChannel(Channel channel);
    CnCNetGame? GetGameForChannel(Channel? channel);
    void SendMessage(string text);
    void ExecuteChannelCommand(string text);
    ChannelUser? FindChannelUser(string playerName);
    bool IsSelf(string playerName);
    void InvitePlayer(ChannelUser user);
    void ToggleFriend(ChannelUser user);
    bool IsFriend(string playerName);
    void ToggleFriend(string playerName);
    void ToggleIgnore(string playerName, string? ident);
    bool IsIgnored(string playerName, string? ident);
    void ToggleIgnore(ChannelUser user);
    void SendPrivateMessage(string playerName, string message);
    void OpenPmSession(string playerName);
    PmSession? FindPmSession(string playerName);
    void MarkPmRead(string playerName);
    void ClosePmSession(string playerName);
    void DismissInvitation(string sender, string channelName);
    void ApplyFollowedGames();
}
