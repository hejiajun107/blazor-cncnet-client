using System.Text.Json;
using System.Text.RegularExpressions;
using CnCNetClient.Core;
using CnCNetClient.Plugin.Abstractions;
using CnCNetClient.Tools;

namespace BlazorCncnetClient.Infrastructure.Plugins;

public sealed record PluginText(string? Zh, string? En)
{
    public string In(bool chinese, string fallback = "") =>
        new[] { chinese ? Zh : En, chinese ? En : Zh }.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? fallback;
}

public sealed record PluginRelease(string Url);
public sealed record PluginBuild(string Project, string? Configuration, string TargetFramework, string? Output, string? PluginId, Dictionary<string, string>? Properties = null);
public sealed record PluginCenterEntry(string Id, PluginText Name, PluginText? Summary, string Repo, string? Branch,
    string? Author, string[]? Tags, string? License, string? MinClientVersion, int? MinApiVersion,
    PluginText? Readme, PluginRelease? Release, PluginBuild? Build, bool Asset = false)
{
    public string Ref => string.IsNullOrWhiteSpace(Branch) ? "main" : Branch;
    public string DescriptorId => Build?.PluginId ?? Id;
    public bool Compatible => (!MinApiVersion.HasValue || MinApiVersion <= PluginApi.CurrentVersion) &&
        (!Version.TryParse(MinClientVersion, out var minimum) || typeof(PluginCenterEntry).Assembly.GetName().Version >= minimum);

    internal string RepoPath => new Uri(Repo).AbsolutePath.Trim('/');
    internal string RepoOwner => RepoPath.Split('/')[0];
    internal static string UrlPath(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
    public Uri SourceUrl => new($"https://codeload.github.com/{RepoPath}/zip/refs/heads/{UrlPath(Ref)}");
    public Uri ReadmeUrl(string path) => new($"https://raw.githubusercontent.com/{RepoPath}/{UrlPath(Ref)}/{UrlPath(path)}");
}

public sealed record PluginCenterOptions(string? ListPath, bool AllowBuild, int BuildTimeoutSeconds, string? ProxyUrl);

public sealed class PluginCenterDefinitionService
{
    public string InstallPath { get; }
    public string DefinitionsPath { get; }
    public string DataPath { get; }
    private readonly Lazy<PluginCenterOptions> _options;

    public PluginCenterDefinitionService() : this(ProgramConstants.InstallPath, ProgramConstants.GetBaseResourcePath(), ProgramConstants.ClientUserFilesPath) { }

    public PluginCenterDefinitionService(string installPath, string resourcePath, string userFilesPath)
    {
        InstallPath = Path.GetFullPath(installPath);
        DefinitionsPath = Path.Combine(resourcePath, ClientConfiguration.CLIENT_DEFS);
        DataPath = Path.Combine(userFilesPath, "plugin-center");
        _options = new Lazy<PluginCenterOptions>(() =>
        {
            var ini = new IniFile(DefinitionsPath, applyBaseIni: false);
            const string section = "PluginCenter";
            return new(ini.GetStringValue(section, "ListPath", "").Trim(), ini.GetBooleanValue(section, "AllowBuild", true),
                Math.Clamp(ini.GetIntValue(section, "BuildTimeoutSeconds", 600), 1, 3600), ini.GetStringValue(section, "ProxyUrl", "").Trim());
        });
    }

    public PluginCenterOptions Options => _options.Value;

    public IReadOnlyList<string> CatalogPaths
    {
        get
        {
            string[] defaults = [Path.Combine(InstallPath, "ClientApp", "PluginCenter", "plugin-catalog.json"),
                Path.Combine(Path.GetDirectoryName(DefinitionsPath)!, "PluginCenter", "plugin-catalog.json")];
            return string.IsNullOrWhiteSpace(Options.ListPath) ? defaults :
                [Path.GetFullPath(Options.ListPath, InstallPath), .. defaults];
        }
    }
}

public sealed partial class PluginCenterCatalogService(PluginCenterDefinitionService definitions)
{
    private sealed record Document(int SchemaVersion, PluginCenterEntry[] Plugins);
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public (string Path, IReadOnlyList<PluginCenterEntry> Entries) Load()
    {
        var paths = definitions.CatalogPaths;
        string file = paths.FirstOrDefault(File.Exists) ?? throw new FileNotFoundException(string.Join(Environment.NewLine, paths));
        using var stream = File.OpenRead(file);
        if (stream.Length > 2 * 1024 * 1024)
            throw new InvalidDataException("Catalog exceeds 2 MiB.");
        var document = JsonSerializer.Deserialize<Document>(stream, Json);
        if (document is not { SchemaVersion: 1, Plugins: not null })
            throw new InvalidDataException("Expected schemaVersion=1 and a plugins array.");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.Plugins)
        {
            if (entry is null || !IdPattern().IsMatch(entry.Id ?? "") || GitHubSourceService.IsReserved(entry.Id) || !ids.Add(entry.Id) ||
                string.IsNullOrWhiteSpace(entry.Name?.In(true)) || !RepoPattern().IsMatch(entry.Repo ?? "") ||
                entry.Repo.TrimEnd('/').Split('/')[^1] is "." or ".." ||
                !Relative(entry.Ref) || !RefPattern().IsMatch(entry.Ref) || !IdPattern().IsMatch(entry.DescriptorId) ||
                entry.MinApiVersion is < 1 || (entry.MinClientVersion is not null && !Version.TryParse(entry.MinClientVersion, out _)))
                throw new InvalidDataException($"Invalid or duplicate catalog entry: {entry?.Id ?? "?"}");
            if (entry.Readme is { } readme && new[] { readme.Zh, readme.En }.Any(p => p is not null && !Relative(p)))
                throw new InvalidDataException($"Invalid README path for {entry.Id}.");
            if (entry.Release is { } release && (!ReleasePattern().IsMatch(release.Url ?? "") ||
                !release.Url.StartsWith(entry.Repo.TrimEnd('/') + "/releases/download/", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Invalid GitHub Release asset for {entry.Id}.");
            if (entry.Build is { } build && (!Relative(build.Project) ||
                !build.Project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
                !FrameworkPattern().IsMatch(build.TargetFramework ?? "") ||
                (build.Configuration is not null && !IdPattern().IsMatch(build.Configuration)) ||
                (build.Output is not null && !Relative(build.Output))))
                throw new InvalidDataException($"Invalid build settings for {entry.Id}.");
            if (entry.Asset && (entry.Release is not null || entry.Build is not null))
                throw new InvalidDataException($"Asset entries cannot declare release or build settings: {entry.Id}.");
        }
        return (file, document.Plugins);
    }

    internal static bool Relative(string? value) => !string.IsNullOrWhiteSpace(value) &&
        !Path.IsPathRooted(value) && !value.Contains('\\') && !value.Contains(':') &&
        value.Split('/').All(part => part is not ("" or "." or "..") && !part.Any(char.IsControl));

    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}\z")]
    private static partial Regex IdPattern();
    [GeneratedRegex(@"\Ahttps://github\.com/[A-Za-z0-9-]+/[A-Za-z0-9_.-]+/?\z")]
    private static partial Regex RepoPattern();
    [GeneratedRegex(@"\Ahttps://github\.com/[A-Za-z0-9-]+/[A-Za-z0-9_.-]+/releases/download/[^/?#]+/[^/?#]+\.zip\z", RegexOptions.IgnoreCase)]
    private static partial Regex ReleasePattern();
    [GeneratedRegex(@"\A[A-Za-z0-9_./-]+\z")]
    private static partial Regex RefPattern();
    [GeneratedRegex(@"\Anet[1-9][0-9]?\.[0-9]+(?:-[a-zA-Z][a-zA-Z0-9.]*)?\z")]
    internal static partial Regex FrameworkPattern();

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]{0,63}\z")]
    internal static partial Regex PropertyPattern();

    internal static bool ValidPropertyValue(string? value) =>
        value is { Length: <= 512 } && !value.Any(char.IsControl);
}
