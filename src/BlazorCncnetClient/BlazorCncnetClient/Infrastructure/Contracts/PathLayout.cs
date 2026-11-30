using CnCNetClient.Contracts;
using CnCNetClient.Core;

namespace BlazorCncnetClient.Infrastructure.Contracts;

/// <summary>
/// <see cref="IPathLayout"/> 的默认实现：只读转发到既有的 <see cref="ProgramConstants"/> 静态字段。
/// </summary>
/// <remarks>
/// 静态字段保持原样（兼容 shim），接口本身不提供写入能力，避免插件改变宿主路径。
/// </remarks>
public sealed class PathLayout : IPathLayout
{
    public string InstallPath => ProgramConstants.InstallPath;

    public string ResourcesPath => ProgramConstants.ResourcesPath;

    public string GamePath => ProgramConstants.GamePath;

    public string ClientUserFilesPath => ProgramConstants.ClientUserFilesPath;

    public string PluginsPath => ProgramConstants.PluginsPath;
}
