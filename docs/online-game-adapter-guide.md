# 在线开局适配器接入指南（给插件作者）

本文对应宿主侧已落地的「在线开局适配器」契约与接线，说明插件该如何把 Oreo 的开局流程移植进来。

- 契约程序集：`CnCNetClient.Contracts`（仅依赖 BCL，插件与宿主共用同一份）
- 契约版本：`PluginApi.CurrentVersion = 3`，插件 `ICncNetPlugin.ApiVersion` 必须写 **3**
- 没有注册任何适配器时，宿主的内置开局流程与改造前完全一致（这是硬性回归保证）

---

## 1. 已经由宿主提供的能力

| 宿主负责 | 说明 |
| --- | --- |
| 房间状态快照 | 频道、本机名、房主、真人列表（保序，含观战）、当前/可用隧道节点 |
| 快照版本号 | 每次房间状态变化递增，用于丢弃过期回调 |
| 隧道编号申请 | 房主点击开始后向选中的隧道节点申请端口，按玩家姓名返回 |
| 端口规范化 | 隧道服务按有符号 16 位返回的编号已还原为 `0..65535` 的合法端口，并丢弃非法/重复项 |
| spawn 写盘 | 按适配器给出的玩家顺序、SourceIndex、端点写 `spawn.ini` / `spawnmap.ini` |
| 开局提交 | 导航到加载页并**只启动一次**游戏进程 |
| 资源回收 | 本局挂上的资源在取消/失败/超时/退出时恰好释放一次 |
| 命令通道 | 把声明的房间命令转给适配器，其余命令仍走内置解析 |

需要适配器自己实现的是：**你自己游戏的编号规则、就绪确认协议（ACK）、玩家顺序与 SourceIndex 的计算、以及 START 参数格式**。

---

## 2. 注册

```csharp
public sealed class OreoPlugin : ICncNetPlugin
{
    public string Id => "oreo";
    public string Name => "Oreo";
    public int ApiVersion => 3;   // 必须是 3，宿主会在加载入口类型前比对

    public void RegisterServices(IPluginContext context)
    {
        // 按 LocalGame 自动匹配，建议用 Scoped（与房间服务同生命周期）
        context.Services.AddScoped<IOnlineGameAdapter, OreoOnlineGameAdapter>();
    }

    public void RegisterUi(IPluginUiRegistrar ui) { /* 你原有的 UI 贡献 */ }
}
```

要点：

- `LocalGameId` 必须与 `ClientDefinitions.ini` 的 `LocalGame` 一致（忽略大小写），否则不会接管。
- 同一个 `LocalGame` 注册多个适配器时，宿主会**全部禁用**并在房间提示，回退内置流程。
- 适配器是 Scoped：一次房间会话拿一个实例。

### 专用发行包：强制要求适配器

发行方可以声明「这个游戏必须有适配器」，避免玩家漏装插件后用内置流程进游戏：

```ini
[Settings]
LocalGame=OREO
RequireOnlineGameAdapter=yes
```

为 `yes` 时（默认 `no`，普通游戏行为不变）：

- 没有可用适配器（未安装，或注册冲突）时，**进入房间即提示**、**禁用「开始」按钮**；
- 房主点开始会抛错而不是回退内置开局；
- 加入者收到房主的 `START` 会被忽略并提示，不会用内置流程启动；
- 插件装上并正常解析后，以上限制自动解除。


---

## 3. 生命周期时序

### 房主点击「开始」

```
房间通用校验（有地图 / 所有人就绪 / 未锁定）
        ↓
session.StartAsync(snapshot, roomClosed)        ← 在这里驱动整局流程
        ↓
host.TryBegin(revision, timeout)                ← 原子占位，返回 attemptId；已有尝试时为 null
        ↓
host.AllocateAsync(attemptId)                   ← 仅房主；一人一个隧道编号；可重复调用（幂等）
        ↓
host.SendAsync("O2PREP", "...")                 ← 向房间广播你的准备命令
        ↓
（各端 ACK 通过 ReceiveAsync 到达，适配器自行等待）
        ↓
host.PrepareAsync(attemptId, plan)              ← 写 spawn.ini / spawnmap.ini，不启动
        ↓
host.CommitAsync(attemptId, "START 参数")        ← 房主传参数：宿主发 START + 启动游戏
```

### 加入者收到开局命令

```
ReceiveAsync(snapshot, RoomCommand)              ← 命令名在你 Commands 里
        ↓
host.TryBegin(snapshot.Revision, timeout, gameId) ← 传入房主给的本局编号
        ↓
host.PrepareAsync(attemptId, plan)               ← 同样的写盘
        ↓
host.CommitAsync(attemptId, null)                ← 加入者不传参数：宿主只启动游戏
```

