using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace AIWorkbench.Core;

internal static class UserMessageContext
{
    private const string Start = "[AI Workbench IDE context]\n";
    private const string End = "\n[/AI Workbench IDE context]";
    private const string LegacyStart = "[IDE context]\n";

    internal static JArray Input(string prompt, string summary, JArray attachments)
    {
        var input = (JArray)attachments.DeepClone();
        input.Insert(0, new JObject { ["type"] = "text", ["text"] = prompt });
        input.Add(new JObject { ["type"] = "text", ["text"] = Start + summary.Replace("\r\n", "\n") + End });
        return input;
    }

    internal static string Display(JArray content)
    {
        // A separate generated block lets us preserve every character in the user's own text.
        var separateContext = content.Count > 0 && IsContext((string?)content.Last!["text"]);
        return string.Join("\n", content.Take(content.Count - (separateContext ? 1 : 0))
            .Select(part => part["text"]?.Type == JTokenType.String
                ? separateContext ? (string)part["text"]! : WithoutSuffix((string)part["text"]!)
                : UiText.Get("AttachmentPlaceholder")));
    }

    private static bool IsSummary(string value)
    {
        var lines = value.Split('\n');
        return lines[0].StartsWith("Visual Studio solution: ", StringComparison.Ordinal)
            && lines.Skip(1).All(line => line.StartsWith("Project: ", StringComparison.Ordinal));
    }

    internal static string Preview(string value)
    {
        // Server previews can end halfway through the generated summary.
        var normalized = value.Replace("\r\n", "\n");
        var at = normalized.LastIndexOf("\n" + Start + "Visual Studio solution:", StringComparison.Ordinal);
        var legacyAt = normalized.LastIndexOf("\n\n" + LegacyStart + "Visual Studio solution:", StringComparison.Ordinal);
        at = Math.Max(at, legacyAt);
        return at >= 0 ? normalized.Substring(0, at).TrimEnd('\n') : value;
    }

    private static bool IsContext(string? value)
    {
        if (value == null) return false;
        var normalized = value.Replace("\r\n", "\n");
        return normalized.Length >= Start.Length + End.Length
            && normalized.StartsWith(Start, StringComparison.Ordinal) && normalized.EndsWith(End, StringComparison.Ordinal)
            && IsSummary(normalized.Substring(Start.Length, normalized.Length - Start.Length - End.Length));
    }

    private static string WithoutSuffix(string value)
    {
        var normalized = value.Replace("\r\n", "\n");
        var at = normalized.LastIndexOf(Start, StringComparison.Ordinal);
        if (at >= 0 && (at == 0 || normalized[at - 1] == '\n') && IsContext(normalized.Substring(at)))
            return normalized.Substring(0, at).TrimEnd('\n');
        // Previously saved turns appended an unwrapped summary to the first text part.
        var marker = "\n\n" + LegacyStart;
        at = normalized.LastIndexOf(marker, StringComparison.Ordinal);
        if (at >= 0 && IsSummary(normalized.Substring(at + marker.Length))) return normalized.Substring(0, at);
        return value;
    }
}
