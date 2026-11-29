using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Reflection;
using CnCNetClient.Tools;
using CnCNetClient.Core.Extensions;

namespace CnCNetClient.Core
{
    /// <summary>
    /// Contains various static variables and constants that the client uses for operation.
    /// </summary>
    public static class ProgramConstants
    {
        public static readonly string StartupExecutable = Assembly.GetEntryAssembly()?.Location ?? AppContext.BaseDirectory;

        public static readonly string StartupPath = SafePath.CombineDirectoryPath(new FileInfo(StartupExecutable).Directory.FullName);

        /// <summary>布局配置文件名（安装根下，可缺省）。</summary>
        public const string LAUNCHER_INI_NAME = "launcher.ini";

        /// <summary>自动探测游戏目录时使用的默认游戏可执行文件名。</summary>
        public const string DEFAULT_GAME_EXECUTABLE = "gamemd.exe";

        // ── 三根模型（docs/game-dir-layout-plan.md §3）──────────────────────
        // InstallPath：安装根（Launcher.exe / ClientApp / Resources / 更新元数据）
        // ResourcesPath：客户端资源根，固定 InstallPath\Resources，不可配置
        // GamePath：游戏内容根，旧布局下等于 InstallPath；可被 launcher.ini / 参数 / 环境变量覆盖
        // 三个字段保持可写（不是 readonly），与 BASE_RESOURCE_PATH 一致，便于测试夹具用反射重定向。

        /// <summary>安装根：Launcher.exe、ClientApp、Resources、launcher.ini 所在目录（确定性推导）。</summary>
        public static string InstallPath;

        /// <summary>客户端资源根：固定为 <c>InstallPath\Resources</c>，不开放配置。</summary>
        public static string ResourcesPath;

        /// <summary>布局配置文件完整路径（<c>InstallPath\launcher.ini</c>）。</summary>
        public static readonly string LauncherIniPath;

        /// <summary>游戏内容根：显式配置 &gt; 自动探测 &gt; 回退 <see cref="InstallPath"/>（旧行为）。</summary>
        public static string GamePath;

        /// <summary>launcher.ini 的布局配置（文件缺失时为空配置）。</summary>
        public static readonly LauncherLayoutConfig Layout;

        /// <summary>
        /// 布局解析错误（显式配置的 GameDir 无效）。非 null 时客户端应提示用户并退出，
        /// 而不是带着错误的路径继续运行。
        /// </summary>
        public static readonly string LayoutError;

        static ProgramConstants()
        {
            InstallPath = ResolveInstallPath(StartupPath);
            ResourcesPath = SafePath.CombineDirectoryPath(InstallPath, BASE_RESOURCE_PATH);
            LauncherIniPath = SafePath.CombineFilePath(InstallPath, LAUNCHER_INI_NAME);
            Layout = LauncherLayoutConfig.Read(LauncherIniPath);

            GamePath = ResolveGamePath(out string layoutError);
            LayoutError = layoutError;

            Logger.Log("安装布局：" +
                $"InstallPath={InstallPath}；ResourcesPath={ResourcesPath}；GamePath={GamePath}" +
                (layoutError is null ? string.Empty : $"；布局错误={layoutError}"));
        }

        public static string ClientUserFilesPath => SafePath.CombineDirectoryPath(InstallPath, "Client");

        /// <summary>客户端插件目录（安装根下，不跟随游戏内容目录）。</summary>
        public static string PluginsPath => SafePath.CombineDirectoryPath(InstallPath, "Plugins");

        public static event EventHandler PlayerNameChanged;

        public const string QRES_EXECUTABLE = "qres.dat";

