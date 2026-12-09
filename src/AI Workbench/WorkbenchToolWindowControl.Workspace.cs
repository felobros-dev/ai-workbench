using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using AIWorkbench.Core;
using AIWorkbench.Ui;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;

namespace AIWorkbench;

public partial class WorkbenchToolWindowControl
{
    private static string CurrentWorkspace()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return IdeContext.Workspace(WorkbenchPackage.Instance?.Options.WorkspacePath ?? "");
    }

    private static void CheckClaudeModel(string model)
    {
        if (!Regex.IsMatch(model, @"\A[a-zA-Z0-9][a-zA-Z0-9_.-]*\z"))
            throw new ArgumentException(UiText.Get("RetrieveAndSelectAValidClaudeModel"));
    }

    private async Task StartTerminalAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var service = preferences.Service;
        if (Providers.OfficialCli(service)) {
            var command = OfficialAgent.Command(service, Profile(service).Model);
            AttachTerminal(new ProjectTerminal(command, CurrentWorkspace(), OfficialAgent.EnvironmentFor(service)));
            return;
        }
        await StartClaudeAsync();
    }

    private async Task StartClaudeAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        claudeStatusRevision++; // Ignore a late passive sign-in check once session startup takes over.
        var directory = CurrentWorkspace();
        var model = Profile(AiService.ClaudeWeb).Model;
        CheckClaudeModel(model);
        try { await ClaudeSession.VerifyAccountAsync(CancellationToken.None); }
        catch (Exception ex) {
            if (!disposed) ShowClaudeStatus("Disconnected", false, ex.Message);
            throw;
        }
        if (disposed || preferences.Service != AiService.ClaudeWeb) return;
        ShowClaudeStatus("Connected", true);
        var exe = ClaudeSession.Executable();
        var command = "\"" + exe + "\" --model " + model + " --append-system-prompt \"" +
            UiText.Get("ChatLanguagePreference").Replace("\"", "\\\"") + "\"" + PrepareClaudeUsage();
        AttachTerminal(new ProjectTerminal(command, directory));
    }

    private void AttachTerminal(ProjectTerminal terminal)
    {
        activeTerminal = terminal;
        startingTerminal = terminal;
        terminal.SetFont(preferences.ClaudeFont, preferences.ClaudeFontSize);
        terminal.Started += () => {
            if (activeTerminal != terminal) return;
            startingTerminal = null;
            UpdateProviderControls();
        };
        terminal.Exited += () => {
            if (disposed || activeTerminal != terminal) return;
            StopClaude();
            StatusLabel.Text = UiText.Get("TerminalExited");
            UpdateProviderControls();
        };
        activeTerminal.Failed += message => { StatusLabel.Text = message; AiPanel.Visibility = Visibility.Visible; StopClaude(); UpdateProviderControls(); };
        ClaudeHost.Content = activeTerminal.View;
    }

    private ProjectTerminal? activeTerminal;
    private ProjectTerminal? startingTerminal;
    private void StopClaude()
    {
        startingTerminal = null;
        activeTerminal?.Dispose();
        activeTerminal = null;
        ClaudeHost.Content = null;
        StopClaudeUsage();
    }

    private sealed class Proposal
    {
        public WorkspaceFiles Files { get; }
        public WorkspaceFiles.Edit Edit { get; }
        public string Path => Edit.Path;
        public string? RequestId { get; set; }
        public Proposal(WorkspaceFiles files, WorkspaceFiles.Edit edit) { Files = files; Edit = edit; }
    }

    private void FileAccess_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (InterventionPanel != null) InterventionPanel.Visibility = Show(FileAccessBox.SelectedIndex == 2);
    }

