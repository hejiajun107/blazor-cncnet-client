using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using CnCNetClient.Contracts;
using CnCNetClient.Core;
using CnCNetClient.Core.Extensions;
using CnCNetClient.Tools;

namespace CnCNetClient.Integration;

/// <summary>
/// Controls launching and exiting of the game executable.
/// Migrated from ClientGUI.GameProcessLogic. UI-dependent dialogs (XNAMessageBox)
/// are replaced by host-provided error callbacks (<see cref="GameProcessLaunchFailed"/>).
/// <see cref="UseQres"/> / <see cref="SingleCoreAffinity"/> are set by
/// <c>DirectDrawWrapperManager</c> (Domain) at renderer selection time.
/// </summary>
public static class GameProcessLogic
{
    /// <summary>Raised after the game process has started successfully.</summary>
    public static event Action? GameProcessStarted;

    /// <summary>Raised just before the game process is launched (after spawn files are written).</summary>
    public static event Action? GameProcessStarting;

    /// <summary>Raised when the game process exits.</summary>
    public static event Action? GameProcessExited;

    /// <summary>
    /// 最近一次游戏进程的退出码（进程启动失败时为 -1）。
    /// <see cref="GameProcessExited"/> 是参数无关的事件，需要退出码的调用方（在线开局适配器）在此读取。
    /// </summary>
    public static int LastExitCode { get; private set; } = -1;

    /// <summary>
    /// Raised when the game process could not be launched (replaces the original
    /// XNAMessageBox dialog). Parameters: (title, message).
    /// </summary>
    public static event Action<string, string>? GameProcessLaunchFailed;

    public static bool UseQres { get; set; }

    public static bool SingleCoreAffinity { get; set; }

    /// <summary>
    /// 按当前配置生成默认启动参数（供 <see cref="CnCNetClient.Contracts.IGameLauncher"/> 门面与钩子读取/修改）。
    /// </summary>
    public static GameLaunchOptions CreateDefaultOptions()
    {
        var options = new GameLaunchOptions
        {
            WorkingDirectory = ProgramConstants.GamePath,
            UseQres = UseQres,
            SingleCoreAffinity = SingleCoreAffinity,
        };

        OSVersion osVersion = ClientConfiguration.Instance.GetOperatingSystemVersion();

        if (osVersion == OSVersion.UNIX)
        {
            options.GameExecutableName = ClientConfiguration.Instance.UnixGameExecutableName;
        }
        else
        {
            string launcherExecutableName = ClientConfiguration.Instance.GameLauncherExecutableName;
            if (string.IsNullOrEmpty(launcherExecutableName))
            {
                options.GameExecutableName = ClientConfiguration.Instance.GetGameExecutableName();
            }
            else
            {
                options.GameExecutableName = launcherExecutableName;
                options.AdditionalExecutableName = "\"" + ClientConfiguration.Instance.GetGameExecutableName() + "\" ";
            }
        }

        options.ExtraCommandLineParameters = ClientConfiguration.Instance.ExtraExeCommandLineParameters;
        return options;
    }

    /// <summary>
    /// Starts the main game process.
    /// </summary>
    public static void StartGameProcess() => StartGameProcess(CreateDefaultOptions());

