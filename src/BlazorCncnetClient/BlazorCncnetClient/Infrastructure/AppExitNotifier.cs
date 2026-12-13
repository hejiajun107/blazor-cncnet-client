using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using CnCNetClient.Integration.Lifecycle;

namespace BlazorCncnetClient.Infrastructure;

/// <summary>
/// InfiniFrame 宿主实现 <see cref="IAppExitNotifier"/>。
/// 替代原 XNA 客户端的 <c>windowManager.GameClosing</c> 事件。
/// 宿主在窗口关闭、应用退出前调用 <see cref="NotifyExiting"/>，
/// 订阅方（如 CnCNetUserData）在此持久化状态。
/// </summary>
public sealed class AppExitNotifier : IAppExitNotifier
{
    public event EventHandler? ApplicationExiting;

    private int notified;
    private int windowClosed;

    internal void OnWindowClosed()
    {
        if (Interlocked.Exchange(ref windowClosed, 1) != 0) return;
        // Run() 在消息循环结束后可能一直等待宿主释放。仅在确认关窗后计时。
        _ = EnforceShutdownDeadlineAsync();
        NotifyExiting();
        Log.Information("客户端窗口已关闭，退出通知已发送");
    }

    private static async Task EnforceShutdownDeadlineAsync()
    {
        var start = Stopwatch.GetTimestamp();
        await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        try
        {
            Log.Warning("窗口关闭后客户端仍未退出，已等待 {ElapsedMs} 毫秒，清理或保存可能未完成，强制退出（退出码 1）",
                Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        finally
        {
            Environment.Exit(1);
        }
    }

    public void NotifyExiting()
    {
        if (Interlocked.Exchange(ref notified, 1) != 0 || ApplicationExiting is not { } handlers)
            return;

        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try { handler(this, EventArgs.Empty); }
            catch (Exception ex) { Log.Warning(ex, "客户端退出回调失败，继续清理"); }
        }
    }
}
