using System.Diagnostics;
using AIWorkbench.Core;
using Newtonsoft.Json.Linq;

internal static class ClaudeUsageChecks
{
    internal static Task Snapshots()
    {
        var now = DateTimeOffset.UtcNow;
        var sample = Sample(now, 0, 100);
        var snapshot = ClaudeUsageSnapshot.Parse(sample) ?? throw new Exception("Missing Claude snapshot");
        if (!snapshot.Usage(now).Text.Contains("5 h: 100%") || !snapshot.Usage(now).Text.Contains("7 g: 0%"))
            throw new Exception("Quota must show remaining percentages including zero and full usage.");
        if (snapshot.Usage(now.AddMinutes(6)).Text.Contains("5 h:") || !snapshot.Usage(now.AddMinutes(6)).Text.Contains("7 g:"))
            throw new Exception("Expired quota window was kept or valid weekly quota was lost.");
        if (snapshot.Usage(now.AddDays(8)).HasData || snapshot.NextReset(now.AddDays(8)) != null)
            throw new Exception("Expired quota must not imply a new 100% allowance.");
        foreach (var value in new JToken[] { JValue.CreateNull(), new JValue("25"), new JValue(-1), new JValue(101), new JValue(double.NaN), new JObject { ["private"] = "ignored" } }) {
            var invalid = Sample(now, 25, 50);
            invalid["rate_limits"]!["five_hour"]!["used_percentage"] = value;
            invalid["rate_limits"]!["seven_day"] = null;
            if (ClaudeUsageSnapshot.Parse(invalid)!.Usage(now).HasData) throw new Exception("Invalid percentage became a quota.");
        }
        foreach (var value in new[] { new JValue(-1), new JValue(253402300800L), new JValue(1.5), new JValue("tomorrow") }) {
            var invalid = Sample(now, 25, 50);
            invalid["rate_limits"]!["five_hour"]!["resets_at"] = value;
            invalid["rate_limits"]!["seven_day"] = null;
            if (ClaudeUsageSnapshot.Parse(invalid)!.Usage(now).HasData) throw new Exception("Invalid reset became a quota.");
        }
        if (ClaudeUsageSnapshot.Parse(new JObject()) != null || ClaudeUsageSnapshot.Parse(new JObject { ["schema"] = long.MaxValue }) != null)
            throw new Exception("Invalid status-line schema accepted.");
        var empty = Sample(now, 25, 50);
        empty["rate_limits"] = new JObject();
        if (ClaudeUsageSnapshot.Parse(empty)!.Usage(now).HasData) throw new Exception("Missing fields must remain unavailable.");
        return Task.CompletedTask;
    }

    internal static JObject Sample(DateTimeOffset now, double five, double seven) => new JObject {
        ["schema"] = 1, ["capturedAt"] = now.ToUnixTimeSeconds(), ["rate_limits"] = new JObject {
            ["five_hour"] = new JObject { ["used_percentage"] = five, ["resets_at"] = now.AddMinutes(5).ToUnixTimeSeconds() },
            ["seven_day"] = new JObject { ["used_percentage"] = seven, ["resets_at"] = now.AddDays(7).ToUnixTimeSeconds() }
        }
    };

    internal static async Task Collector()
    {
        var parent = Directory.CreateTempSubdirectory("AIWorkbench-quote-$-' ");
        string settings, output;
        try {
            using (var collector = new ClaudeUsageCollector(parent.FullName)) {
                settings = collector.SettingsPath; output = collector.SamplePath;
                var config = JObject.Parse(await File.ReadAllTextAsync(settings));
                if (config.Count != 1 || config["statusLine"]?["command"]?.ToString() != collector.Command || config["statusLine"]?["type"]?.ToString() != "command")
                    throw new Exception("Collector must only supply a session-local statusLine setting.");
                var seen = new TaskCompletionSource<ClaudeUsageSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
                collector.Updated += sample => seen.TrySetResult(sample);
                var input = Sample(DateTimeOffset.UtcNow, 25.5, 80);
                input["session_id"] = "private-session-do-not-save";
                input["transcript_path"] = "private-transcript-do-not-save";
                input["prompt"] = "private-prompt-do-not-save";
                input["rate_limits"]!["five_hour"]!["secret"] = "private-secret-do-not-save";
                await RunCollector(collector.Command, input.ToString());
                var snapshot = await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));
                if (snapshot == null || !snapshot.Usage(DateTimeOffset.UtcNow).Text.Contains("74,5%") && !snapshot.Usage(DateTimeOffset.UtcNow).Text.Contains("74.5%"))
                    throw new Exception("Actual PowerShell collector or file notification failed.");
                var raw = await File.ReadAllTextAsync(output);
                if (raw.Contains("private-") || raw.Contains("transcript") || raw.Contains("session_id") || raw.Contains("secret"))
                    throw new Exception("Collector persisted data outside the numeric quota whitelist.");
                await RunCollector(collector.Command, "{}");
                collector.Refresh();
                if (ClaudeUsageSnapshot.Parse(JObject.Parse(await File.ReadAllTextAsync(output)))!.Usage(DateTimeOffset.UtcNow).HasData)
                    throw new Exception("Missing fields retained a prior account quota.");
                await RunCollector(collector.Command, "{'not':'valid-json-for-powershell'}");
                collector.Refresh();
            }
            if (File.Exists(settings) || File.Exists(output)) throw new Exception("Collector session files survived disposal.");
            using var next = new ClaudeUsageCollector(parent.FullName);
            if (next.SamplePath == output || File.Exists(next.SamplePath)) throw new Exception("Sessions must not share previous account samples.");
        } finally { parent.Delete(true); }
    }

    private static async Task RunCollector(string command, string input)
    {
        var start = new ProcessStartInfo("powershell.exe", command.Substring("powershell.exe ".Length)) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var process = Process.Start(start) ?? throw new Exception("PowerShell collector failed to start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        var output = await stdout;
        var error = await stderr;
        if (process.ExitCode != 0 || output.Length != 0 || error.Length != 0)
            throw new Exception("Collector failed: exit=" + process.ExitCode + ", stdout=" + output.Length + ", stderr=" + error);
    }
}