### 结束路径

| 触发 | 宿主行为 | 适配器收到 |
| --- | --- | --- |
| 超时（`TryBegin` 的 timeout） | 回收资源、清空尝试 | `EndedAsync(id, Timeout)` |
| 你调用 `CancelAsync` | 回收资源、房间提示原因 | `EndedAsync(id, Cancelled)` |
| 成员/房主/选中隧道变化 | 立即作废本局 | `EndedAsync(id, RoomChanged)` |
| 离开房间（未开局） | 回收资源并释放会话 | `EndedAsync(id, Disposed)` → `DisposeAsync()` |
| 离开房间（对局运行中） | **推迟**到进程退出再释放 | 先 `ProcessExitedAsync`，再 `DisposeAsync()` |
| 游戏进程退出 | 回收资源，允许开下一局 | `ProcessExitedAsync(id, exitCode)` |

---

## 4. 各方法实现要点

### `IOnlineGameAdapter`

```csharp
string LocalGameId { get; }                                     // 必填
bool FollowChannel(string otherGameId, bool alwaysEnabled, bool defaultDecision); // 默认返回 defaultDecision
bool AcceptRoom(string channel);                                 // 默认 true
IOnlineRoomSession Open(IOnlineRoomHost host);
```

- `FollowChannel`：控制大厅「跟随哪些游戏的频道」。不覆写就保持内置规则。
- `AcceptRoom`：同时作用于**房间列表、邀请、实际进房**。专用大厅可以只接受自己的房间格式。
- `Open`：进房时调用一次。这里不要做耗时操作，也不要发命令。

### `IOnlineRoomSession`

```csharp
ImmutableArray<string> Commands { get; }   // 你要接管的命令名，含 "START"
ValueTask StartAsync(OnlineRoomSnapshot room, CancellationToken roomClosed);
ValueTask ReceiveAsync(OnlineRoomSnapshot room, RoomCommand command, CancellationToken roomClosed);
ValueTask EndedAsync(Guid attemptId, LaunchEnd reason);
ValueTask ProcessExitedAsync(Guid attemptId, int exitCode);
```

- `Commands`：**只声明你自己处理的**。未声明的命令仍由内置解析（`PO`/`OR`/`R` 等）。
  声明了 `START` 就必须自己处理房主与加入者两侧。
- `StartAsync`：**只在房主点击开始时调用一次**，是整局流程的入口。在这里 `await` 到你自己的流程结束（提交、取消或失败），宿主不会替你推进。
- `ReceiveAsync`：每个命令一个线程池任务，**不保证串行**。多条 ACK 可能并发到达，请用 `ConcurrentDictionary` 或 `lock` 保护自己的状态。
- `EndedAsync`：未提交的尝试结束。这里清掉自己的本局状态，不要释放全局资源（那是 `DisposeAsync` 的事）。
- `ProcessExitedAsync`：游戏进程退出，`exitCode` 来自进程（启动失败为 `-1`）。这里可以展示结算、重开等。

> 已提交的对局不会调用 `EndedAsync`，只会在进程退出时收到 `ProcessExitedAsync`。

### `IOnlineRoomHost`

| 成员 | 约束 |
| --- | --- |
| `long CurrentRevision` | 当前房间版本号 |
| `LaunchAttempt? TryBegin(long revision, TimeSpan timeout, int? gameId = null)` | 原子占位 + 开超时计时。`revision` 必须是当前快照的版本，过期返回 `null`。房主不传 `gameId`（宿主生成），加入者传房主的编号。已有尝试时返回 `null` |
| `ValueTask<ImmutableArray<RelaySlot>> AllocateAsync(Guid attemptId)` | 仅房主；按房间真人顺序一人一项；同一尝试重复调用返回同一结果；隧道不可用会抛异常（自行 `Report` 后 `CancelAsync`） |
| `bool TryAttach(Guid attemptId, IAsyncDisposable resource)` | 把 UDP 桥之类的资源挂到本局；提交后不再接受；结束路径保证恰好释放一次 |
| `ValueTask<PreparedSpawn> PrepareAsync(Guid attemptId, OnlineSpawnPlan plan)` | 用房间冻结数据（地图/种子/AI/队伍/选项）+ 你的 plan 写盘；不启动进程 |
| `ValueTask SendAsync(string command, string arguments, CancellationToken)` | 只能发**非 START** 命令；START 只能经 `CommitAsync` |
| `void Report(RoomNotice notice)` | 展示到房间；`Info` 走系统消息，`Warning`/`Error` 走警告色；自动切回 UI 线程 |
| `ValueTask<LaunchOutcome> CommitAsync(Guid attemptId, string? startArguments)` | 房主传 START 参数（宿主发 START 并发起启动），加入者传 `null`；幂等；房间发生实质变化时失败并作废本局 |
| `ValueTask CancelAsync(Guid attemptId, string reason)` | 取消并回滚；`reason` 会展示给玩家，可传空 |