#pragma warning disable VSTHRD001 // All WPF dispatch is asynchronous; no dispatcher task is synchronously blocked.
    private WorkspaceFileAgent CreateFileAgent(WorkspaceFiles files, InferenceProfile profile) => new WorkspaceFileAgent(
        files, profile.FileAccess, profile.Intervention,
        (edit, token) => ApproveFileChangeAsync(files, edit, token),
        async token => await Dispatcher.InvokeAsync(() => {
            ThreadHelper.ThrowIfNotOnUIThread();
            token.ThrowIfCancellationRequested();
            if (disposed || !string.Equals(CurrentWorkspace(), files.Root, StringComparison.OrdinalIgnoreCase))
                throw new IOException(UiText.Get("TheActiveSolutionChanged"));
            if (IdeContext.DirtyFiles(files.Root).Length > 0) throw new IOException(UiText.Get("SavePendingEditsInTheEditorFirst"));
        }),
        edit => { _ = Dispatcher.InvokeAsync(() => {
            if (disposed) return;
            FilePathBox.Text = edit.Path; DiffBox.Text = FilePreview(edit);
            AddEntry(UiText.Get("FileOperationApplied"), OperationName(edit) + ": " + edit.Path);
        }); });

    private static string OperationName(WorkspaceFiles.Edit edit) => UiText.Get(edit.Kind == WorkspaceFiles.FileOperation.Create
        ? "CreateFile" : edit.Kind == WorkspaceFiles.FileOperation.Delete ? "DeleteFile" : "ModifyFile");

    private static string FilePreview(WorkspaceFiles.Edit edit) => OperationName(edit) + ": " + edit.Path + "\n--- " +
        (edit.Kind == WorkspaceFiles.FileOperation.Create ? "/dev/null" : edit.Path) + "\n+++ " +
        (edit.Kind == WorkspaceFiles.FileOperation.Delete ? "/dev/null" : edit.Path) + "\n" +
        string.Join("\n", edit.Before.Split('\n').Select(x => "- " + x.TrimEnd('\r'))) + "\n" +
        string.Join("\n", edit.After.Split('\n').Select(x => "+ " + x.TrimEnd('\r')));

    private async Task<bool> ApproveFileChangeAsync(WorkspaceFiles files, WorkspaceFiles.Edit edit, CancellationToken token)
    {
        if (!Dispatcher.CheckAccess())
            return await Dispatcher.InvokeAsync(() => ApproveFileChangeAsync(files, edit, token)).Task.Unwrap();
        token.ThrowIfCancellationRequested();
        if (disposed) throw new OperationCanceledException(token);
        var id = Guid.NewGuid().ToString("N");
        var proposal = new Proposal(files, edit) { RequestId = id };
        ProposalsBox.Items.Add(proposal); ProposalsBox.SelectedItem = proposal; ProposalPanel.Visibility = Visibility.Visible;
        var answer = RequestAsync(new JObject { ["id"] = id, ["method"] = "workbench/file/requestApproval",
            ["params"] = new JObject { ["reason"] = FilePreview(edit), ["cwd"] = files.Root } });
        using var cancel = token.Register(() => { _ = Dispatcher.InvokeAsync(() => {
            if (requests.TryGetValue(id, out var card)) card.Cancel();
        }); });
        try {
            var decision = await answer;
            token.ThrowIfCancellationRequested();
            return (string?)decision["decision"] == "accept";
        } finally {
            ProposalsBox.Items.Remove(proposal);
            if (ProposalsBox.Items.Count == 0) ProposalPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void ClearProposals()
    {
        ProposalsBox.Items.Clear();
        ProposalPanel.Visibility = Visibility.Collapsed;
    }
#pragma warning restore VSTHRD001

    private void Proposal_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ProposalsBox.SelectedItem is not Proposal p) return;
        FilePathBox.Text = p.Path;
        DiffBox.Text = FilePreview(p.Edit);
    }

    private void DiscardProposal_Click(object sender, RoutedEventArgs e)
    {
        if (ProposalsBox.SelectedItem is not Proposal p) return;
        if (p.RequestId != null && requests.TryGetValue(p.RequestId, out var card)) card.Cancel();
        ProposalsBox.Items.Remove(p);
        if (ProposalsBox.Items.Count > 0) ProposalsBox.SelectedIndex = 0;
        else { ClearProposals(); FilePathBox.Clear(); DiffBox.Clear(); }
    }

    private void ApplyProposal_Click(object sender, RoutedEventArgs e)
    {
        if (ProposalsBox.SelectedItem is not Proposal p) return;
        if (p.RequestId != null && requests.TryGetValue(p.RequestId, out var card)) card.ApproveFileChange();
    }
}
