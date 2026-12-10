using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Memory;

namespace BlazorCncnetClient.Infrastructure.Plugins;

public sealed class GitHubSourceService : IDisposable
{
    public const int MaxArchiveBytes = 200 * 1024 * 1024;
    private const int MaxReadmeBytes = 2 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly MemoryCache _readmes = new(new MemoryCacheOptions { SizeLimit = 16 * 1024 * 1024 });

    public GitHubSourceService(PluginCenterDefinitionService definitions)
        : this(CreateHandler(definitions.Options)) { }

    public GitHubSourceService(HttpMessageHandler handler) => _http = new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    private static HttpClientHandler CreateHandler(PluginCenterOptions options)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        if (Uri.TryCreate(options.ProxyUrl, UriKind.Absolute, out var proxy) && proxy.Scheme is "http" or "https")
            handler.Proxy = new WebProxy(proxy);
        return handler;
    }

    public async Task<string> ReadReadmeAsync(PluginCenterEntry plugin, string path, CancellationToken token)
    {
        Uri uri = plugin.ReadmeUrl(path);
        if (_readmes.TryGetValue(uri, out string? cached) && cached is not null)
            return cached;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        using var response = await GetAsync(uri, false, deadline.Token);
        using var memory = new MemoryStream();
        await ReadAsync(response, memory, MaxReadmeBytes, deadline.Token);
        string text = Encoding.UTF8.GetString(memory.GetBuffer(), 0, checked((int)memory.Length)).TrimStart('\uFEFF');
        _readmes.Set(uri, text, new MemoryCacheEntryOptions { Size = Math.Max(1, text.Length * 2), AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(20) });
        return text;
    }

    public async Task ExtractAsync(Uri uri, string destination, bool release, CancellationToken token)
    {
        string archive = destination + ".zip";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            using (var response = await GetAsync(uri, release, deadline.Token))
            await using (var file = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await ReadAsync(response, file, MaxArchiveBytes, deadline.Token);
            using var zip = OpenZip(archive);
            await ExtractZipAsync(zip, destination, MaxArchiveBytes, 20_000, deadline.Token);
        }
        finally
        {
            if (File.Exists(archive)) File.Delete(archive);
        }
    }

    private static ZipArchive OpenZip(string path)
    {
        try { return ZipFile.OpenRead(path); }
        catch (InvalidDataException) { throw new PluginPackageException("The downloaded file is not a valid ZIP archive."); }
    }

    public static async Task ExtractZipAsync(ZipArchive zip, string destination, long maxBytes, int maxEntries, CancellationToken token)
    {
        if (zip.Entries.Count > maxEntries || zip.Entries.Sum(entry => (decimal)entry.Length) > maxBytes)
            throw new InvalidDataException("ZIP exceeds the extraction limit.");

        Directory.CreateDirectory(destination);
        var extracted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long remaining = maxBytes;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            // Reject Unix symlinks and Windows junction/reparse metadata before touching the destination.
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 ||
                ((FileAttributes)entry.ExternalAttributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("ZIP contains a link.");
            string path = entry.FullName.TrimEnd('/');
            if (!PluginCenterCatalogService.Relative(path) || path.Split('/').Any(part =>
                part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(['<','>','"','|','?','*']) >= 0 || IsReserved(part)))
                throw new InvalidDataException("ZIP contains an invalid path.");
            string target = PluginCenterFiles.Resolve(destination, path);
            if (!extracted.Add(target)) throw new InvalidDataException("ZIP contains duplicate paths.");
            if (entry.FullName.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            remaining -= await CopyAsync(input, output, remaining, token);
        }
    }

    internal static bool IsReserved(string part)
    {
        string name = part.Split('.')[0].ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" ||
            (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal)) &&
                "123456789¹²³".Contains(name[3]));
    }

    private async Task<HttpResponseMessage> GetAsync(Uri uri, bool release, CancellationToken token)
    {
        for (int redirects = 0; redirects <= 5; redirects++)
        {
            if (!Allowed(uri, release)) throw new InvalidDataException("The download redirected outside the allowed GitHub hosts.");
            var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
            {
                uri = new Uri(uri, location);
                response.Dispose();
                continue;
            }
            if (response.IsSuccessStatusCode) return response;
            var status = response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"GitHub returned HTTP {(int)status}.", null, status);
        }
        throw new HttpRequestException("Too many GitHub redirects.");
    }

    private static bool Allowed(Uri uri, bool release) => uri.IsAbsoluteUri && uri.Scheme == "https" &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 && (uri.Host is "github.com" or "codeload.github.com" or "raw.githubusercontent.com" ||
        (release && uri.Host is ("release-assets.githubusercontent.com" or "objects.githubusercontent.com")));

    private static async Task ReadAsync(HttpResponseMessage response, Stream output, int maxBytes, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > maxBytes) throw new InvalidDataException("GitHub response exceeds the download limit.");
        await using var input = await response.Content.ReadAsStreamAsync(token);
        await CopyAsync(input, output, maxBytes, token);
    }

    private static async Task<long> CopyAsync(Stream input, Stream output, long limit, CancellationToken token)
    {
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, token)) != 0)
        {
            total += read;
            if (total > limit) throw new InvalidDataException("Download or ZIP data exceeds the configured size limit.");
            await output.WriteAsync(buffer.AsMemory(0, read), token);
        }
        return total;
    }

    public void Dispose()
    {
        _http.Dispose();
        _readmes.Dispose();
    }
}
