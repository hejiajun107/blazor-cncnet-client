namespace CnCNetClient.Contracts;

/// <summary>
/// 一次游戏启动的参数快照。启动前钩子可修改字段；宿主随后按此启动进程。
/// </summary>
public sealed class GameLaunchOptions
{
    /// <summary>要启动的可执行文件名（相对 <see cref="WorkingDirectory"/>；可为外层启动器）。</summary>
    public string GameExecutableName { get; set; } = string.Empty;

    /// <summary>外层启动器场景下追加的游戏真实可执行名（已带引号与尾空格；无外层启动器时为空）。</summary>
    public string AdditionalExecutableName { get; set; } = string.Empty;

    /// <summary>追加的命令行参数（来自 ClientDefinitions [Settings] ExtraCommandLineParams 或钩子修改）。</summary>
    public string ExtraCommandLineParameters { get; set; } = string.Empty;

    /// <summary>仅传给此次启动进程的额外环境变量，可覆盖同名继承值。</summary>
    public Dictionary<string, string> EnvironmentVariables { get; } = new();

    /// <summary>游戏进程工作目录。</summary>
    public string WorkingDirectory { get; set; } = string.Empty;

    /// <summary>是否允许使用 qres.dat 调整分辨率。</summary>
    public bool UseQres { get; set; }

    /// <summary>是否把游戏进程绑定到单核。</summary>
    public bool SingleCoreAffinity { get; set; }
}

/// <summary>
/// 游戏进程启动门面。宿主默认实现转发到既有 <c>GameProcessLogic</c>，行为与改造前一致；
/// 插件可注册自己的实现整体替换，或注册 <see cref="GameLauncherBase"/> 只做启动前/后增强。
/// </summary>
public interface IGameLauncher
{
    /// <summary>游戏进程启动成功。</summary>
    event Action? GameProcessStarted;

    /// <summary>即将启动游戏进程（spawn 文件已写入）。</summary>
    event Action? GameProcessStarting;

    /// <summary>游戏进程已退出。</summary>
    event Action? GameProcessExited;

    /// <summary>启动失败（参数：标题、消息）。</summary>
    event Action<string, string>? GameProcessLaunchFailed;

    /// <summary>是否使用 qres.dat（渲染器选择时由 DirectDrawWrapperManager 设置）。</summary>
    bool UseQres { get; set; }

    /// <summary>是否绑定单核（渲染器选择时由 DirectDrawWrapperManager 设置）。</summary>
    bool SingleCoreAffinity { get; set; }

    /// <summary>启动游戏进程。</summary>
    void StartGameProcess();
}

/// <summary>
/// 启动钩子基类：插件在 RegisterServices 中注册派生实例即可在默认启动流程前后介入，
/// 无需替换 <see cref="IGameLauncher"/> 整体实现。钩子异常由宿主记录并继续启动。
/// </summary>
public abstract class GameLauncherBase
{
    /// <summary>启动前调用：可修改 <paramref name="options"/>（可执行文件、参数、工作目录等）。</summary>
    public virtual void OnBeforeStart(GameLaunchOptions options)
    {
    }

    /// <summary>启动调用返回后（成功或失败）调用。</summary>
    public virtual void OnAfterStart(GameLaunchOptions options)
    {
    }
}
