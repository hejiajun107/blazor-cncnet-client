using Serilog;
using Microsoft.Extensions.DependencyInjection;
using BlazorCncnetClient.Infrastructure.Contracts;
using BlazorCncnetClient.Infrastructure.Online;
using BlazorCncnetClient.Infrastructure.Plugins;
using BlazorCncnetClient.Infrastructure.Theme;
using CnCNetClient.Contracts;
using CnCNetClient.Domain.Multiplayer;
using CnCNetClient.Domain.Multiplayer.CnCNet;
using CnCNetClient.Integration.Lifecycle;
using CnCNetClient.Integration.Threading;
using CnCNetClient.Online;
using CnCNetClient.Tools;

namespace BlazorCncnetClient.Infrastructure.Composition;

internal static class CnCnetClientServiceCollectionExtensions
{
    public static IServiceCollection AddCnCnetClientServices(
        this IServiceCollection services,
        AppExitNotifier exitNotifier,
        GameContentServer contentServer)
    {
        // IDispatcher：网络/后台线程 → UI 线程调度（替代 WindowManager.AddCallback）
        services.AddSingleton<InfiniFrameDispatcher>();
        services.AddSingleton<IDispatcher>(sp => sp.GetRequiredService<InfiniFrameDispatcher>());

        // IAppExitNotifier：应用退出前持久化（替代 windowManager.GameClosing）
        services.AddSingleton(exitNotifier);
        services.AddSingleton<IAppExitNotifier>(exitNotifier);

        // 资源/路径提供（1.11 spec §4.2C/§6.5）：统一游戏目录定位，UI 层不再复制查找逻辑
        services.AddSingleton<CnCNetClient.Integration.Resources.IAssetPathProvider,
            CnCNetClient.Integration.Resources.ProgramConstantsAssetPathProvider>();

        // 启动环境检测（M2.2）：定位游戏资源 + 初始化 ClientConfiguration
        services.AddSingleton<EnvironmentCheck>();
        // 游戏运行文件引导：检测 GamePath 缺失的必要 YR 文件，缺失时首页引导选择完整目录并提取
        services.AddSingleton<GameFileSetupService>();
        // 游戏渲染器管理（渲染器设置）：读 Renderers.ini 按 OS 兼容选择 ddraw 渲染器，Save() 应用配置。
        // 依赖游戏资源（Renderers.ini 在 Resources），环境未就绪时构造抛 ClientConfigurationException →
        // 工厂兜底返回 null，设置页渲染器下拉在不可用时禁用（GetService 走 null，不阻断页面）。
        services.AddSingleton<CnCNetClient.Domain.DirectDrawWrapperManager>(_ =>
        {
            try
            {
                return new CnCNetClient.Domain.DirectDrawWrapperManager();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "渲染器列表加载失败（游戏资源未就绪），渲染器选择暂不可用");
                return null!;
            }
        });

        // 主题系统（M2.5）：design tokens（CSS 变量）+ IThemeProvider + 运行时切换 + localStorage 持久化
        // 注：scoped 注册，与组件共享同一 WebView 上下文的 IJSRuntime。
        services.AddScoped<IThemeProvider, ThemeProvider>();
        // F3：ClientDefinitions.ini [UI] 节 UI 扩展配置（MOD 可定制）
        services.AddScoped<UiDefinitionService>();
        services.AddSingleton<PluginCenterDefinitionService>();
        services.AddSingleton<PluginCenterCatalogService>();
        services.AddSingleton<PluginCenterStateStore>();
        services.AddSingleton<GitHubSourceService>();
        services.AddSingleton<DotNetBuildService>();
        services.AddSingleton<PluginInstallService>();
        services.AddSingleton<MarkdownRenderer>();
        // F2：可替换组件注册表（ClientDefinitions.ini [Components] 覆盖 → 槽位组件类型）
        services.AddScoped<ReplaceableComponentService>();

