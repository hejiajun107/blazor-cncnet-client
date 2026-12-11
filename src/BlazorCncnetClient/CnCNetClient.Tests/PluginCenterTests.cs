using System.IO.Compression;
using System.Net;
using System.Text;
using BlazorCncnetClient.Infrastructure.Plugins;
using CnCNetClient.Core;
using CnCNetClient.Tools;
using Xunit;

namespace CnCNetClient.Tests;

public sealed class PluginCenterTests : IDisposable
{
    private const string Repo = "https://github.com/owner/sample";
    private const string Release = Repo + "/releases/download/v1.0.0/plugin.zip";
    private const string Descriptor = "[Plugin]\nId=sample\nApiVersion=2\nStyle=plugin.css\n";
    private readonly string _root = Directory.CreateTempSubdirectory("cncnet-center-").FullName;
    private readonly PluginCenterDefinitionService _definitions;

    public PluginCenterTests()
    {
        _definitions = new(_root, Path.Combine(_root, "Resources"), Path.Combine(_root, "Client"));
        Write("Resources/ClientDefinitions.ini", "; keep\n[UI]\nHiddenMenus=extras\n\n[Plugins]\nother=Plugins/other ; keep\n");
    }

    [Fact]
    public void CatalogUsesLocalPriorityAndLanguageFallback()
    {
        Write("Resources/ClientDefinitions.ini", "[PluginCenter]\nListPath=custom/local.json\nAllowBuild=false\nBuildTimeoutSeconds=30\n");
        string catalog = """
            {"schemaVersion":1,"plugins":[{"id":"sample","name":{"en":"Sample"},"repo":"https://github.com/owner/sample"}]}
            """;
        string resources = Write("Resources/PluginCenter/plugin-catalog.json", catalog);
        var service = new PluginCenterCatalogService(_definitions);
        Assert.Equal(resources, service.Load().Path);
        string packaged = Write("ClientApp/PluginCenter/plugin-catalog.json", catalog);
        Assert.Equal(packaged, service.Load().Path);
        string custom = Write("custom/local.json", catalog);
        var result = service.Load();
        Assert.Equal(custom, result.Path);
        Assert.Equal("Sample", Assert.Single(result.Entries).Name.In(true));
        Assert.False(_definitions.Options.AllowBuild);
        Assert.Equal(30, _definitions.Options.BuildTimeoutSeconds);
    }

