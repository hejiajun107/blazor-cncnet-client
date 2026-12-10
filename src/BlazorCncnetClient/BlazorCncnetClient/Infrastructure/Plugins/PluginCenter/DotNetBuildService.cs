using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace BlazorCncnetClient.Infrastructure.Plugins;

public sealed partial class DotNetBuildService(PluginCenterDefinitionService definitions)
{
    public static bool SupportsSdk(IEnumerable<string> lines, string framework)
    {
        if (!PluginCenterCatalogService.FrameworkPattern().IsMatch(framework)) return false;
        int major = int.Parse(framework.AsSpan(3, framework.IndexOf('.') - 3));
        return lines.Select(line => SdkLine().Match(line))
            .Any(match => match.Success && int.Parse(match.Groups[1].Value) >= major);
    }

    [GeneratedRegex(@"^\s*(\d{1,2})\.\d+\.\d+(?:-[^\s]+)?\s+\[.+\]\s*$")]
    private static partial Regex SdkLine();

    public async Task CheckSdkAsync(string framework, Action<string> report, CancellationToken token)
    {
        var lines = new List<string>();
        try
        {
            int code = await RunAsync(["--list-sdks"], definitions.InstallPath, TimeSpan.FromSeconds(20), line =>
            {
                lines.Add(line);
                report(line);
            }, token);
            if (code == 0 && SupportsSdk(lines, framework)) return;
        }
        catch (Win32Exception) { }
        throw new InvalidOperationException($"A .NET SDK for {framework} or newer is required. https://dotnet.microsoft.com/download");
    }

    public async Task PublishAsync(PluginBuild build, string repository, string output, Action<string> report, CancellationToken token)
    {
        string project = PluginCenterFiles.Resolve(repository, build.Project);
        PluginCenterFiles.RejectLinks(project);
        if (!File.Exists(project)) throw new InvalidDataException($"Build project not found: {build.Project}");
        string[] args = ["publish", project, "-c", build.Configuration ?? "Release", "-f", build.TargetFramework, "-o", output, "--nologo"];
        int code = await RunAsync(args, repository, TimeSpan.FromSeconds(definitions.Options.BuildTimeoutSeconds), report, token);
        if (code != 0) throw new InvalidOperationException($"dotnet publish exited with code {code}.");
    }

    private static async Task<int> RunAsync(string[] args, string directory, TimeSpan timeout, Action<string> report,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        // Keep MSBuild worker processes scoped to this invocation.
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        foreach (string argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet.");
        using var killOnCancel = deadline.Token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });
        var logLock = new object();
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(deadline.Token), DrainAsync(process.StandardOutput), DrainAsync(process.StandardError));
            deadline.Token.ThrowIfCancellationRequested();
            return process.ExitCode;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException($"dotnet exceeded the {timeout.TotalSeconds:0}-second timeout.");
        }

        async Task DrainAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync(deadline.Token) is { } line)
            {
                lock (logLock) report(line);
            }
        }
    }
}