    /// <summary>
    /// Starts the main game process with explicit options (used by the launcher facade/hooks).
    /// </summary>
    public static void StartGameProcess(GameLaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        Logger.Log("About to launch main game executable.");

        // 启动前补齐游戏 INI 里缺失/非法的必需键（分辨率 + [Intro] Play=no），不覆盖已有值：
        // 游戏以 0x0 建屏或播放开场影片都会在 GScreenClass::DoBlit 崩溃（2026-10-19 实测）。
        UserINISettings.Instance.SyncGameSettingsIni();

        string gameExecutableName = options.GameExecutableName;
        string additionalExecutableName = options.AdditionalExecutableName;
        string extraCommandLine = options.ExtraCommandLineParameters;
        bool useQres = options.UseQres;
        bool singleCoreAffinity = options.SingleCoreAffinity;
        string workingDirectory = string.IsNullOrWhiteSpace(options.WorkingDirectory)
            ? ProgramConstants.GamePath
            : options.WorkingDirectory;

        // 文案按当前语言取（原版 Translation.ini 兼容，未命中回退内置 Resx）。
        string errorLaunchingTitle = "Failed to launch game".L10N("Client:UI:Launch.ErrorTitle");
        string errorLaunchingText = ("Failed to launch {0}. Check whether antivirus software blocked CnCNet Client. " +
            "You can also try running the client as administrator.\n\nYou cannot join this match.\n\nReturned error: {1}")
            .L10N("Client:UI:Launch.ErrorText");

        SafePath.DeleteFileIfExists(ProgramConstants.GamePath, "DTA.LOG");
        SafePath.DeleteFileIfExists(ProgramConstants.GamePath, "TI.LOG");
        SafePath.DeleteFileIfExists(ProgramConstants.GamePath, "TS.LOG");

        GameProcessStarting?.Invoke();

        // qres.dat 与 syringe.exe 同性质：属于游戏启动链工具，随游戏内容走。
        // 旧安装可能把它留在 Resources 下，作为迁移回退；都没有则跳过 QRes 直接启动。
        string? qresPath = ResolveQresPath();

        if (UserINISettings.Instance.WindowedMode && useQres && qresPath is null &&
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Logger.Log("Windowed mode is enabled but qres.dat was not found in the game directory or Resources; launching without QRes.");
        }

        if (UserINISettings.Instance.WindowedMode && useQres && RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && qresPath is not null)
        {
            Logger.Log("Windowed mode is enabled - using QRes.");
            Process qresProcess = new Process();
            qresProcess.StartInfo.FileName = qresPath;
            qresProcess.StartInfo.UseShellExecute = false;
            // 工作目录设回游戏根目录，避免 QRes 派生的游戏进程在 ClientApp\ 下找不到 spawn.ini
            qresProcess.StartInfo.WorkingDirectory = workingDirectory;

            if (!string.IsNullOrEmpty(extraCommandLine))
                qresProcess.StartInfo.Arguments = "c=16 /R " + "\"" + SafePath.CombineFilePath(workingDirectory, gameExecutableName) + "\" " + additionalExecutableName + "-SPAWN " + extraCommandLine;
            else
                qresProcess.StartInfo.Arguments = "c=16 /R " + "\"" + SafePath.CombineFilePath(workingDirectory, gameExecutableName) + "\" " + additionalExecutableName + "-SPAWN";
            qresProcess.EnableRaisingEvents = true;
            qresProcess.Exited += Process_Exited;
            Logger.Log("Launch executable: " + qresProcess.StartInfo.FileName);
            Logger.Log("Launch arguments: " + qresProcess.StartInfo.Arguments);
            try
            {
                qresProcess.Start();
            }
            catch (Exception ex)
            {
                Logger.Log("Error launching QRes: " + ex.ToString());
                GameProcessLaunchFailed?.Invoke(errorLaunchingTitle,
                    string.Format(errorLaunchingText, ProgramConstants.QRES_EXECUTABLE, ex.Message));
                Process_Exited(qresProcess, EventArgs.Empty);
                return;
            }

            if (Environment.ProcessorCount > 1 && singleCoreAffinity)
                qresProcess.ProcessorAffinity = (IntPtr)2;
        }
        else
        {
            string arguments;

            if (!string.IsNullOrWhiteSpace(extraCommandLine))
                arguments = " " + additionalExecutableName + "-SPAWN " + extraCommandLine;
            else
                arguments = additionalExecutableName + "-SPAWN";

            FileInfo gameFileInfo = SafePath.GetFile(workingDirectory, gameExecutableName);

            var gameProcess = new Process();
            gameProcess.StartInfo.FileName = gameFileInfo.FullName;
            gameProcess.StartInfo.Arguments = arguments;
            gameProcess.StartInfo.UseShellExecute = false;
            // 对齐旧版启动语义：游戏按进程工作目录读 spawn.ini/资源。旧版客户端位于游戏根目录
            // 即 CWD=GamePath；迁移版自包含在 ClientApp\ 子目录，须显式设回游戏根目录，否则找不到 spawn.ini。
            gameProcess.StartInfo.WorkingDirectory = workingDirectory;

            gameProcess.EnableRaisingEvents = true;
            gameProcess.Exited += Process_Exited;

            Logger.Log("Launch executable: " + gameProcess.StartInfo.FileName);
            Logger.Log("Launch arguments: " + gameProcess.StartInfo.Arguments);
            try
            {
                gameProcess.Start();
                Logger.Log("GameProcessLogic: Process started.");
            }
            catch (Exception ex)
            {
                Logger.Log("Error launching " + gameFileInfo.Name + ": " + ex.ToString());
                GameProcessLaunchFailed?.Invoke(errorLaunchingTitle,
                    string.Format(errorLaunchingText, gameFileInfo.Name, ex.Message));
                Process_Exited(gameProcess, EventArgs.Empty);
                return;
            }

            if ((RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                && Environment.ProcessorCount > 1 && singleCoreAffinity)
            {
                gameProcess.ProcessorAffinity = (IntPtr)2;
            }
        }

        GameProcessStarted?.Invoke();

        Logger.Log("Waiting for qres.dat or " + gameExecutableName + " to exit.");
    }

    /// <summary>
    /// 定位 qres.dat：优先游戏内容根，回退客户端资源根（旧安装把工具放在 Resources 下）。
    /// 返回 null 表示两处都没有，调用方应跳过 QRes 直接启动游戏。
    /// </summary>
    private static string? ResolveQresPath()
    {
        string inGameDir = SafePath.CombineFilePath(ProgramConstants.GamePath, ProgramConstants.QRES_EXECUTABLE);
        if (File.Exists(inGameDir))
            return inGameDir;

        string inResources = SafePath.CombineFilePath(ProgramConstants.GetResourcePath(), ProgramConstants.QRES_EXECUTABLE);
        if (File.Exists(inResources))
            return inResources;

        return null;
    }

    private static void Process_Exited(object? sender, EventArgs e)
    {
        Logger.Log("GameProcessLogic: Process exited.");
        if (sender is Process proc)
        {
            proc.Exited -= Process_Exited;
            try
            {
                LastExitCode = proc.ExitCode;
            }
            catch (InvalidOperationException)
            {
                // 进程已释放或无法读取退出码：保持上一次的值
            }
            proc.Dispose();
        }
        GameProcessExited?.Invoke();
    }
}
