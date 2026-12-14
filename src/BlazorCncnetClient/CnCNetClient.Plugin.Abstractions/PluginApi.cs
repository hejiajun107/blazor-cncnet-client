namespace CnCNetClient.Plugin.Abstractions;

/// <summary>
/// 插件契约版本：宿主升级导致契约不兼容变更时递增本值，并发布新的主版本 nupkg。
/// 宿主加载插件前会比对 <see cref="ICncNetPlugin.ApiVersion"/>，不匹配则禁用该插件。
/// </summary>
/// <remarks>
/// 该校验不只是友好提示，而是「类型身份不分裂」的硬防线：
/// 插件必须使用与宿主**同一份**契约程序集（共享默认 AssemblyLoadContext）。
/// 若允许版本漂移，宿主可能从插件目录加载到"版本更高"的同名程序集，
/// 导致 <c>ICncNetPlugin</c>/<c>IComponent</c> 等类型出现两份、渲染与注入失败。
/// <para>因此校验规则是「插件版本不得高于宿主」（插件 1 + 宿主 2 允许，反之拒绝）：
/// 契约只做增量演进，旧插件在新宿主上恒可用；新插件用到的成员在旧宿主上不存在，
/// 必须在加载阶段就明确拒绝，而不是等到运行时抛 MissingMethodException。</para>
/// </remarks>
public static class PluginApi
{
    /// <summary>当前契约版本（与 nupkg 主版本号对应，如 3.0.0 ↔ 3）。</summary>
    /// <remarks>
    /// 版本 2：新增插件主题贡献（<see cref="PluginTheme"/> / <see cref="IPluginUiRegistrar.AddTheme"/>）。
    /// <para>版本 3：新增在线开局适配器契约（<c>IOnlineGameAdapter</c> / <c>IOnlineRoomSession</c> / <c>IOnlineRoomHost</c>）。</para>
    /// </remarks>
    public const int CurrentVersion = 3;
}

/// <summary>
/// 插件主菜单项（由插件在 <see cref="IPluginUiRegistrar.AddMenuEntry"/> 中声明）。
/// </summary>
/// <param name="Key">唯一键（同插件内不得重复）。</param>
/// <param name="Label">中文主文本。</param>
/// <param name="LabelEn">英文副文本（Orbitron 小字）。</param>
/// <param name="Icon">图标字符（如 ◆）。</param>
/// <param name="Route">点击后跳转的客户端内路由（如 /plugin/my-plugin/home）。</param>
/// <param name="Order">排序权重，默认 100（位于内置项之后、「退出」之前）。</param>
/// <param name="VisibleWhen">可选可见性条件；当前宿主仅支持 null（始终可见）。</param>
public sealed record PluginMenuEntry(
    string Key,
    string Label,
    string LabelEn,
    string Icon,
    string Route,
    int Order = 100,
    string? VisibleWhen = null);

/// <summary>
/// 插件提供的主题：注册后出现在「设置 → 界面主题」下拉中，与内置/外部主题同权。
/// </summary>
/// <remarks>
/// 两种声明方式，等价：
/// <list type="bullet">
/// <item>纯资源插件（推荐）：在 <c>plugin.ini</c> 写 <c>[Theme.&lt;key&gt;]</c> 小节，无需编译。</item>
/// <item>代码插件：在 <see cref="IPluginUiRegistrar.AddTheme"/> 中传入本类型（适合按运行时数据生成主题）。</item>
/// </list>
/// <para><b>作用域约定</b>：宿主只在主题被选中期间注入 <see cref="Styles"/>，
/// 切走即移除对应 &lt;link&gt;，因此样式表可以不加 <c>:root[data-theme=…]</c> 前缀；
/// 若一份样式表同时服务多个主题，请自行用 <see cref="DataTheme"/> 对应的属性做作用域限定。</para>
/// </remarks>
public sealed record PluginTheme
{
    /// <summary>主题唯一键（写进 settings INI 的 <c>[MultiPlayer] Theme</c>；建议带插件前缀防撞名）。</summary>
    public required string Key { get; init; }

    /// <summary>下拉中显示的主题名。</summary>
    public required string Name { get; init; }

    /// <summary>下拉中的副标题（如「深色 · 粉玻璃」）。</summary>
    public string? Hint { get; init; }

    /// <summary>
    /// 主题样式文件（相对插件目录），按声明顺序注入，后者覆盖前者。
    /// 为空表示「仅切换 <see cref="DataTheme"/> 属性」，由插件自己的脚本处理外观。
    /// </summary>
    public IReadOnlyList<string> Styles { get; init; } = [];

    /// <summary>
    /// 宿主写到 <c>&lt;html data-theme="…"&gt;</c> 的值（插件 CSS/脚本据此判断当前主题）。
    /// 为空时使用 <see cref="Key"/>；置空字符串则不设置该属性。
    /// </summary>
    public string? DataTheme { get; init; }
}
