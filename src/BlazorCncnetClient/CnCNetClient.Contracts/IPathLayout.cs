namespace CnCNetClient.Contracts;

/// <summary>
/// 客户端目录布局（只读）：安装根、资源根、游戏内容根与插件/用户数据目录。
/// </summary>
/// <remarks>
/// 三根模型见 docs/game-dir-layout-plan.md §3。实现由宿主提供，值在启动时确定后不再变化；
/// 插件不得依赖可写行为。<see cref="CnCNetClient.Core.ProgramConstants"/> 静态字段仍保留（兼容 shim）。
/// </remarks>
public interface IPathLayout
{
    /// <summary>安装根：Launcher.exe / ClientApp / Resources / launcher.ini 所在目录。</summary>
    string InstallPath { get; }

    /// <summary>客户端资源根：固定为 <c>InstallPath\Resources</c>。</summary>
    string ResourcesPath { get; }

    /// <summary>游戏内容根：显式配置 &gt; 自动探测 &gt; 回退安装根。</summary>
    string GamePath { get; }

    /// <summary>客户端用户数据目录（好友/忽略/最近玩家、自定义地图缓存等）。</summary>
    string ClientUserFilesPath { get; }

    /// <summary>插件目录（安装根下，不跟随游戏内容目录）。</summary>
    string PluginsPath { get; }
}