        // 全局弹窗（M2.7）：MessageBoxService 驱动 <MessageBox /> 宿主组件，供任意页面 ShowAsync 等待确认
        services.AddScoped<MessageBoxService>();

        // 启动闪屏（M5 2.3 LoadingScreen）：ClientDefinitions.ini [LoadingScreen] 配置 +
        // 进程内本地内容服务器（独立文件 URL 加载游戏目录媒体，视频支持 Range，不打包 base64）
        services.AddScoped<LoadingScreenService>();
        // 主菜单视口视频（默认嵌入 YR；ClientDefinitions.ini [MainMenu] Video 可切内置 RA2 或目录自定义视频）
        services.AddScoped<MainMenuVideoService>();
        // 内容伺服：按实例注册（创建与 Start 见 Program.cs，须在 Build 前完成）
        services.AddSingleton(contentServer);

        // F4 插件资源注入：把插件声明的 style/script 注入 WebView（MainLayout 首帧）
        services.AddScoped<PluginAssetInjector>();

        // 全局异常兜底（M2.8）：Serilog 落盘定位崩溃 + 迁移 DisplayErrorAction 语义（MessageBox 呈现错误、exit 时退出）
        services.AddScoped<GlobalExceptionHandler>();

        // 登录浮窗（M3.1 spec §5.3.1）：LoginService 驱动 <LoginModal /> 宿主组件
        services.AddScoped<LoginService>();

        // 附加功能窗（M4.7）：ExtrasService 驱动 <ExtrasWindow /> 宿主组件（地图编辑器/更新日志/鸣谢/关于）
        services.AddScoped<ExtrasService>();

        // 聊天链接安全打开（第五轮补缺，原版 URLHandler）：可信域名直开、非可信确认
        services.AddScoped<ChatLinkService>();

        // 游戏进程日志收集（第五轮补缺，原版 GameInProgressWindow）：崩溃/同步错误日志归档 + 截图转 PNG；
        // App.razor 注入实例化以订阅 GameProcessLogic 静态事件
        services.AddScoped<GameLogCollector>();

        // Discord Rich Presence（r9-4，原版 DiscordHandler）：包装 DiscordHandler 按页面更新呈现，
        // 设置页「Discord 集成」开关经 SettingsChanged 运行时启停。
        services.AddScoped<DiscordPresenceService>();

        // 设置中心（M4.1 spec §5.3/§6.10）：包装 UserINISettings（settings INI），
        // 提供变更即存 Save() 与 SettingsChanged；退出兜底订阅 IAppExitNotifier。
        services.AddScoped<SettingsService>();

        // 语言切换（M4.2 spec §6.8）：运行时切 Culture（UI Resx）+ 重载 INI 游戏翻译 +
        // 持久化 [Options] Translation。scoped，与组件共享同一 WebView 上下文。
        services.AddScoped<ITranslationService, TranslationService>();

        // 自动更新（M4.3 spec §5.3/D6）：包装静态 CnCNetClient.Updater.Updater，
        // 懒初始化（环境就绪后）→ 启动检查/手动查询/下载解压；Restart 时持久化并退出。
        services.AddScoped<UpdateService>();

        // 在线连接（M3.1）：CnCNetManager 以工厂注册并懒实例化——
        // 其依赖链（GameCollection 依赖 ClientConfiguration 的 LocalGame）在环境检测后才就绪，
        // 首次发起登录/自动连接时（此时已在主菜单）才解析构造。Random 显式提供（DI 无法解析）。
        services.AddSingleton<GameCollection>();
        services.AddSingleton<CnCNetUserData>();
        // IRC 服务器列表选择器（插件扩展口）：默认原样使用配置列表；
        // 插件在 RegisterServices 中注册同接口即覆盖（解析时取最后一个注册）。
        services.AddSingleton<IIrcServerListProvider, DefaultIrcServerListProvider>();
        services.AddSingleton<CnCNetManager>(sp =>
        {
            var manager = new CnCNetManager(
                sp.GetRequiredService<IDispatcher>(),
                sp.GetRequiredService<GameCollection>(),
                sp.GetRequiredService<CnCNetUserData>(),
                new Random(),
                sp.GetRequiredService<IIrcServerListProvider>());

            // 关窗即断开：退出通知可能在 Run() 返不回来时先发，必须尽早停止心跳与消息循环
            exitNotifier.ApplicationExiting += (_, _) =>
            {
                if (manager.IsConnected)
                    manager.Disconnect();
            };

            return manager;
        });

