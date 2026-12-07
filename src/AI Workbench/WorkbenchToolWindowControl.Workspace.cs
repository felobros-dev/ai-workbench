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
        terminal.SetFont(preferences.ClaudeFont, preferences.ClaudeFontSize);
        terminal.Started += UpdateProviderControls;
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
    private void StopClaude()
    {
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
        public Proposal(WorkspaceFiles files, WorkspaceFiles.Edit edit) { Files = files; Edit = edit; }
    }

    private string ExecuteFileTool(WorkspaceFiles files, int permission, string name, JObject args)
    {
        var path = (string?)args["path"] ?? "";
        switch (name) {
            case "list_files": return files.Listing((string?)args["filter"] ?? "");
            case "read_file": return files.Read(path);
            case "propose_edit" when permission == 2:
                var proposal = new Proposal(files, files.Propose(path, (string?)args["before"] ?? "", (string?)args["after"] ?? ""));
#pragma warning disable VSTHRD001 // Queue the preview without blocking the inference thread.
                _ = Dispatcher.BeginInvoke(new Action(() => {
                    if (disposed || inferenceRequest?.IsCancellationRequested != false || workspace != files.Root) return;
                    ProposalsBox.Items.Add(proposal);
                    ProposalsBox.SelectedItem = proposal;
                    ProposalPanel.Visibility = Visibility.Visible;
                    AddEntry(UiText.Get("ProposedEdit"), path + UiText.Get("OpenChangesToApplyOrDiscard"));
                }));
#pragma warning restore VSTHRD001
                return UiText.Get("ProposalAwaitingApproval");
            default: throw new IOException(UiText.Get("ToolNotAllowed"));
        }
    }

    private void ClearProposals()
    {
        ProposalsBox.Items.Clear();
        ProposalPanel.Visibility = Visibility.Collapsed;
    }

    private void Proposal_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ProposalsBox.SelectedItem is not Proposal p) return;
        FilePathBox.Text = p.Path;
        DiffBox.Text = "--- " + p.Path + "\n+++ " + p.Path + "\n" +
            string.Join("\n", p.Edit.Before.Split('\n').Select(x => "- " + x.TrimEnd('\r'))) + "\n" +
            string.Join("\n", p.Edit.After.Split('\n').Select(x => "+ " + x.TrimEnd('\r')));
    }

    private void DiscardProposal_Click(object sender, RoutedEventArgs e)
    {
        if (ProposalsBox.SelectedItem is not Proposal p) return;
        ProposalsBox.Items.Remove(p);
        if (ProposalsBox.Items.Count > 0) ProposalsBox.SelectedIndex = 0;
        else { ClearProposals(); FilePathBox.Clear(); DiffBox.Clear(); }
    }

    private void ApplyProposal_Click(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (ProposalsBox.SelectedItem is not Proposal p) return;
        try {
            if (!string.Equals(CurrentWorkspace(), p.Files.Root, StringComparison.OrdinalIgnoreCase)) throw new IOException(UiText.Get("TheActiveSolutionChanged"));
            if (IdeContext.DirtyFiles(p.Files.Root).Length > 0) throw new IOException(UiText.Get("SavePendingEditsInTheEditorFirst"));
            p.Files.Apply(p.Edit);
            AddEntry(UiText.Get("EditApplied"), p.Path);
            DiscardProposal_Click(sender, e);
        } catch (Exception ex) { StatusLabel.Text = ex.Message; }
    }
}
