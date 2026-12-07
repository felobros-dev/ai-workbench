using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace AIWorkbenchForVisualStudio;

internal static class ClaudeSession
{
    internal static string Executable()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var npm = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return new[] { Path.Combine(home, ".local", "bin", "claude.exe"),
            Path.Combine(npm, "npm", "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe") }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
                .Where(Path.IsPathRooted).Select(p => Path.Combine(p, "claude.exe")))
            .FirstOrDefault(File.Exists) ?? throw new InvalidOperationException(UiText.Get("InstallClaudeCodeForWindowsFirst"));
    }

    private static async Task<string> RunAsync(string args, string? input, CancellationToken token)
    {
        using var process = Process.Start(new ProcessStartInfo(Executable(), args) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        }) ?? throw new IOException(UiText.Get("CouldNotStartClaudeCode"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var cancel = timeout.Token.Register(() => { try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } });
        if (input != null) await process.StandardInput.WriteLineAsync(input).ConfigureAwait(false);
        process.StandardInput.Close();
        var output = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
        timeout.Token.ThrowIfCancellationRequested();
        return output;
    }

    internal static async Task VerifyAccountAsync(CancellationToken token)
    {
        var status = JObject.Parse(await RunAsync("auth status --json", null, token).ConfigureAwait(false));
        if ((bool?)status["loggedIn"] != true || (string?)status["authMethod"] != "claude.ai"
            || !string.Equals((string?)status["apiProvider"], "firstParty", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(UiText.Get("SignInWithClaudeAndSelectYourSubscription"));
    }

    internal static async Task<string[]> ModelsAsync(CancellationToken token)
    {
        await VerifyAccountAsync(token).ConfigureAwait(false);
        var output = await RunAsync("-p --input-format stream-json --output-format stream-json --verbose --no-session-persistence",
            "{\"type\":\"control_request\",\"request_id\":\"models\",\"request\":{\"subtype\":\"initialize\"}}", token).ConfigureAwait(false);
        foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
            var response = JObject.Parse(line)["response"];
            if ((string?)response?["request_id"] == "models" && response?["response"]?["models"] is JArray rows)
                return rows.Select(row => (string?)row["value"] ?? "").Where(id => id.Length > 0).Distinct().ToArray();
        }
        throw new IOException(UiText.Get("ClaudeCodeCatalogUnavailable"));
    }
}
