using System;
using System.IO;
using CnCNetClient.Contracts;
using CnCNetClient.Core;
using CnCNetClient.Integration.Resources;
using CnCNetClient.Tools;

namespace BlazorCncnetClient.Infrastructure;

/// <summary>
/// 启动环境检测（M2.2）：定位游戏资源目录并尝试初始化 <see cref="ClientConfiguration"/>。
/// 路径定位复用 Integration 的 <see cref="IAssetPathProvider"/>（权威实现在 Core 的
/// <see cref="ProgramConstants.FindGamePath"/>），未找到游戏资源时 UI 仍可正常显示
/// （返回 <see cref="IsReady"/> = false 与原因），不会崩溃。
/// </summary>
public sealed class EnvironmentCheck
{
    private readonly IAssetPathProvider _assetPaths;
    private readonly IPathLayout _paths;
    private readonly IClientConfiguration _configuration;

    /// <summary>可执行文件所在目录（原 <c>ProgramConstants.StartupPath</c> 逻辑）。</summary>
    public string StartupPath { get; }

    /// <summary>安装根（Launcher.exe / ClientApp / Resources 所在目录）。</summary>
    public string InstallPath { get; }

    /// <summary>客户端资源根，固定为 <c>InstallPath\Resources</c>。</summary>
    public string ResourcesPath { get; }

    /// <summary>游戏内容根；旧布局下等于 <see cref="InstallPath"/>。</summary>
    public string? GamePath { get; private set; }

    /// <summary>是否找到 Resources 目录（判据固定为 <see cref="ResourcesPath"/>）。</summary>
    public bool ResourcesFound { get; private set; }

    /// <summary>是否找到 ClientDefinitions.ini（客户端运行必需）。</summary>
    public bool ClientDefinitionsFound { get; private set; }

    /// <summary>客户端配置是否初始化成功。</summary>
    public bool ConfigurationReady { get; private set; }

    /// <summary>总体是否就绪（资源 + 配置均已就绪）。</summary>
    public bool IsReady => ResourcesFound && ClientDefinitionsFound && ConfigurationReady;

    /// <summary>供首页展示的检测信息。</summary>
    public string Message { get; private set; } = UiText.T("Env.Detecting", "Detecting…");

    public EnvironmentCheck(
        IAssetPathProvider assetPaths,
        IPathLayout paths,
        IClientConfiguration configuration)
    {
        _assetPaths = assetPaths;
        _paths = paths;
        _configuration = configuration;
        StartupPath = SafePath.CombineDirectoryPath(
            new FileInfo(Environment.ProcessPath ?? AppContext.BaseDirectory).Directory!.FullName);
        InstallPath = _paths.InstallPath;
        ResourcesPath = _paths.ResourcesPath;
    }

    /// <summary>
    /// 执行检测。幂等，可重复调用（如首页"重新检测"）。
    /// </summary>
    public void Detect()
    {
        // 三根模型：InstallPath / ResourcesPath 是确定值，GamePath 由 ProgramConstants 解析。
        GamePath = _assetPaths.FindGamePath(StartupPath);
        ResourcesFound = Directory.Exists(ResourcesPath);

        Logger.Log($"环境检测：InstallPath={InstallPath}；ResourcesPath={ResourcesPath}；GamePath={GamePath}");

        if (!ResourcesFound)
        {
            Message = string.Format(
                UiText.T("Env.ResourcesNotFound",
                    "Couldn't find the game resources directory at {0}. Please make sure the client is running from inside the game directory (the program should sit in a directory tree that contains the Resources directory)."),
                ResourcesPath);
            return;
        }

        string clientDefs = SafePath.CombineFilePath(ResourcesPath, ClientConfiguration.CLIENT_DEFS);
        ClientDefinitionsFound = File.Exists(clientDefs);

        if (!ClientDefinitionsFound)
        {
            Message = string.Format(
                UiText.T("Env.ClientDefinitionsMissing",
                    "Game directory located: {0}, but {1} was not found. This mod may not have the client resources installed yet."),
                GamePath, $"{_assetPaths.BaseResourcePath}\\{ClientConfiguration.CLIENT_DEFS}");
            return;
        }

        // 资源就绪，尝试初始化客户端配置（无 UI 下亦可执行，符合 spec §M1.13）。
        try
        {
            _ = _configuration.LocalGame; // 触发 ClientConfiguration 初始化（失败则抛）
            ConfigurationReady = true;
            ApplyGameVersion();
            Message = string.Format(UiText.T("Env.Ready", "Game resources ready: {0}"), GamePath);
        }
        catch (Exception ex)
        {
            ConfigurationReady = false;
            Message = string.Format(UiText.T("Env.ConfigInitFailed", "Failed to initialize the client configuration: {0}"), ex.Message);
        }
    }

    /// <summary>
    /// 与上游 LoadingScreen.Finish 一致：GAME_VERSION 取自本地 version 文件 [DTA] Version，
    /// ModMode 时为 "N/A"。闪屏 BUILD 行、大厅版本串、存档与 LAN 兼容判断都读这个静态值，
    /// 必须在首帧渲染（闪屏）之前就绪，不能等更新检查。
    /// </summary>
    private void ApplyGameVersion()
    {
        try
        {
            if (_configuration.ModMode)
            {
                ProgramConstants.GAME_VERSION = "N/A";
                return;
            }

            // version 元数据属于安装根（不跟随游戏内容目录）。
            string versionFile = SafePath.CombineFilePath(InstallPath, CnCNetClient.Updater.Updater.VERSION_FILE);
            ProgramConstants.GAME_VERSION = File.Exists(versionFile)
                ? new IniFile(versionFile).GetStringValue("DTA", "Version", "N/A")
                : "N/A";
        }
        catch (Exception ex)
        {
            // 版本号只用于展示与兼容串，读失败不应影响环境检测结果。
            ProgramConstants.GAME_VERSION = "N/A";
            Logger.Log("读取游戏版本失败：" + ex);
        }
    }
}
