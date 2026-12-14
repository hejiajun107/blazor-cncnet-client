using System.Collections.Immutable;

namespace CnCNetClient.Contracts;

/// <summary>
/// 在线开局适配器：接管某个 <c>LocalGame</c> 的在线多人开局（准备 spawn 文件、申请隧道编号、广播 START）。
/// </summary>
/// <remarks>
/// 插件在 <c>RegisterServices</c> 中注册实现，宿主按 <see cref="LocalGameId"/> 与
/// <c>ClientDefinitions.ini</c> 的 <c>LocalGame</c> 匹配（忽略大小写），每个 LocalGame 至多生效一个实现。
/// <para>没有注册适配器时，宿主沿用内置开局流程，既有行为完全不变。</para>
/// </remarks>
public interface IOnlineGameAdapter
{
    /// <summary>要接管的 LocalGame（对应 <c>ClientDefinitions.ini</c> 的 <c>LocalGame</c>，忽略大小写）。</summary>
    string LocalGameId { get; }

    /// <summary>是否跟随其他玩家的 LocalGame 进入同一频道。</summary>
    /// <param name="otherGameId">对方玩家的 LocalGame。</param>
    /// <param name="alwaysEnabled">全局「始终显示所有游戏房间」开关。</param>
    /// <param name="defaultDecision">宿主内置判定结果；默认返回它即保持原有行为。</param>
    bool FollowChannel(string otherGameId, bool alwaysEnabled, bool defaultDecision) => defaultDecision;

    /// <summary>是否接受某个频道的房间；同时作用于房间列表、邀请与实际进房。</summary>
    bool AcceptRoom(string channel) => true;

    /// <summary>玩家进房时调用，返回该房间的会话；宿主在退房时释放。</summary>
    IOnlineRoomSession Open(IOnlineRoomHost host);
}

/// <summary>
/// 一次在线房间的会话。每次进房创建、退房销毁；同一会话可连续开多局。
/// </summary>
/// <remarks>
/// <see cref="Commands"/> 中列出的命令由会话独占处理，宿主不再执行内置逻辑
/// （包括 <c>START</c>）：处理失败也不回落旧流程，避免半新半旧的开局状态。
/// </remarks>
public interface IOnlineRoomSession : IAsyncDisposable
{
    /// <summary>要由本会话接管的房间命令名（含 <c>START</c>）；未列出的命令仍由宿主内置逻辑处理。</summary>
    ImmutableArray<string> Commands { get; }

    /// <summary>
    /// 房主点击开始、通用房间校验通过后调用一次（在申请编号之前），由会话驱动本局开局流程。
    /// 加入者不调用此方法，改由 <see cref="ReceiveAsync"/> 收到房主的开局命令后自行准备。
    /// </summary>
    ValueTask StartAsync(OnlineRoomSnapshot room, CancellationToken roomClosed);

    /// <summary>收到 <see cref="Commands"/> 中的命令时调用。</summary>
    ValueTask ReceiveAsync(OnlineRoomSnapshot room, RoomCommand command, CancellationToken roomClosed);

    /// <summary>本机某次开局尝试结束（未提交或已回滚）时调用；提交成功的运行期资源由宿主单独保管。</summary>
    ValueTask EndedAsync(Guid attemptId, LaunchEnd reason);

    /// <summary>本机游戏进程退出时调用（正常退出与崩溃都会触发）。</summary>
    ValueTask ProcessExitedAsync(Guid attemptId, int exitCode);
}

/// <summary>房间内收到的一条命令。</summary>
/// <param name="Sender">发送者玩家名。</param>
/// <param name="Command">命令名（如 <c>START</c>、<c>GAMEOPT</c>）。</param>
/// <param name="Arguments">命令参数原文。</param>
public sealed record RoomCommand(string Sender, string Command, string Arguments);

/// <summary>一个隧道节点的可见端点。</summary>
/// <param name="Address">节点 IP 或域名。</param>
/// <param name="UdpPort">节点 UDP 端口。</param>
public sealed record RelayEndpoint(string Address, int UdpPort);

