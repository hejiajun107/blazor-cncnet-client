# 服务层契约化与插件扩展方案

> 状态：已实施（P1–P4）
> 日期：2026-11-30
> 关联：[plugin-plan.md](./plugin-plan.md)、[plugin-mechanism.md](./plugin-mechanism.md)、[plugin-dev.md](./plugin-dev.md)

## 1. 目标与非目标

**目标**

1. 把"业务服务"从具体类型依赖改为依赖契约，改善宿主可测试性、降低耦合。
2. 给插件提供稳定、可发现、可校验的 C# 扩展点（注册服务即可替换）。
3. 不改变无插件时的运行时行为，现有插件无需重新编译。

**非目标**

- 不追求"所有业务类接口化"，只抽象宿主自身也受益的边界。
- **不追求把存量静态调用批量迁移为构造注入**。契约的目标是"可替换/可发现"，不是"处处不静态"；
  存量代码继续使用 `ProgramConstants` / `UserINISettings.Instance` / `ClientConfiguration.Instance`
  等静态 shim，避免制造与上游核对的大面积 diff。新代码优先注入契约；存量代码"改到哪个文件才顺手迁移哪个文件"。
- 不改 Blazor 组件替换机制（继续走现有槽位白名单）。
- 不提供热插拔/卸载。

## 2. 已确认决策

| # | 决策 | 结论 |
|---|---|---|
| 1 | 契约工程 | 新建 `CnCNetClient.Contracts`；`CnCNetClient.Plugin.Abstractions` 引用它 |
| 2 | 页面替换范围 | 维持白名单，不开放任意路由替换 |
| 3 | 扩展方式 | 钩子/基类优先，策略接口其次，整体替换兜底；装饰器暂不提供 |
| 4 | 钩子范围 | 仅 `IGameLauncher` 配 `GameLauncherBase`；其余只给接口 |
| 5 | Harmony | 插件自行使用属"不受支持"路径，不纳入契约版本与兼容承诺 |
| 6 | 存量静态迁移 | 不做专项批量替换；只迁移服务层中需要被替换/隔离的边界，其余保留静态 shim |
| 7 | 契约程序集归属 | 纯 BCL 契约放 `CnCNetClient.Contracts`；签名依赖 Domain/Online/Updater 类型的服务契约放宿主 `Infrastructure/Contracts`（避免 Contracts 引用宿主实现） |

## 3. 契约清单

### 3.1 第一批（P2：设置与路径）

| 契约 | 现有类型 | 主要消费者 | 兼容动作 |
|---|---|---|---|
| `IPathLayout` | `ProgramConstants`（InstallPath/ResourcesPath/GamePath/ClientUserFilesPath/PluginsPath） | 插件、`EnvironmentCheck`、`GameLogCollector` | 静态字段保留；接口只读转发；存量调用点不批量改写 |
| `IClientSettings` | `UserINISettings` + `SettingsService` | 插件（设置页仍走 `SettingsService`） | 保留 `UserINISettings.Instance` shim |
| `IUserDataStore` | `CnCNetUserData` | 插件（好友/忽略/最近） | 保留原 DI 单例与静态入口 |
| `IClientConfiguration` | `ClientConfiguration.Instance` | 插件、`EnvironmentCheck` | 只读接口；原静态保留；存量调用点不批量改写 |

> 实现方式：均以宿主适配器（`Infrastructure/Contracts/*Adapter.cs`）只读转发到既有静态/单例，
> 不修改 Core/Online 原类型，因而不会与上游同名文件产生 diff。

### 3.2 第二批（P3：大厅与房间）

| 契约 | 现有类型 | 说明 |
|---|---|---|
| `ILobbyService` | `Infrastructure/LobbyService` | 大厅列表、聊天、玩家状态；UI 已改为注入接口 |
| `IGameRoomService` | `GameRoomService` | 建房/加入/离开/房间协议；UI 已改为注入接口 |
| `ILanLobbyService`（可选） | `LanLobbyService` | 仅 LAN 扩展需要；UI 已改为注入接口 |

> 因签名依赖 `Channel` / `CnCNetGame` / `GameModeMap` 等 Domain/Online 类型，
> 这三个契约放在宿主 `BlazorCncnetClient.Infrastructure`（`Infrastructure/Contracts/`），
> 通过接口别名注册暴露；插件按既有插件文档从 ClientApp 引用宿主程序集即可使用。

### 3.3 第三批（P4：流程型）

| 契约 | 现有类型 | 是否给基类 |
|---|---|---|
| `IGameLauncher` | `GameProcessLogic`（静态） | 是：`GameLauncherBase`，钩子=启动前/后 |
| `IUpdateService` | `UpdateService` | 否 |
| `IMapCatalog` / `IMapPreview`（可选） | `MapLoader` / `MapPreviewService` | 否 |

`GameProcessLogic` 保持静态实现，`IGameLauncher` 作为薄门面，内部复用现有逻辑。
`IGameLauncher` / `GameLauncherBase` / `GameLaunchOptions` 放在 `CnCNetClient.Contracts`（纯 BCL）；
`IUpdateService` 因签名依赖 Updater 类型，放在宿主 `Infrastructure/Contracts`。
所有启动服务（在线/LAN/遭遇战/战役/读档/回放）与 `GameLogCollector` 已改为消费 `IGameLauncher`。

## 4. 明确不抽象

