using CnCNetClient.Contracts;
using CnCNetClient.Core;

namespace BlazorCncnetClient.Infrastructure.Contracts;

/// <summary>
/// <see cref="IClientConfiguration"/> 的默认实现：只读转发到 <see cref="ClientConfiguration.Instance"/>。
/// </summary>
/// <remarks>
/// 配置在环境检测阶段初始化；首次解析本适配器之前必须已完成
/// <c>ClientConfiguration.Instance</c> 的可用性检查（与现有消费者一致）。
/// </remarks>
public sealed class ClientConfigurationAdapter : IClientConfiguration
{
    private static ClientConfiguration Config => ClientConfiguration.Instance;

    public string LocalGame => Config.LocalGame;

    public string SettingsIniName => Config.SettingsIniName;

    public string WindowTitle => Config.WindowTitle;

    public string LongGameName => Config.LongGameName;

    public bool ModMode => Config.ModMode;

    public bool ReplaySupport => Config.ReplaySupport;

    public string UnixGameExecutableName => Config.UnixGameExecutableName;

    public string GameLauncherExecutableName => Config.GameLauncherExecutableName;

    public string ExtraExeCommandLineParameters => Config.ExtraExeCommandLineParameters;

    public string MapFileExtension => Config.MapFileExtension;

    public string[] RequiredFiles => Config.RequiredFiles;

    public string[] ForbiddenFiles => Config.ForbiddenFiles;

    public string GetGameExecutableName() => Config.GetGameExecutableName();
}