        // 隧道服务器（M3.11 D2.3）：刷新/选择隧道列表并为多人对局下发端口；
        // 随 CnCNetManager 连接生命周期单例运行（Connected 自动 Start，懒实例化时若已连接也立即启动）。
        services.AddSingleton<TunnelHandler>();
        // 隧道列表来源扩展口：默认不提供数据（走原下载 / 缓存逻辑）；插件注册同接口即覆盖。
        services.AddSingleton<ITunnelListProvider, DefaultTunnelListProvider>();
        // spawnmap.ini 补丁扩展口：默认不修改（保持原行为）；插件注册同接口即覆盖（后注册者胜）。
        services.AddSingleton<ISpawnMapPatcher, DefaultSpawnMapPatcher>();
        // 昵称处理扩展口：默认原样返回；插件注册同接口即覆盖（如非法字符替换、专属名称）。
        services.AddSingleton<IPlayerNameProcessor, DefaultPlayerNameProcessor>();

        // 在线大厅（M3.2 spec §5.3.2）：聚合频道/聊天/房间/玩家状态，供 /online/lobby 读取
        services.AddScoped<LobbyService>();

        // LAN 大厅（M4.4 D3.1 spec §5.3 LAN）：UDP 广播发现 + 游戏列表 + 聊天 + 玩家，
        // 供 /lan/lobby 读取；进大厅 Start、离开 Stop。
        // Random：LanLobbyService 构造注入（消息去重种子），显式注册（DI 无法解析）。
        services.AddSingleton<Random>();
        services.AddScoped<LanLobbyService>();

        // LAN 游戏房间（M4.4 D3.2）：TCP 1233 大厅通信 + GAME/OPTS/POPTS/POREQ/READY/GETREADY/LAUNCH，
        // 供 /lan/game 读取；依赖 LanLobbyService 复用 UDP 广播 socket 转发 GAME/GAMECLOSED。
        services.AddScoped<LanGameRoomService>();

        // LAN 大厅 → LAN 房间页导航参数（创建/加入请求），scoped 随电路存续。
        services.AddScoped<LanGameNavigation>();

        // LAN 游戏启动协调（M4.4 D3.2）：生成无隧道 spawn.ini + 启动游戏进程 + 最小化/恢复窗口 + 跳转加载页。
        // scoped 随电路存续；注入 LanGame.razor 触发实例化，从而订阅 LanGameRoomService.GameStartRequested。
        services.AddScoped<LanGameLaunchService>();

        // 连接状态监视（M3.10 D2.7）：断线/重连状态机 + 通知，供全局顶栏状态灯与 Toast
        services.AddScoped<ConnectionMonitor>();

        // 地图加载/预览（M3.4 spec §6.4）：MapLoader 单例持全量地图集合（官方 + 自定义），
        // 首次被解析时后台 LoadMapsAsync；MapPreviewService 单例复用其提取/缓存，
        // 预览图 base64 缓存跨页面导航保留。均不依赖 UI 线程，可安全单例。
        services.AddSingleton<MapLoader>();
        services.AddSingleton<MapPreviewService>();

        // 在线开局适配器（可选）：插件注册 IOnlineGameAdapter，宿主按 LocalGame 解析后接管开局。
        // 未注册任何实现时解析结果为空，房间/大厅行为与改造前一致。
        services.AddScoped<OnlineGameAdapterRegistry>();

