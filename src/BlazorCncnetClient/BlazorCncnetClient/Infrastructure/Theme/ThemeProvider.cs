using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using BlazorCncnetClient.Infrastructure.Plugins;

using CnCNetClient.Core;
using CnCNetClient.Tools;

using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace BlazorCncnetClient.Infrastructure.Theme;

/// <summary>
/// 主题提供者默认实现（M4.1：持久化迁移至 settings INI，spec §6.10 方案 A；F1 外部主题目录）。
/// 内置主题：
///   · menu    — 青色 HUD（主菜单，app.css :root 默认）
///   · inner   — 蓝色 HUD（内页，:root[data-theme="inner"]）
///   · ra      — 战场指挥 · 废土工业终端（随包 css/themes/command.css，按外部主题链路注入）
///   · console — 控制台终端（随包 css/themes/console.css，按外部主题链路注入）
///   · cyberpunk — 赛博朋克（随包 css/themes/cyberpunk.css，按外部主题链路注入）
///   · orange  — 活力橙（随包 css/themes/orange.css，按外部主题链路注入）
/// 外部主题（F1，MOD 可定制）：ClientDefinitions.ini [Themes] 节声明 key=游戏根目录相对主题目录；
/// 目录约定含 theme.css（覆盖 design tokens 整体换肤，url() 相对资源经 GameContentServer 伺服）
/// 与可选 theme.ini（[Theme] Name/Hint 中文名）。
/// 持久化：settings INI <c>[MultiPlayer] Theme</c>（原版语义，跨客户端一致）为权威来源；
/// 启动时在挂载界面前读取 INI，并等待主题样式表加载。
/// </summary>
public sealed class ThemeProvider : IThemeProvider
{
    /// <summary>原版主题配置文件（各主题目录内各一份，[General] MainMenuTheme 指定主菜单音乐）。</summary>
    private const string THEME_INI_NAME = "DTACnCNetClient.ini";
    private const string RESOURCES_DIRECTORY = "Resources";
    private const string DEFAULT_THEME_DIRECTORY = "Resources/ThemeDefault";

    /// <summary>内置「战场指挥」主题的随包 CSS（相对 index.html；版本号用于 WebView 缓存失效）。</summary>
    private const string COMMAND_THEME_CSS = "css/themes/command.css?v=20261205a";

    /// <summary>内置「控制台」主题的随包 CSS（相对 index.html；版本号用于 WebView 缓存失效）。</summary>
    private const string CONSOLE_THEME_CSS = "css/themes/console.css?v=20261209b";

    /// <summary>内置「赛博朋克」主题的随包 CSS（相对 index.html；版本号用于 WebView 缓存失效）。</summary>
    private const string CYBERPUNK_THEME_CSS = "css/themes/cyberpunk.css?v=20261209a";

    /// <summary>内置「活力橙」主题的随包 CSS（相对 index.html；版本号用于 WebView 缓存失效）。</summary>
    private const string ORANGE_THEME_CSS = "css/themes/orange.css?v=20261209b";

    /// <summary>浏览器可直接播放的音频扩展名（原版 .wma 不被 Chromium 支持，故按此顺序探测同名文件）。</summary>
    private static readonly string[] WEB_AUDIO_EXTENSIONS = [".mp3", ".ogg", ".wav"];

    // 内置主题定义只存默认文案（英文），实际显示名按当前语言在 Localize 里动态查翻译表，
    // 不在静态字段里固化译文（否则切换语言后下拉不会刷新）。
    private static readonly ThemeInfo Menu = new("menu", "Cyan HUD", "Monochrome teal HUD");
    private static readonly ThemeInfo Inner = new("inner", "Blue HUD", "Blue command deck");
    private static readonly ThemeInfo Ra = new("ra", "Battlefield Command", "Wasteland · industrial terminal");
    private static readonly ThemeInfo Console = new("console", "Console Terminal", string.Empty);
    private static readonly ThemeInfo Cyberpunk = new("cyberpunk", "Cyberpunk", string.Empty);
    private static readonly ThemeInfo Orange = new("orange", "Vibrant Orange", string.Empty);