/// <summary>
/// 房间状态快照。宿主在每次状态变化时递增 <see cref="Revision"/>，
/// 会话用它判断异步回调是否已过期（旧快照不得修改新一局）。
/// </summary>
/// <param name="Revision">快照版本号，单调递增。</param>
/// <param name="Channel">频道名。</param>
/// <param name="Self">本机玩家名。</param>
/// <param name="Host">房主玩家名。</param>
/// <param name="Humans">真人玩家名（保序；含观战，不含 AI）。</param>
/// <param name="SelectedRelay">当前选中的隧道节点；未选择时为 null。</param>
/// <param name="KnownRelays">当前可用隧道节点列表。</param>
public sealed record OnlineRoomSnapshot(
    long Revision,
    string Channel,
    string Self,
    string Host,
    ImmutableArray<string> Humans,
    RelayEndpoint? SelectedRelay,
    ImmutableArray<RelayEndpoint> KnownRelays);

/// <summary>
/// 一次开局尝试。<paramref name="Id"/> 只用于本机异步关联，<paramref name="GameId"/> 才是写入 spawn.ini 的本局编号。
/// </summary>
/// <param name="Id">本机尝试标识。</param>
/// <param name="GameId">本局编号（房主生成，加入者从 START 参数读取）。</param>
/// <param name="Cancelled">取消令牌，用于终止检查。</param>
public sealed record LaunchAttempt(Guid Id, int GameId, CancellationToken Cancelled);

/// <summary>开局尝试的结束原因。</summary>
public enum LaunchEnd
{
    /// <summary>被取消。</summary>
    Cancelled,

    /// <summary>房间状态变化（人数/房主/地图等）导致本次尝试作废。</summary>
    RoomChanged,

    /// <summary>等待其他人就绪超时。</summary>
    Timeout,

    /// <summary>启动或准备阶段失败。</summary>
    LaunchFailed,

    /// <summary>会话被释放。</summary>
    Disposed,
}

/// <summary>
/// 提交结果。失败时 <paramref name="Reason"/> 给出可直接展示给玩家的原因。
/// </summary>
/// <param name="Committed">是否成功提交（<c>true</c> 表示宿主已接管并在启动游戏）。</param>
/// <param name="Reason">失败原因；成功时为 null。</param>
public sealed record LaunchOutcome(bool Committed, string? Reason)
{
    /// <summary>提交成功。</summary>
    public static LaunchOutcome Success { get; } = new(true, null);

    /// <summary>提交失败。</summary>
    public static LaunchOutcome Fail(string reason) => new(false, reason);
}

/// <summary>
/// 隧道编号分配结果。按玩家姓名关联服务器返回的编号，
/// 避免传输层编号混入游戏端口。
/// </summary>
/// <param name="Name">玩家名。</param>
/// <param name="RawId">
/// 隧道服务器返回的编号。宿主已在读取时把有符号 16 位形式还原为 0..65535 的合法端口，
/// 并丢弃非法/重复项，因此该值可以直接用作 UDP 端口。
/// </param>
public sealed record RelaySlot(string Name, int RawId);

/// <summary>spawn.ini 中的一条玩家记录。</summary>
/// <param name="Name">玩家名。</param>
/// <param name="Ip">连接地址（隧道场景为本地代理的回环地址）。</param>
/// <param name="Port">端口。</param>
public sealed record SpawnPeer(string Name, string Ip, int Port);

/// <summary>
/// 开局写入计划。
/// </summary>
/// <remarks>
/// <see cref="SourceOrder"/> 是 Resolve 之前的真人全排列，数组下标即 SourceIndex；
/// <see cref="MultiOrder"/> 是 <c>Multi1..N</c> 对应的真人姓名排列，AI 由宿主接在后面；
/// <see cref="Tunnel"/> 为 null 时省略 <c>[Tunnel]</c> 段，不影响各游戏自己的 Port。
/// </remarks>
/// <param name="SourceOrder">SourceIndex 对应的玩家名排列。</param>
/// <param name="MultiOrder">Multi1..N 对应的玩家名排列。</param>
/// <param name="Peers">写入 spawn.ini 的玩家连接信息。</param>
/// <param name="WriteSourceIndex">是否写入 SourceIndex。</param>
/// <param name="Tunnel">隧道节点；null 表示不使用隧道段。</param>
public sealed record OnlineSpawnPlan(
    ImmutableArray<string> SourceOrder,
    ImmutableArray<string> MultiOrder,
    ImmutableArray<SpawnPeer> Peers,
    bool WriteSourceIndex,
    RelayEndpoint? Tunnel);

