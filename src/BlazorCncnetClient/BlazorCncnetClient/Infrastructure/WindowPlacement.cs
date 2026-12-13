using System;
using System.Threading;

using CnCNetClient.Core;

using InfiniFrame;

using Serilog;

namespace BlazorCncnetClient.Infrastructure;

/// <summary>
/// 窗口位置持久化：运行期定时采样窗口左上角坐标，退出时写回
/// <c>ClientSettings.ini [Video] WindowX/WindowY</c>，下次启动由 <c>Program</c> 还原。
/// 采样而非"退出时读取"是因为窗口销毁后句柄读数失效。
/// </summary>
internal sealed class WindowPlacement : IDisposable
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(2);

    private readonly IInfiniFrameWindow window;
    private readonly Timer timer;
    private readonly object sync = new();

    private int left;
    private int top;
    private bool hasPosition;

    public WindowPlacement(IInfiniFrameWindow window)
    {
        this.window = window;
        // 立即采样一次，之后按固定间隔刷新（Timer 随进程退出，无需显式停止）
        timer = new Timer(_ => Sample(), null, TimeSpan.Zero, SampleInterval);
    }

    private void Sample()
    {
        if (!WindowSizing.TryGetWindowPosition(window.WindowHandle, out int x, out int y))
            return;

        lock (sync)
        {
            left = x;
            top = y;
            hasPosition = true;
        }
    }

    /// <summary>退出前调用：把最后一次有效坐标写回设置（与已保存值相同则不动盘）。</summary>
    public void Persist()
    {
        Sample();

        int x;
        int y;
        lock (sync)
        {
            if (!hasPosition)
                return;

            x = left;
            y = top;
        }

        try
        {
            UserINISettings settings = UserINISettings.Instance;
            if (settings.WindowX.Value == x && settings.WindowY.Value == y)
                return;

            settings.WindowX.Value = x;
            settings.WindowY.Value = y;
            settings.SettingsIni.WriteIniFile();
            Log.Information("窗口位置已保存：{X},{Y}", x, y);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "保存窗口位置失败");
        }
    }

    public void Dispose() => timer.Dispose();
}
