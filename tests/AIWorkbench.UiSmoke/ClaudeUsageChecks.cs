using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AIWorkbench;
using AIWorkbench.Core;
using Newtonsoft.Json.Linq;

internal static class ClaudeUsageChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Invoke(object target, string name, params object?[] args) => target.GetType().GetMethod(name, Private)!.Invoke(target, args);
    private static object? Field(object target, string name) => target.GetType().GetField(name, Private)!.GetValue(target);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    internal static void Run()
    {
        var preferences = new ClientPreferences { Service = AiService.ClaudeWeb };
        using var pane = (WorkbenchToolWindowControl)Activator.CreateInstance(typeof(WorkbenchToolWindowControl), Private, null,
            new object?[] { preferences, null }, null)!;
        var label = (TextBlock)pane.FindName("ProviderUsageLabel");
        var refresh = (Button)pane.FindName("UsageRefreshButton");
        pane.GetType().GetField("claudeAuthenticated", Private)!.SetValue(pane, true);
        var arguments = (string)Invoke(pane, "PrepareClaudeUsage")!;
        Check(arguments.StartsWith(" --settings \"") && !label.Text.Contains("%"), "Claude must wait for actual quota data.");
        var collector = Field(pane, "claudeUsageCollector")!;
        var snapshotType = pane.GetType().Assembly.GetType("AIWorkbench.Core.ClaudeUsageSnapshot", true)!;
        object Parse(JObject sample) => snapshotType.GetMethod("Parse", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { sample })!;
        JObject Sample(long reset) => new JObject {
            ["schema"] = 1, ["capturedAt"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ["rate_limits"] = new JObject {
                ["five_hour"] = new JObject { ["used_percentage"] = 25, ["resets_at"] = reset },
                ["seven_day"] = new JObject { ["used_percentage"] = 40, ["resets_at"] = reset }
            }
        };
        var sample = Parse(Sample(DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()));
        Invoke(pane, "ApplyClaudeUsage", collector, sample);
        Check(label.Text.Contains("5 h: 75%") && label.Text.Contains("7 g: 60%"), "Claude quotas not shown in the bottom footer.");
        Check(((TextBlock)pane.FindName("TokenLabel")).Visibility == Visibility.Collapsed, "Codex quota must not overlap Claude.");

        Invoke(pane, "SuspendClaudeUsage");
        Invoke(pane, "ApplyClaudeUsage", collector, sample);
        Check(!label.Text.Contains("%") && !refresh.IsEnabled && label.Text.Contains("salva"), "Sign-in must hide the previous account's quota.");
        Invoke(pane, "PrepareClaudeUsage");
        var current = Field(pane, "claudeUsageCollector")!;
        Invoke(pane, "ApplyClaudeUsage", collector, sample);
        Check(!label.Text.Contains("%"), "An earlier session's callback overwrote the new session.");
        Invoke(pane, "ApplyClaudeUsage", current, sample);
        var missing = Sample(DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds());
        missing["rate_limits"] = new JObject();
        Invoke(pane, "ApplyClaudeUsage", current, Parse(missing));
        Check(!label.Text.Contains("%"), "Missing Claude counters retained an earlier quota.");

        Invoke(pane, "ApplyClaudeUsage", current, Parse(Sample(DateTimeOffset.UtcNow.AddSeconds(1).ToUnixTimeSeconds())));
        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (label.Text.Contains("%") && DateTime.UtcNow < deadline) {
            var frame = new DispatcherFrame();
            pane.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(20);
        }
        Check(!label.Text.Contains("%"), "Expired Claude quotas must clear automatically without inventing a fresh allowance.");

        preferences.Service = AiService.OpenAiApi;
        Invoke(pane, "UpdateControls");
        Invoke(pane, "ApplyClaudeUsage", current, sample);
        Check(!label.Text.Contains("%") && !label.Text.Contains("Quota Claude"), "Claude usage leaked into another provider.");
        var path = (string)current.GetType().GetProperty("SettingsPath", Private)!.GetValue(current)!;
        Invoke(pane, "StopClaude");
        Check(!File.Exists(path), "Stopping Claude must remove the session's collector settings.");
        Console.WriteLine("PASS Claude footer: quota updates, first-response wait, login reset, late callbacks, expiry and provider isolation.");
    }
}