        // 游戏房间（M3.5 spec §5.3）：建房间/加入/离开 + 房间内协议（GAME/GSETTINGS/GO/PO/OR/R/START）。
        // 依赖 CnCNetManager/MapLoader 等单例，状态按会话（scoped）隔离。
        services.AddScoped<GameRoomService>();

        // 界面音效（对齐上游 EnhancedSoundEffect）：Resources 音效 URL 解析 + 音量 + 每类音效冷却，
        // 供主布局初始化、房间/大厅服务事件驱动播放（scoped，与组件共享同一 JS 上下文）。
        services.AddScoped<UiSoundService>();

        // 大厅 → 游戏房间页导航参数（创建/加入请求），scoped 随电路存续。
        services.AddScoped<GameRoomNavigation>();

        // 游戏启动协调（M3.7 spec §5.3）：生成 spawn.ini、启动游戏进程、最小化/恢复窗口、跳转加载页。
        // scoped 随电路存续；注入 GameLobby.razor 触发实例化，从而订阅 GameStartRequested。
        services.AddScoped<GameLaunchService>();

        // 遭遇战（M4.5 spec §5.3）：单个人类玩家 + AI 玩家本地对局。
        // SkirmishService：状态管理 + Client/SkirmishSettings.ini 持久化 + 校验 + GameStartRequested。
        // SkirmishLaunchService：生成含 AI 的 spawn.ini + 启动游戏进程 + 窗口管理（注入 Skirmish.razor 触发订阅）。
        services.AddScoped<SkirmishService>();
        services.AddScoped<SkirmishLaunchService>();

        // 战役（M4.6 spec §5.3）：单机任务选择（Battle.ini / BattleFS.ini 解析 + 自定义任务）。
        // CampaignService：任务列表/选择/难度（UserINISettings 持久化）+ 作弊检查 + GameStartRequested。
        // CampaignLaunchService：生成任务 spawn.ini + 启动游戏进程 + 窗口管理（注入 Campaign.razor 触发订阅）。
        services.AddScoped<CampaignService>();
        services.AddScoped<CampaignLaunchService>();

        // 加载单机存档（原版 GameLoadingWindow）：枚举 Saved Games/*.SAV → 生成加载 spawn.ini → 启动/删除。
        services.AddScoped<LoadGameService>();
        services.AddScoped<ReplayLaunchService>();

        // 统计窗口（M4.8 spec §5.3，原版 StatisticsWindow）：包装 StatisticsManager 读取 dscore.dat，
        // 提供对局列表过滤（类别/模式/观战）、玩家明细、总统计汇总、清空统计，供 /stats 页面读取。
        services.AddScoped<StatisticsService>();

        // ── 服务契约（docs/service-di-plan.md）────────────────────────────
        // 只加不改：具体类型注册全部保留，接口作为别名额外注册；老插件解析具体类型仍成功。
        // P2：路径 / 设置 / 用户数据 / 静态配置（只读适配器，内部转发到既有静态 shim）。
        services.AddSingleton<IPathLayout, PathLayout>();
        services.AddSingleton<IClientSettings, ClientSettingsAdapter>();
        services.AddSingleton<IClientConfiguration, ClientConfigurationAdapter>();
        services.AddSingleton<IUserDataStore, UserDataStoreAdapter>();

        // P3：大厅 / 房间 / LAN 大厅（同一个 scoped 实例以接口别名暴露）。
        services.AddScoped<ILobbyService>(sp => sp.GetRequiredService<LobbyService>());
        services.AddScoped<IGameRoomService>(sp => sp.GetRequiredService<GameRoomService>());
        services.AddScoped<ILanLobbyService>(sp => sp.GetRequiredService<LanLobbyService>());

        // P4：游戏启动门面（含 GameLauncherBase 钩子）与更新服务。
        services.AddScoped<GameLauncher>();
        services.AddScoped<IGameLauncher>(sp => sp.GetRequiredService<GameLauncher>());
        services.AddScoped<IUpdateService>(sp => sp.GetRequiredService<UpdateService>());

        return services;
    }
}
