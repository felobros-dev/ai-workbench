using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AIWorkbenchForVisualStudio.Core;

public enum InteractionMode { Agent, Plan, Auto }

/// <summary>UI preferences only; no credentials, prompts or workspace data.</summary>
public sealed class ClientPreferences
{
    public AiService Service { get; set; }
    public JObject LastAccess { get; set; } = new JObject();
    public JObject Profiles { get; set; } = new JObject();
    public string Model { get; set; } = "";
    public string Effort { get; set; } = "";
    public InteractionMode Mode { get; set; }
    public PermissionMode Permissions { get; set; }
    public bool Fast { get; set; }
    public string ClaudeFont { get; set; } = "Consolas";
    public int ClaudeFontSize { get; set; } = 11;
    public bool Think { get; set; }
    public bool Ops { get; set; }
    public bool ShowArchived { get; set; }

    public string Serialize() => new JObject {
        ["claudeFont"] = ClaudeFont, ["claudeFontSize"] = ClaudeFontSize,
        ["service"] = Service.ToString(), ["profiles"] = Profiles, ["lastAccess"] = LastAccess,
        ["model"] = Model, ["effort"] = Effort, ["mode"] = Mode.ToString(),
        ["permissions"] = Permissions.ToString(), ["fast"] = Fast,
        ["think"] = Think, ["ops"] = Ops, ["showArchived"] = ShowArchived
    }.ToString(Formatting.None);

    public static ClientPreferences Parse(string? json)
    {
        var preferences = new ClientPreferences();
        if (string.IsNullOrWhiteSpace(json)) return preferences;
        try
        {
            var data = JObject.Parse(json!);
            preferences.Service = EnumValue<AiService>(data["service"]);
            preferences.LastAccess = data["lastAccess"] as JObject ?? new JObject();
            preferences.Profiles = data["profiles"] as JObject ?? new JObject();
            var font = String(data["claudeFont"]);
            if (!string.IsNullOrWhiteSpace(font)) preferences.ClaudeFont = font;
            if (int.TryParse(data["claudeFontSize"]?.ToString(), out var points) && points >= 8 && points <= 32)
                preferences.ClaudeFontSize = points;
            preferences.Model = String(data["model"]);
            preferences.Effort = String(data["effort"]);
            preferences.Mode = EnumValue<InteractionMode>(data["mode"]);
            preferences.Permissions = EnumValue<PermissionMode>(data["permissions"]);
            preferences.Fast = Boolean(data["fast"]);
            preferences.Think = Boolean(data["think"]);
            preferences.Ops = Boolean(data["ops"]);
            preferences.ShowArchived = Boolean(data["showArchived"]);
        }
        catch (JsonException) { /* Corrupt/older settings must not prevent opening the pane. */ }
        return preferences;
    }

    private static string String(JToken? value) => value?.Type == JTokenType.String ? (string)value! : "";
    private static bool Boolean(JToken? value) => value?.Type == JTokenType.Boolean && (bool)value;
    private static T EnumValue<T>(JToken? value) where T : struct
        => Array.IndexOf(Enum.GetNames(typeof(T)), String(value)) >= 0 && Enum.TryParse(String(value), out T result) ? result : default;
}
