// Copyright 2022-2025 CnCNet
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY, without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <http://www.gnu.org/licenses/>.

// 移植说明：本例程移植自 CnCNet/xna-cncnet-client 的 SecondStageUpdater/Program.cs
// （GPLv3，见上方许可头），改为 NativeAOT 单文件原生 exe：
//  - 自身路径改用 Environment.ProcessPath（AOT 下 Assembly.Location 为空）；
//  - 去掉 Rampastring.Tools（SafePath/Logger）与 GitVersion 依赖，等价逻辑内置；
//  - 其余文件移动、跳过规则、版本文件与重启流程与原版保持一致。

namespace SecondStageUpdater;

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>
/// CnCNet 客户端第二阶段更新器。
/// 协议：<c>SecondStageUpdater.exe &lt;调用方 exe 名&gt; "&lt;安装根&gt;"</c>。
/// 流程：等客户端退出（Global 互斥锁）→ 把安装根下 <c>Updater\</c> 暂存目录按相对路径覆盖到安装根
/// → 写 <c>version</c> → 读 <c>Resources\ClientDefinitions.ini</c> 的 LauncherExe → 拉起启动器。
/// </summary>
internal static class Program
{
    private const int MutexTimeoutInSeconds = 30;

    /// <summary>暂存目录名（位于安装根下），客户端第一阶段把待替换文件下载解压到此处。</summary>
    private const string StagingDirectory = "Updater";

    private const string VersionFileName = "version";

    private const string ResourcesDirectory = "Resources";

    private const string ClientDefinitionsIni = "ClientDefinitions.ini";

    /// <summary>更新器自身文件名（不含扩展名），用于跳过别覆盖正在运行的自己。</summary>
    private const string UpdaterName = "SecondStageUpdater";

    /// <summary>必须与客户端（原版 DXMainClient/Program.cs）使用的 Global 互斥锁一致。</summary>
    private static readonly string ClientMutexId =
        FormattableString.Invariant($"Global{Guid.Parse("1CC9F8E7-9F69-4BBC-B045-E734204027A9")}");

    private static ConsoleColor defaultColor;
    private static bool hasHandle;
    private static Mutex clientMutex;