| 类型 | 原因 |
|---|---|
| `ThemeProvider`、`TranslationService` | 已有接口 |
| `CnCNetManager`、`TunnelHandler` | 成员多、替换成本极高；插件共享 ALC 可直接使用 |
| `GameContentServer` | 已通过 `PluginCatalog.ContentUrlProvider` 暴露 |
| `UiSoundService`、`LoadingScreenService`、`MainMenuVideoService`、`MessageBoxService`、`LoginService`、`ExtrasService`、`ChatLinkService`、`DiscordPresenceService` | UI 辅助；插件用槽位或 Harmony 即可 |
| `DirectDrawWrapperManager`、`GameFileSetupService` | 更换频率低 |
| `IIrcServerListProvider`、`ITunnelListProvider`、`ISpawnMapPatcher`、`IPlayerNameProcessor` | 已有策略接口，保持不动 |

## 5. 兼容性约束（现有插件零影响）

1. **只加不改**：接口由原类实现；类名、命名空间、公开方法、构造函数均不改。
2. **双注册**：同时保留具体类型与接口注册；老插件解析具体类型仍成功。
3. **静态 shim**：`UserINISettings.Instance`、`CnCNetUserData` 静态入口保留（标 `[Obsolete]` 但不删除）。
4. **Contracts 仅宿主一份**：`PluginCatalog.FindEntryType` 跳过 `CnCNetClient.Contracts.dll`；`AssemblyResolve` 不从插件目录加载它。
5. **打包**：`Contracts.dll` 随宿主进 `ClientApp`（ProjectReference 自动满足）。
6. **版本**：新增接口不 bump `PluginApi.CurrentVersion`；删除/改签名才 bump。
7. **语义变化**：若旧插件曾注册某接口覆盖、但宿主消费者写死具体类型，该覆盖以前无效、改造后开始生效——需在升级说明中注明。

## 6. 工程结构

```
src/BlazorCncnetClient/
├── CnCNetClient.Contracts/            # 新增：仅接口/事件/选项/只读 POCO
├── CnCNetClient.Plugin.Abstractions/  # 引用 Contracts
├── CnCNetClient.Core|Domain|Online|Integration|Updater  # 实现 Contracts
└── BlazorCncnetClient/                # 组合根 + UI
```

`Contracts` 允许引用：BCL、`Microsoft.Extensions.DependencyInjection.Abstractions`（仅扩展方法签名需要时）。
禁止引用：Core/Domain/Online/Integration/Blazor/任何 UI 类型。

由于上述限制，签名依赖宿主类型（Domain/Online/Updater）的服务契约不能放进 `Contracts`，
放在宿主 `Infrastructure/Contracts/`；`Contracts` 只承载纯 BCL 契约（路径/设置/用户数据/静态配置/启动门面）。
宿主通过适配器/别名实现两类契约，Core/Online/Domain/Integration 均不需要引用 `Contracts`（`Integration` 仅因 `GameLaunchOptions` 引用）。

## 7. 分阶段

| 阶段 | 内容 | 验收 |
|---|---|---|
| P0 | 服务清单与生命周期表；禁止 UI `new` 业务类、禁止新增静态 Instance | 构建绿；清单入库 |
| P1 | 抽 `AddCnCnetClientServices` 组合根，Program.cs 只做流程编排 | 无插件时行为逐路径一致 |
| P2 | 第一批 4 个契约 + 适配器 + 静态 shim | 接口可在 DI 中解析；存量静态调用保持原样（不做专项批量替换） |
| P3 | 大厅/房间契约 | UI 注入接口；插件替换一条协议行为不改宿主 |
| P4 | `IGameLauncher` + 基类钩子；更新器契约 | 插件可改启动参数与更新源；启动服务全部走门面 |

每阶段独立可回滚；P1 之前不改任何公开行为。

## 8. 风险与对策

| 风险 | 对策 |
|---|---|
| 静态初始化顺序（三根路径） | 只读事实保留；接口只读，不做可写配置 |
| Scoped/Singleton 混用 | 生命周期表 + 启动日志打印"契约→实现" |
| 消费者仍写死具体类型 | P0 禁止非组合根 `GetRequiredService<Concrete>` |
| 接口爆炸 | 只抽象边界，内部协作者保持 `internal` |
| 插件自带旧 Contracts.dll | 加载器跳过 + 版本校验 |
| 老插件行为变化 | 只加不改；升级说明注明覆盖语义变化 |

## 9. 测试矩阵

- 无插件 + 旧布局：启动、设置、大厅、遭遇战、更新检查逐项回归。
- 无插件 + 新布局（`GameDir`）：同上，验证路径契约。
- 示例插件：继承 `GameLauncherBase` 改启动参数；替换 `ILobbyService` 过滤房间。
- 兼容性：用旧版示例插件 DLL（未重新编译）加载，确认仍可用。
- 启动日志：断言输出的契约实现表与预期一致。

## 10. 已知限制

- 不提供装饰器 helper；需要"前后处理"的插件用 Hook 或整体替换。
- 页面替换仍只支持宿主声明的槽位。
- Harmony 修改内部实现不受支持，宿主升级不保证兼容。
- 存量静态调用仍大量存在（截至 P4：`ProgramConstants.*` 约 441 处、`ClientConfiguration.Instance` 约 186 处、
  `UserINISettings.Instance` 约 79 处）。这是**有意保留**：批量改写会显著增加与上游同步的冲突面，
  而契约能力已通过适配器与接口别名提供。后续仅在新增代码或恰好修改某文件时逐步迁移。