    private readonly IJSRuntime _js;
    private readonly ILogger<ThemeProvider> _logger;
    private readonly UiDefinitionService _uiDefs;
    private readonly GameContentServer _content;
    private readonly PluginCatalog _plugins;
    private readonly List<ThemeInfo> _themes = [Menu, Inner, Ra, Console, Cyberpunk, Orange];
    /// <summary>主题键 → 样式表 URL 列表（插件主题可多份，按顺序注入，后者覆盖前者）。</summary>
    private readonly Dictionary<string, string[]> _externalCss = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>主题键 → 写到 html[data-theme] 的值（仅插件主题与内置 link 主题需要）。</summary>
    private readonly Dictionary<string, string> _dataThemes = new(StringComparer.OrdinalIgnoreCase);
    private ThemeInfo _current = Menu;
    private bool _initialized;
    private bool _externalLoaded;

    public ThemeProvider(
        IJSRuntime js,
        ILogger<ThemeProvider> logger,
        UiDefinitionService uiDefs,
        GameContentServer contentServer,
        PluginCatalog plugins)
    {
        _js = js;
        _logger = logger;
        _uiDefs = uiDefs;
        _content = contentServer;
        _plugins = plugins;
    }

    public ThemeInfo Current => Localize(_current);

    public IReadOnlyList<ThemeInfo> Themes => _themes.Select(Localize).ToArray();

