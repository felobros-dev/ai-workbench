using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AIWorkbenchForVisualStudio.Core;

namespace AIWorkbenchForVisualStudio;

internal static class OfficialAgent
{
    private static string Executable(AiService service)
    {
        if (!Providers.OfficialCli(service)) throw new ArgumentOutOfRangeException(nameof(service));
        bool grok = service == AiService.GrokBuild;
        var preferred = grok ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".grok", "bin") :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin");
        var dirs = new[] { preferred }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        var name = grok ? "grok.exe" : "agy.exe";
        return dirs.Select(d => d.Trim('"')).Where(Path.IsPathRooted).Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException(UiText.Get("OfficialAgentMissing") + " (" + name + ")");
    }

    // Only the child environment changes. Keep subscription credentials separate from API credentials.
    internal static SortedDictionary<string, string> EnvironmentFor(AiService service)
    {
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry item in Environment.GetEnvironmentVariables()) {
            var name = (string)item.Key;
            if (service == AiService.GrokBuild && (name.StartsWith("GROK_", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("XAI_API_KEY", StringComparison.OrdinalIgnoreCase))) continue;
            if (service == AiService.Antigravity && new[] { "GEMINI_API_KEY", "GOOGLE_API_KEY", "AGY_ADC_AUTH" }.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            env[name] = (string)item.Value!;
        }
        if (service == AiService.GrokBuild) {
            var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIWorkbenchForVisualStudio", "Grok");
            Directory.CreateDirectory(home);
            env["GROK_HOME"] = home;
        }
        return env;
    }

    private static ProcessStartInfo StartInfo(AiService service, string args)
    {
        var start = new ProcessStartInfo(Executable(service), args) {
            UseShellExecute = false, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        start.EnvironmentVariables.Clear();
        foreach (var kv in EnvironmentFor(service)) start.EnvironmentVariables[kv.Key] = kv.Value;
        return start;
    }

    internal static void Login(AiService service)
    {
        var start = StartInfo(service, service == AiService.GrokBuild ? "login" : "acp --login");
        Process.Start(start)?.Dispose();
    }

    internal static string Command(AiService service, string model)
    {
        if (!Regex.IsMatch(model, @"\A[a-zA-Z0-9][a-zA-Z0-9._-]*\z") || !Providers.AcceptsModel(service, model))
            throw new ArgumentException(UiText.Get("SelectOrEnterAModel"));
        return "\"" + Executable(service) + "\" --model " + model;
    }

    internal static async Task<string[]> ModelsAsync(AiService service, CancellationToken token)
    {
        var start = StartInfo(service, "models");
        start.CreateNoWindow = start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        using var process = Process.Start(start) ?? throw new IOException(UiText.Get("OfficialAgentMissing"));
        process.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var cancel = timeout.Token.Register(() => { try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } });
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(output, error, Task.Run(() => process.WaitForExit())).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (timeout.IsCancellationRequested || process.ExitCode != 0) throw new IOException(UiText.Get("AgentCatalogFailed"));
        var models = ParseModels(service, await output.ConfigureAwait(false));
        if (models.Length == 0) throw new IOException(UiText.Get("AgentCatalogFailed"));
        return models;
    }

    internal static string[] ParseModels(AiService service, string output)
    {
        var plain = Regex.Replace(output, @"\x1b\[[0-9;]*[a-zA-Z]", "");
        return Regex.Matches(plain, @"(?<![\w./-])(?:gemini|grok)-[a-zA-Z0-9][a-zA-Z0-9._-]*", RegexOptions.IgnoreCase)
            .Cast<Match>().Select(m => m.Value.TrimEnd('.')).Where(id => Providers.AcceptsModel(service, id)).Distinct().ToArray();
    }
}
