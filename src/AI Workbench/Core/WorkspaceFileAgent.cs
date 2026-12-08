using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace AIWorkbench.Core;

public enum FileIntervention { AskForApproval, ApproveForMe, FullAccess }

internal sealed class WorkspaceFileAgent
{
    private readonly WorkspaceFiles files;
    private readonly int access;
    private readonly FileIntervention intervention;
    private readonly Func<WorkspaceFiles.Edit, CancellationToken, Task<bool>> approve;
    private readonly Func<CancellationToken, Task> validate;
    private readonly Action<WorkspaceFiles.Edit>? applied;

    internal WorkspaceFileAgent(WorkspaceFiles files, int access, FileIntervention intervention,
        Func<WorkspaceFiles.Edit, CancellationToken, Task<bool>> approve,
        Func<CancellationToken, Task> validate, Action<WorkspaceFiles.Edit>? applied = null)
    {
        this.files = files; this.access = access; this.intervention = intervention;
        this.approve = approve; this.validate = validate; this.applied = applied;
    }

    internal async Task<string> ExecuteAsync(string name, JObject args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (access < 1 || access > 2) throw new IOException(UiText.Get("ToolNotAllowed"));
        var path = (string?)args["path"] ?? "";
        if (name == "list_files") return files.Listing((string?)args["filter"] ?? "");
        if (name == "read_file") return files.Read(path);
        if (access != 2 || !Enum.IsDefined(typeof(FileIntervention), intervention)) throw new IOException(UiText.Get("ToolNotAllowed"));
        var edit = name switch {
            "propose_edit" => files.Propose(path, (string?)args["before"] ?? "", (string?)args["after"] ?? ""),
            "create_file" => files.Create(path, (string?)args["content"] ?? ""),
            "delete_file" => files.Delete(path),
            _ => throw new IOException(UiText.Get("ToolNotAllowed"))
        };
        var needsApproval = intervention == FileIntervention.AskForApproval ||
            intervention == FileIntervention.ApproveForMe && edit.Kind == WorkspaceFiles.FileOperation.Delete;
        if (needsApproval && !await approve(edit, token).ConfigureAwait(false)) return UiText.Get("Declined") + ": " + path;
        token.ThrowIfCancellationRequested();
        await validate(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        files.Apply(edit);
        applied?.Invoke(edit);
        return UiText.Get("FileOperationApplied") + ": " + edit.Kind + " · " + path;
    }
}
