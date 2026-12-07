using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AIWorkbenchForVisualStudio.Core;

public sealed class CodexProcess : IDisposable
{
    private readonly Process process;
    private int disposed;
    public RpcConnection Rpc { get; }
    public string Executable { get; }
    public bool AutoQuestionsEnabled { get; }
    public CodexProcess(string executable, string workspace, string? isolatedHome = null, bool autoQuestions = false)
    {
        Executable = executable;
        AutoQuestionsEnabled = autoQuestions;
        var arguments = "app-server --listen stdio:// -c analytics.enabled=false -c model_provider=openai";
        if (autoQuestions) arguments += " -c features." + AutoInteraction.Feature + "=true";
        var start = new ProcessStartInfo(executable, arguments) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workspace,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        if (isolatedHome != null) start.EnvironmentVariables["CODEX_HOME"] = isolatedHome;
        process = Process.Start(start) ?? throw new IOException(UiText.Get("UnableToStartCodex"));
        var input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { NewLine = "\n" };
        Rpc = new RpcConnection(process.StandardOutput, input);
        _ = DrainErrorsAsync();
    }
    private async Task DrainErrorsAsync()
    {
        try { while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) != null) { } }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }
    public static string FindExecutable(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var full = Path.GetFullPath(configured);
            if (!File.Exists(full) || !full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException(UiText.Get("SetTheCodexExePathInToolsOptions"));
            return full;
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var root = dir.Trim('"');
            var direct = Path.Combine(root, "codex.exe");
            if (File.Exists(direct)) return direct;
            var npm = FindNpmBinary(root);
            if (npm != null) return npm;
        }
        var fallback = FindNpmBinary(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
        if (fallback != null) return fallback;
        throw new FileNotFoundException(UiText.Get("CodexCLINotFoundInstallTheOfficialCLI"));
    }
    private static string? FindNpmBinary(string root)
    {
        var package = Path.Combine(root, "node_modules", "@openai", "codex");
        if (!Directory.Exists(package)) return null;
        var bases = new[] { Path.Combine(package, "node_modules", "@openai", "codex-win32-x64", "vendor"), Path.Combine(package, "vendor") };
        foreach (var b in bases)
            foreach (var tail in new[] { "bin", "codex" })
            {
                var path = Path.Combine(b, "x86_64-pc-windows-msvc", tail, "codex.exe");
                if (File.Exists(path)) return path;
            }
        return null;
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Rpc.Dispose();
        try { process.StandardInput.Close(); } catch (InvalidOperationException) { }
        catch (IOException) { }
        _ = Task.Run(() => {
            try { if (!process.WaitForExit(2000)) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally { process.Dispose(); }
        });
    }
}
