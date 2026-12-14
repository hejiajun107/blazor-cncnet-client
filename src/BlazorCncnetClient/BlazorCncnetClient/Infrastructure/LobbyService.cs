using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BlazorCncnetClient.Infrastructure.Online;
using CnCNetClient.Contracts;
using CnCNetClient.Core;
using CnCNetClient.Core.Enums;
using CnCNetClient.Domain.Multiplayer.CnCNet;
using CnCNetClient.Integration.Threading;
using CnCNetClient.Integration.XnaCompat;
using CnCNetClient.Online;
using CnCNetClient.Online.EventArguments;

namespace BlazorCncnetClient.Infrastructure
{
    /// <summary>
    /// 大厅状态服务（M3.2 spec §5.3）：维护频道 / 聊天 / 房间 / 玩家状态。
    /// 网络事件已由 CnCNetManager 派发到 UI 线程，此处仅做聚合与缓存。
    /// 房间列表协议迁移自原客户端 GameBroadcastChannel_CTCPReceived。
    /// </summary>
    public sealed class LobbyService : ILobbyService, IDisposable
    {
        private const int STALE_GAME_SECONDS = 15;
        private const int CLEANUP_INTERVAL_MS = 5000;
        private const int PM_MESSAGE_LIMIT = 300;

        public event Action? Changed;

        /// <summary>私聊会话存储变化（M3.8 多标签私聊中心）：新增/关闭/未读/消息变更时触发。</summary>
        public event Action? PmChanged;

        /// <summary>收到新私聊消息（参数为发送者昵称，M3.8）：UI 用于自动打开/激活会话。</summary>
        public event Action<string>? PmReceived;

        /// <summary>收到游戏邀请（第六轮补缺，原版 HandleGameInviteCommand）：UI 弹顶部邀请条。</summary>
        public event Action<GameInvitation>? GameInvitationReceived;

        /// <summary>邀请未被送达（原版 HandleGameInvitationFailedNotification）：参数为被邀请者昵称。</summary>
        public event Action<string>? InvitationFailed;

        /// <summary>请求播放界面音效（对齐原版 EnhancedSoundEffect：gamecreated/pm）。</summary>
        public event Action<string>? UiSoundRequested;

        private readonly CnCNetManager _manager;
        private readonly GameCollection _gameCollection;
        private readonly CnCNetUserData _userData;
        private readonly IDispatcher _dispatcher;
        private readonly GameRoomService _room;
        private readonly OnlineGameAdapterRegistry _onlineAdapters;

        private readonly List<Channel> _channels = new();
        private readonly List<Channel> _broadcastChannels = new();
        private readonly List<LobbyGameItem> _games = new();
        private readonly Dictionary<string, LobbyGameItem> _gamesByHost = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PmSession> _pmSessions = new(StringComparer.OrdinalIgnoreCase);
        private Timer? _cleanupTimer;
        private bool _initialized;
        private bool _wired;
        private bool _rejoinPending;
        private bool _pmCenterRequested;

        public CnCNetGame? LocalGame { get; }
        public Channel? CurrentChannel { get; private set; }
        public bool IsConnected => _manager.IsConnected;
        public IReadOnlyList<Channel> Channels => _channels;
        public IReadOnlyList<LobbyGameItem> Games => _games;

        /// <summary>私聊会话列表（M3.8）：按最近活动时间倒序，供多标签栏渲染。</summary>
        public IReadOnlyList<PmSession> PmSessions =>
            _pmSessions.Values.OrderByDescending(s => s.LastActivity).ToList();

        /// <summary>未读私聊总数（顶栏「消息」角标）。</summary>
        public int PmUnreadTotal => _pmSessions.Values.Sum(s => s.UnreadCount);

        /// <summary>请求打开私聊中心（原版 F4）：大厅页已打开时立即响应，否则由页面初始化时消费。</summary>
        public event Action? PmCenterRequested;

        public void RequestPmCenter()
        {
            _pmCenterRequested = true;
            PmCenterRequested?.Invoke();
        }

        /// <summary>取走并清除「打开私聊中心」请求（页面初始化时调用）。</summary>
        public bool ConsumePmCenterRequest()
        {
            bool requested = _pmCenterRequested;
            _pmCenterRequested = false;
            return requested;
        }

        public LobbyService(CnCNetManager manager, GameCollection gameCollection, CnCNetUserData userData, IDispatcher dispatcher, GameRoomService room, OnlineGameAdapterRegistry onlineAdapters)
        {
            _manager = manager;
            _gameCollection = gameCollection;
            _userData = userData;
            _dispatcher = dispatcher;
            _room = room;
            _onlineAdapters = onlineAdapters;
            LocalGame = _gameCollection.GameList.Find(g =>
                string.Equals(g.InternalName, ClientConfiguration.Instance.LocalGame, StringComparison.InvariantCultureIgnoreCase));

            ChannelCommands = new List<ChannelCommand>
            {
                new("KICK", UiText.T("LobbySvc.CmdKickDesc", "Kick a player from the channel"), RequiresAdmin: true, HandleKick),
                new("BAN", UiText.T("LobbySvc.CmdBanDesc", "Ban a player (by host)"), RequiresAdmin: true, HandleBan),
                new("MUTE", UiText.T("LobbySvc.CmdMuteDesc", "Mute a player"), RequiresAdmin: true, args => HandleVoice(args, muted: true)),
                new("VOICE", UiText.T("LobbySvc.CmdVoiceDesc", "Unmute a player"), RequiresAdmin: true, args => HandleVoice(args, muted: false)),
                new("INVITE", UiText.T("LobbySvc.CmdInviteDesc", "Invite a player to the current game"), RequiresAdmin: false, HandleInvite),
                new("HELP", UiText.T("LobbySvc.CmdHelpDesc", "Show available channel commands"), RequiresAdmin: false, _ => ShowCommandHelp()),
            };
        }