    [Fact]
    public void BundledCatalogIsValid()
    {
        string destination = Path.Combine(_root, "ClientApp", "PluginCenter", "plugin-catalog.json");
        Directory.CreateDirectory(Path.GetDirectoryName(destination));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "plugin-catalog.json"), destination);
        var entries = new PluginCenterCatalogService(_definitions).Load().Entries;
        Assert.Contains(entries, entry => entry.Id == "tips");
        Assert.Contains(entries, entry => entry is { Id: "video-bg", Asset: true });
        Assert.Contains(entries, entry => entry is { Id: "sakura", Asset: true });
        Assert.Contains(entries, entry => entry.Id == "vera20k-renderer");
    }

    [Theory]
    [InlineData("""{"id":"sample","repo":"https://github.com/owner/sample"}""")]
    [InlineData("""{"id":"sample","name":{"en":"Sample"},"repo":"https://github.com.evil.test/owner/sample"}""")]
    [InlineData("""{"id":"sample","name":{"en":"Sample"},"repo":"https://github.com/owner/sample","release":{"url":"https://github.com/other/project/releases/download/v1/p.zip"}}""")]
    [InlineData("""{"id":"sample","name":{"en":"Sample"},"repo":"https://github.com/owner/sample","asset":true,"build":{"project":"a.csproj","targetFramework":"net10.0"}}""")]
    [InlineData("""{"id":"sample","name":{"en":"Sample"},"repo":"https://github.com/owner/sample"},{"id":"SAMPLE","name":{"en":"Dupe"},"repo":"https://github.com/owner/dupe"}""")]
    public void RejectsInvalidCatalogEntries(string entries)
    {
        Write("Resources/PluginCenter/plugin-catalog.json", """{"schemaVersion":1,"plugins":[""" + entries + "]}");
        Assert.Throws<InvalidDataException>(() => new PluginCenterCatalogService(_definitions).Load());
    }

    [Fact]
    public void MainMenuVisibilityDefaultsToVisibleAndHonorsIni()
    {
        Assert.True(MainMenuConfiguration.IsVisible(null, "plugincenter"));
        var ini = new IniFile(Write("Resources/MainMenu.ini", "[btnplugincenter]\nVisible=0"));
        Assert.False(MainMenuConfiguration.IsVisible(ini, "plugincenter"));
    }

    [Theory]
    [InlineData("../escaped.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("C:/absolute.txt")]
    [InlineData("normal/../escape.txt")]
    [InlineData("normal/COM1.txt")]
    [InlineData("normal/target.txt ")]
    public async Task RejectsUnsafeArchivePaths(string path)
    {
        using var archive = OpenZip(Zip((path, "x")));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            GitHubSourceService.ExtractZipAsync(archive, Path.Combine(_root, "extract"), 1024, 10, default));
    }

    [Fact]
    public async Task RejectsArchiveSymlinks()
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            archive.CreateEntry("file").ExternalAttributes = unchecked((int)0xA0000000);
        using var zip = OpenZip(memory.ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            GitHubSourceService.ExtractZipAsync(zip, Path.Combine(_root, "extract"), 1024, 10, default));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(10, 1)]
    public async Task EnforcesArchiveLimits(int bytes, int entries)
    {
        using var archive = OpenZip(Zip(("one", "12"), ("two", "12")));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            GitHubSourceService.ExtractZipAsync(archive, Path.Combine(_root, "extract"), bytes, entries, default));
    }

    [Fact]
    public void SdkListRequiresCompatibleMajor()
    {
        Assert.False(DotNetBuildService.SupportsSdk(["9.0.400 [C:\\sdk]", "10.0.111 text"], "net10.0"));
        Assert.True(DotNetBuildService.SupportsSdk(["10.0.100 [C:\\Program Files\\dotnet\\sdk]"], "net10.0-windows"));
        Assert.True(DotNetBuildService.SupportsSdk(["11.0.100-preview.1 [/dotnet/sdk]"], "net10.0"));
    }

    [Theory]
    [InlineData("wrong", 2)]
    [InlineData("sample", 1)]
    public void RejectsMismatchedDescriptor(string id, int api)
    {
        string file = Write("payload/plugin.ini", $"[Plugin]\nId={id}\nApiVersion={api}\nStyle=plugin.css\n");
        Assert.Throws<PluginPackageException>(() => PluginInstallService.ValidatePayload(Path.GetDirectoryName(file), "sample"));
    }

    [Fact]
    public void IniUpdatePreservesCommentEncodingAndUnrelatedSections()
    {
        var encoding = new UnicodeEncoding(false, true);
        string ini = "; 中文\r\n[Plugins] ; plugin registration\r\nother=Plugins/other\r\nsample=old ; kept\n[UI]\r\nHiddenMenus=sample";
        byte[] initial = [.. encoding.GetPreamble(), .. encoding.GetBytes(ini)];
        byte[] installed = PluginCenterIni.Set(initial, "sample", "Plugins/sample");
        Assert.Equal(ini.Replace("sample=old", "sample=Plugins/sample"), encoding.GetString(installed.AsSpan(2)));
        byte[] removed = PluginCenterIni.Set(installed, "sample", null);
        Assert.Equal(ini.Replace("sample=old ; kept", "; kept"), encoding.GetString(removed.AsSpan(2)));
    }

    [Fact]
    public void MarkdownEscapesRawHtmlAndRestrictsLinks()
    {
        string html = new MarkdownRenderer().Render("""
            # Readme

            <script>alert(1)</script><img src=x onerror="alert(1)">

            [unsafe](javascript:alert%281%29) [entity](javascript&#x3a;alert)
            <ftp://example.com/demo> <person@example.com>

            [docs](guide.md) ![picture](https://example.com/item.jpg)
            """, new Uri("https://raw.githubusercontent.com/owner/sample/main/README.md"));
        Assert.Contains("<h1>Readme</h1>", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("href=\"javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=\"ftp:", html);
        Assert.DoesNotContain("href=\"mailto:", html);
        Assert.Contains("href=\"https://raw.githubusercontent.com/owner/sample/main/guide.md\"", html);
        Assert.Contains("href=\"https://example.com/item.jpg\"", html);
    }

    [Fact]
    public async Task InstallsValidReleaseWithoutSdkThenBacksUpAndUninstalls()
    {
        Write("Resources/ClientDefinitions.ini", "; keep\n[PluginCenter]\nAllowBuild=false\n[Plugins]\nother=Plugins/other\n");
        var entry = Entry(new(Release), new("unused.csproj", null, "net99.0", null, null));
        using var github = new GitHubSourceService(new FakeGitHub(uri =>
        {
            if (uri.Host == "github.com")
                return new(HttpStatusCode.Redirect) { Headers = { Location = new("https://release-assets.githubusercontent.com/example/package") } };
            Assert.Equal("release-assets.githubusercontent.com", uri.Host);
            return Bytes(Zip(("package/plugin.ini", Descriptor), ("package/plugin.css", "body {}")));
        }));
        var state = new PluginCenterStateStore(_definitions);
        var service = new PluginInstallService(_definitions, github, new(_definitions), state);
        await service.InstallAsync(entry, _ => { }, _ => { }, default);
        Assert.Equal(Release, service.InstalledSource(entry, state.Read()));
        await service.InstallAsync(entry, _ => { }, _ => { }, default);
        Assert.Single(Directory.GetDirectories(Path.Combine(_root, "Client", "plugin-center", "backup")));
        await service.UninstallAsync(entry, default);
        Assert.Empty(state.Read());
        Assert.False(Directory.Exists(Path.Combine(_root, "Plugins", "sample")));
        Assert.DoesNotContain("sample=Plugins/sample", File.ReadAllText(_definitions.DefinitionsPath));
        Assert.Contains("other=Plugins/other", File.ReadAllText(_definitions.DefinitionsPath));
    }

    [Fact]
    public async Task InstallsResourceAssetWithoutSdk()
    {
        Write("Resources/ClientDefinitions.ini", "; keep\n[PluginCenter]\nAllowBuild=false\n[Plugins]\nother=Plugins/other\n");
        var entry = Entry(asset: true);
        using var github = new GitHubSourceService(new FakeGitHub(uri => uri.Host switch
        {
            "codeload.github.com" => Bytes(Zip(("sample-main/plugin.ini", Descriptor), ("sample-main/plugin.css", "body {}"))),
            _ => throw new InvalidOperationException("Unexpected host.")
        }));
        var state = new PluginCenterStateStore(_definitions);
        var service = new PluginInstallService(_definitions, github, new(_definitions), state);
        await service.InstallAsync(entry, _ => { }, _ => { }, default);
        Assert.True(File.Exists(Path.Combine(_root, "Plugins", "sample", "plugin.css")));
        Assert.Equal(entry.SourceUrl.AbsoluteUri, service.InstalledSource(entry, state.Read()));
    }

    [Fact]
    public async Task RejectsUntrustedRedirectAndLeavesExistingCache()
    {
        var entry = Entry();
        int calls = 0;
        using var github = new GitHubSourceService(new FakeGitHub(_ =>
        {
            calls++;
            return new(HttpStatusCode.Redirect) { Headers = { Location = new("https://example.com/untrusted") } };
        }));
        var service = new PluginInstallService(_definitions, github, new(_definitions), new(_definitions));
        string cached = Write("Client/plugin-center/cache/sample/keep.txt", "keep");
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(entry, _ => { }, default));
        Assert.Equal(1, calls);
        Assert.True(File.Exists(cached));
    }

    [Fact]
    public async Task FallsBackToActualDotnetBuild()
    {
        var entry = Entry(new(Release), new("Sample.csproj", "Release", "net10.0", null, null));
        using var github = new GitHubSourceService(new FakeGitHub(uri => uri.Host switch
        {
            "github.com" => Bytes(Zip(("broken.txt", "missing plugin.ini"))),
            "raw.githubusercontent.com" => new() { Content = new StringContent("# Sample README") },
            "codeload.github.com" => Bytes(Zip(
                ("sample-main/Sample.csproj", """
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup>
                      <ItemGroup>
                        <None Update="plugin.ini" CopyToPublishDirectory="PreserveNewest" />
                        <None Update="plugin.css" CopyToPublishDirectory="PreserveNewest" />
                      </ItemGroup>
                    </Project>
                    """),
                ("sample-main/plugin.ini", Descriptor), ("sample-main/plugin.css", "body {}"))),
            _ => throw new InvalidOperationException("Unexpected host.")
        }));
        var state = new PluginCenterStateStore(_definitions);
        var service = new PluginInstallService(_definitions, github, new(_definitions), state);
        Assert.Equal("# Sample README", await github.ReadReadmeAsync(entry, "README.md", default));
        var lines = new List<string>();
        await service.InstallAsync(entry, lines.Add, path => Assert.EndsWith(".log", path), default);
        Assert.Contains(lines, line => line.Contains("Building from source.", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(_root, "Plugins", "sample", "Sample.dll")));
        Assert.Equal(entry.SourceUrl.AbsoluteUri, service.InstalledSource(entry, state.Read()));
    }

    private static PluginCenterEntry Entry(PluginRelease release = null, PluginBuild build = null, bool asset = false) =>
        new("sample", new(null, "Sample"), null, Repo, null, "Author", null, null, null, null, null, release, build, asset);

    private static HttpResponseMessage Bytes(byte[] bytes) => new() { Content = new ByteArrayContent(bytes) };
    private static ZipArchive OpenZip(byte[] bytes) => new(new MemoryStream(bytes), ZipArchiveMode.Read);

    private static byte[] Zip(params (string Name, string Contents)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(file.Name).Open());
                writer.Write(file.Contents);
            }
        }
        return stream.ToArray();
    }

    private string Write(string name, string text)
    {
        string path = Path.GetFullPath(name, _root);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class FakeGitHub(Func<Uri, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request.RequestUri));
    }
}
