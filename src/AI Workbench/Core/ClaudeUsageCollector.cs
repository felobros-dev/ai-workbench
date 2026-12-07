using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AIWorkbench.Core;

// A session-scoped statusLine command. No OAuth credentials or transcripts are read.
internal sealed class ClaudeUsageCollector : IDisposable
{
    private readonly object gate = new();
    private readonly string directory;
    private readonly FileSystemWatcher watcher;
    private bool disposed;
    private string? lastJson;
    internal string SettingsPath { get; }
    internal string SamplePath { get; }
    internal string Command { get; }
    internal event Action<ClaudeUsageSnapshot?>? Updated;

    internal ClaudeUsageCollector(string? parent = null)
    {
        parent ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIWorkbench", "ClaudeUsage");
        directory = Path.Combine(Path.GetFullPath(parent), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        SettingsPath = Path.Combine(directory, "settings.json");
        SamplePath = Path.Combine(directory, "quota.json");
        var scriptPath = Path.Combine(directory, "collector.ps1");
        // EncodedCommand keeps paths (spaces, quotes, $, Unicode) out of the parent shell grammar.
        var invocation = "& '" + scriptPath.Replace("'", "''") + "' -OutputPath '" + SamplePath.Replace("'", "''") + "'";
        Command = "powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes(invocation));
        File.WriteAllText(scriptPath, CollectorScript, new UTF8Encoding(true));
        File.WriteAllText(SettingsPath, new JObject {
            ["statusLine"] = new JObject { ["type"] = "command", ["command"] = Command }
        }.ToString(Formatting.None), new UTF8Encoding(false));
        watcher = new FileSystemWatcher(directory, "quota.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
        watcher.Changed += (_, _) => Refresh();
        watcher.Created += (_, _) => Refresh();
        watcher.Deleted += (_, _) => Refresh();
        watcher.Renamed += (_, _) => Refresh();
        watcher.Error += (_, _) => Refresh();
        watcher.EnableRaisingEvents = true;
    }

    internal void Refresh()
    {
        lock (gate) {
            if (disposed) return;
            string? json = null;
            try {
                using var stream = new FileStream(SamplePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length <= 16384) {
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    json = reader.ReadToEnd();
                }
            } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (json == lastJson) return;
            lastJson = json;
            ClaudeUsageSnapshot? sample = null;
            try { if (json != null) sample = ClaudeUsageSnapshot.Parse(JObject.Parse(json)); }
            catch (JsonException) { }
            catch (ArgumentException) { }
            Updated?.Invoke(sample);
        }
    }

    public void Dispose()
    {
        lock (gate) {
            if (disposed) return;
            disposed = true;
            watcher.Dispose();
            Updated = null;
        }
        // Only files in this freshly generated session directory are removed; never recurse.
        try {
            foreach (var path in Directory.EnumerateFiles(directory)) File.Delete(path);
            Directory.Delete(directory);
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private const string CollectorScript = """
param([Parameter(Mandatory=$true)][string]$OutputPath)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$temporaryPath = $null
try {
    $payload = [Console]::In.ReadToEnd() | ConvertFrom-Json
    $sample = @{ schema = 1; capturedAt = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds(); rate_limits = @{} }
    foreach ($name in @('five_hour', 'seven_day')) {
        $window = $payload.rate_limits.$name
        if ($null -eq $window) { continue }
        $used = $window.used_percentage
        $reset = $window.resets_at
        $usedIsNumber = $used -is [int] -or $used -is [long] -or $used -is [double] -or $used -is [decimal]
        $resetIsNumber = $reset -is [int] -or $reset -is [long] -or $reset -is [double] -or $reset -is [decimal]
        if ($usedIsNumber -and $resetIsNumber -and $used -ge 0 -and $used -le 100 -and $reset -gt 0 -and
            $reset -le 253402300799 -and [Math]::Truncate($reset) -eq $reset) {
            $sample.rate_limits[$name] = @{ used_percentage = [double]$used; resets_at = [long]$reset }
        }
    }
    $temporaryPath = $OutputPath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    [IO.File]::WriteAllText($temporaryPath, ($sample | ConvertTo-Json -Compress -Depth 4), [Text.UTF8Encoding]::new($false))
    if ([IO.File]::Exists($OutputPath)) {
        [IO.File]::Replace($temporaryPath, $OutputPath, $OutputPath + '.previous')
        [IO.File]::Delete($OutputPath + '.previous')
    }
    else { [IO.File]::Move($temporaryPath, $OutputPath) }
} catch {
    # Monitoring must never interrupt the official CLI or expose its stdin in an error.
} finally {
    if ($temporaryPath -and [IO.File]::Exists($temporaryPath)) {
        try { [IO.File]::Delete($temporaryPath) } catch { }
    }
}
""";
}