        /// <summary>订阅管理器事件并（若已连接）直接进入大厅状态。</summary>
        public void Initialize()
        {
            if (_initialized)
                return;
            _initialized = true;
            WireManager();
            if (_manager.IsConnected)
                JoinDefaultChannels();
        }

        /// <summary>离开大厅：断开连接并清理状态。</summary>
        public void Logout()
        {
            // 主动登出不涉及「重连补 JOIN」，避免下次手动登录时重复 JOIN。
            _rejoinPending = false;
            foreach (var channel in _channels)
            {
                _manager.LeaveFromChannel(channel);
                UnwireChannel(channel);
            }
            foreach (var channel in _broadcastChannels)
            {
                channel.CTCPReceived -= OnBroadcastCTCP;
                _manager.LeaveFromChannel(channel);
            }
            _channels.Clear();
            _broadcastChannels.Clear();
            ClearGames();
            _pmSessions.Clear();
            if (_manager.IsConnected)
                _manager.Disconnect();
            CurrentChannel = null;
            NotifyChanged();
        }

        private void WireManager()
        {
            if (_wired)
                return;
            _wired = true;
            _manager.Connected += OnConnected;
            _manager.Disconnected += OnDisconnected;
            _manager.ConnectionLost += OnConnectionLost;
            _manager.PrivateMessageReceived += OnPrivateMessageReceived;
            _manager.PrivateCTCPReceived += OnPrivateCTCPReceived;
            _cleanupTimer = new Timer(_ => _dispatcher.Post(CleanupStaleGames), null, CLEANUP_INTERVAL_MS, CLEANUP_INTERVAL_MS);
        }

        private void OnConnected(object? sender, EventArgs e)
        {
            // 断线重连：manager 只清理非持久频道，持久聊天/广播频道对象仍留在 channels 里，
            // ClearState 也会丢掉本地引用。因此重连后必须重新 JOIN，否则客户端「以为」在频道里，
            // 服务器侧实际未加入（PRIVMSG 401/404、成员列表为空），只能重启客户端恢复。
            bool rejoin = _rejoinPending;
            _rejoinPending = false;

            JoinDefaultChannels();

            if (rejoin)
            {
                foreach (var channel in _channels)
                    channel.Join();
                foreach (var channel in _broadcastChannels)
                    channel.Join();
            }

            NotifyChanged();
        }

        private void OnDisconnected(object? sender, EventArgs e)
        {
            _rejoinPending = true;
            ClearState();
            NotifyChanged();
        }

        private void OnConnectionLost(object? sender, ConnectionLostEventArgs e)
        {
            _rejoinPending = true;
            ClearState();
            NotifyChanged();
        }

        private void ClearState()
        {
            foreach (var channel in _channels)
                UnwireChannel(channel);
            foreach (var channel in _broadcastChannels)
                channel.CTCPReceived -= OnBroadcastCTCP;
            _channels.Clear();
            _broadcastChannels.Clear();
            CurrentChannel = null;
            ClearGames();
            // 私聊会话不在断线时清空：重连后仍需保留历史（原版 PrivateMessagingWindow 同样跨重连保留），
            // 仅登出（Logout）时清空。
        }

        private void ClearGames()
        {
            _games.Clear();
            _gamesByHost.Clear();
        }

        private void JoinDefaultChannels()
        {
            foreach (var game in _gameCollection.GameList.Where(ShouldFollowGame))
            {
                string uiName = game.UIName ?? game.InternalName ?? "CnCNet";

                if (!string.IsNullOrEmpty(game.ChatChannel))
                    EnsureChannel(uiName, game.ChatChannel!, persistent: true);
                if (!string.IsNullOrEmpty(game.GameBroadcastChannel))
                    EnsureBroadcastChannel(uiName, game.GameBroadcastChannel!);
            }

            var target = _channels.FirstOrDefault(c => c.ChannelName == LocalGame?.ChatChannel)
                ?? _channels.FirstOrDefault();
            if (target is not null && CurrentChannel != target)
            {
                CurrentChannel = target;
                target.RequestUserInfo();
            }
        }

        /// <summary>本机游戏适配器是否接受该房间频道（无适配器时一律接受）。</summary>
        private bool AcceptRoomForLocalGame(string channelName)
        {
            if (LocalGame is null || string.IsNullOrEmpty(channelName))
                return true;
            IOnlineGameAdapter? adapter = _onlineAdapters.Resolve(LocalGame.InternalName);
            return adapter is null || adapter.AcceptRoom(channelName);
        }

