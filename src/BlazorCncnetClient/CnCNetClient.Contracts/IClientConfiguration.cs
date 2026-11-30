namespace CnCNetClient.Contracts;

/// <summary>
/// 客户端静态配置（Resources\ClientDefinitions.ini）的只读稳定面。
/// </summary>
/// <remarks>
/// 完整配置仍由 <c>ClientConfiguration.Instance</c> 提供（兼容 shim）；
/// 本接口只覆盖插件与宿主服务最常读的字段。
/// </remarks>
public interface IClientConfiguration
{
    /// <summary>当前客户端所属游戏内部名（ClientDefinitions [Settings] LocalGame，如 DTA）。</summary>
    string LocalGame { get; }

    /// <summary>游戏设置 INI 文件名（[Settings] SettingsFile，如 RA2MD.ini）。</summary>
    string SettingsIniName { get; }

    /// <summary>窗口标题（未配置时为空）。</summary>
    string WindowTitle { get; }

    /// <summary>展示用长游戏名。</summary>
    string LongGameName { get; }

    /// <summary>是否 MOD 模式（版本号显示 N/A 等）。</summary>
    bool ModMode { get; }

    /// <summary>是否支持录像。</summary>
    bool ReplaySupport { get; }

    /// <summary>非 Windows 平台的游戏启动脚本名。</summary>
    string UnixGameExecutableName { get; }

    /// <summary>可选的外层启动器可执行名（为空表示直接启动游戏）。</summary>
    string GameLauncherExecutableName { get; }

    /// <summary>追加到游戏命令行的参数。</summary>
    string ExtraExeCommandLineParameters { get; }

    /// <summary>地图文件扩展名（不含点）。</summary>
    string MapFileExtension { get; }

    /// <summary>必需文件列表（相对安装根）。</summary>
    string[] RequiredFiles { get; }

    /// <summary>禁止文件列表（相对安装根）。</summary>
    string[] ForbiddenFiles { get; }

    /// <summary>解析当前平台应启动的游戏可执行文件名。</summary>
    string GetGameExecutableName();
}
