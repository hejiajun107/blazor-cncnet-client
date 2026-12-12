using CnCNetClient.Plugin.Abstractions;
using CnCNetClient.Tools;

namespace BlazorCncnetClient.Infrastructure.Plugins;

public sealed class PluginPackageException(string message) : Exception(message);

public sealed class PluginInstallService(PluginCenterDefinitionService definitions, GitHubSourceService github,
    DotNetBuildService builder, PluginCenterStateStore state)
{
    private readonly SemaphoreSlim _operation = new(1, 1);

    public string? InstalledSource(PluginCenterEntry entry, IReadOnlyDictionary<string, PluginCenterInstallation> history)
    {
        if (!Directory.Exists(InstalledPath(entry))) return null;
        var ini = new IniFile(definitions.DefinitionsPath, applyBaseIni: false);
        string? key = ini.GetSectionKeys("Plugins")?.FirstOrDefault(key =>
            key.Equals(entry.Id, StringComparison.OrdinalIgnoreCase));
        if (key is null) return null;
        string path = ini.GetStringValue("Plugins", key, "").Trim().Replace('\\', '/').TrimEnd('/');
        if (!path.Equals(RelativePath(entry), StringComparison.OrdinalIgnoreCase)) return null;
        return history.TryGetValue(entry.Id, out var installation) ? installation.SourceUrl : "";
    }

    public bool HasSource(PluginCenterEntry entry) => Directory.Exists(CachePath(entry));
    public bool CanInstall(PluginCenterEntry entry) => entry.Compatible &&
        (entry.Release is not null || entry.Asset || (definitions.Options.AllowBuild && entry.Build is not null));

    public async Task<string> DownloadAsync(PluginCenterEntry entry, Action<string> report, CancellationToken token)
    {
        await _operation.WaitAsync(token);
        try { return await DownloadSourceAsync(entry, report, token); }
        finally { _operation.Release(); }
    }

    public async Task InstallAsync(PluginCenterEntry entry, Action<string> report, Action<string> logOpened, CancellationToken token)
    {
        if (!CanInstall(entry)) throw new InvalidOperationException("No compatible installation method is available.");
        await _operation.WaitAsync(token);
        try
        {
            string logs = Path.Combine(definitions.DataPath, "logs");
            PluginCenterFiles.RejectLinks(logs);
            Directory.CreateDirectory(logs);
            string logPath = PluginCenterFiles.Resolve(logs, entry.Id + "-" + Stamp() + ".log");
            using var log = new StreamWriter(new FileStream(logPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
            logOpened(logPath);
            await InstallCoreAsync(entry, Log, token);

            void Log(string line)
            {
                // The build controls its output. Avoid recording credential-bearing URL fields.
                line = System.Text.RegularExpressions.Regex.Replace(line, @"(?i)(https?://)[^/\s@]+@", "$1[redacted]@");
                line = System.Text.RegularExpressions.Regex.Replace(line, @"(?i)([?&](?:token|sig|key|password|access_token)=)[^&\s]+", "$1[redacted]");
                log.WriteLine(line);
                report(line);
            }
        }
        finally { _operation.Release(); }
    }

    public async Task<bool> UninstallAsync(PluginCenterEntry entry, CancellationToken token)
    {
        await _operation.WaitAsync(token);
        try
        {
            string installed = InstalledPath(entry);
            PluginCenterFiles.RejectLinks(installed);
            var change = PrepareRecords(entry, null);
            string pending = Path.Combine(definitions.DataPath, "remove-on-restart");
            string removed = Path.Combine(pending, Guid.NewGuid().ToString("N"));
            bool moved = Directory.Exists(installed);
            if (moved)
            {
                PluginCenterFiles.RejectLinks(pending);
                Directory.CreateDirectory(pending);
                Directory.Move(installed, removed);
            }
            try { ApplyRecords(change); }
            catch
            {
                if (moved) Directory.Move(removed, installed);
                throw;
            }
            // Loaded DLLs can be moved but cannot be deleted until the old process exits on Windows.
            return !moved || PluginCenterFiles.CleanDirectory(removed);
        }
        finally { _operation.Release(); }
    }

    internal static void CleanPendingUninstalls(PluginCenterDefinitionService definitions)
    {
        string pending = Path.Combine(definitions.DataPath, "remove-on-restart");
        try
        {
            PluginCenterFiles.RejectLinks(pending);
            if (!Directory.Exists(pending)) return;
            foreach (string directory in Directory.EnumerateDirectories(pending))
            {
                if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _)) continue;
                PluginCenterFiles.RejectLinks(directory);
                if (!PluginCenterFiles.CleanDirectory(directory))
                    Serilog.Log.Warning("Could not finish removing plugin files at {Path}", directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Serilog.Log.Warning(ex, "Plugin removal cleanup failed");
        }
    }

    public static string LocatePayload(string directory)
    {
        if (File.Exists(Path.Combine(directory, "plugin.ini"))) return directory;
        if (Directory.Exists(directory))
        {
            var directories = Directory.EnumerateDirectories(directory)
                .Where(path => File.Exists(Path.Combine(path, "plugin.ini"))).Take(2).ToArray();
            if (directories.Length == 1) return directories[0];
        }
        throw new PluginPackageException("Expected a single plugin.ini in the output root or one subdirectory. See docs/plugin-dev.md.");
    }

    public static void ValidatePayload(string directory, string expectedId, bool resourceOnly = false)
    {
        string descriptor = Path.Combine(directory, "plugin.ini");
        PluginCenterFiles.RejectLinks(descriptor);
        if (!File.Exists(descriptor)) throw new PluginPackageException("Missing plugin.ini.");
        var ini = new IniFile(descriptor, applyBaseIni: false);
        string id = ini.GetStringValue("Plugin", "Id", "").Trim();
        if (!id.Equals(expectedId, StringComparison.OrdinalIgnoreCase))
            throw new PluginPackageException($"Expected plugin ID '{expectedId}', found '{id}'.");
        int api = ini.GetIntValue("Plugin", "ApiVersion", 0);
        string entryType = ini.GetStringValue("Plugin", "EntryType", "").Trim();
        string assembly = ini.GetStringValue("Plugin", "Assembly", "").Trim();
        string style = ini.GetStringValue("Plugin", "Style", "").Trim();
        string script = ini.GetStringValue("Plugin", "Script", "").Trim();
        // 纯资源插件不涉及契约程序集，宿主也不校验 ApiVersion。
        if (resourceOnly && entryType.Length > 0)
            throw new PluginPackageException("This catalog entry only supports resource plugins.");
        // 契约保持向下兼容：只拒绝比宿主更新的插件，与运行时加载器的判定保持一致。
        if (!resourceOnly && api > PluginApi.CurrentVersion)
            throw new PluginPackageException($"Incompatible plugin API {api}; this client supports plugin API {PluginApi.CurrentVersion} and older.");
        if (entryType.Length == 0 && style.Length == 0 && script.Length == 0)
            throw new PluginPackageException("plugin.ini must declare an EntryType, Style or Script.");
        foreach (string path in new[] { assembly, style, script }.Where(path => path.Length > 0))
        {
            string asset = PluginCenterFiles.Resolve(directory, path.Replace('\\', '/'));
            PluginCenterFiles.RejectLinks(asset);
            if (!File.Exists(asset)) throw new PluginPackageException($"Missing file declared in plugin.ini: {path}");
        }
        if (entryType.Length > 0 && assembly.Length == 0 && !Directory.EnumerateFiles(directory, "*.dll").Any())
            throw new PluginPackageException("No plugin assembly found.");
    }

    private async Task InstallCoreAsync(PluginCenterEntry entry, Action<string> report, CancellationToken token)
    {
        string work = CreateWorkDirectory();
        try
        {
            if (entry.Release is { } release)
            {
                string? payload = null;
                try
                {
                    report($"Downloading GitHub Release for {entry.Id}.");
                    string releasePath = Path.Combine(work, "release");
                    await github.ExtractAsync(new Uri(release.Url), releasePath, release: true, token);
                    payload = LocatePayload(releasePath);
                    ValidatePayload(payload, entry.DescriptorId);
                }
                catch (Exception ex) when (entry.Build is not null && definitions.Options.AllowBuild &&
                    (ex is PluginPackageException or HttpRequestException ||
                     ex is OperationCanceledException && !token.IsCancellationRequested))
                {
                    report($"Release unavailable: {ex.Message} Building from source.");
                    payload = null;
                }
                if (payload is not null)
                {
                    token.ThrowIfCancellationRequested();
                    InstallPayload(entry, payload, release.Url);
                    return;
                }
            }

            if (entry.Asset)
            {
                string source = await DownloadSourceAsync(entry, report, token);
                string payload = LocatePayload(source);
                ValidatePayload(payload, entry.DescriptorId, resourceOnly: true);
                token.ThrowIfCancellationRequested();
                InstallPayload(entry, payload, entry.SourceUrl.AbsoluteUri);
                return;
            }

            if (entry.Build is not { } build || !definitions.Options.AllowBuild)
                throw new InvalidOperationException("Source builds are disabled or unavailable.");
            await builder.CheckSdkAsync(build.TargetFramework, report, token);
            string repository = await DownloadSourceAsync(entry, report, token);
            string output = Path.Combine(work, "publish");
            await builder.PublishAsync(build, repository, output, report, token);
            if (build.Output is { } alternative && !File.Exists(Path.Combine(output, "plugin.ini")))
            {
                string alternativePath = PluginCenterFiles.Resolve(repository, alternative);
                if (!Directory.Exists(alternativePath))
                    alternativePath = PluginCenterFiles.Resolve(Path.GetDirectoryName(PluginCenterFiles.Resolve(repository, build.Project))!, alternative);
                if (Directory.Exists(alternativePath)) output = alternativePath;
            }
            string published = LocatePayload(output);
            token.ThrowIfCancellationRequested();
            InstallPayload(entry, published, entry.SourceUrl.AbsoluteUri);
        }
        finally { PluginCenterFiles.CleanDirectory(work); }
    }

    private async Task<string> DownloadSourceAsync(PluginCenterEntry entry, Action<string> report, CancellationToken token)
    {
        string cached = CachePath(entry);
        PluginCenterFiles.RejectLinks(cached);
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        string staged = cached + ".stage-" + Guid.NewGuid().ToString("N");
        string previous = staged + ".previous";
        try
        {
            report($"Downloading source for {entry.Id} ({entry.Ref}).");
            await github.ExtractAsync(entry.SourceUrl, staged, release: false, token);
            string[] roots = Directory.GetDirectories(staged);
            if (roots.Length != 1 || Directory.EnumerateFiles(staged).Any())
                throw new PluginPackageException("Expected a single GitHub repository root in the downloaded ZIP.");
            string root = roots[0];
            if (!Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any())
                throw new PluginPackageException("The downloaded repository is empty.");
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(cached)) Directory.Move(cached, previous);
            try { Directory.Move(root, cached); }
            catch
            {
                if (Directory.Exists(previous)) Directory.Move(previous, cached);
                throw;
            }
            PluginCenterFiles.CleanDirectory(previous);
            return cached;
        }
        finally { PluginCenterFiles.CleanDirectory(staged); }
    }

    private void InstallPayload(PluginCenterEntry entry, string payload, string source)
    {
        string installed = InstalledPath(entry);
        PluginCenterFiles.RejectLinks(installed);
        string staged = installed + ".stage-" + Guid.NewGuid().ToString("N");
        string backup = PluginCenterFiles.Resolve(Path.Combine(definitions.DataPath, "backup"), entry.Id + "-" + Stamp());
        var change = PrepareRecords(entry, new(RelativePath(entry), source, DateTimeOffset.UtcNow, true));
        try
        {
            PluginCenterFiles.CopyTree(payload, staged);
            ValidatePayload(staged, entry.DescriptorId);
            if (Directory.Exists(installed))
            {
                PluginCenterFiles.RejectLinks(backup);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                Directory.Move(installed, backup);
            }
            try
            {
                Directory.Move(staged, installed);
                try { ApplyRecords(change); }
                catch
                {
                    Directory.Move(installed, staged);
                    throw;
                }
            }
            catch
            {
                if (Directory.Exists(backup)) Directory.Move(backup, installed);
                throw;
            }
        }
        finally { PluginCenterFiles.CleanDirectory(staged); }
    }

    private sealed record RecordChange(byte[] DefinitionsBefore, byte[] DefinitionsAfter, byte[] StateAfter);

    private RecordChange PrepareRecords(PluginCenterEntry entry, PluginCenterInstallation? installation)
    {
        byte[] ini = PluginCenterFiles.Read(definitions.DefinitionsPath) ??
            throw new FileNotFoundException("ClientDefinitions.ini was not found.", definitions.DefinitionsPath);
        var entries = PluginCenterStateStore.Parse(PluginCenterFiles.Read(state.StatePath));
        if (installation is null) entries.Remove(entry.Id);
        else entries[entry.Id] = installation;
        return new(ini, PluginCenterIni.Set(ini, entry.Id, installation?.InstalledPath), PluginCenterStateStore.Encode(entries));
    }

    private void ApplyRecords(RecordChange change)
    {
        if (PluginCenterFiles.Read(definitions.DefinitionsPath) is not { } current ||
            !current.AsSpan().SequenceEqual(change.DefinitionsBefore))
            throw new IOException("ClientDefinitions.ini changed during installation. Retry.");
        PluginCenterFiles.Write(definitions.DefinitionsPath, change.DefinitionsAfter);
        try { PluginCenterFiles.Write(state.StatePath, change.StateAfter); }
        catch
        {
            PluginCenterFiles.Write(definitions.DefinitionsPath, change.DefinitionsBefore);
            throw;
        }
    }

    private string CreateWorkDirectory()
    {
        string work = Path.Combine(definitions.DataPath, "cache", ".work-" + Guid.NewGuid().ToString("N"));
        PluginCenterFiles.RejectLinks(work);
        return Directory.CreateDirectory(work).FullName;
    }

    private string InstalledPath(PluginCenterEntry entry) => PluginCenterFiles.Resolve(definitions.InstallPath, RelativePath(entry));
    private string CachePath(PluginCenterEntry entry) => PluginCenterFiles.Resolve(definitions.DataPath, $"cache/{entry.Id}");
    private static string RelativePath(PluginCenterEntry entry) => $"Plugins/{entry.Id}";
    private static string Stamp() => DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff");
}