        /// <summary>
        /// 是否应加入该游戏频道：始终启用的通用频道、本机游戏、以及设置里勾选跟随的游戏
        /// （原版 CnCNetLobby：本地游戏固定加入，其余游戏按 UserINISettings.IsGameFollowed）。
        /// </summary>
        private bool ShouldFollowGame(CnCNetGame game)
        {
            if (!game.Supported || string.IsNullOrEmpty(game.ChatChannel))
                return false;

            if (game.AlwaysEnabled || LocalGame is null)
                return true;

            if (string.Equals(game.InternalName, LocalGame.InternalName, StringComparison.OrdinalIgnoreCase))
                return true;

            bool defaultDecision = !string.IsNullOrEmpty(game.InternalName)
                && UserINISettings.Instance.IsGameFollowed(game.InternalName.ToUpperInvariant());

            // 在线开局适配器可自定义「跟随哪些游戏」（如专用大厅只跟随自身与公共必选频道）
            IOnlineGameAdapter? adapter = _onlineAdapters.Resolve(LocalGame.InternalName);
            return adapter is null
                ? defaultDecision
                : adapter.FollowChannel(game.InternalName ?? string.Empty, game.AlwaysEnabled, defaultDecision);
        }

        /// <summary>
        /// 应用「跟随的游戏」设置（原版 CnCNetLobby.Instance_SettingsSaved）：已连接时即时加入/离开对应游戏的
        /// 聊天与房间广播频道，无需重连；大厅频道下拉由 <see cref="Channels"/> 驱动，随勾选同步变化。
        /// </summary>
        public void ApplyFollowedGames()
        {
            if (!_manager.IsConnected || LocalGame is null)
                return;

            var followedChatNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var followedBroadcastNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var game in _gameCollection.GameList.Where(ShouldFollowGame))
            {
                if (!string.IsNullOrEmpty(game.ChatChannel))
                    followedChatNames.Add(game.ChatChannel!);
                if (!string.IsNullOrEmpty(game.GameBroadcastChannel))
                    followedBroadcastNames.Add(game.GameBroadcastChannel!);
            }

            // 取消跟随：离开并从频道列表移除（#cncnet 等 AlwaysEnabled 频道永不取消）。
            foreach (var channel in _channels.ToList())
            {
                if (followedChatNames.Contains(channel.ChannelName))
                    continue;
                channel.Leave();
                UnwireChannel(channel);
                _channels.Remove(channel);
            }

            foreach (var channel in _broadcastChannels.ToList())
            {
                if (followedBroadcastNames.Contains(channel.ChannelName))
                    continue;
                channel.CTCPReceived -= OnBroadcastCTCP;
                channel.Leave();
                _broadcastChannels.Remove(channel);
            }

            // 新勾选：加入聊天与广播频道（已存在但此前 PART 过的频道需重新 JOIN）。
            foreach (var game in _gameCollection.GameList.Where(ShouldFollowGame))
            {
                string uiName = game.UIName ?? game.InternalName ?? "CnCNet";

                if (!string.IsNullOrEmpty(game.ChatChannel))
                {
                    var existing = _manager.FindChannel(game.ChatChannel!);
                    bool listed = existing is not null && _channels.Contains(existing);
                    var channel = EnsureChannel(uiName, game.ChatChannel!, persistent: true);
                    if (existing is not null && !listed)
                        channel.Join();
                }

                if (!string.IsNullOrEmpty(game.GameBroadcastChannel))
                {
                    var existing = _manager.FindChannel(game.GameBroadcastChannel!);
                    bool listed = existing is not null && _broadcastChannels.Contains(existing);
                    var channel = EnsureBroadcastChannel(uiName, game.GameBroadcastChannel!);
                    if (existing is not null && !listed)
                        channel.Join();
                }
            }

            if (CurrentChannel is null || !_channels.Contains(CurrentChannel))
            {
                CurrentChannel = _channels.FirstOrDefault(c => c.ChannelName == LocalGame.ChatChannel)
                    ?? _channels.FirstOrDefault();
                CurrentChannel?.RequestUserInfo();
            }

            NotifyChanged();
        }

        private Channel EnsureChannel(string uiName, string channelName, bool persistent)
        {
            var channel = _manager.FindChannel(channelName);
            if (channel is null)
            {
                channel = _manager.CreateChannel(uiName, channelName, persistent, isChatChannel: true, password: null);
                _manager.AddChannel(channel);
                _channels.Add(channel);
                WireChannel(channel);
                channel.Join();
            }
            else if (!_channels.Contains(channel))
            {
                _channels.Add(channel);
                WireChannel(channel);
            }

            return channel;
        }

        private Channel EnsureBroadcastChannel(string uiName, string channelName)
        {
            var channel = _manager.FindChannel(channelName);
            if (channel is null)
            {
                channel = _manager.CreateChannel(string.Format(UiText.T("LobbySvc.BroadcastChannelName", "{0} Broadcast"), uiName), channelName, persistent: true, isChatChannel: false, password: null);
                _manager.AddChannel(channel);
                channel.Join();
            }

            if (!_broadcastChannels.Contains(channel))
            {
                channel.CTCPReceived += OnBroadcastCTCP;
                _broadcastChannels.Add(channel);
            }

            return channel;
        }

        private void WireChannel(Channel channel)
        {
            channel.MessageAdded += OnChannelMessageAdded;
            channel.UserAdded += OnChannelUserChanged;
            channel.UserLeft += OnChannelUserChanged;
            channel.UserKicked += OnChannelUserChanged;
            channel.UserQuitIRC += OnChannelUserChanged;
            channel.UserListReceived += OnChannelUserChanged;
        }