        /// <summary>
        /// CnCNet 游戏列表/房间协议修订号（原版即为 "A"，勿改为网络握手修订号）。
        /// 服务器 GAME 广播、建房广播、房间 TOPIC 均以此字段校验；迁移版曾误设 "R14"
        /// 导致 <c>LobbyService.OnBroadcastCTCP</c> 丢弃全部房间广播、大厅房间列表恒为空。
        /// </summary>
        public const string CNCNET_PROTOCOL_REVISION = "A";
        public const string LAN_PROTOCOL_REVISION = "RL8";
        public const int LAN_PORT = 1234;
        public const int LAN_INGAME_PORT = 1234;
        public const int LAN_LOBBY_PORT = 1232;
        public const int LAN_GAME_LOBBY_PORT = 1233;
        public const char LAN_DATA_SEPARATOR = (char)01;
        public const char LAN_MESSAGE_SEPARATOR = (char)02;

        public const string SPAWNMAP_INI = "spawnmap.ini";
        public const string SPAWNER_SETTINGS = "spawn.ini";
        public const string SAVED_GAME_SPAWN_INI = "Saved Games/spawnSG.ini";

        /// <summary>
        /// The locale code that corresponds to the language the hardcoded client strings are in.
        /// </summary>
        public const string HARDCODED_LOCALE_CODE = "en";

        /// <summary>
        /// Used to denote <see cref="Environment.NewLine"/> in the INI files.
        /// </summary>
        /// <remarks>
        /// Historically Westwood used '@' for this purpose, so we keep it for compatibility.
        /// </remarks>
        public const string INI_NEWLINE_PATTERN = "@";

        public const int GAME_ID_MAX_LENGTH = 4;

        public static readonly Encoding LAN_ENCODING = Encoding.UTF8;

#if NETFRAMEWORK
        private static bool? isMono;

        /// <summary>
        /// Gets a value whether or not the application is running under Mono. Uses lazy loading and caching.
        /// </summary>
        public static bool ISMONO => isMono ??= Type.GetType("Mono.Runtime") != null;
#endif

        public static string GAME_VERSION = "Undefined";
        private static string PlayerName = "No name";