规则：

1. **不要自己发 START**，也不要假设 START 已经到达就代表可以启动游戏——必须走 `CommitAsync`。
2. 任何 `attemptId` 在尝试结束后即失效，继续使用会抛 `InvalidOperationException`。
3. `TryBegin` 返回 `null` 时不要重试成死循环：先 `Report` 一条提示，再让 `StartAsync` 结束。
4. 提交失败时把 `LaunchOutcome.Reason` 展示给玩家，不要静默回退到内置启动。
5. **提交成功后 `CancelAsync` 会被忽略**：资源要继续给正在运行的游戏用，等 `ProcessExitedAsync` 或启动失败再回收。
6. `PrepareAsync` / `CommitAsync` 在宿主内部**串行执行**（共享同一套 spawn 文件）：A 局的写盘不会覆盖 B 局的写盘，
   被取消的写盘会在返回时抛 `InvalidOperationException`，请按失败处理。
7. 只有「正在运行的那次尝试」的进程退出才会结束本局：旧对局的进程退出不会清掉新房间正在准备的尝试。

---

## 5. 快照与失效判定

```csharp
public sealed record OnlineRoomSnapshot(
    long Revision,
    string Channel,
    string Self,
    string Host,
    ImmutableArray<string> Humans,        // 真人，保序，含观战
    RelayEndpoint? SelectedRelay,
    ImmutableArray<RelayEndpoint> KnownRelays);
```

- 宿主在 `TryBegin` 时**冻结**一份写盘数据（地图、种子、侧数、真人阵营/颜色/队伍/出生点、AI、队伍出生映射、游戏选项），
  `PrepareAsync` 只用这份冻结数据：之后房间里的编辑不会影响本局已写出的文件。
- 提交时还会比对一次冻结数据指纹：地图/阵营/队伍/选项/AI 在准备期间被改动会直接作废本局（`RoomChanged`）。
- 宿主只在**房主变化、真人集合变化、选中隧道变化**时作废本局；聊天、就绪开关、重复广播不会。
- 你自己新增的准备字段（例如 Oreo 的选项）如果也要求开局前一致，请在 `StartAsync` 里锁定它们，并在 `ReceiveAsync` 中发现变化时主动 `CancelAsync`——宿主不知道这些字段。
- `Revision` 是单调递增的整数，不要跨房间复用。

---

## 6. 写盘计划（`OnlineSpawnPlan`）

```csharp
public sealed record OnlineSpawnPlan(
    ImmutableArray<string> SourceOrder,   // 下标 = SourceIndex（跨端稳定）
    ImmutableArray<string> MultiOrder,    // 本端 Multi1..N 顺序（各端可不同）
    ImmutableArray<SpawnPeer> Peers,      // 姓名 → 连接端点
    bool WriteSourceIndex,                // 是否把 SourceIndex 写进 [Settings] / [OtherN]
    RelayEndpoint? Tunnel);               // null 表示不写 [Tunnel] 段
```

- `SourceOrder`：**所有端必须一致**，并且它就是写盘顺序——出生存点由
  `PlayerHouseInfo.RandomizeStart` 按传入顺序消耗共享随机数分配，顺序不同各端会算出不同出生点。
  宿主因此固定用 `SourceOrder` 调 `WriteSpawnIni` / `WriteMap`，随机阵营/颜色也用同一顺序解析。
- `MultiOrder`：**只用于 Multi1..N 映射**（覆盖默认的「按颜色升序」），不参与出生点分配；缺人则写盘直接失败（说明快照过期）。
- `Peers`：必须逐人覆盖 `SourceOrder` 里的每个名字，缺任何一个 `PrepareAsync` 会抛异常而不是写成 0 端口。
- `Peers` 里的端点：多人局填隧道节点下的 `Ip/Port`；`Tunnel` 非 null 时宿主写 `[Tunnel]` 段，`Tunnel` 为 null 时省略。
- AI 由宿主从房间状态补写，不需要放进 `Peers` / `MultiOrder`。