        private void UnwireChannel(Channel channel)
        {
            channel.MessageAdded -= OnChannelMessageAdded;
            channel.UserAdded -= OnChannelUserChanged;
            channel.UserLeft -= OnChannelUserChanged;
            channel.UserKicked -= OnChannelUserChanged;
            channel.UserQuitIRC -= OnChannelUserChanged;
            channel.UserListReceived -= OnChannelUserChanged;
            channel.CTCPReceived -= OnBroadcastCTCP;
        }

        /// <summary>切换当前聊天频道。</summary>
        public void SwitchChannel(Channel channel)
        {
            if (channel == CurrentChannel || !channel.IsChatChannel)
                return;
            CurrentChannel = channel;
            channel.RequestUserInfo();
            NotifyChanged();
        }

        /// <summary>频道对应的游戏（用于在大厅频道名旁显示游戏 logo）；频道为空或通用频道等找不到时返回 null。</summary>
        public CnCNetGame? GetGameForChannel(Channel? channel)
        {
            if (channel is null)
                return null;

            return _gameCollection.GameList.FirstOrDefault(g =>
                !string.IsNullOrEmpty(g.ChatChannel) &&
                string.Equals(g.ChatChannel, channel.ChannelName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>向当前频道发送聊天消息；以 / 开头的输入按频道指令处理（M3.9）。</summary>
        public void SendMessage(string text)
        {
            if (CurrentChannel is null || string.IsNullOrWhiteSpace(text))
                return;
            var message = text.Trim();
            if (message.Length == 0)
                return;

            if (message.StartsWith('/'))
            {
                ExecuteChannelCommand(message);
                return;
            }

            var defaultColor = _manager.GetIRCColors().FirstOrDefault(c => c.Selectable)
                ?? _manager.GetIRCColors().First();
            CurrentChannel.SendChatMessage(message, defaultColor);
        }

        // ── M3.9 频道指令（邀请/踢/禁言，复用指令注册表模式） ──

        /// <summary>可用的频道指令注册表（/ 开头输入触发，见 <see cref="ExecuteChannelCommand"/>）。</summary>
        public IReadOnlyList<ChannelCommand> ChannelCommands { get; }

        /// <summary>当前用户是否为当前频道的管理员（决定指令/菜单权限）。</summary>
        public bool IsCurrentChannelAdmin
        {
            get
            {
                var self = FindChannelUser(ProgramConstants.PLAYERNAME);
                return self is not null && self.IsAdmin;
            }
        }

        /// <summary>解析并执行一条 / 频道指令（未知指令/无权限在频道内给出系统提示）。</summary>
        public void ExecuteChannelCommand(string text)
        {
            if (CurrentChannel is null)
                return;

            var trimmed = text.Trim().Substring(1);
            int spaceIndex = trimmed.IndexOf(' ');
            string commandName = spaceIndex == -1 ? trimmed : trimmed.Substring(0, spaceIndex);
            string args = spaceIndex == -1 ? string.Empty : trimmed.Substring(spaceIndex + 1).Trim();

            var command = ChannelCommands.FirstOrDefault(c =>
                string.Equals(c.Command, commandName, StringComparison.OrdinalIgnoreCase));
            if (command is null)
            {
                AddChannelMessage(string.Format(UiText.T("LobbySvc.UnknownCommand", "Unknown command /{0}. Type /help for available commands."), commandName));
                return;
            }

            if (command.RequiresAdmin && !IsCurrentChannelAdmin)
            {
                AddChannelMessage(string.Format(UiText.T("LobbySvc.AdminRequired", "/{0} requires channel administrator privileges."), command.Command));
                return;
            }

            command.Handler(args);
        }

        /// <summary>按昵称在当前频道查找玩家（大小写不敏感）。</summary>
        public ChannelUser? FindChannelUser(string playerName)
        {
            if (CurrentChannel is null || string.IsNullOrEmpty(playerName))
                return null;
            return CurrentChannel.Users.Find(playerName);
        }

        private void HandleKick(string args)
        {
            var name = FirstArg(args);
            if (name is null)
            {
                AddChannelMessage(UiText.T("LobbySvc.KickUsage", "Usage: /kick <player name>"));
                return;
            }
            if (IsSelf(name))
            {
                AddChannelMessage(UiText.T("LobbySvc.KickSelf", "You cannot kick yourself."));
                return;
            }
            if (FindChannelUser(name) is null)
            {
                AddChannelMessage(string.Format(UiText.T("LobbySvc.PlayerNotFound", "Player {0} not found in the current channel."), name));
                return;
            }
            CurrentChannel!.SendKickMessage(name, 8);
            AddChannelMessage(string.Format(UiText.T("LobbySvc.KickDone", "Kicked {0} from the channel."), name));
        }

        private void HandleBan(string args)
        {
            var name = FirstArg(args);
            if (name is null)
            {
                AddChannelMessage(UiText.T("LobbySvc.BanUsage", "Usage: /ban <player name>"));
                return;
            }
            if (IsSelf(name))
            {
                AddChannelMessage(UiText.T("LobbySvc.BanSelf", "You cannot ban yourself."));
                return;
            }
            var user = FindChannelUser(name);
            if (user is null)
            {
                AddChannelMessage(string.Format(UiText.T("LobbySvc.PlayerNotFound", "Player {0} not found in the current channel."), name));
                return;
            }
            // 封禁按 host（缺失时回退昵称），并连带踢出
            var host = string.IsNullOrEmpty(user.IRCUser.Hostname) ? name : user.IRCUser.Hostname;
            CurrentChannel!.SendBanMessage(host, 8);
            CurrentChannel.SendKickMessage(name, 8);
            AddChannelMessage(string.Format(UiText.T("LobbySvc.BanDone", "Banned {0}."), name));
        }

        private void HandleVoice(string args, bool muted)
        {
            var name = FirstArg(args);
            if (name is null)
            {
                AddChannelMessage(muted
                    ? UiText.T("LobbySvc.MuteUsage", "Usage: /mute <player name>")
                    : UiText.T("LobbySvc.VoiceUsage", "Usage: /voice <player name>"));
                return;
            }
            if (IsSelf(name))
            {
                AddChannelMessage(muted
                    ? UiText.T("LobbySvc.MuteSelf", "You cannot mute yourself.")
                    : UiText.T("LobbySvc.VoiceSelf", "You cannot unmute yourself."));
                return;
            }
            if (FindChannelUser(name) is null)
            {
                AddChannelMessage(string.Format(UiText.T("LobbySvc.PlayerNotFound", "Player {0} not found in the current channel."), name));
                return;
            }
            _manager.SendCustomMessage(new QueuedMessage(
                $"MODE {CurrentChannel!.ChannelName} {(muted ? "-" : "+")}v {name}",
                QueuedMessageType.INSTANT_MESSAGE, 8));
            AddChannelMessage(muted
                ? string.Format(UiText.T("LobbySvc.MuteDone", "Muted {0}."), name)
                : string.Format(UiText.T("LobbySvc.VoiceDone", "Unmuted {0}."), name));
        }

        private void HandleInvite(string args)
        {
            var name = FirstArg(args);
            if (name is null)
            {
                AddChannelMessage(UiText.T("LobbySvc.InviteUsage", "Usage: /invite <player name>"));
                return;
            }
            if (!_room.IsInGameRoom)
            {
                AddChannelMessage(UiText.T("LobbySvc.InviteNoRoom", "Please create or join a game room before inviting players."));
                return;
            }
            _room.InvitePlayer(name);
            AddChannelMessage(string.Format(UiText.T("LobbySvc.InviteDone", "Invited {0} to the game."), name));
        }

        private void ShowCommandHelp()
        {
            var help = string.Join("  ", ChannelCommands.Select(c => $"/{c.Command}"));
            AddChannelMessage(string.Format(UiText.T("LobbySvc.HelpPrefix", "Available channel commands: {0}"), help));
        }

        private static string? FirstArg(string args)
        {
            var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 0 ? null : parts[0];
        }

        /// <summary>向当前频道追加本地系统消息（指令反馈，不发送到服务器）。</summary>
        private void AddChannelMessage(string message)
        {
            CurrentChannel?.AddMessage(new ChatMessage(ColorConstants.Yellow, message));
        }

        // ── 玩家右键动作（M3.3 spec §5.3.3：私聊/邀请/加友/屏蔽） ──

        /// <summary>目标是否为自己（对自己不出菜单）。</summary>
        public bool IsSelf(string playerName) =>
            string.Equals(playerName, ProgramConstants.PLAYERNAME, StringComparison.OrdinalIgnoreCase);

        /// <summary>是否可邀请加入（第六轮补缺，原版 GlobalContextMenu Invite 判定：仅在游戏房间内可邀请）。</summary>
        public bool CanInvite => _room.IsInGameRoom;

        /// <summary>邀请频道玩家加入当前游戏房间（第六轮补缺，INVITE 私有 CTCP，复用频道 /invite 指令通道）。</summary>
        public void InvitePlayer(ChannelUser user)
        {
            if (user is null)
                return;
            _room.InvitePlayer(user.IRCUser.Name);
            NotifyChanged();
        }

        /// <summary>加友 / 取消加友，并同步 <see cref="IRCUser.IsFriend"/>。</summary>
        public void ToggleFriend(ChannelUser user)
        {
            _userData.ToggleFriend(user.IRCUser.Name);
            user.IRCUser.IsFriend = _userData.IsFriend(user.IRCUser.Name);
            NotifyChanged();
        }

        /// <summary>昵称是否为好友（2-1 房间筛选「好友专用」判定）。</summary>
        public bool IsFriend(string playerName) =>
            !string.IsNullOrEmpty(playerName) && _userData.IsFriend(playerName);

        /// <summary>加友 / 取消加友（在线房间玩家，无 <see cref="ChannelUser"/> 实例，2-2）。</summary>
        public void ToggleFriend(string playerName) => _userData.ToggleFriend(playerName);

        /// <summary>屏蔽 / 取消屏蔽（在线房间玩家，按 ident，缺失时回退昵称，2-2）。</summary>
        public void ToggleIgnore(string playerName, string? ident)
        {
            _userData.ToggleIgnoreUser(string.IsNullOrEmpty(ident) ? playerName : ident);
            NotifyChanged();
        }

        /// <summary>是否已屏蔽（在线房间玩家，ident 缺失回退昵称，2-2）。</summary>
        public bool IsIgnored(string playerName, string? ident) =>
            _userData.IsIgnored(string.IsNullOrEmpty(ident) ? playerName : ident);

        /// <summary>屏蔽 / 取消屏蔽（按 ident，缺失时回退昵称）。</summary>
        public void ToggleIgnore(ChannelUser user)
        {
            var ident = string.IsNullOrEmpty(user.IRCUser.Ident) ? user.IRCUser.Name : user.IRCUser.Ident;
            _userData.ToggleIgnoreUser(ident);
            user.IRCUser.IsIgnored = _userData.IsIgnored(ident);
            NotifyChanged();
        }

        /// <summary>在线玩家列表（全局，房间页「邀请玩家」浮层数据源，第六轮补缺）。</summary>
        public IReadOnlyList<IRCUser> OnlineUsers => _manager.UserList;

        /// <summary>最近玩家列表（第七轮补缺，原版 RecentPlayerTable 数据源；开始游戏时由 GameRoomService 记录）。</summary>
        public IReadOnlyList<RecentPlayer> RecentPlayers => _userData.RecentList;

        /// <summary>发送私聊消息（M3.3 快捷单聊；M3.8 扩展为多标签会话存储，本方消息即时入列）。</summary>
        public void SendPrivateMessage(string playerName, string message)
        {
            if (string.IsNullOrWhiteSpace(playerName) || string.IsNullOrWhiteSpace(message))
                return;
            var text = message.Trim();
            if (text.Length == 0)
                return;
            _manager.SendCustomMessage(new QueuedMessage(
                $"PRIVMSG {playerName} :{text}", QueuedMessageType.SYSTEM_MESSAGE, 0));

            var session = GetOrCreateSession(playerName);
            AddPmMessage(session, ProgramConstants.PLAYERNAME, text, true);
            session.LastActivity = DateTime.Now;
            session.UnreadCount = 0;
            PmChanged?.Invoke();
        }

        // ── M3.8 私聊多标签：会话存储与接收 ──

        /// <summary>确保会话存在（右键「私聊」时先建档）。</summary>
        public void OpenPmSession(string playerName)
        {
            if (string.IsNullOrWhiteSpace(playerName))
                return;
            GetOrCreateSession(playerName);
            PmChanged?.Invoke();
        }

        /// <summary>查找会话（UI 按激活标签取消息列表）。</summary>
        public PmSession? FindPmSession(string playerName) =>
            !string.IsNullOrWhiteSpace(playerName) && _pmSessions.TryGetValue(playerName, out var session)
                ? session
                : null;

        /// <summary>标记会话已读（激活标签 / 展示会话时清零未读）。</summary>
        public void MarkPmRead(string playerName)
        {
            if (_pmSessions.TryGetValue(playerName, out var session) && session.UnreadCount != 0)
            {
                session.UnreadCount = 0;
                PmChanged?.Invoke();
            }
        }

        /// <summary>关闭（移除）会话标签。</summary>
        public void ClosePmSession(string playerName)
        {
            if (_pmSessions.Remove(playerName))
                PmChanged?.Invoke();
        }

        private PmSession GetOrCreateSession(string playerName)
        {
            if (!_pmSessions.TryGetValue(playerName, out var session))
            {
                session = new PmSession(playerName);
                _pmSessions[playerName] = session;
            }
            return session;
        }

        /// <summary>追加私聊消息（M4.9 内存有界：与 <see cref="Channel"/> 的 MESSAGE_LIMIT 同语义，超出削头）。</summary>
        private static void AddPmMessage(PmSession session, string senderName, string text, bool isMine)
        {
            if (session.Messages.Count == PM_MESSAGE_LIMIT)
                session.Messages.RemoveAt(0);
            session.Messages.Add(new PmMessage(senderName, text, DateTime.Now, isMine));
        }

        private void OnPrivateMessageReceived(object? sender, CnCNetPrivateMessageEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Sender) || string.IsNullOrEmpty(e.Message))
                return;
            if (IsSelf(e.Sender))
                return;

            // 屏蔽判定按 ident（缺失回退昵称），与右键屏蔽逻辑一致
            var ircUser = _manager.UserList.Find(u =>
                string.Equals(u.Name, e.Sender, StringComparison.OrdinalIgnoreCase));
            var ident = ircUser is not null && !string.IsNullOrEmpty(ircUser.Ident)
                ? ircUser.Ident
                : e.Sender;
            if (_userData.IsIgnored(ident))
                return;
            // 原版 PrivateMessagingWindow：按「允许私信来源」设置过滤（None / 仅好友 / 当前频道）。
            if (!CanReceivePrivateMessagesFrom(e.Sender))
                return;

            var session = GetOrCreateSession(e.Sender);
            AddPmMessage(session, e.Sender, e.Message, false);
            session.LastActivity = DateTime.Now;
            session.UnreadCount++;
            // 原版 PrivateMessagingWindow：收到私聊时播放 pm.wav
            UiSoundRequested?.Invoke(UiSoundService.PrivateMessage);
            PmReceived?.Invoke(session.UserName);
            PmChanged?.Invoke();
        }

        /// <summary>
        /// 是否接受来自该玩家的私聊（对齐原版 PrivateMessagingWindow.PrivateMessageHandler_PrivateMessageReceived）：
        /// None 全部拒绝；仅好友时非好友拒绝；其它模式要求发送者在当前频道（好友不受频道限制）。
        /// </summary>
        private bool CanReceivePrivateMessagesFrom(string sender)
        {
            int state = UserINISettings.Instance.AllowPrivateMessagesFromState.Value;

            if (state == (int)AllowPrivateMessagesFromEnum.None)
                return false;

            bool isFriend = _userData.IsFriend(sender);

            if (state == (int)AllowPrivateMessagesFromEnum.Friends && !isFriend)
                return false;

            if (!isFriend &&
                state != (int)AllowPrivateMessagesFromEnum.All &&
                CurrentChannel?.Users.Find(sender) is null)
                return false;

            return true;
        }

        private void OnChannelMessageAdded(object? sender, IRCMessageEventArgs e) => NotifyChanged();

        private void OnChannelUserChanged(object? sender, EventArgs e) => NotifyChanged();

        // ── 游戏邀请（第六轮补缺，迁移原版 CnCNetLobby 私有 CTCP 处理：INVITE 接收 + INVITATION_FAILED） ──

        /// <summary>待处理邀请去重表：key = sender|channelName（原版 invitationIndex：同一邀请只弹一次）。</summary>
        private readonly HashSet<string> _pendingInvitations = new(StringComparer.OrdinalIgnoreCase);

        private void OnPrivateCTCPReceived(object? sender, PrivateCTCPEventArgs e)
        {
            if (e.Message.StartsWith(ProgramConstants.GAME_INVITE_CTCP_COMMAND + " "))
                HandleGameInviteCommand(e.Sender, e.Message.Substring(ProgramConstants.GAME_INVITE_CTCP_COMMAND.Length + 1));
            else if (string.Equals(e.Message, ProgramConstants.GAME_INVITATION_FAILED_CTCP_COMMAND, StringComparison.Ordinal))
                HandleGameInvitationFailedNotification(e.Sender);
        }

        /// <summary>
        /// 接收游戏邀请：解析 <c>频道名;房名[;密码]</c>，做「在线/未屏蔽 + 仅好友」检查，
        /// 去重后通过 <see cref="GameInvitationReceived"/> 交给 UI 弹邀请条（原版 HandleGameInviteCommand）。
        /// </summary>
        private void HandleGameInviteCommand(string sender, string argumentsString)
        {
            var arguments = argumentsString.Split(';');
            if (arguments.Length < 2 || arguments.Length > 3)
                return;

            string channelName = arguments[0];
            string gameName = arguments[1];
            string password = arguments.Length == 3 ? arguments[2] : string.Empty;

            if (!CanReceiveInvitationMessagesFrom(sender))
                return;

            var gameIndex = _games.FindIndex(g => string.Equals(g.ChannelName, channelName, StringComparison.OrdinalIgnoreCase));

            if (gameIndex < 0 ||
                !AcceptRoomForLocalGame(channelName) ||
                (UserINISettings.Instance.AllowGameInvitesFromFriendsOnly.Value && !_userData.IsFriend(sender)))
            {
                // 通知发起方：邀请无法送达（原版：无法加入游戏 / 仅接受好友邀请时仍回执）
                _manager.SendCustomMessage(new QueuedMessage(
                    $"PRIVMSG {sender} :\u0001{ProgramConstants.GAME_INVITATION_FAILED_CTCP_COMMAND}\u0001",
                    QueuedMessageType.CHAT_MESSAGE, 0));
                return;
            }

            string key = sender + "|" + channelName;
            if (_pendingInvitations.Contains(key))
                return;

            _pendingInvitations.Add(key);
            // 原版 CnCNetLobby：收到游戏邀请时播放 pm.wav
            UiSoundRequested?.Invoke(UiSoundService.PrivateMessage);
            GameInvitationReceived?.Invoke(new GameInvitation(sender, gameName, channelName, password));
        }

        /// <summary>邀请送达失败回执：在房间时提示发起方（原版 HandleGameInvitationFailedNotification，GameLobby.AddWarning）。</summary>
        private void HandleGameInvitationFailedNotification(string sender)
        {
            if (!_room.IsInGameRoom)
                return;
            _room.AddRoomWarning(
                string.Format(UiText.T("LobbySvc.InvitationFailed", "{0} cannot receive your invitation; they may be in a game or only accept invitations from friends. Please make sure the room is not locked and is visible in the lobby, then try again."), sender));
        }

        /// <summary>是否接受来自该玩家的邀请：在线且未被屏蔽（原版 CanReceiveInvitationMessagesFrom）。</summary>
        private bool CanReceiveInvitationMessagesFrom(string sender)
        {
            var iu = _manager.UserList.Find(u => string.Equals(u.Name, sender, StringComparison.OrdinalIgnoreCase));
            if (iu is null)
                return false;
            if (_userData.IsIgnored(iu.Ident))
                return false;
            return true;
        }

        /// <summary>接受/拒绝邀请后清理去重表（UI 调用）。</summary>
        public void DismissInvitation(string sender, string channelName)
            => _pendingInvitations.Remove(sender + "|" + channelName);

        // ── 房间列表（游戏广播协议解析，迁移自原客户端 GameBroadcastChannel_CTCPReceived） ──

        private void OnBroadcastCTCP(object? sender, ChannelCTCPEventArgs e)
        {
            if (!e.Message.StartsWith("GAME "))
                return;

            var split = e.Message.Substring(5).Split(';');
            if (split.Length != 14)
                return;

            try
            {
                if (split[0] != ProgramConstants.CNCNET_PROTOCOL_REVISION)
                    return;

                string gameVersion = split[1];
                int maxPlayers = int.TryParse(split[2], out var mp) ? mp : 0;
                string roomChannel = split[3];
                if (!AcceptRoomForLocalGame(roomChannel))
                    return;
                string roomName = split[4];
                string flags = split[5];
                bool locked = flags.Length > 0 && flags[0] == '1';
                bool customPassword = flags.Length > 1 && flags[1] == '1';
                bool closed = flags.Length > 2 && flags[2] == '1';
                bool isLoaded = flags.Length > 3 && flags[3] == '1';
                bool isLadder = flags.Length > 4 && flags[4] == '1';
                string[] players = split[6].Split(',', StringSplitOptions.RemoveEmptyEntries);
                string mapName = split[7];
                string gameMode = split[8];
                string tunnelField = split[9];
                bool tunneled = tunnelField != "[DYN]";
                // GAME 广播字段：10=游戏内人数 11=观战 12=地图 SHA1 哈希 13=模式ID
                string mapHash = split[12];

                var item = new LobbyGameItem(
                    roomName,
                    e.UserName,
                    mapName,
                    mapHash,
                    gameMode,
                    players,
                    maxPlayers,
                    customPassword,
                    locked || (isLoaded && !players.Contains(ProgramConstants.PLAYERNAME, StringComparer.OrdinalIgnoreCase)),
                    tunneled,
                    isLadder,
                    roomChannel,
                    gameVersion,
                    DateTime.Now);

                if (closed)
                {
                    _gamesByHost.Remove(e.UserName);
                    NotifyChanged();
                    return;
                }

                // 原版 CnCNetLobby：新房间首次出现在列表时播放 gamecreated（周期性广播刷新不重复播放），
                // 受 PlaySoundOnGameHosted（默认开）与房间锁定/本机已在对局中的限制。
                bool isNewGame = !_gamesByHost.ContainsKey(e.UserName);
                _gamesByHost[e.UserName] = item;
                if (isNewGame
                    && UserINISettings.Instance.PlaySoundOnGameHosted.Value
                    && !item.Locked
                    && !ProgramConstants.IsInGame)
                {
                    UiSoundRequested?.Invoke(UiSoundService.GameCreated);
                }
                NotifyChanged();
            }
            catch (Exception)
            {
                // 单条广播解析失败不影响大厅运行
            }
        }

        private void CleanupStaleGames()
        {
            if (_gamesByHost.Count == 0)
                return;
            var cutoff = DateTime.Now.AddSeconds(-STALE_GAME_SECONDS);
            var stale = _gamesByHost.Where(kv => kv.Value.LastRefreshTime < cutoff).Select(kv => kv.Key).ToList();
            if (stale.Count == 0)
                return;
            foreach (var host in stale)
                _gamesByHost.Remove(host);
            NotifyChanged();
        }

        private void NotifyChanged()
        {
            RefreshGames();
            Changed?.Invoke();
        }

        private void RefreshGames()
        {
            _games.Clear();
            _games.AddRange(_gamesByHost.Values
                .OrderBy(g => g.RoomName, StringComparer.OrdinalIgnoreCase));
        }

        public void Dispose()
        {
            _cleanupTimer?.Dispose();
            _cleanupTimer = null;
            if (_wired)
            {
                _manager.Connected -= OnConnected;
                _manager.Disconnected -= OnDisconnected;
                _manager.ConnectionLost -= OnConnectionLost;
                _manager.PrivateMessageReceived -= OnPrivateMessageReceived;
                _manager.PrivateCTCPReceived -= OnPrivateCTCPReceived;
                _wired = false;
            }
        }
    }