    public event Action<ThemeInfo>? ThemeChanged;

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        try
        {
            // 主菜单音乐：先解析内置主题（原版默认主题资源），再随外部主题目录逐个解析
            ResolveBuiltInMenuMusic();

            // F1：加载外部主题目录（[Themes] 节）并把 CSS 地址表交给前端注入
            LoadExternalThemes();
            // 插件提供的主题（plugin.ini [Theme.*] / IPluginUiRegistrar.AddTheme）
            LoadPluginThemes();
            // 内置「战场指挥」（ra）与「控制台」（console）：与外部主题共用 <link> 注入链路，
            // 但资源随宿主打包，始终可用
            _externalCss[Ra.Key] = [COMMAND_THEME_CSS];
            _externalCss[Console.Key] = [CONSOLE_THEME_CSS];
            _externalCss[Cyberpunk.Key] = [CYBERPUNK_THEME_CSS];
            _externalCss[Orange.Key] = [ORANGE_THEME_CSS];
            // 内置 link 主题保留 data-theme（插件可按 :root[data-theme=…] 覆盖变量）
            _dataThemes[Ra.Key] = Ra.Key;
            _dataThemes[Console.Key] = Console.Key;
            _dataThemes[Cyberpunk.Key] = Cyberpunk.Key;
            _dataThemes[Orange.Key] = Orange.Key;
            // [UI] HiddenThemes：MOD 可隐藏内置主题（menu/inner/ra）或外部主题
            ApplyHiddenThemes();
            // 权威来源：settings INI [MultiPlayer] Theme（spec §6.10 方案 A）；
            // 未持久化时回退 ClientDefinitions.ini [UI] DefaultTheme（F3，MOD 可定制默认主题）；
            var persisted = UserINISettings.Instance.ClientTheme.Value;
            if (string.IsNullOrEmpty(persisted))
                persisted = _uiDefs.DefaultTheme;
            var theme = Resolve(persisted);
            if (!await _js.InvokeAsync<bool>("cncnet.initializeTheme", theme.Key, _externalCss, _dataThemes))
            {
                _logger.LogWarning("启动主题样式加载失败：{Key}，回退默认主题", theme.Key);
                theme = _themes.FirstOrDefault(t => t.Key == Menu.Key) ?? Menu;
                await _js.InvokeVoidAsync("cncnet.applyTheme", theme.Key, false);
            }
            _current = theme;
            _logger.LogInformation("主题初始化：{Key}", theme.Key);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "主题初始化失败，回退默认主题");
        }
    }

    public async Task ApplyAsync(string key)
    {
        var theme = Resolve(key);
        if (theme.Key == _current.Key)
        {
            return;
        }

        _current = theme;
        try
        {
            await _js.InvokeVoidAsync("cncnet.applyTheme", theme.Key);
            // 持久化至 settings INI（原版语义，跨客户端一致；localStorage 由 applyTheme 同步作缓存）
            var ini = UserINISettings.Instance;
            if (ini.ClientTheme.Value != theme.Key)
            {
                ini.ClientTheme.Value = theme.Key;
                ini.SaveSettings();
            }
            ThemeChanged?.Invoke(Localize(theme));
            _logger.LogInformation("主题已切换：{Key} - {Name}", theme.Key, Localize(theme).Name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "主题切换失败：{Key}", theme.Key);
        }
    }

    private ThemeInfo Resolve(string? key) =>
        _themes.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase))
        ?? (_themes.Count > 0 ? _themes[0] : Menu);

    /// <summary>
    /// 主题名/副标题按当前语言动态解析：翻译表键为
    /// <c>Client:UI:Theme.&lt;Key&gt;Name</c> 与 <c>Client:UI:Theme.&lt;Key&gt;Hint</c>
    /// （Key 首字母大写，如 menu → Theme.MenuName、console → Theme.ConsoleName）。
    /// 查不到译文时回退主题定义/theme.ini/插件提供的原始文案。
    /// 外部主题与插件主题同样支持按自身 key 在翻译表中覆盖显示名。
    /// </summary>
    private static ThemeInfo Localize(ThemeInfo raw)
    {
        string suffix = string.IsNullOrEmpty(raw.Key)
            ? string.Empty
            : char.ToUpperInvariant(raw.Key[0]) + raw.Key[1..];
        return raw with
        {
            Name = UiText.T($"Theme.{suffix}Name", raw.Name),
            Hint = UiText.T($"Theme.{suffix}Hint", raw.Hint),
        };
    }

    /// <summary>
    /// 按 ClientDefinitions.ini <c>[UI] HiddenThemes</c> 过滤主题列表（内置与外部都可隐藏）。
    /// 若配置把主题全部隐藏，回退保留内置 menu，避免主题下拉为空。
    /// </summary>
    private void ApplyHiddenThemes()
    {
        var hidden = _uiDefs.HiddenThemes;
        if (hidden.Count == 0)
            return;

        int removed = _themes.RemoveAll(t => hidden.Contains(t.Key));
        if (removed > 0)
            _logger.LogInformation("按 [UI] HiddenThemes 隐藏主题：{Keys}", string.Join(",", hidden));

        if (_themes.Count == 0)
        {
            _themes.Add(Menu);
            _logger.LogWarning("[UI] HiddenThemes 隐藏了全部主题，已回退显示内置 menu。");
        }
    }

    /// <summary>
    /// 加载外部主题（F1）：ClientDefinitions.ini [Themes] 节 key=主题目录。
    /// 主题目录约定含 theme.css 与可选 theme.ini（[Theme] Name/Hint）。
    /// 与内置主题重名的 key 忽略（保留内置）。服务器未就绪/环境未就绪时跳过（下次初始化再试）。
    /// </summary>
    private void LoadExternalThemes()
    {
        if (_externalLoaded || !_content.IsRunning || _uiDefs.RootPath is null)
            return;

        _externalLoaded = true;

        var defs = _uiDefs.Definitions;
        if (defs is null)
            return;

        foreach ((string name, string dir) in GetThemeEntries())
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;
            if (_themes.Any(t => string.Equals(t.Key, name, StringComparison.OrdinalIgnoreCase)))
                continue; // 与内置主题重名：忽略

            // 原版约定：[Themes] 的值相对 Resources 目录（"Theme directory in Resources directory"）
            string relativeDir = RESOURCES_DIRECTORY + "/" + dir;
            string displayName = name;
            string hint = dir;
            string metaPath = SafePath.CombineFilePath(_uiDefs.RootPath, relativeDir, "theme.ini");
            if (File.Exists(metaPath))
            {
                var meta = new IniFile(metaPath);
                displayName = meta.GetStringValue("Theme", "Name", name).Trim();
                hint = meta.GetStringValue("Theme", "Hint", dir).Trim();
            }

            _themes.Add(new ThemeInfo(name, displayName, hint, ResolveMenuMusicUrl(relativeDir)));
            _externalCss[name] = [_content.MapUrl(SafePath.CombineFilePath(relativeDir, "theme.css"))];
            _logger.LogInformation("外部主题已加载：{Key} → {Dir}", name, relativeDir);
        }
    }

    /// <summary>
    /// 合并插件提供的主题（plugin.ini <c>[Theme.*]</c> 或 <c>IPluginUiRegistrar.AddTheme</c>）。
    /// <para>与内置/外部主题重名时跳过并告警（避免插件顶掉宿主主题）；MUSIC 沿用内置解析结果，
    /// 插件暂不支持自带主菜单音乐。样式文件按声明顺序映射为内容 URL，注入顺序即覆盖顺序。</para>
    /// </summary>
    private void LoadPluginThemes()
    {
        if (!_plugins.Enabled.Any())
            return;

        if (!_content.IsRunning)
        {
            _logger.LogWarning("插件主题未加载：内容伺服不可用");
            return;
        }

        string? music = _themes.FirstOrDefault(t => t.Key == Menu.Key)?.MusicUrl;

        foreach (var plugin in _plugins.Enabled)
        {
            foreach (var theme in plugin.Themes)
            {
                if (_themes.Any(t => string.Equals(t.Key, theme.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    _logger.LogWarning("插件 {Id} 的主题 {Key} 与已有主题重名，已跳过", plugin.Id, theme.Key);
                    continue;
                }

                var urls = new List<string>();
                foreach (string style in theme.Styles)
                {
                    string relative = SafePath.CombineFilePath(plugin.RelativeDirectory, style);
                    urls.Add(_content.MapUrl(relative));
                }

                _themes.Add(new ThemeInfo(theme.Key, theme.Name, theme.Hint ?? string.Empty, music, theme.DataTheme));
                if (urls.Count > 0)
                    _externalCss[theme.Key] = [.. urls];
                if (!string.IsNullOrEmpty(theme.DataTheme))
                    _dataThemes[theme.Key] = theme.DataTheme;

                _logger.LogInformation("插件主题已加载：{Id} / {Key}（{Name}）样式={Count} data-theme={Attr}",
                    plugin.Id, theme.Key, theme.Name, urls.Count, theme.DataTheme ?? "-");
            }
        }
    }

    /// <summary>
    /// 内置主题（menu/inner/ra）没有独立目录，统一取原版默认主题资源里的主菜单音乐。
    /// </summary>
    private void ResolveBuiltInMenuMusic()
    {
        string? url = ResolveMenuMusicUrl(null);
        for (int i = 0; i < _themes.Count; i++)
        {
            if (_themes[i].MusicUrl is null)
                _themes[i] = _themes[i] with { MusicUrl = url };
        }

        if (url is not null)
            _logger.LogInformation("内置主题主菜单音乐：{Url}", url);
    }

    /// <summary>
    /// 解析主菜单音乐（原版 [General] MainMenuTheme 语义）。
    /// 搜索顺序：传入的主题目录 → Resources/ThemeDefault（原版默认主题）→ ClientDefinitions.ini [Themes]
    /// 声明的各主题目录 → Resources 根，取第一个既有 DTACnCNetClient.ini 且 MainMenuTheme 能落到实际音频文件的配置。
    /// 值可含多首（逗号分隔，原版随机取一首），路径相对配置文件所在目录。
    /// </summary>
    private string? ResolveMenuMusicUrl(string? themeDir)
    {
        string? root = _uiDefs.RootPath;
        if (string.IsNullOrEmpty(root) || !_content.IsRunning)
            return null;

        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(themeDir))
            dirs.Add(themeDir.Trim('/', '\\'));
        dirs.Add(DEFAULT_THEME_DIRECTORY);
        // 对齐上游：主菜单音乐取自主题目录的 DTACnCNetClient.ini。内置主题没有独立目录，
        // 而部分资源包（如按 DTA 布局制作的包）不带 Resources/ThemeDefault（原版默认主题目录名是
        // Defaults Theme），因此再按 [Themes] 声明的主题目录顺序回退，最后才是 Resources 根。
        dirs.AddRange(GetThemeEntries().Select(e => RESOURCES_DIRECTORY + "/" + e.Directory));
        dirs.Add(RESOURCES_DIRECTORY);

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in dirs)
        {
            string normalized = dir.Trim('/', '\\').Replace('\\', '/');
            if (normalized.Length == 0 || !visited.Add(normalized))
                continue;
            string iniPath = SafePath.CombineFilePath(root, normalized, THEME_INI_NAME);
            if (!File.Exists(iniPath))
                continue;

            string raw = new IniFile(iniPath).GetStringValue("General", "MainMenuTheme", string.Empty).Trim();
            // 对齐上游：键缺失/为空时回退 "mainmenu"（ClientConfiguration.GetMainMenuMusicName 的默认值）
            if (raw.Length == 0)
                raw = "mainmenu";

            var found = new List<string>();
            string? wmaOnly = null;
            foreach (string name in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string? relative = ResolveAudioFile(root, normalized, name, out string? wmaHint);
                if (relative is not null)
                    found.Add(relative);
                else if (wmaHint is not null)
                    wmaOnly ??= wmaHint;
            }

            if (found.Count > 0)
            {
                // 原版 [General] MainMenuTheme 支持逗号分隔多首并随机取一首，此处保持一致
                string chosen = found[Random.Shared.Next(found.Count)];
                _logger.LogInformation("主菜单音乐已解析：{Dir} / {Path}", normalized, chosen);
                return _content.MapUrl(chosen);
            }

            if (wmaOnly is not null)
            {
                // 原版默认资源就是 .wma，但 Chromium/WebView2 不带 WMA 解码器，无法播放
                _logger.LogWarning("主菜单音乐只有 WMA，WebView2 无法解码：{Path}；请转换为同名 .mp3 或 .ogg", wmaOnly);
            }
            else
            {
                _logger.LogInformation("主菜单音乐未找到音频文件：{Ini} 的 MainMenuTheme={Raw}", iniPath, raw);
            }
        }

        return null;
    }

    /// <summary>
    /// ClientDefinitions.ini [Themes] 的条目（显示名, 主题目录），按声明顺序。
    /// 原版值格式为 <c>&lt;显示名&gt;,&lt;相对 Resources 的目录&gt;</c>，例如
    /// <c>0=Default,ThemeDefault/</c> 指向 <c>Resources\ThemeDefault</c>。
    /// </summary>
    private IReadOnlyList<(string Name, string Directory)> GetThemeEntries()
    {
        var defs = _uiDefs.Definitions;
        if (defs is null)
            return [];

        const string section = "Themes";
        var entries = new List<(string Name, string Directory)>();
        foreach (string key in defs.GetSectionKeys(section))
        {
            string raw = defs.GetStringValue(section, key, string.Empty).Trim();
            if (raw.Length == 0)
                continue;

            string[] parts = raw.Split(',', 2, StringSplitOptions.TrimEntries);
            string name = parts.Length > 1 && parts[0].Length > 0 ? parts[0] : key;
            string dir = (parts.Length > 1 ? parts[1] : parts[0]).Trim().Trim('/', '\\');
            if (dir.Length == 0)
                continue;

            entries.Add((name, dir));
        }

        return entries;
    }

    /// <summary>
    /// 把 MainMenuTheme 的值解析成游戏根相对的文件路径。
    /// 原版用 .ogg/.wma，浏览器只认 mp3/ogg/wav，故忽略值里的扩展名，
    /// 按 .mp3 → .ogg → .wav 顺序探测同名文件；都没有时把 .wma 路径通过 <paramref name="wmaHint"/>
    /// 返回，供调用方给出「WMA 无法解码」的明确提示。
    /// 搜索目录：配置文件所在目录 → Resources → 游戏根（原版主题 ini 的值常相对 Resources 根，
    /// 例如 <c>Resources/MainMenuTheme.wma</c>）；值本身自带目录时直接按游戏根相对路径解析。
    /// </summary>
    private static string? ResolveAudioFile(string root, string configDir, string value, out string? wmaHint)
    {
        wmaHint = null;

        string relative = value.Trim().Trim('/', '\\').Replace('\\', '/');
        if (relative.Length == 0)
            return null;

        bool explicitDirectory = relative.Contains('/');
        string withoutExtension = Path.HasExtension(relative)
            ? relative[..relative.LastIndexOf('.')]
            : relative;

        string[] dirs = explicitDirectory
            // 对齐上游：含目录的值以 Resources 为基准（如 Default Theme\MainMenuTheme）；
            // 同时保留相对游戏根的形式，兼容把主题资源直接放在安装根的资源包。
            ? [RESOURCES_DIRECTORY, string.Empty]
            : [configDir, RESOURCES_DIRECTORY, string.Empty];

        foreach (string dir in dirs)
        {
            string prefix = dir.Length == 0 ? string.Empty : dir.Replace('\\', '/').TrimEnd('/') + "/";

            foreach (string extension in WEB_AUDIO_EXTENSIONS)
            {
                string candidate = prefix + withoutExtension + extension;
                if (File.Exists(SafePath.CombineFilePath(root, candidate)))
                    return candidate;
            }

            string wma = prefix + withoutExtension + ".wma";
            if (wmaHint is null && File.Exists(SafePath.CombineFilePath(root, wma)))
                wmaHint = wma;
        }

        return null;
    }
}
