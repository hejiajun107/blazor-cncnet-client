using CnCNetClient.Contracts;
using CnCNetClient.Integration;
using Serilog;

namespace BlazorCncnetClient.Infrastructure;

/// <summary>
/// <see cref="IGameLauncher"/> 的默认实现：薄门面转发到既有静态 <see cref="GameProcessLogic"/>，
/// 并在启动前/后调用插件注册的 <see cref="GameLauncherBase"/> 钩子。
/// </summary>
/// <remarks>
/// 未注册任何钩子时行为与改造前完全一致（事件、QRes、单核绑定均由静态实现承担）。
/// 插件也可注册自己的 <see cref="IGameLauncher"/> 整体替换本实现（后注册者胜）。
/// </remarks>
public sealed class GameLauncher : IGameLauncher
{
    private readonly IReadOnlyList<GameLauncherBase> _hooks;

    public GameLauncher(IEnumerable<GameLauncherBase> hooks)
    {
        _hooks = hooks.ToList();
    }

    public event Action? GameProcessStarted
    {
        add => GameProcessLogic.GameProcessStarted += value;
        remove => GameProcessLogic.GameProcessStarted -= value;
    }

    public event Action? GameProcessStarting
    {
        add => GameProcessLogic.GameProcessStarting += value;
        remove => GameProcessLogic.GameProcessStarting -= value;
    }

    public event Action? GameProcessExited
    {
        add => GameProcessLogic.GameProcessExited += value;
        remove => GameProcessLogic.GameProcessExited -= value;
    }

    public event Action<string, string>? GameProcessLaunchFailed
    {
        add => GameProcessLogic.GameProcessLaunchFailed += value;
        remove => GameProcessLogic.GameProcessLaunchFailed -= value;
    }

    public bool UseQres
    {
        get => GameProcessLogic.UseQres;
        set => GameProcessLogic.UseQres = value;
    }

    public bool SingleCoreAffinity
    {
        get => GameProcessLogic.SingleCoreAffinity;
        set => GameProcessLogic.SingleCoreAffinity = value;
    }

    public void StartGameProcess()
    {
        var options = GameProcessLogic.CreateDefaultOptions();

        foreach (var hook in _hooks)
        {
            try
            {
                hook.OnBeforeStart(options);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "游戏启动前钩子 {Hook} 失败（已忽略）", hook.GetType().FullName);
            }
        }

        try
        {
            GameProcessLogic.StartGameProcess(options);
        }
        finally
        {
            foreach (var hook in _hooks)
            {
                try
                {
                    hook.OnAfterStart(options);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "游戏启动后钩子 {Hook} 失败（已忽略）", hook.GetType().FullName);
                }
            }
        }
    }
}