    /// <summary>大厅房间列表条目（广播解析产物，UI 只读展示）。</summary>
    public sealed record LobbyGameItem(
        string RoomName,
        string HostName,
        string Map,
        string MapHash,
        string GameMode,
        string[] Players,
        int MaxPlayers,
        bool Passworded,
        bool Locked,
        bool Tunneled,
        bool IsLadder,
        string ChannelName,
        string GameVersion,
        DateTime LastRefreshTime)
    {
        public int PlayerCount => Players.Length;
        public bool IsFull => PlayerCount >= MaxPlayers;

        /// <summary>版本是否与本机一致（原版 GameFiltersPanel「隐藏不兼容房间」判定依据）。</summary>
        public bool IsVersionCompatible =>
            string.Equals(GameVersion, ProgramConstants.GAME_VERSION, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>游戏邀请（第六轮补缺，原版 HandleGameInviteCommand 解析结果，驱动全局邀请条 UI）。</summary>
    public sealed record GameInvitation(string Sender, string GameName, string ChannelName, string Password);

    /// <summary>私聊会话（M3.8 多标签）：一个会话对应一个玩家，含消息历史与未读数。</summary>
    public sealed class PmSession
    {
        public string UserName { get; }
        public List<PmMessage> Messages { get; } = new();
        public int UnreadCount { get; set; }
        public DateTime LastActivity { get; set; } = DateTime.Now;

        public PmSession(string userName) => UserName = userName;
    }

    /// <summary>单条私聊消息（M3.8）。<see cref="IsMine"/> 为 true 表示本方发送。</summary>
    public sealed record PmMessage(string SenderName, string Text, DateTime Time, bool IsMine);

    /// <summary>
    /// 频道指令（M3.9，复用原客户端 ChatBoxCommand 注册表模式）。
    /// <see cref="RequiresAdmin"/> 为 true 时仅频道管理员（@ 前缀）可执行。
    /// </summary>
    public sealed record ChannelCommand(string Command, string Description, bool RequiresAdmin, Action<string> Handler);
}
