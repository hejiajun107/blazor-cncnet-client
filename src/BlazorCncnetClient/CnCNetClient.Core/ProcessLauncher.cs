using System;
using System.Diagnostics;
using CnCNetClient.Tools;

namespace CnCNetClient.Core
{
    public static class ProcessLauncher
    {
        /// <summary>
        /// 用系统 shell 启动外部程序/URL。失败时记日志，不抛出异常，避免打断调用方流程（上游 #1101 同步）。
        /// 保留原 void 签名，避免破坏已编译插件对 CnCNetClient.Core 的二进制依赖。
        /// </summary>
        public static void StartShellProcess(string commandLine, string arguments = null)
        {
            TryStartShellProcess(commandLine, arguments);
        }

        /// <summary>
        /// 同 <see cref="StartShellProcess"/>，但通过返回值告知是否启动成功，供需要提示用户的调用方使用。
        /// </summary>
        public static bool TryStartShellProcess(string commandLine, string arguments = null)
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo
                {
                    FileName = commandLine,
                    Arguments = arguments,
                    UseShellExecute = true
                });

                return true;
            }
            catch (Exception ex)
            {
                if (string.IsNullOrEmpty(arguments))
                    Logger.Log($"Failed to start process '{commandLine}': {ex.Message}");
                else
                    Logger.Log($"Failed to start process '{commandLine} {arguments}': {ex.Message}");

                return false;
            }
        }
    }
}