        public static string PLAYERNAME
        {
            get { return PlayerName; }
            set
            {
                string oldPlayerName = PlayerName;
                PlayerName = value;
                if (oldPlayerName != PlayerName)
                    PlayerNameChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        public static string BASE_RESOURCE_PATH = "Resources";
        public static string RESOURCES_DIR = BASE_RESOURCE_PATH;

        /// <summary>外壳启动器约定：客户端程序目录名（与 CnCNetClient.Launcher 的 ClientDir 一致）。</summary>
        public const string CLIENT_APP_DIRECTORY_NAME = "ClientApp";

        /// <summary>外壳启动器文件名（安装根下的自更新重启入口）。</summary>
        public const string LAUNCHER_EXECUTABLE_NAME = "Launcher.exe";

        public static int LOG_LEVEL = 1;

        public static bool IsInGame { get; set; }

        public static string GetResourcePath()
        {
            return ResourcesPath;
        }

        public static string GetBaseResourcePath()
        {
            return ResourcesPath;
        }

        public const string GAME_INVITE_CTCP_COMMAND = "INVITE";
        public const string GAME_INVITATION_FAILED_CTCP_COMMAND = "INVITATION_FAILED";

        public static string GetAILevelName(int aiLevel)
        {
            if (aiLevel > -1 && aiLevel < AI_PLAYER_NAMES.Count)
                return AI_PLAYER_NAMES[aiLevel];

            return "";
        }

        public static readonly List<string> TEAMS = new List<string> { "A", "B", "C", "D" };

        // Static fields might be initialized before the translation file is loaded. Change to readonly properties here.
        // 键改用客户端 UI 资源（Client:UI:Skirmish.*）：原 Client:Main:*AIName 在资源包与 Translation.ini
        // 中均不存在，L10N 会回退英文原文，导致选完难度后名字变英文、并写进 spawn.ini。
        public static List<string> AI_PLAYER_NAMES => new List<string> { "Easy AI".L10N("Client:UI:Skirmish.EasyAI"), "Medium AI".L10N("Client:UI:Skirmish.MediumAI"), "Hard AI".L10N("Client:UI:Skirmish.HardAI") };

        public static string LogFileName { get; set; }

        /// <summary>
        /// 兼容包装：返回已解析的游戏内容根 <see cref="GamePath"/>（不再扫描目录）。
        /// 保留本方法供 <c>IAssetPathProvider</c> 等现有调用方使用。
        /// </summary>
        /// <param name="startupPath">启动目录（已不参与解析，保留参数以兼容旧签名）。</param>
        /// <returns>游戏内容根，恒非 null。</returns>
        public static string FindGamePath(string startupPath)
        {
            return GamePath;
        }

        /// <summary>
        /// 推断 Resources 的「正确位置」（仅用于资源缺失提示）。
        /// 客户端由外壳启动器放在 <c>ClientApp\</c> 内时，安装根是启动目录的上一级
        /// （Resources 与 Launcher.exe 同级）；否则视启动目录本身为安装根。
        /// 用 <see cref="DirectoryInfo.Parent"/> 而非 <c>Path.GetDirectoryName</c>，
        /// 避免盘符根（如 <c>C:\</c>）拼出 <c>C:Resources</c> 这类驱动器相对路径。
        /// </summary>
        /// <param name="startupPath">启动目录（可执行文件所在目录）。</param>
        public static string GetExpectedResourcesPath(string startupPath)
        {
            var startupDirectory = new DirectoryInfo(startupPath);
            string? parent = startupDirectory.Parent?.FullName;

            bool insideClientApp =
                string.Equals(startupDirectory.Name, CLIENT_APP_DIRECTORY_NAME, StringComparison.OrdinalIgnoreCase) ||
                (parent is not null && File.Exists(Path.Combine(parent, LAUNCHER_EXECUTABLE_NAME)));

            string installRoot = insideClientApp && parent is not null ? parent : startupDirectory.FullName;
            return Path.Combine(installRoot, BASE_RESOURCE_PATH);
        }

        // ── 布局解析（docs/game-dir-layout-plan.md §3.2 / §4.2 / §4.3 / §12）────

        /// <summary>
        /// 推导安装根：显式覆盖 &gt; 启动器注入 &gt; Resources 锚点（向上 ≤3 层）&gt; ClientApp 父目录 &gt; 启动目录。
        /// 不依赖启动器可执行文件名（可被改名）。
        /// </summary>
        private static string ResolveInstallPath(string startupPath)
        {
            string explicitRoot =
                GetCommandLineValue("--install-root") ??
                Environment.GetEnvironmentVariable("CNCNET_INSTALL_ROOT");

            if (!string.IsNullOrWhiteSpace(explicitRoot))
            {
                try
                {
                    string full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(explicitRoot.Trim()));
                    if (Directory.Exists(full))
                        return SafePath.CombineDirectoryPath(full);

                    Logger.Log($"指定的安装根不存在，忽略：{full}");
                }
                catch (Exception ex)
                {
                    Logger.Log($"指定的安装根无效，忽略：{ex.Message}");
                }
            }

            // C：Resources 锚点。Resources 恒为安装根的直接子目录（本方案约束），
            // 以它为锚可以把「启动器叫什么」「客户端目录叫什么」从等式里消掉。
            DirectoryInfo current = new(startupPath);
            for (int i = 0; i < 3 && current is not null; i++)
            {
                if (string.Equals(current.Name, BASE_RESOURCE_PATH, StringComparison.OrdinalIgnoreCase))
                {
                    if (current.Parent is not null)
                        return SafePath.CombineDirectoryPath(current.Parent.FullName);
                }
                else if (Directory.Exists(Path.Combine(current.FullName, BASE_RESOURCE_PATH)))
                {
                    return SafePath.CombineDirectoryPath(current.FullName);
                }

                current = current.Parent;
            }

            // D：ClientApp 是发布脚本产出的固定目录名（Resources 缺失时的兜底）。
            var startupDirectory = new DirectoryInfo(startupPath);
            if (string.Equals(startupDirectory.Name, CLIENT_APP_DIRECTORY_NAME, StringComparison.OrdinalIgnoreCase) &&
                startupDirectory.Parent is not null)
            {
                return SafePath.CombineDirectoryPath(startupDirectory.Parent.FullName);
            }

            // E：开发环境（dotnet run）或非常规解包。
            return SafePath.CombineDirectoryPath(startupPath);
        }

        /// <summary>
        /// 解析游戏内容根（§4.2 优先级 + §4.3 自动探测）。
        /// 显式配置无效时通过 <paramref name="error"/> 上报，由启动流程提示并退出。
        /// </summary>
        private static string ResolveGamePath(out string error)
        {
            error = null;

            string gameExe = Layout.GameExecutable.Length > 0
                ? Layout.GameExecutable
                : ReadGameExecutableName();

            string configured =
                GetCommandLineValue("--game-dir") ??
                Environment.GetEnvironmentVariable("CNCNET_GAME_DIR") ??
                (string.IsNullOrWhiteSpace(Layout.GameDir) ? null : Layout.GameDir.Trim());

            if (configured is not null)
            {
                string resolved;
                try
                {
                    resolved = Path.GetFullPath(Path.IsPathRooted(configured)
                        ? Environment.ExpandEnvironmentVariables(configured)
                        : Path.Combine(InstallPath, configured));
                }
                catch (Exception ex)
                {
                    error = $"GameDir 配置无效：{configured}（{ex.Message}）";
                    return SafePath.CombineDirectoryPath(InstallPath);
                }

                if (!Directory.Exists(resolved))
                {
                    error = $"GameDir 指向的目录不存在：{resolved}";
                    return SafePath.CombineDirectoryPath(resolved);
                }

                if (!File.Exists(Path.Combine(resolved, gameExe)))
                {
                    error = $"GameDir 指向的目录不是游戏目录（缺少 {gameExe}）：{resolved}";
                    return SafePath.CombineDirectoryPath(resolved);
                }

                if (File.Exists(Path.Combine(InstallPath, gameExe)))
                {
                    Logger.Log($"警告：GameDir 已配置为 {resolved}，但安装根下仍存在 {gameExe}；" +
                        "请确认游戏文件已移动，否则会有两份游戏文件。");
                }

                return SafePath.CombineDirectoryPath(resolved);
            }

            // 旧布局：游戏可执行就在安装根。
            if (File.Exists(Path.Combine(InstallPath, gameExe)))
                return SafePath.CombineDirectoryPath(InstallPath);

            // 新布局自动探测：只在安装根的直接子目录找（不递归），并排除客户端归属目录。
            var candidates = new List<string>();
            try
            {
                foreach (string dir in Directory.GetDirectories(InstallPath))
                {
                    if (InstallOwnedDirectories.Contains(Path.GetFileName(dir), StringComparer.OrdinalIgnoreCase))
                        continue;

                    if (File.Exists(Path.Combine(dir, gameExe)))
                        candidates.Add(dir);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"自动探测游戏目录失败：{ex.Message}");
            }

            if (candidates.Count == 1)
            {
                Logger.Log($"GamePath 自动探测：{candidates[0]}（找到 {gameExe}）");
                return SafePath.CombineDirectoryPath(candidates[0]);
            }

            if (candidates.Count > 1)
            {
                Logger.Log($"安装根下存在多个含 {gameExe} 的子目录，回退旧布局；" +
                    "请在 launcher.ini [Layout] GameDir 指定游戏目录。");
            }

            return SafePath.CombineDirectoryPath(InstallPath);
        }

        /// <summary>安装根归属的一级目录（自动探测游戏目录时排除）。</summary>
        private static readonly HashSet<string> InstallOwnedDirectories = new(StringComparer.OrdinalIgnoreCase)
        {
            CLIENT_APP_DIRECTORY_NAME,
            "Resources",
            "Client",
            "Plugins",
            "Updater",
        };

        /// <summary>
        /// 自动探测标记：游戏可执行文件名。优先 launcher.ini [Layout] GameExecutable，
        /// 否则读 <c>Resources\ClientDefinitions.ini [Settings] GameExecutable</c>，再缺省 gamemd.exe。
        /// </summary>
        private static string ReadGameExecutableName()
        {
            try
            {
                string defs = Path.Combine(ResourcesPath, ClientConfiguration.CLIENT_DEFS);
                if (File.Exists(defs))
                {
                    var ini = new IniFile(defs);

                    // 客户端启动时实际使用的是 GameExecutableNames 的第一项
                    // （见 ClientConfiguration.GetGameExecutableName）；GameExecutable 为兼容旧配置的可选键。
                    string[] exeNames = ini.GetStringListValue("Settings", "GameExecutableNames", string.Empty);
                    if (exeNames.Length > 0 && exeNames[0].Trim().Length > 0)
                        return exeNames[0].Trim();

                    string legacyName = ini.GetStringValue("Settings", "GameExecutable", string.Empty).Trim();
                    if (legacyName.Length > 0)
                        return legacyName;
                }
            }
            catch (Exception ex)
            {
                Logger.Log("读取 GameExecutable 失败（回退默认游戏可执行名）：" + ex.Message);
            }

            return DEFAULT_GAME_EXECUTABLE;
        }

        /// <summary>
        /// 读取 <c>--name=value</c> / <c>--name value</c> 形式的命令行参数。
        /// 启动器只透传参数、不解析布局配置，因此客户端的读取结果是唯一权威。
        /// </summary>
        private static string GetCommandLineValue(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];

                if (arg.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return i + 1 < args.Length ? args[i + 1] : string.Empty;

                string prefix = name + "=";
                if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return arg[prefix.Length..];
            }

            return null;
        }
    }

