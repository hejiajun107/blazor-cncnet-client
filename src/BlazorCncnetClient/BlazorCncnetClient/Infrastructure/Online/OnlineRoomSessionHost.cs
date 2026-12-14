using System.Collections.Immutable;
using CnCNetClient.Contracts;
using CnCNetClient.Integration.Threading;
using Serilog;

namespace BlazorCncnetClient.Infrastructure.Online;

/// <summary>
/// 在线开局适配器的宿主实现：持有房间会话、管理本机开局尝试（<see cref="LaunchAttempt"/>）的生命周期，
/// 并把适配器调用串行化在本机状态之内（过期回调一律拒绝，不能篡改下一局）。
/// </summary>
/// <remarks>
/// <para>没有适配器时本类不接管任何流程：<see cref="TryBeginHostStart"/> 与
/// <see cref="TryDispatchCommand"/> 都返回 false，房间继续走内置开局与命令解析。</para>
/// <para>由 <see cref="GameRoomService"/> 直接创建（不注册到 DI），生命周期与房间服务一致（scoped）。</para>
/// </remarks>
internal sealed class OnlineRoomSessionHost : IOnlineRoomHost, IDisposable
{
    private readonly GameRoomService _room;
    private readonly OnlineGameAdapterRegistry _registry;
    private readonly IDispatcher _dispatcher;
    private readonly object _gate = new();

    private IOnlineGameAdapter? _adapter;
    private IOnlineRoomSession? _session;
    private OnlineRoomSnapshot? _snapshot;
    private CancellationTokenSource? _roomClosed;
    private Attempt? _current;
    private bool _hostStartRunning;

    /// <summary>
    /// 对局已启动但玩家先离房时，会话与本局资源要推迟到进程退出后再回收
    /// （适配器可能仍持有游戏正在使用的 UDP 桥，提前关闭会导致对局断线）。
    /// </summary>
    private readonly List<(Attempt Attempt, IOnlineRoomSession Session)> _deferredLaunches = new();

    public OnlineRoomSessionHost(
        GameRoomService room,
        OnlineGameAdapterRegistry registry,
        IDispatcher dispatcher)
    {
        _room = room;
        _registry = registry;
        _dispatcher = dispatcher;
    }

    /// <summary>当前房间是否已有接管在线开局的适配器会话。</summary>
    public bool HasSession
    {
        get
        {
            lock (_gate)
                return _session is not null;
        }
    }

    /// <summary>是否有进行中的本机开局尝试（UI 可据此禁用「开始」按钮）。</summary>
    public bool IsBusy
    {
        get
        {
            lock (_gate)
                return _current is not null && !_current.Ended;
        }
    }

    // ── 房间生命周期（由 GameRoomService 调用） ──

    /// <summary>适配器是否接受该房间频道（房间列表 / 邀请 / 实际进房共用同一判定）。</summary>
    public bool AcceptRoom(string channel)
    {
        IOnlineGameAdapter? adapter = _registry.Resolve(_room.OnlineLocalGameId);
        return adapter is null || adapter.AcceptRoom(channel);
    }

    /// <summary>进入房间：解析适配器并创建会话；无适配器时什么都不做。</summary>
    public void EnterRoom()
    {
        string localGameId = _room.OnlineLocalGameId;
        if (_registry.Conflicts.Contains(localGameId))
        {
            _room.ShowOnlineNotice(new RoomNotice(RoomNoticeLevel.Error, null,
                $"LocalGame \"{localGameId}\" 注册了多个在线开局适配器，已回退内置开局；请联系插件作者。"));
            return;
        }

        IOnlineGameAdapter? adapter = _registry.Resolve(localGameId);
        if (adapter is null)
            return;

        IOnlineRoomSession session;
        try
        {
            session = adapter.Open(this);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "在线开局适配器 {Adapter} 打开房间会话失败", adapter.GetType().FullName);
            _room.ShowOnlineNotice(new RoomNotice(RoomNoticeLevel.Error, null,
                "在线开局适配器初始化失败，已回退内置开局流程。"));
            return;
        }

        IOnlineRoomSession? previous;
        lock (_gate)
        {
            previous = _session;
            _adapter = adapter;
            _session = session;
            _roomClosed?.Dispose();
            _roomClosed = new CancellationTokenSource();
        }

        if (previous is not null)
            _ = DisposeSessionAsync(previous);

