using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using CnCNetClient.Integration.Lifecycle;
using Serilog;

namespace BlazorCncnetClient.Infrastructure;

/// <summary>
/// InfiniFrame 宿主实现 <see cref="IAppExitNotifier"/>。
/// 替代原 XNA 客户端的 <c>windowManager.GameClosing</c> 事件。
/// 宿主在窗口关闭时立即调用 <see cref="OnWindowClosed"/>，确保断开连接与状态持久化
/// 不依赖 <c>app.Run()</c> 返回（消息循环可能长期不返回，导致进程滞留）。
/// </summary>
public sealed class AppExitNotifier : IAppExitNotifier
{
    public event EventHandler? ApplicationExiting;

    private int notified;
    private int windowClosed;

    /// <summary>
    /// 原生窗口确认关闭时调用：先启动退出兜底计时，再通知订阅方清理。
    /// 只执行一次（隐藏窗口或取消关闭不会走到这里）。
    /// </summary>
    internal void OnWindowClosed()
    {
        if (Interlocked.Exchange(ref windowClosed, 1) != 0)
            return;

        // Run() 在消息循环结束后可能一直不返回，只有确认关窗才计时
        _ = EnforceShutdownDeadlineAsync();
        NotifyExiting();
        Log.Information("客户端窗口已关闭，退出通知已发送");
    }

    private static async Task EnforceShutdownDeadlineAsync()
    {
        long start = Stopwatch.GetTimestamp();
        await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        Log.Warning("窗口关闭后客户端仍未退出，已等待 {ElapsedMs} 毫秒，清理或保存可能未完成，强制退出（退出码 1）",
            Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        Environment.Exit(1);
    }

    /// <summary>
    /// 通知订阅方应用即将退出。由宿主在窗口关闭时调用；<c>app.Run()</c> 返回后的兜底调用不会重复通知。
    /// </summary>
    public void NotifyExiting()
    {
        if (Interlocked.Exchange(ref notified, 1) != 0 || ApplicationExiting is not { } handlers)
            return;

        // 单个订阅方异常不能中断其余清理
        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "客户端退出回调失败，继续清理");
            }
        }
    }
}