    /// <summary>
    /// <c>launcher.ini</c> 的布局配置（docs/game-dir-layout-plan.md §4.1）。
    /// 只由客户端读取：Launcher 不解析本文件，避免双解析不一致。
    /// </summary>
    public sealed class LauncherLayoutConfig
    {
        public const string LAYOUT_SECTION = "Layout";
        public const string UPDATER_SECTION = "Updater";

        /// <summary>游戏内容目录（相对安装根或绝对路径）；空 = 未配置。</summary>
        public string GameDir { get; init; } = string.Empty;

        /// <summary>自动探测用的游戏可执行文件名；空 = 读 ClientDefinitions.ini。</summary>
        public string GameExecutable { get; init; } = string.Empty;

        /// <summary>追加的「安装根归属」前缀（更新器使用，§6.2）。</summary>
        public IReadOnlyList<string> InstallPrefixes { get; init; } = Array.Empty<string>();

        internal static LauncherLayoutConfig Read(string path)
        {
            if (!File.Exists(path))
                return new LauncherLayoutConfig();

            try
            {
                var ini = new IniFile(path);
                return new LauncherLayoutConfig
                {
                    GameDir = ini.GetStringValue(LAYOUT_SECTION, "GameDir", string.Empty).Trim(),
                    GameExecutable = ini.GetStringValue(LAYOUT_SECTION, "GameExecutable", string.Empty).Trim(),
                    InstallPrefixes = ini.GetStringValue(UPDATER_SECTION, "InstallPrefixes", string.Empty)
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToArray(),
                };
            }
            catch (Exception ex)
            {
                Logger.Log($"读取 {path} 失败，按未配置处理：{ex.Message}");
                return new LauncherLayoutConfig();
            }
        }
    }
}
