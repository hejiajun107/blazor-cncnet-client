namespace CnCNetClient.Contracts;

/// <summary>
/// 客户端用户设置（ClientSettings.ini）的稳定读取/写入面。
/// </summary>
/// <remarks>
/// 仅暴露最常用、语义稳定的设置项；完整强类型设置仍可通过宿主
/// <c>UserINISettings.Instance</c> / <c>SettingsService</c> 访问（兼容 shim）。
/// 写入后需调用 <see cref="Save"/> 落盘。
/// </remarks>
public interface IClientSettings
{
    /// <summary>界面/游戏翻译语言（如 zh-CN、en）。</summary>
    string Translation { get; set; }

    /// <summary>玩家昵称。</summary>
    string PlayerName { get; set; }

    /// <summary>客户端主题名。</summary>
    string ClientTheme { get; set; }

    /// <summary>启动时是否检查更新。</summary>
    bool CheckForUpdates { get; set; }

    /// <summary>游戏是否窗口化运行。</summary>
    bool WindowedMode { get; set; }

    /// <summary>读取 ClientSettings.ini 中插件持久化的自定义键。</summary>
    string GetValue(string section, string key, string fallback) => fallback;

    /// <summary>把当前设置写回 INI。</summary>
    void Save();
}
