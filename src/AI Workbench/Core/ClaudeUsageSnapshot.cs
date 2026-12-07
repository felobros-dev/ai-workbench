using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace AIWorkbench.Core;

// Only account quota counters from the documented statusLine input are retained.
internal sealed class ClaudeUsageSnapshot
{
    private readonly JObject limits;
    internal DateTimeOffset CapturedAt { get; }
    private ClaudeUsageSnapshot(DateTimeOffset capturedAt, JObject limits)
    {
        CapturedAt = capturedAt;
        this.limits = limits;
    }

    internal static ClaudeUsageSnapshot? Parse(JObject sample)
    {
        if (sample["schema"]?.Type != JTokenType.Integer || sample["schema"]!.ToString() != "1" ||
            Unix(sample["capturedAt"]) is not long captured || sample["rate_limits"] is not JObject source) return null;
        var limits = new JObject();
        foreach (var name in new[] { "five_hour", "seven_day" }) {
            if (source[name] is not JObject window || Number(window["used_percentage"]) is not double used || used < 0 || used > 100 ||
                Unix(window["resets_at"]) is not long reset) continue;
            limits[name] = new JObject { ["used"] = used, ["reset"] = reset };
        }
        return new ClaudeUsageSnapshot(DateTimeOffset.FromUnixTimeSeconds(captured), limits);
    }

    internal AccountUsage Usage(DateTimeOffset now)
    {
        var snapshot = new JObject { ["limitId"] = "claude", ["limitName"] = "Claude" };
        foreach (var pair in Active(now)) {
            snapshot[pair.Key == "five_hour" ? "primary" : "secondary"] = new JObject {
                ["usedPercent"] = pair.Value["used"], ["resetsAt"] = pair.Value["reset"],
                ["windowDurationMins"] = pair.Key == "five_hour" ? 300 : 10080
            };
        }
        var usage = new AccountUsage();
        if (snapshot["primary"] != null || snapshot["secondary"] != null)
            usage.Apply(new JObject { ["rateLimits"] = snapshot }, false);
        return usage;
    }

    internal DateTimeOffset? NextReset(DateTimeOffset now)
    {
        var reset = Active(now).Select(p => (long)p.Value["reset"]!).DefaultIfEmpty(0).Min();
        return reset == 0 ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeSeconds(reset);
    }

    private IEnumerable<KeyValuePair<string, JObject>> Active(DateTimeOffset now) => limits.Properties()
        .Where(p => (long)p.Value["reset"]! > now.ToUnixTimeSeconds())
        .Select(p => new KeyValuePair<string, JObject>(p.Name, (JObject)p.Value));

    private static double? Number(JToken? value)
    {
        if (value?.Type != JTokenType.Integer && value?.Type != JTokenType.Float) return null;
        var number = (double)value;
        return double.IsNaN(number) || double.IsInfinity(number) ? (double?)null : number;
    }

    private static long? Unix(JToken? value)
    {
        if (Number(value) is not double number || number <= 0 || number > 253402300799d || Math.Truncate(number) != number) return null;
        return (long)number;
    }
}