    /// <summary>e.g. args = ["Launcher.exe", "\"C:\\Game\\\""];</summary>
    private static void Main(string[] args)
    {
        defaultColor = Console.ForegroundColor;

        try
        {
            Write("CnCNet Client Second-Stage Updater", true, ConsoleColor.Green);
            Write(string.Empty);

            if (args.Length < 2 || string.IsNullOrEmpty(args[0]) || string.IsNullOrEmpty(args[1]))
            {
                Write("Invalid arguments given!", true, ConsoleColor.Red);
                Write("Usage: <client_executable_name> <base_directory>");
                Write(string.Empty);
                Exit(false);
                return;
            }

            DirectoryInfo baseDirectory = new(Path.GetFullPath(args[1].Replace("\"", string.Empty)));

            if (!baseDirectory.Exists)
            {
                Write("Base directory does not exist!", true, ConsoleColor.Red);
                Write(baseDirectory.FullName);
                Write(string.Empty);
                Exit(false);
                return;
            }

            string clientExecutable = args[0];
            DirectoryInfo resourceDirectory = new(Path.Combine(baseDirectory.FullName, ResourcesDirectory));
            DirectoryInfo logDirectory = new(Path.Combine(baseDirectory.FullName, "Client"));
            FileInfo logFile = new(Path.Combine(logDirectory.FullName, "SecondStageUpdater.log"));

            if (logFile.Exists)
                logFile.Delete();

            Logger.Initialize(logDirectory.FullName, logFile.Name);
            Logger.Log("CnCNet Client Second-Stage Updater");
            Logger.Log("Version: " + ProgramVersion);

            Write("Base directory: " + baseDirectory.FullName);
            Write($"Waiting for the client ({clientExecutable}) to exit..");

            clientMutex = new Mutex(false, ClientMutexId, out _);

            try
            {
                hasHandle = clientMutex.WaitOne(TimeSpan.FromSeconds(MutexTimeoutInSeconds), false);
            }
            catch (AbandonedMutexException)
            {
                hasHandle = true;
            }

            if (!hasHandle)
            {
                Write($"Timeout while waiting for the client ({clientExecutable}) to exit!", true, ConsoleColor.Red);
                Exit(false);
                return;
            }

            // 原版同行为：留一拍给系统释放主程序占用的文件句柄，避免紧接着覆盖失败。
            Thread.Sleep(1000);

            DirectoryInfo updaterDirectory = new(Path.Combine(baseDirectory.FullName, StagingDirectory));

            if (!updaterDirectory.Exists)
            {
                Write($"{updaterDirectory.Name} directory does not exist!", true, ConsoleColor.Red);
                Exit(false);
                return;
            }

            Write("Updating files.", true, ConsoleColor.Green);
            UpdateFiles(baseDirectory, updaterDirectory);
            Write("Files successfully updated. Starting launcher..", true, ConsoleColor.Green);

            string launcherExe = ReadLauncherExeName(resourceDirectory);
            FileInfo architectureLauncherExeFile = new(Path.Combine(
                resourceDirectory.FullName,
                "Launcher",
                FormattableString.Invariant($"{Path.GetFileNameWithoutExtension(launcherExe)}-{RuntimeInformation.OSArchitecture}{Path.GetExtension(launcherExe)}")));
            FileInfo launcherExeFile = new(Path.Combine(baseDirectory.FullName, launcherExe));

            if (architectureLauncherExeFile.Exists)
            {
                architectureLauncherExeFile.CopyTo(launcherExeFile.FullName, true);
                launcherExeFile.Refresh();
            }

            if (!launcherExeFile.Exists)
            {
                Write("No suitable launcher executable found! Client will not automatically start after updater closes.", true, ConsoleColor.Yellow);
                Exit(false);
                return;
            }

            Write("Launcher executable found: " + launcherExe, true, ConsoleColor.Green);
            using Process launcherProcess = Process.Start(new ProcessStartInfo
            {
                FileName = launcherExeFile.FullName
            });

            Exit(true);
        }
        catch (Exception ex)
        {
            Write("An error occurred during the Launcher Updater's operation.", true, ConsoleColor.Red);
            Write($"Returned error was: {ex}");
            Write(string.Empty);
            Write("If you were updating a game, please try again. If the problem continues, contact the staff for support.");
            Exit(false);
        }
    }

    /// <summary>
    /// 把暂存目录内的文件按相对安装根的路径覆盖上去，并同步 <c>version</c>。
    /// 跳过：更新器自身（运行中的 exe 不能被覆盖）、<c>version</c>（最后单独写）。
    /// </summary>
    private static void UpdateFiles(DirectoryInfo baseDirectory, DirectoryInfo updaterDirectory)
    {
        FileInfo executableFile = GetOwnExecutableFile();
        string baseFullName = baseDirectory.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string relativeExecutablePath = executableFile.FullName.StartsWith(baseFullName, StringComparison.OrdinalIgnoreCase)
            ? executableFile.FullName.Substring(baseFullName.Length)
            : Path.DirectorySeparatorChar + executableFile.Name;
        string relativeExecutablePathWithoutExtension = Path.ChangeExtension(relativeExecutablePath, null);
        string executableNameWithoutExtension = Path.GetFileNameWithoutExtension(executableFile.Name);

        Write($"{UpdaterName}: {relativeExecutablePath}");

        foreach (FileInfo fileInfo in updaterDirectory.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            string relativeFileName = fileInfo.FullName.Substring(updaterDirectory.FullName.Length);
            string relativeFileNameWithoutExtension = Path.ChangeExtension(relativeFileName, null);

            if (relativeFileNameWithoutExtension.Equals(relativeExecutablePathWithoutExtension, StringComparison.OrdinalIgnoreCase)
                || relativeFileNameWithoutExtension.Equals(Path.Combine(ResourcesDirectory, executableNameWithoutExtension), StringComparison.OrdinalIgnoreCase))
            {
                Write($"Skipping {UpdaterName} file {relativeFileName}");
            }
            else if (relativeFileName.Equals(VersionFileName, StringComparison.OrdinalIgnoreCase))
            {
                Write($"Skipping {relativeFileName}");
            }
            else
            {
                try
                {
                    FileInfo copiedFile = new(Path.Combine(baseDirectory.FullName, relativeFileName.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));

                    Write($"Updating {relativeFileName}");

                    if (copiedFile.Exists && copiedFile.IsReadOnly)
                    {
                        copiedFile.IsReadOnly = false;
                        fileInfo.CopyTo(copiedFile.FullName, true);
                        copiedFile.IsReadOnly = true;
                    }
                    else
                    {
                        copiedFile.Directory?.Create();
                        fileInfo.CopyTo(copiedFile.FullName, true);
                    }
                }
                catch (Exception ex)
                {
                    Write($"Updating file failed! Returned error message: {ex}", true, ConsoleColor.Yellow);
                    Write("If the problem persists, try to move the content of the \"Updater\" directory to the main directory manually or contact the staff for support.");
                    Exit(false);
                    return;
                }
            }
        }

        FileInfo versionFile = new(Path.Combine(updaterDirectory.FullName, VersionFileName));

        if (versionFile.Exists)
        {
            FileInfo destinationFile = new(Path.Combine(baseDirectory.FullName, VersionFileName));
            Write($"Updating {VersionFileName}");
            versionFile.CopyTo(destinationFile.FullName, true);
        }
    }

