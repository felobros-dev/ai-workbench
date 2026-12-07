using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace AIWorkbenchForVisualStudio.Core;

/// <summary>Account quotas, kept separately by limit id. Never derived from thread tokens.</summary>
internal sealed class AccountUsage
{
    private readonly Dictionary<string, JObject> buckets = new(StringComparer.Ordinal);
    public bool HasData => buckets.Count != 0;
    public void Clear() => buckets.Clear();

    public void Apply(JObject payload, bool incremental)
    {
        if (!incremental) Clear();
        if (payload["rateLimits"] is JObject legacy)
            Put((string?)legacy["limitId"] ?? "codex", legacy, incremental);
        if (payload["rateLimitsByLimitId"] is JObject byId)
            foreach (var property in byId.Properties())
                if (property.Value is JObject snapshot) Put(property.Name, snapshot, incremental);
    }

    private void Put(string id, JObject snapshot, bool incremental)
    {
        if (!incremental || !buckets.TryGetValue(id, out var current))
        {
            buckets[id] = (JObject)snapshot.DeepClone();
            return;
        }
        // Rolling updates are sparse. Null does not clear previously known metadata.
        // A supplied window is a complete window snapshot, not a patch to another window.
        foreach (var property in snapshot.Properties())
            if (property.Value.Type != JTokenType.Null) current[property.Name] = property.Value.DeepClone();
    }

    public string Text => Format(false);
    public string Details => Format(true);

    private string Format(bool details)
    {
        var lines = new List<string>();
        foreach (var pair in buckets.OrderBy(x => x.Key == "codex" ? 0 : 1).ThenBy(x => x.Key, StringComparer.Ordinal))
        {
            var snapshot = pair.Value;
            var windows = new List<string>();
            AddWindow(windows, snapshot["primary"] as JObject, UiText.Get("PrimaryWindow"), details);
            AddWindow(windows, snapshot["secondary"] as JObject, UiText.Get("SecondaryWindow"), details);
            if (snapshot["individualLimit"] is JObject individual && Number(individual["remainingPercent"]) is double remaining)
                windows.Add(UiText.Get("PersonalLimit") + Percent(remaining) + (details ? Reset(individual) : ""));

            var name = (string?)snapshot["limitName"];
            if (string.IsNullOrWhiteSpace(name)) name = pair.Key == "codex" ? "Codex" : pair.Key;
            lines.Add(UiText.Get("Quota") + name + UiText.Get("Remaining") + (windows.Count == 0 ? UiText.Get("Unavailable") : string.Join(" · ", windows)));
            if (details && snapshot["credits"] is JObject credits && (bool?)credits["hasCredits"] == true)
                lines.Add(UiText.Get("AdditionalCredits") + ((bool?)credits["unlimited"] == true ? UiText.Get("Unlimited") : (string?)credits["balance"] ?? UiText.Get("CreditsAvailable")));
        }
        return lines.Count == 0 ? UiText.Get("SubscriptionQuotaUnavailable") : string.Join("\n", lines);
    }

    private static void AddWindow(List<string> windows, JObject? window, string fallback, bool details)
    {
        if (window == null || Number(window["usedPercent"]) is not double used) return;
        var duration = Number(window["windowDurationMins"]);
        var label = fallback;
        if (duration > 0)
            label = duration % 1440 == 0 ? (duration.Value / 1440).ToString("0", CultureInfo.CurrentCulture) + UiText.Get("D")
                : duration % 60 == 0 ? (duration.Value / 60).ToString("0", CultureInfo.CurrentCulture) + " h"
                : duration.Value.ToString("0", CultureInfo.CurrentCulture) + " min";
        windows.Add(label + ": " + Percent(100 - used) + (details ? Reset(window) : ""));
    }

    private static string Percent(double remaining) => Math.Max(0, Math.Min(100, remaining)).ToString("0.#", CultureInfo.CurrentCulture) + "%";
    private static double? Number(JToken? token)
    {
        if (token?.Type != JTokenType.Integer && token?.Type != JTokenType.Float) return null;
        var value = (double)token;
        return double.IsNaN(value) || double.IsInfinity(value) ? (double?)null : value;
    }
    private static string Reset(JObject window)
    {
        var timestamp = Number(window["resetsAt"]);
        if (!timestamp.HasValue || timestamp < -62135596800d || timestamp > 253402300799d) return UiText.Get("ResetUnavailable");
        var local = DateTimeOffset.FromUnixTimeSeconds((long)timestamp.Value).ToLocalTime();
        return UiText.Get("Resets") + local.ToString("g", CultureInfo.CurrentCulture) + ")";
    }
}
