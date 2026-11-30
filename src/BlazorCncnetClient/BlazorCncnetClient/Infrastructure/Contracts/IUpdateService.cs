using CnCNetClient.Updater;

namespace BlazorCncnetClient.Infrastructure;

/// <summary>
/// 自动更新服务契约：版本检查、下载进度、更新镜像与自定义组件。
/// </summary>
/// <remarks>
/// 由 <see cref="UpdateService"/> 实现并以别名注册；UI 注入接口。
/// 插件在 RegisterServices 中注册同接口即可替换更新源/更新流程（解析时取最后一个注册）。
/// </remarks>
public interface IUpdateService
{
    /// <summary>状态变化（版本检查/进度/完成/失败）。</summary>
    event Action? StateChanged;

    /// <summary>更新失败（失败信息）。</summary>
    event Action<string>? UpdateFailed;

    /// <summary>自定义组件进度/状态变化。</summary>
    event Action<CustomComponent>? ComponentChanged;

    bool IsAvailable { get; }
    string CurrentFileName { get; }
    int CurrentFilePercentage { get; }
    int TotalPercentage { get; }
    string LastError { get; }
    VersionState VersionState { get; }
    string GameVersion { get; }
    string ServerGameVersion { get; }
    string UpdaterVersion { get; }
    int UpdateSizeInKb { get; }
    bool ManualUpdateRequired { get; }
    string ManualDownloadURL { get; }
    int MirrorCount { get; }
    IReadOnlyList<CustomComponent> CustomComponents { get; }
    bool IsComponentDownloadInProgress { get; }
    bool IsBusy { get; }

    void EnsureInitialized();
    void CheckForUpdates();
    void StartUpdate();
    void StopUpdate();
    int GetComponentDownloadPercentage(CustomComponent component);
}