        Log.Information("在线开局适配器已接管房间：{Adapter}（LocalGame={LocalGame}）",
            adapter.GetType().FullName, localGameId);
    }

    /// <summary>离开房间：取消进行中的尝试并释放会话。</summary>
    public void LeaveRoom()
    {
        IOnlineRoomSession? session;
        Attempt? attempt;
        CancellationTokenSource? roomClosed;
        lock (_gate)
        {
            session = _session;
            _session = null;
            _adapter = null;
            attempt = _current;
            _current = null;
            _hostStartRunning = false;
            roomClosed = _roomClosed;
            _roomClosed = null;
        }

        try
        {
            roomClosed?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已释放，忽略
        }
        roomClosed?.Dispose();

        if (attempt is not null && attempt.Committed && session is not null)
        {
            // 对局仍在运行：会话与本局资源都推迟到进程退出后回收（游戏还在用适配器的桥）
            lock (_gate)
                _deferredLaunches.Add((attempt, session));
            attempt = null;
            session = null;
        }

        if (session is not null)
        {
            // 先通知本局回滚，再释放会话（顺序不能反）
            _ = EndThenDisposeAsync(attempt, session);
        }
        else if (attempt is not null)
        {
            _ = EndAttemptAsync(attempt, LaunchEnd.Disposed, notifySession: true);
        }
    }

    private async Task EndThenDisposeAsync(Attempt? attempt, IOnlineRoomSession session)
    {
        if (attempt is not null)
            await EndAttemptAsync(attempt, LaunchEnd.Disposed, notifySession: true).ConfigureAwait(false);
        await DisposeSessionAsync(session).ConfigureAwait(false);
    }

    /// <summary>房间快照更新：检查本局是否已因成员/房主/节点变化失效。</summary>
    public void UpdateSnapshot(OnlineRoomSnapshot snapshot)
    {
        Attempt? stale = null;
        lock (_gate)
        {
            OnlineRoomSnapshot? previous = _snapshot;
            _snapshot = snapshot;
            if (_current is { Committed: false, Ended: false } &&
                previous is not null &&
                IsMaterialChange(previous, snapshot))
            {
                stale = _current;
                _current = null;
                _hostStartRunning = false;
            }
        }

        if (stale is not null)
        {
            Log.Information("房间状态变化，取消本机开局尝试 {AttemptId}", stale.Id);
            _ = EndAttemptAsync(stale, LaunchEnd.RoomChanged, notifySession: true);
        }
    }

    /// <summary>
    /// 房主点击开始后由房间调用：交由会话驱动开局流程（TryBegin → 申请编号 → 准备 → 提交）。
    /// 返回 false 表示没有适配器接管，房间应继续内置流程。
    /// </summary>
    public bool TryBeginHostStart()
    {
        IOnlineRoomSession? session;
        OnlineRoomSnapshot? snapshot;
        CancellationToken token;
        bool busy;
        Guid? busyAttemptId;
        lock (_gate)
        {
            session = _session;
            snapshot = _snapshot;
            if (session is null || snapshot is null || _roomClosed is null)
                return false;
            busy = _hostStartRunning || (_current is not null && !_current.Ended);
            busyAttemptId = _current?.Id;
            token = busy ? default : _roomClosed.Token;
            if (!busy)
                _hostStartRunning = true;
        }

        if (busy || session is null || snapshot is null)
        {
            // 已在开局流程中：消费掉重复点击，避免二次申请编号
            _dispatcher.Post(() => _room.ShowOnlineNotice(new RoomNotice(RoomNoticeLevel.Warning, busyAttemptId,
                "游戏正在准备中，请稍候。")));
            return true;
        }

        _ = RunHostStartAsync(session, snapshot, token);
        return true;
    }

    /// <summary>收到房间命令：命令名被会话接管时转发并返回 true（房间不再执行内置解析）。</summary>
    public bool TryDispatchCommand(string sender, string command, string arguments)
    {
        IOnlineRoomSession? session;
        OnlineRoomSnapshot? snapshot;
        CancellationToken token;
        lock (_gate)
        {
            session = _session;
            snapshot = _snapshot;
            if (session is null || snapshot is null || _roomClosed is null)
                return false;
            if (!IsCommandClaimed(session, command))
                return false;
            token = _roomClosed.Token;
        }

        var received = new RoomCommand(sender, command, arguments);
        _ = Task.Run(async () =>
        {
            try
            {
                await session.ReceiveAsync(snapshot, received, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 房间已关闭
            }
            catch (Exception ex)
            {
                Log.Error(ex, "在线开局适配器处理命令 {Command} 失败（发送者 {Sender}）", command, sender);
                _dispatcher.Post(() => _room.ShowOnlineNotice(new RoomNotice(RoomNoticeLevel.Error, null,
                    $"处理房间命令 {command} 失败：{ex.Message}")));
            }
        });

        return true;
    }

    /// <summary>游戏进程退出：通知适配器并释放本局资源（释放后即可开下一局）。</summary>
    public void NotifyProcessExited(int exitCode)
    {
        Attempt? attempt;
        IOnlineRoomSession? session;
        List<(Attempt Attempt, IOnlineRoomSession Session)> deferred;
        lock (_gate)
        {
            attempt = _current;
            session = _session;
            _current = null;
            _hostStartRunning = false;
            deferred = new List<(Attempt, IOnlineRoomSession)>(_deferredLaunches);
            _deferredLaunches.Clear();
        }

        if (attempt is not null)
        {
            if (session is not null && attempt.Committed)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await session.ProcessExitedAsync(attempt.Id, exitCode).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "在线开局适配器处理进程退出失败（{AttemptId}）", attempt.Id);
                    }
                });
            }

            // 进程已退出：只回收资源，不再把「已运行过的一局」当作失败结束上报
            _ = EndAttemptAsync(attempt, LaunchEnd.Disposed, notifySession: false);
        }

        // 玩家先离房、对局仍在跑的情况：到这里才回收会话
        foreach ((Attempt deferredAttempt, IOnlineRoomSession deferredSession) in deferred)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await deferredSession.ProcessExitedAsync(deferredAttempt.Id, exitCode).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "在线开局适配器处理进程退出失败（{AttemptId}）", deferredAttempt.Id);
                }

                await EndAttemptAsync(deferredAttempt, LaunchEnd.Disposed, notifySession: false).ConfigureAwait(false);
                await DisposeSessionAsync(deferredSession).ConfigureAwait(false);
            });
        }
    }

    public void Dispose()
    {
        LeaveRoom();

        List<(Attempt Attempt, IOnlineRoomSession Session)> deferred;
        lock (_gate)
        {
            deferred = new List<(Attempt, IOnlineRoomSession)>(_deferredLaunches);
            _deferredLaunches.Clear();
        }

        foreach ((Attempt attempt, IOnlineRoomSession session) in deferred)
        {
            _ = EndAttemptAsync(attempt, LaunchEnd.Disposed, notifySession: false);
            _ = DisposeSessionAsync(session);
        }
    }

    // ── IOnlineRoomHost ──

    public long CurrentRevision => _room.OnlineRevision;

    public LaunchAttempt? TryBegin(long revision, TimeSpan timeout, int? gameId = null)
    {
        lock (_gate)
        {
            if (_session is null || _snapshot is null)
                return null;
            if (_snapshot.Revision != revision || _room.OnlineRevision != revision)
                return null; // 快照已过期，拒绝在过期的成员表上开局
            if (_current is not null && !_current.Ended)
                return null; // 已有进行中的尝试

            int id = gameId ?? _room.BeginOnlineGameId();
            if (gameId.HasValue)
                _room.UseOnlineGameId(gameId.Value);

            var cts = new CancellationTokenSource();
            if (timeout > TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
                cts.CancelAfter(timeout);

            var attempt = new Attempt
            {
                Id = Guid.NewGuid(),
                GameId = id,
                Revision = revision,
                Snapshot = _snapshot,
                Cancellation = cts,
            };
            _current = attempt;

            // 超时：未提交的尝试自动回滚（已提交的对局不受准备计时器影响）
            attempt.TimeoutRegistration = cts.Token.Register(() => OnAttemptTimeout(attempt));
            _dispatcher.Post(_room.NotifyUiChanged);
            return new LaunchAttempt(attempt.Id, id, cts.Token);
        }
    }

    public ValueTask<ImmutableArray<RelaySlot>> AllocateAsync(Guid attemptId)
    {
        lock (_gate)
        {
            Attempt attempt = RequireLiveAttempt(attemptId);
            if (!_room.OnlineIsHost)
                throw new InvalidOperationException("只有房主可以申请隧道编号。");
            if (!attempt.Allocated)
            {
                attempt.Slots = _room.AllocateOnlineRelaySlots();
                attempt.Allocated = true;
            }
            return new ValueTask<ImmutableArray<RelaySlot>>(attempt.Slots);
        }
    }

    public bool TryAttach(Guid attemptId, IAsyncDisposable resource)
    {
        if (resource is null)
            return false;
        lock (_gate)
        {
            if (_current is null || _current.Id != attemptId || _current.Ended || _current.Committed)
                return false;
            _current.Resources.Add(resource);
            return true;
        }
    }

    public ValueTask<PreparedSpawn> PrepareAsync(Guid attemptId, OnlineSpawnPlan plan)
    {
        Attempt attempt;
        lock (_gate)
            attempt = RequireLiveAttempt(attemptId);

        PreparedSpawn prepared = _room.PrepareOnlineSpawn(plan, attempt.GameId, attempt.Id);
        lock (_gate)
        {
            attempt.Prepared = true;
            attempt.PreparedSpawn = prepared;
        }
        return new ValueTask<PreparedSpawn>(prepared);
    }

    public ValueTask SendAsync(string command, string arguments, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.Equals(command, "START", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("START 命令必须通过 CommitAsync 提交。");

        _room.SendOnlineCommand(command, arguments ?? string.Empty);
        return ValueTask.CompletedTask;
    }

    public void Report(RoomNotice notice)
    {
        if (notice is null)
            return;
        _dispatcher.Post(() => _room.ShowOnlineNotice(notice));
    }

    public ValueTask<LaunchOutcome> CommitAsync(Guid attemptId, string? startArguments)
    {
        Attempt attempt;
        bool isHost;
        bool stale;
        lock (_gate)
        {
            if (_current is null || _current.Id != attemptId || _current.Ended)
                return new ValueTask<LaunchOutcome>(LaunchOutcome.Fail("开局尝试已失效。"));

            attempt = _current;
            isHost = _room.OnlineIsHost;
            if (attempt.Committed)
                return new ValueTask<LaunchOutcome>(LaunchOutcome.Success); // 重复提交幂等
            if (!attempt.Prepared)
                return new ValueTask<LaunchOutcome>(LaunchOutcome.Fail("开局文件尚未准备完成。"));

            stale = _snapshot is null || IsMaterialChange(attempt.Snapshot, _snapshot);
            if (stale)
                _current = null;
            else
                attempt.Committed = true;
        }

        if (stale)
        {
            // 房间状态已变化：作废本局，禁止改用默认启动
            _ = EndAttemptAsync(attempt, LaunchEnd.RoomChanged, notifySession: true);
            return new ValueTask<LaunchOutcome>(LaunchOutcome.Fail("房间状态已变化，请重新开始。"));
        }

        if (isHost && startArguments is not null)
            _room.SendOnlineCommand("START", startArguments);

        if (!_room.CommitOnlineLaunch(attempt.Id))
        {
            attempt.Committed = false;
            lock (_gate)
            {
                if (ReferenceEquals(_current, attempt))
                    _current = null;
            }
            _ = EndAttemptAsync(attempt, LaunchEnd.LaunchFailed, notifySession: true);
            return new ValueTask<LaunchOutcome>(LaunchOutcome.Fail("游戏进程启动失败。"));
        }

        return new ValueTask<LaunchOutcome>(LaunchOutcome.Success);
    }

    public ValueTask CancelAsync(Guid attemptId, string reason)
    {
        Attempt? attempt;
        lock (_gate)
        {
            attempt = _current is not null && _current.Id == attemptId ? _current : null;
            if (attempt is not null)
                _current = null;
        }

        if (attempt is null)
            return ValueTask.CompletedTask;

        if (!string.IsNullOrWhiteSpace(reason))
            _dispatcher.Post(() => _room.ShowOnlineNotice(new RoomNotice(RoomNoticeLevel.Warning, attemptId, reason)));
        return new ValueTask(EndAttemptAsync(attempt, LaunchEnd.Cancelled, notifySession: true));
    }

    // ── 内部流程 ──

    private async Task RunHostStartAsync(
        IOnlineRoomSession session,
        OnlineRoomSnapshot snapshot,
        CancellationToken roomClosed)
    {
        try
        {
            await session.StartAsync(snapshot, roomClosed).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 房间已关闭或用户取消
        }
        catch (Exception ex)
        {
            Log.Error(ex, "在线开局适配器启动开局失败");
            _dispatcher.Post(() => _room.ShowOnlineNotice(new RoomNotice(RoomNoticeLevel.Error, null,
                $"开局失败：{ex.Message}")));
        }
        finally
        {
            lock (_gate)
                _hostStartRunning = false;
            // 未提交的残留尝试由 TryBegin 的超时计时器兜底取消，这里不擅自清理
        }
    }

    private void OnAttemptTimeout(Attempt attempt)
    {
        lock (_gate)
        {
            if (attempt.Ended || attempt.Committed || !ReferenceEquals(_current, attempt))
                return;
            _current = null;
        }

        // 不阻塞计时器线程：放到线程池结束
        _ = Task.Run(() => EndAttemptAsync(attempt, LaunchEnd.Timeout, notifySession: true));
    }

    /// <summary>结束一次尝试：释放本局资源（恰好一次），必要时通知适配器。</summary>
    private async Task EndAttemptAsync(Attempt attempt, LaunchEnd reason, bool notifySession)
    {
        lock (_gate)
        {
            if (attempt.Ended)
                return;
            attempt.Ended = true;
            _hostStartRunning = false;
        }

        try
        {
            attempt.TimeoutRegistration.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // 忽略
        }
        attempt.TimeoutRegistration = default;

        try
        {
            attempt.Cancellation.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // 忽略
        }

        foreach (IAsyncDisposable resource in attempt.Resources)
        {
            try
            {
                await resource.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "释放在线开局资源失败（{AttemptId}）", attempt.Id);
            }
        }
        attempt.Resources.Clear();
        _dispatcher.Post(_room.NotifyUiChanged);

        if (!notifySession)
            return;

        IOnlineRoomSession? session;
        lock (_gate)
            session = _session;
        if (session is null)
            return;

        try
        {
            await session.EndedAsync(attempt.Id, reason).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "在线开局适配器处理尝试结束失败（{AttemptId}）", attempt.Id);
        }
    }

    private async Task DisposeSessionAsync(IOnlineRoomSession session)
    {
        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "释放在线开局会话失败");
        }
    }

    private Attempt RequireLiveAttempt(Guid attemptId)
    {
        if (_current is null || _current.Id != attemptId || _current.Ended)
            throw new InvalidOperationException("开局尝试已失效。");
        return _current;
    }

    private static bool IsCommandClaimed(IOnlineRoomSession session, string command)
    {
        ImmutableArray<string> commands = session.Commands;
        foreach (string item in commands)
        {
            if (string.Equals(item, command, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsMaterialChange(OnlineRoomSnapshot previous, OnlineRoomSnapshot current)
    {
        if (!string.Equals(previous.Host, current.Host, StringComparison.OrdinalIgnoreCase))
            return true;
        if (previous.Humans.Length != current.Humans.Length)
            return true;
        for (int i = 0; i < previous.Humans.Length; i++)
        {
            if (!string.Equals(previous.Humans[i], current.Humans[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return !SameRelay(previous.SelectedRelay, current.SelectedRelay);
    }

    private static bool SameRelay(RelayEndpoint? left, RelayEndpoint? right)
    {
        if (left is null || right is null)
            return left is null && right is null;
        return left.UdpPort == right.UdpPort
            && string.Equals(left.Address, right.Address, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>本机一次开局尝试的运行时状态。</summary>
    private sealed class Attempt
    {
        public required Guid Id { get; init; }
        public required int GameId { get; init; }
        public required long Revision { get; init; }
        public required OnlineRoomSnapshot Snapshot { get; init; }
        public required CancellationTokenSource Cancellation { get; init; }
        public CancellationTokenRegistration TimeoutRegistration { get; set; }
        public List<IAsyncDisposable> Resources { get; } = new();
        public ImmutableArray<RelaySlot> Slots { get; set; } = ImmutableArray<RelaySlot>.Empty;
        public bool Allocated { get; set; }
        public bool Prepared { get; set; }
        public bool Committed { get; set; }
        public bool Ended { get; set; }
        public PreparedSpawn? PreparedSpawn { get; set; }
    }
}

/// <summary>
/// 在线开局所需的「准备/提交」两步（由 <see cref="GameLaunchService"/> 实现）：
/// 准备阶段只写 spawn.ini / spawnmap.ini，不导航、不启动进程。
/// </summary>
internal interface IOnlineRoomLauncher
{
    /// <summary>按适配器给出的计划写盘，返回两份最终文件路径。</summary>
    PreparedSpawn Prepare(OnlineSpawnPlan plan, int gameId, Guid attemptId);

    /// <summary>复用已准备好的文件启动游戏（导航到加载页 + 启动进程）。</summary>
    bool Commit(Guid attemptId);
}
