using System;
using System.Threading;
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
    private static Timer? shutdownDeadline;

    internal void OnWindowClosed()
    {
        // Run() 在原生消息循环结束后同步等待异步释放，可能永远不返回。
        // 定时器随进程退出，由静态字段保持引用。只限制本客户端的退出清理时间。
        shutdownDeadline ??= new Timer(_ =>
        {
            try { Log.Warning("窗口已关闭，宿主清理超过 5 秒，结束客户端"); }
            finally { Environment.Exit(0); }
        }, null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
        NotifyExiting();
        Log.Information("客户端窗口已关闭，退出通知已发送");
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