    /// <summary>
    /// 从 <c>Resources\ClientDefinitions.ini</c> 读启动器文件名（原版失败时只告警、继续）。
    /// </summary>
    private static string ReadLauncherExeName(DirectoryInfo resourceDirectory)
    {
        try
        {
            Write("Checking ClientDefinitions.ini for launcher executable filename.");

            string[] lines = File.ReadAllLines(Path.Combine(resourceDirectory.FullName, ClientDefinitionsIni));
            string launcherPropertyName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "LauncherExe" : "UnixLauncherExe";
            string line = lines.Single(q => q.Trim().StartsWith(launcherPropertyName, StringComparison.OrdinalIgnoreCase) && q.Contains('='));
            int commentStart = line.IndexOf(";", StringComparison.OrdinalIgnoreCase);

            if (commentStart >= 0)
                line = line.Substring(0, commentStart);

            return line.Split('=')[1].Trim();
        }
        catch (Exception ex)
        {
            Write($"Failed to read {ClientDefinitionsIni}: {ex}", true, ConsoleColor.Yellow);
            return string.Empty;
        }
    }

    /// <summary>
    /// 更新器自身文件路径。NativeAOT 单文件发布下 <c>Assembly.Location</c> 为空，
    /// 须改用 <see cref="Environment.ProcessPath"/>。
    /// </summary>
    private static FileInfo GetOwnExecutableFile()
    {
        string processPath = Environment.ProcessPath;

        if (string.IsNullOrEmpty(processPath))
            processPath = Path.Combine(AppContext.BaseDirectory, "SecondStageUpdater" + (OperatingSystem.IsWindows() ? ".exe" : string.Empty));

        return new FileInfo(processPath);
    }

    private static string ProgramVersion
    {
        get
        {
            Version version = typeof(Program).Assembly.GetName().Version;
            return version is null ? "N/A" : version.ToString();
        }
    }

    private static void Exit(bool success)
    {
        if (hasHandle)
        {
            clientMutex.ReleaseMutex();
            clientMutex.Dispose();
        }

        if (!success)
        {
            Write("Press any key to exit.");
            Console.ReadKey();
            Environment.Exit(1);
        }
    }

    private static void Write(string text, bool logToFile = true, ConsoleColor? color = null)
    {
        Console.ForegroundColor = color ?? defaultColor;
        Console.WriteLine(text);

        if (logToFile)
            Logger.Log(text);
    }
}

/// <summary>
/// 极简文件日志（替代原版 Rampastring.Tools.Logger，保持 AOT 无第三方依赖）。
/// </summary>
internal static class Logger
{
    private static readonly object SyncRoot = new();
    private static StreamWriter writer;

    internal static void Initialize(string directory, string fileName)
    {
        Directory.CreateDirectory(directory);
        writer?.Dispose();
        writer = new StreamWriter(Path.Combine(directory, fileName), false) { AutoFlush = true };
    }

    internal static void Log(string message)
    {
        lock (SyncRoot)
        {
            writer?.WriteLine(FormattableString.Invariant($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}"));
        }
    }
}
