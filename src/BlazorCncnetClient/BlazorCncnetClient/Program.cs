using InfiniFrame;
using InfiniFrame.BlazorWebView;
using InfiniFrame.WebServer;
using Serilog;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using BlazorCncnetClient.Components;
using BlazorCncnetClient.Infrastructure;
using BlazorCncnetClient.Infrastructure.Composition;
using BlazorCncnetClient.Infrastructure.Plugins;
using BlazorCncnetClient.Infrastructure.Theme;
using CnCNetClient.Core;
using CnCNetClient.Core.Extensions;
using CnCNetClient.Core.I18N;
using CnCNetClient.Domain.Multiplayer;
using CnCNetClient.Domain.Multiplayer.CnCNet;
using CnCNetClient.Integration.Lifecycle;
using CnCNetClient.Integration.Threading;
using CnCNetClient.Online;
using CnCNetClient.Tools;

namespace BlazorCncnetClient
{
    internal class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            var appBuilder = InfiniFrameBlazorAppBuilder.CreateDefault(args);

            // 2.8 日志落盘：logs/client-yyyyMMdd.log 滚动文件（保留 14 天），崩溃/错误可离线定位。
            // 路径放在应用目录下，避免写入保护目录；异步写入避免阻塞 UI。
            // 必须在此**显式创建并赋值静态 Log.Logger**：AddSerilog(Action) 重载会把 logger 创建
            // 推迟到 Build() 解析 ILoggerFactory 时，静态 Log.Logger 那时才被赋值，导致 Build 之前
            // （插件发现、环境检测等启动最早期）的 Log.* 全部写入 Serilog 默认静默 logger 而丢失
            // （实测：插件发现阶段的「已加载 / 目录不存在」诊断行完全查不到，只剩 Build 之后的）。
            var logDir = Path.Combine(AppContext.BaseDirectory, "logs");
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Debug()
                .WriteTo.Async(c => c.Console())
                .WriteTo.Async(c => c.File(
                    Path.Combine(logDir, "client-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 14,
                    shared: true,
                    flushToDiskInterval: TimeSpan.FromSeconds(1)))
                .CreateLogger();

            appBuilder.Services.AddLogging(config =>
            {
                config.ClearProviders();
                config.AddSerilog();
            });

            // 复用同一实例，避免重复创建 logger/sink（dispose:false：进程生命周期内由静态持有）
            appBuilder.Services.AddSerilog(Log.Logger, dispose: false);

            // M5 日志清理：connection.log 无限追加，超限归档重开；logs 下超 14 天日志兜底清除
            // （须在 Logger.Initialize 之前执行，避免文件句柄冲突）
            LogCleanup.Run(Path.Combine(AppContext.BaseDirectory, "logs"));

            // CnCNetClient 内部 Logger 落盘（连接/网络诊断，与 Serilog 互补；原版 DXMainClient 亦输出 client.log）
            Logger.Initialize(Path.Combine(AppContext.BaseDirectory, "logs"), "connection.log");
            Logger.WriteLogFile = true;

            // 布局配置错误（launcher.ini / --game-dir 指向无效目录）：明确报错并退出，
            // 不带着错误的 GamePath 继续运行（docs/game-dir-layout-plan.md §4.4）。
            if (ProgramConstants.LayoutError is { } layoutError)
            {
                Log.Fatal("游戏目录布局配置无效：{Error}", layoutError);
                NativeMessageBox.Show(
                    "Invalid game directory".L10N("Client:UI:Startup.InvalidGameDirTitle"),
                    layoutError + "\r\n\r\n" +
                    @"Fix [Layout] GameDir in launcher.ini, or remove the setting to use the installation directory."
                        .L10N("Client:UI:Startup.InvalidGameDirHint"),
                    error: true);
                Environment.Exit(1);
                return;
            }

            // M5.2 WebView2 运行时检测：Photino 渲染引擎依赖 WebView2 Runtime，
            // 先于窗口创建探测，缺失时原生弹窗引导下载后退出，避免创建窗口时才抛晦涩异常。
            if (!WebView2RuntimeGuard.EnsureAvailable())
                return;

            InfiniFrameBlazorApp app;
            AppExitNotifier exitNotifier;
            WindowPlacement? windowPlacement = null;
            try
            {
            // M4.2 语言切换（spec §6.8，镜像原版 PreStartup）：先记录启动 UI 文化，
            // 供 UserINISettings.Initialize 计算 [Options] Translation 默认值时做系统匹配。
            Translation.InitialUICulture = CultureInfo.CurrentUICulture;

            // CnCNet 用户设置（ClientSettings.ini）：原版在主窗口初始化时调用 UserINISettings.Initialize。
            // 移植版在启动时初始化，否则创建 persistent Channel 时会访问 UserINISettings.Instance 并抛出
            // InvalidOperationException("UserINISettings not initialized!")，导致登录一直卡在「连接中」。
            // 三根模型：客户端设置固定在安装根，游戏设置跟随游戏内容根（旧布局下同一目录）。
            string clientSettingsPath = SafePath.CombineFilePath(ProgramConstants.InstallPath, "ClientSettings.ini");
            string gameSettingsPath = SafePath.CombineFilePath(
                ProgramConstants.GamePath, ClientConfiguration.Instance.SettingsIniName);

            // 容错：新布局切换时若漏把 RA2MD.ini 搬进游戏目录，从安装根复制一份（保留原文件）。
            if (!string.Equals(ProgramConstants.GamePath, ProgramConstants.InstallPath, StringComparison.OrdinalIgnoreCase) &&
                !File.Exists(gameSettingsPath))
            {
                string legacyGameSettings = SafePath.CombineFilePath(
                    ProgramConstants.InstallPath, ClientConfiguration.Instance.SettingsIniName);
                if (File.Exists(legacyGameSettings))
                {
                    File.Copy(legacyGameSettings, gameSettingsPath);
                    Log.Information("已把安装根的游戏设置 {File} 复制到游戏目录 {Target}",
                        ClientConfiguration.Instance.SettingsIniName, gameSettingsPath);
                }
            }

            UserINISettings.Initialize(clientSettingsPath, gameSettingsPath, "ClientSettings.ini");

            // 禁止文件检查（ClientDefinitions.ini [Settings] ForbiddenFiles，非必填）：
            // 游戏目录存在被禁止的文件时原生弹窗告知并退出，避免带着冲突文件进游戏。
            if (!ForbiddenFilesGuard.EnsureNoForbiddenFiles())
            {
                Environment.Exit(1);
                return;
            }

            // Client 用户数据目录（friend_list / custom_map_cache_v5 / SkirmishSettings.ini 等）。
            // MapLoader 加载自定义地图结束时写 custom_map_cache_v5 到该目录，缺失时抛
            // DirectoryNotFoundException 使整个地图加载中断、快照不发布 → 发布版地图列表为空。
            // （bin\Debug 因历史残留有该目录而正常，发布目录无此目录故必现）
            Directory.CreateDirectory(ProgramConstants.ClientUserFilesPath);

            // ── 插件机制（F4，docs/plugin-plan.md）阶段一：发现 + 加载 ─────────
            // 扫游戏根 Plugins/（由 Resources/ClientDefinitions.ini [Plugins] 启用），
            // 校验契约版本后 Assembly.LoadFrom 到**默认 ALC**（与宿主共享程序集）。
            // 必须在 Build 前完成；任何插件异常仅禁用该插件并记日志，不阻断启动。
            PluginInstallService.CleanPendingUninstalls(new PluginCenterDefinitionService());
            var pluginCatalog = new PluginCatalog();
            pluginCatalog.Discover(ProgramConstants.InstallPath);
            appBuilder.Services.AddSingleton(pluginCatalog);

            // 按持久化语言（默认 zh-CN）设置 CurrentUICulture，保证首帧 Resx 即正确语言。
            try
            {
                CultureInfo.CurrentUICulture = new CultureInfo(UserINISettings.Instance.Translation.Value);
            }
            catch (CultureNotFoundException)
            {
                // 无效持久化区域 → 保持系统文化（UI Resx 回退 neutral=en）
            }

            // ── 宿主适配服务（M2.1）────────────────────────────────────────
            // IAppExitNotifier：应用退出前持久化（替代 windowManager.GameClosing）
            exitNotifier = new AppExitNotifier();

            // 内容伺服：按实例注册并在 Build 前启动（幂等），使插件上下文 ContentUrl 在
            // RegisterServices 阶段即可生成可用 URL（启动闪屏/主题注入同一实例时 IsRunning 短路）。
            // 注：Start 内部对空 root 会抛（Path.GetFullPath），故此处守卫；失败不影响启动。
            var contentServer = new GameContentServer();
            // 内容服务器根 = 安装根：Resources 仍在根，插件目录也在根；游戏内容不通过它伺服。
            if (!string.IsNullOrWhiteSpace(ProgramConstants.InstallPath))
            {
                try
                {
                    contentServer.Start(ProgramConstants.InstallPath);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "内容伺服启动失败，插件/闪屏资源将不可用");
                }
            }
            pluginCatalog.ContentUrlProvider = relative => contentServer.MapUrl(relative);

            appBuilder.Services.AddCnCnetClientServices(exitNotifier, contentServer);

            // register the root component and selector
            appBuilder.RootComponents.Add<App>("app");

            // M4.3 D6.2：Global 互斥锁 —— SecondStageUpdater 靠等待它获知主程序已退出，
            // 随后才替换更新文件并重启客户端。名称必须与原版 DXMainClient/Program.cs 完全一致
            // （"Global" + Guid.ToString()，无花括号、小写），否则第二个进程等的是另一个对象，
            // 会在客户端仍占用 ClientApp\*.exe/*.dll 时就开始覆盖文件。
            // 另外必须真正 WaitOne 持有它：仅 new Mutex 不持有等于没有等待。
            string clientMutexId = FormattableString.Invariant($"Global{Guid.Parse("1CC9F8E7-9F69-4BBC-B045-E734204027A9")}");
            using var clientMutex = new System.Threading.Mutex(false, clientMutexId, out _);
            bool hasMutexHandle;

            try
            {
                // 与上游一致：单实例 + 8 秒等待；SecondStageUpdater 侧等待上限 30 秒。
                hasMutexHandle = clientMutex.WaitOne(8000, false);
            }
            catch (AbandonedMutexException)
            {
                // 上一个实例未释放（如崩溃）：视为已获取。
                hasMutexHandle = true;
            }

            if (!hasMutexHandle)
            {
                Logger.Log("另一个客户端实例正在运行，退出本次启动。");
                return;
            }


            appBuilder.WithInfiniFrameWindowBuilder(builder => {
                // 窗口标题：ClientDefinitions.ini [Settings] WindowTitle，
                // 翻译键 INI:ClientDefinitions:WindowTitle（Translation.ini [Values]）。
                // 原版语义：未配置时保留默认标题。
                string windowTitle = ClientConfiguration.Instance.WindowTitle;
                if (string.IsNullOrWhiteSpace(windowTitle))
                    windowTitle = "CNCNet Client";

                // M 设置对齐旧客户端：客户端窗口分辨率读 ClientSettings.ini [Video] ClientResolutionX/Y
                // （原版 GameClass.SetGraphicsMode 语义），下限保持 1280x720（窗口最小尺寸）。
                // SetSize/SetMinSize 是窗口外框尺寸：按客户区（页面视口）反推外框，
                // 否则 1280x720 的实际视口只有 1264x681，高 DPI 缩放后还会更小。
                var clientResX = Math.Max(1280, (int)UserINISettings.Instance.ClientResolutionX);
                var clientResY = Math.Max(720, (int)UserINISettings.Instance.ClientResolutionY);
                var (windowWidth, windowHeight) = WindowSizing.FromClientSize(clientResX, clientResY);
                var (minWindowWidth, minWindowHeight) = WindowSizing.FromClientSize(1280, 720);

                // 窗口位置：还原上次退出时的坐标（ClientSettings.ini [Video] WindowX/Y）。
                // 上次所在的显示器已不存在（坐标不在任何显示器上）时，退回主显示器居中。
                int windowX = (int)UserINISettings.Instance.WindowX;
                int windowY = (int)UserINISettings.Instance.WindowY;
                if (WindowSizing.IsOnAnyMonitor(windowX, windowY))
                    builder.SetLocation(windowX, windowY);
                else
                    builder.CenteredOnMainMonitor(true);

                builder
                    // .SetTransparent(true)
                    // .SetChromeless(true)
                    // .SetResizable(true)
                    // 只在原生窗口真正关闭时执行。隐藏窗口或取消关闭不进入退出流程。
                    .RegisterWindowClosedHandler(_ => exitNotifier.OnWindowClosed())
                    .SetIconFile("wwwroot/favicon.ico")
                    .SetWindowsAppUserModelId("InfiniLore.InfiniFrame.BlazorCNCNetClient")
                    // .Center()
                    // .SetUseOsDefaultSize(true)
                    // .SetUseOsDefaultLocation(true);
                    .SetTitle(windowTitle)
                    // 用 int 重载，避免宿主层引入 System.Drawing
                    .SetSize(windowWidth, windowHeight)
                    .SetMinSize(minWindowWidth, minWindowHeight) // 最小客户区 1280x720（适配 1280*720 / 1920*1080）
                    .EnableDevTools(true)
                    // 屏蔽 WebView2 默认右键菜单（刷新/另存为等）：界面的自定义右键菜单由页面自身处理，
                    // 不依赖原生菜单。
                    .EnableContextMenu(false)
                    // 解除 WebView2/Chromium 的自动播放限制（autoplay-policy）：
                    // 主菜单音乐与界面悬停音效无需等待用户手势即可发声。
                    .EnableMediaAutoplay(true)
                    //.SetChromeless(true)
                    // .SetMaxSize(new Size(1280, 720))
                    ;
            });

            // ── 插件机制阶段二：插件注册自有服务（必须在 Build 前，Build 后服务集合不可变）──
            pluginCatalog.RegisterServices(appBuilder.Services);

            app = appBuilder.Build();

            // ── 插件机制阶段三：Build 后初始化（此处可解析全部宿主服务，如 CnCNetManager）──
            pluginCatalog.InitializeAll(app.ServiceProvider);

            // 窗口位置持久化：运行期采样窗口坐标，退出时写回 ClientSettings.ini（下次启动还原）。
            if (app.ServiceProvider.GetService(typeof(IInfiniFrameWindow)) is IInfiniFrameWindow mainWindow)
                windowPlacement = new WindowPlacement(mainWindow);

            // M4.2 游戏翻译表预加载：SkirmishService / GameRoomService / LanGameRoomService
            // 在字段初始化时就调用 GameOptionsIniLoader.Load，后者依赖已加载的 Translation.Instance。
            // ITranslationService 是 scoped，必须在窗口/页面创建前主动构造一次，才能设置静态 Translation.Instance。
            try
            {
                using var translationScope = app.ServiceProvider.CreateScope();
                _ = translationScope.ServiceProvider.GetRequiredService<ITranslationService>();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "启动时预加载游戏翻译失败，游戏选项/内容将显示默认语言");
            }