三人房（房主 Z、玩家 A、B）示例，与提案中的表一致：

| 端 | SourceIndex | Multi1..3 | 说明 |
| --- | --- | --- | --- |
| Z | 0 | Z, A, B | 自己在前 |
| A | 1 | A, Z, B | 自己在前 |
| B | 2 | B, Z, A | 自己在前 |

即：`SourceOrder` 三端都是 `[Z, A, B]`，各自 `MultiOrder` 把自己放第一位。

---

## 7. 隧道编号

- `AllocateAsync` 返回的 `RelaySlot.RawId` **已经是可用编号**：宿主读取隧道响应时，只把 `-32768..-1` 还原为
  `32768..65535`，其余按原值使用；越界（`< -32768` 或 `> 65535`）、`0`、重复项一律丢弃。
  因此合法范围是 `1..65535`（`1..1023` 也保留给适配器，宿主不再做「端口下限」过滤）。
- 不要再对 `RawId` 做二次整数转换或取反；把它当编号/端口用即可。判重、配对仍可用它（规范值稳定且唯一）。
- 数量不足时宿主抛异常，`AllocateAsync` 内部已按当前选中节点申请；需要换节点请提示玩家手动选择后重开本局。

---

## 8. 最小骨架

```csharp
public sealed class OreoOnlineGameAdapter : IOnlineGameAdapter
{
    public string LocalGameId => "Oreo";

    public IOnlineRoomSession Open(IOnlineRoomHost host) => new OreoSession(host);

    sealed class OreoSession : IOnlineRoomSession
    {
        private static readonly ImmutableArray<string> HandledCommands =
            ["START", "O2PREP", "O2ACK", "O2CANCEL"];

        private readonly IOnlineRoomHost _host;
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<int>> _acks = new();

        public OreoSession(IOnlineRoomHost host) => _host = host;

        public ImmutableArray<string> Commands => HandledCommands;

        // 房主：整局流程的入口
        public async ValueTask StartAsync(OnlineRoomSnapshot room, CancellationToken roomClosed)
        {
            LaunchAttempt? attempt = _host.TryBegin(room.Revision, TimeSpan.FromSeconds(30));
            if (attempt is null)
            {
                _host.Report(new RoomNotice(RoomNoticeLevel.Warning, null, "房间状态已变化，请重新开始。"));
                return;
            }

            try
            {
                ImmutableArray<RelaySlot> slots = await _host.AllocateAsync(attempt.Id);
                await _host.SendAsync("O2PREP", BuildPrepArgs(slots, room), roomClosed);

                // 等所有 ACK（ReceiveAsync 并发到达，_acks 负责聚合）
                int failed = await WaitAllAcksAsync(room, attempt, roomClosed);
                if (failed > 0)
                {
                    await _host.CancelAsync(attempt.Id, $"有 {failed} 名玩家未确认开局。");
                    return;
                }

                OnlineSpawnPlan plan = BuildPlan(room, slots);
                await _host.PrepareAsync(attempt.Id, plan);

                LaunchOutcome outcome = await _host.CommitAsync(attempt.Id, BuildStartArgs(room, slots));
                if (!outcome.Committed)
                    _host.Report(new RoomNotice(RoomNoticeLevel.Error, attempt.Id, outcome.Reason ?? "开局失败。"));
            }
            catch (Exception ex)
            {
                await _host.CancelAsync(attempt.Id, $"开局失败：{ex.Message}");
            }
        }

        // 加入者：处理房主命令
        public async ValueTask ReceiveAsync(OnlineRoomSnapshot room, RoomCommand command, CancellationToken token)
        {
            switch (command.Command.ToUpperInvariant())
            {
                case "START":
                    await OnStartAsync(room, command, token);
                    return;
                case "O2ACK":
                    // 记录某人已确认
                    return;
                case "O2CANCEL":
                    // 房主取消
                    return;
            }
        }

        private async ValueTask OnStartAsync(OnlineRoomSnapshot room, RoomCommand command, CancellationToken token)
        {
            (int gameId, ImmutableArray<RelaySlot> slots) = ParseStartArgs(command.Arguments);

            LaunchAttempt? attempt = _host.TryBegin(room.Revision, TimeSpan.FromSeconds(30), gameId);
            if (attempt is null)
                return; // 已在准备中，或快照过期

            try
            {
                OnlineSpawnPlan plan = BuildPlan(room, slots);
                await _host.PrepareAsync(attempt.Id, plan);

                LaunchOutcome outcome = await _host.CommitAsync(attempt.Id, null);
                if (!outcome.Committed)
                    _host.Report(new RoomNotice(RoomNoticeLevel.Error, attempt.Id, outcome.Reason ?? "开局失败。"));
            }
            catch (Exception ex)
            {
                await _host.CancelAsync(attempt.Id, $"开局失败：{ex.Message}");
            }
        }

        public ValueTask EndedAsync(Guid attemptId, LaunchEnd reason)
        {
            _acks.Clear();
            return ValueTask.CompletedTask;
        }

        public async ValueTask ProcessExitedAsync(Guid attemptId, int exitCode)
        {
            // 结算、上报、清理你自己的对局状态
            await Task.CompletedTask;
        }

        public async ValueTask DisposeAsync()
        {
            _acks.Clear();
            await Task.CompletedTask;
        }
    }
}
```

