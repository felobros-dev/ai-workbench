using System;
using System.IO;
using Newtonsoft.Json.Linq;

namespace AIWorkbenchForVisualStudio.Core;

public enum PermissionMode { ReadOnly, Workspace, FullAccess }
public static class SessionPolicy
{
    public static string ValidateWorkspace(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) || !Directory.Exists(path))
            throw new InvalidOperationException(UiText.Get("OpenASolutionOrFolderOrSetAn"));
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(full, Path.GetPathRoot(full)?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(UiText.Get("ADriveRootCannotBeTheWorkspace"));
        return full;
    }
    public static JObject ThreadOptions(string workspace, PermissionMode mode, string? model)
    {
        var result = new JObject {
            ["cwd"] = ValidateWorkspace(workspace), ["approvalPolicy"] = "on-request", ["approvalsReviewer"] = "user",
            ["sandbox"] = mode == PermissionMode.ReadOnly ? "read-only" : mode == PermissionMode.FullAccess ? "danger-full-access" : "workspace-write"
        };
        if (!string.IsNullOrEmpty(model)) result["model"] = model;
        return result;
    }
    public static JObject TurnOptions(string threadId, string workspace, PermissionMode mode, string model, string? effort, InteractionMode interaction, bool fast)
    {
        var root = ValidateWorkspace(workspace);
        var sandbox = mode == PermissionMode.FullAccess ? new JObject { ["type"] = "dangerFullAccess" }
            : mode == PermissionMode.ReadOnly ? new JObject { ["type"] = "readOnly" }
            : new JObject { ["type"] = "workspaceWrite", ["writableRoots"] = new JArray(root), ["networkAccess"] = false };
        return new JObject {
            ["threadId"] = threadId, ["cwd"] = root, ["model"] = model, ["effort"] = effort,
            ["approvalPolicy"] = "on-request", ["approvalsReviewer"] = "user", ["sandboxPolicy"] = sandbox,
            ["serviceTier"] = fast ? "fast" : "default",
            ["collaborationMode"] = new JObject { ["mode"] = interaction == InteractionMode.Plan ? "plan" : "default",
                ["settings"] = new JObject { ["model"] = model, ["reasoning_effort"] = effort,
                    ["developer_instructions"] = interaction == InteractionMode.Auto ? new JValue(AutoInteraction.Instructions) : JValue.CreateNull() } }
        };
    }
    public static bool IsInside(string root, string path)
    {
        var normalized = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(normalized, StringComparison.OrdinalIgnoreCase);
    }
}