            // 翻译 stub 生成（原版 PreStartup 同款）：ClientSettings.ini [Options] GenerateTranslationStub=true 时，
            // 进程退出前把本次运行查不到的翻译键写入 Client\Translation.ini（缺失键以 "; 键" 注释形式输出），
            // 便于翻译者补齐；GenerateOnlyNewValuesInTranslationStub=true 时只输出缺失项。
            TranslationService.EnableStubGenerationIfConfigured();
            }
            catch (Exception ex)
            {
                // 启动加固（M5 排查）：窗口创建前的任何初始化失败都不再静默——
                // 落盘 Serilog + 原生 MessageBoxW 提示（WebView 未就绪只能用原生），再非零退出。
                Log.Fatal(ex, "客户端启动初始化失败（窗口创建前），已终止启动");
                NativeMessageBox.Show(
                    "Startup Failed".L10N("Client:UI:Startup.FailedTitle"),
                    "The client failed to initialize and cannot start.".L10N("Client:UI:Startup.FailedMessage") +
                    "\r\n\r\n" +
                    ex.Message +
                    "\r\n\r\n" +
                    @"Details have been written to the log: logs\client-*.log".L10N("Client:UI:Startup.FailedLogHint"),
                    error: true);
                Environment.Exit(1);
                return;
            }

            try
            {
                // M5.6 地图集合预热：启动即后台加载官方 + 自定义地图。
                // 否则懒加载首次触发在进入遭遇战/房间页时（MapThumbnail → MapPreviewService），
                // 333+ 张地图解析会与页面渲染抢 CPU，导致进入遭遇战页明显卡顿。
                try
                {
                    // InfiniFrameBlazorApp 暴露的是 ServiceProvider（IServiceProvider），而非 Services（后者在 Builder 上）。
                    var mapLoader = app.ServiceProvider.GetRequiredService<MapLoader>();
                    _ = mapLoader.LoadMapsAsync();
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "地图集合预热启动失败（进入遭遇战页时仍会懒加载兜底）");
                }

                app.Run();
            }
            finally
            {
                // 记录本次窗口位置（需在窗口销毁读数失效前采样，故由 tracker 提前采集）。
                windowPlacement?.Persist();
                windowPlacement?.Dispose();

                // 宿主异常返回且没有发出 WindowClosed 时兜底（重复调用不会重复通知）。
                exitNotifier.NotifyExiting();
            }
        }
    }
}
