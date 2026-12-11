using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BlazorCncnetClient.Infrastructure.Plugins;

internal static class PluginCenterFiles
{
    public static string Resolve(string root, string relative)
    {
        if (!PluginCenterCatalogService.Relative(relative))
            throw new InvalidDataException("Invalid relative plugin path.");
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(relative, prefix);
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Plugin path leaves its directory.");
        return path;
    }

    public static void RejectLinks(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("Plugin directories and files must not be links.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    public static void CopyTree(string source, string destination)
    {
        RejectLinks(source);
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            RejectLinks(file);
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }
        foreach (string directory in Directory.EnumerateDirectories(source))
            CopyTree(directory, Path.Combine(destination, Path.GetFileName(directory)));
    }

    public static byte[]? Read(string path)
    {
        RejectLinks(path);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    public static void Write(string path, byte[]? contents)
    {
        RejectLinks(path);
        if (contents is null)
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, contents);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static bool CleanDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return !Directory.Exists(path);
    }
}

public sealed record PluginCenterInstallation(string InstalledPath, string SourceUrl, DateTimeOffset BuiltAt, bool Enabled);

public sealed class PluginCenterStateStore(PluginCenterDefinitionService definitions)
{
    private sealed record Document(int SchemaVersion, Dictionary<string, PluginCenterInstallation> Plugins);
    internal string StatePath => Path.Combine(definitions.DataPath, "state.json");
    public IReadOnlyDictionary<string, PluginCenterInstallation> Read() => Parse(PluginCenterFiles.Read(StatePath));

    internal static Dictionary<string, PluginCenterInstallation> Parse(byte[]? content)
    {
        if (content is null) return new(StringComparer.OrdinalIgnoreCase);
        var document = JsonSerializer.Deserialize<Document>(content, PluginCenterCatalogService.Json);
        if (document is not { SchemaVersion: 1, Plugins: not null })
            throw new InvalidDataException("Invalid plugin center state.");
        return new(document.Plugins, StringComparer.OrdinalIgnoreCase);
    }

    internal static byte[] Encode(Dictionary<string, PluginCenterInstallation> entries) =>
        JsonSerializer.SerializeToUtf8Bytes(new Document(1, entries), PluginCenterCatalogService.Json);

    /// <summary>上次显示“清单离线维护”提醒的时间；从未提醒过时返回 null。</summary>
    public DateTimeOffset? LastCatalogReminder()
    {
        try
        {
            return DateTimeOffset.TryParse(File.ReadAllText(ReminderPath), out var value) ? value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    public void RecordCatalogReminder()
    {
        try
        {
            Directory.CreateDirectory(definitions.DataPath);
            File.WriteAllText(ReminderPath, DateTimeOffset.UtcNow.ToString("O"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string ReminderPath => Path.Combine(definitions.DataPath, "catalog-reminder.txt");
}

public static class PluginCenterIni
{
    public static byte[] Set(byte[] original, string id, string? path)
    {
        // Keep the file encoding, mixed line endings, unrelated keys, and comments as written.
        using var stream = new MemoryStream(original);
        using var reader = new StreamReader(stream);
        string text = reader.ReadToEnd();
        var encoding = reader.CurrentEncoding;
        byte[] bom = encoding.GetPreamble();
        if (!original.AsSpan().StartsWith(bom)) bom = [];
        var lines = Regex.Matches(text, @"[^\r\n]*(?:\r\n|\n|\r)|[^\r\n]+$").Select(m => m.Value).ToList();
        string newline = Regex.Match(text, @"\r\n|\n|\r").Value;
        if (newline.Length == 0) newline = Environment.NewLine;
        bool inside = false;
        bool written = false;
        int insertAt = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i].Trim();
            string content = line.Split(';', 2)[0].Trim();
            if (content.StartsWith('[') && content.EndsWith(']'))
            {
                if (inside) insertAt = i;
                inside = content.Equals("[Plugins]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            int equals = line.IndexOf('=');
            if (!inside || line.StartsWith(';') || equals < 0 ||
                !line[..equals].Trim().Equals(id, StringComparison.OrdinalIgnoreCase))
                continue;
            string ending = Regex.Match(lines[i], @"(?:\r\n|\n|\r)$").Value;
            string existing = lines[i][..(lines[i].Length - ending.Length)];
            int commentStart = existing.IndexOf(';');
            string comment = commentStart < 0 ? "" : existing[commentStart..];
            if (path is not null && !written)
            {
                int valueStart = existing.IndexOf('=') + 1;
                while (valueStart < existing.Length && existing[valueStart] is ' ' or '\t') valueStart++;
                lines[i] = existing[..valueStart] + path + (comment.Length == 0 ? "" : " " + comment) + ending;
                written = true;
            }
            else
            {
                // Preserve inline comments as stand-alone comments when the key is removed.
                if (comment.Length > 0) lines[i] = comment + ending;
                else lines.RemoveAt(i--);
            }
        }
        if (inside) insertAt = lines.Count;
        if (path is not null && !written)
        {
            if (insertAt < 0)
            {
                if (lines.Count > 0)
                {
                    AddTerminator(lines, lines.Count, newline);
                    if (lines[^1].Trim().Length > 0) lines.Add(newline);
                }
                lines.Add("[Plugins]" + newline);
                insertAt = lines.Count;
            }
            AddTerminator(lines, insertAt, newline);
            lines.Insert(insertAt, $"{id}={path}{newline}");
        }
        return [.. bom, .. encoding.GetBytes(string.Concat(lines))];
    }

    private static void AddTerminator(List<string> lines, int index, string ending)
    {
        if (index > 0 && !lines[index - 1].EndsWith('\r') && !lines[index - 1].EndsWith('\n'))
            lines[index - 1] += ending;
    }
}