`BuildPlan` / `BuildPrepArgs` / `BuildStartArgs` / `WaitAllAcksAsync` 由你实现，宿主不限制命令格式（建议沿用你们现有的协议，便于与老客户端共存）。

---

## 9. 自测清单

1. **不启用插件**：普通多人房、单机、任务、局域网行为与改造前完全一致（房间列表/建房/开局/退房）。
2. 适配器启用、房主单人开局：`Start` → 写盘 → 启动，只启动一次（连点「开始」不会重复启动）。
3. 两人房：一名玩家取消/超时 → 房主收到 `CancelAsync` 后两人都不启动，房间提示原因。
4. 准备过程中有玩家离开 → 本局立即作废，`EndedAsync(RoomChanged)`，不启动进程。
5. 房主点开始后自己立刻离房 → 不启动；对局运行中离房 → 游戏继续，退出后才释放会话。
6. 游戏进程退出 → `ProcessExitedAsync` 收到正确退出码，可以立刻开下一局。
7. 隧道节点不可用 → 房间出现错误提示，回退到「请换节点/重试」，不出现负端口或 0 端口。
8. 同一 `LocalGame` 注册两个适配器 → 房间提示冲突并回退内置开局（用于验证部署错误可见）。
9. 专用发行包（`RequireOnlineGameAdapter=yes`）：不装插件时进房间有提示、「开始」禁用、手动触发也不启动；
   装上插件后限制解除；普通发行包（`no`）行为完全不变。

---

## 10. 与原始提案的差异（需要你同步修改的地方）

| 提案 | 落地版本 | 原因 |
| --- | --- | --- |
| `OnlineGameAdapter/1` 能力串 | `PluginApi.CurrentVersion = 3` + `ApiVersion = 3` | 宿主加载插件前已有版本闸门，自定义串是重复机制 |
| `CommitAsync` 返回 `bool` | 返回 `LaunchOutcome(bool Committed, string? Reason)` | 失败原因要能展示给玩家 |
| `LaunchEnd.ProcessExited` | 拆成独立回调 `ProcessExitedAsync(attemptId, exitCode)` | 携带退出码，并能区分「未开局的回滚」与「打完退出」 |
| `RawId` 为原始编号 | `RawId` 已是 `1..65535` 的可用编号 | 隧道服务的有符号 16 位序列化在宿主侧统一还原（只还原负数，越界/0/重复丢弃），不应让每个游戏各做一遍 |

---

## 11. 常见坑

- **在一个 `StartAsync` 里不要并发调用两次 `TryBegin`**：第二次一定拿不到（已有尝试）。
- **不要在 `ReceiveAsync` 里直接改房间**（例如替别人设置就绪）。你需要改房间状态时走 `SendAsync` 发命令，让各自客户端更新，保持各端一致。
- **`PrepareAsync` 可能抛异常**（成员变化、地图被删、写盘失败）。捕获后 `CancelAsync`，不要重试同一个 `attemptId`。
- **`CommitAsync` 返回失败时不要改走内置启动**：房间状态已经变化，正确做法是提示玩家重新开始。
- **别把 UI 操作放到后台线程**：`Commit` 会切回 UI 线程，`Report` 也是；你自己的窗口/页面操作用 `InvokeAsync`。
- **别在 `DisposeAsync` 里假设对局已结束**：对局运行中离房时，宿主会先给 `ProcessExitedAsync` 再释放会话。
- **别指望 `CancelAsync` 能撤销已提交的对局**：提交成功后取消会被静默忽略，这是有意为之。
- **别把 `MultiOrder` 当成写盘顺序**：它只影响 MultiN 映射，写盘固定用 `SourceOrder`（否则各端出生点会不一致）。