/// <summary>已准备完成、等待启动的 spawn 文件。</summary>
/// <param name="GameDirectory">游戏目录。</param>
/// <param name="SpawnIni">spawn.ini 完整路径。</param>
/// <param name="SpawnMapIni">spawnmap.ini 完整路径。</param>
public sealed record PreparedSpawn(string GameDirectory, string SpawnIni, string SpawnMapIni);

/// <summary>房间提示的级别。</summary>
public enum RoomNoticeLevel
{
    /// <summary>普通提示。</summary>
    Info,

    /// <summary>警告（不阻断流程）。</summary>
    Warning,

    /// <summary>错误（会展示给玩家）。</summary>
    Error,
}

/// <summary>要展示在房间界面的提示。</summary>
/// <param name="Level">提示级别。</param>
/// <param name="AttemptId">关联的开局尝试；房间级提示为 null。</param>
/// <param name="Message">提示文本（已本地化，可直接展示）。</param>
public sealed record RoomNotice(RoomNoticeLevel Level, Guid? AttemptId, string Message);

/// <summary>
/// 宿主绑定到一个房间的开局门面，适配器通过它申请资源、写盘与发送命令。
/// </summary>
/// <remarks>
/// 所有操作都按本机开局尝试串行校验：过期尝试的回调会被拒绝，不能修改下一局的状态。
/// </remarks>
public interface IOnlineRoomHost
{
    /// <summary>当前房间快照的版本号；可与 <see cref="TryBegin"/> 的返回值比对判断是否过期。</summary>
    long CurrentRevision { get; }

    /// <summary>
    /// 先原子占住开局状态，再申请编号。房主不传 <paramref name="gameId"/>（由宿主生成），
    /// 加入者传从 <c>START</c> 参数收到的值；当前已有进行中的尝试时返回 null。
    /// </summary>
    /// <param name="revision">发起时看到的房间版本号。</param>
    /// <param name="timeout">等待其他人就绪的超时。</param>
    /// <param name="gameId">加入者持有的本局编号；房主传 null。</param>
    LaunchAttempt? TryBegin(long revision, TimeSpan timeout, int? gameId = null);

    /// <summary>
    /// 申请隧道编号（仅房主可调用），使用快照中选中的节点；
    /// 校验人数后按冻结的真人表一人返回一项。
    /// </summary>
    ValueTask<ImmutableArray<RelaySlot>> AllocateAsync(Guid attemptId);

    /// <summary>
    /// 把一份运行期资源挂到本次尝试上（成功后所有权归宿主，失败仍由插件释放）。
    /// 结束路径保证恰好释放一次。
    /// </summary>
    bool TryAttach(Guid attemptId, IAsyncDisposable resource);

    /// <summary>
    /// 按快照中的地图、种子、AI、队伍与选项执行 Resolve，并完成 spawn.ini / spawnmap.ini 写盘。
    /// 此处不启动游戏、不广播 <c>START</c>。
    /// </summary>
    ValueTask<PreparedSpawn> PrepareAsync(Guid attemptId, OnlineSpawnPlan plan);

    /// <summary>向本房间发送已声明的命令；不能指定发送者，<c>START</c> 只能经 <see cref="CommitAsync"/> 发出。</summary>
    ValueTask SendAsync(string command, string arguments, CancellationToken cancellation);

    /// <summary>向房间界面展示提示。</summary>
    void Report(RoomNotice notice);

    /// <summary>
    /// 提交开局：仅当已准备且仍为当前尝试时成功，宿主只启动一次游戏。
    /// 房主传 <c>START</c> 的参数，加入者传 null。
    /// </summary>
    ValueTask<LaunchOutcome> CommitAsync(Guid attemptId, string? startArguments);

    /// <summary>取消并回滚本次尝试。</summary>
    ValueTask CancelAsync(Guid attemptId, string reason);
}
