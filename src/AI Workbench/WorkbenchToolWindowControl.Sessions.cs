using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using AIWorkbench.Core;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;

namespace AIWorkbench;

public partial class WorkbenchToolWindowControl
{
    private void RequireIdle()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (tracker.Busy) throw new InvalidOperationException(UiText.Get("WaitForTheTaskToFinishOrSelect"));
        CheckWorkspace();
    }
    private void ResetChat()
    {
        CancelRequests(); tracker.SelectThread(null); entries.Clear(); entryIndex.Clear(); deltas.Clear(); items.Clear();
        sessionName = null; sessionPreview = null; UpdateSessionHeader();
        RenameCurrentSessionButton.IsEnabled = false;
        DiffBox.Clear(); SessionIdBox.Clear();
    }
    private void UpdateSessionHeader(JObject? thread = null)
    {
        if (thread != null)
        {
            sessionName = (string?)thread["name"];
            sessionPreview = UserMessageContext.Preview((string?)thread["preview"] ?? "");
        }
        SessionNameLabel.Text = tracker.ThreadId == null ? UiText.Get("NewSession")
            : !string.IsNullOrWhiteSpace(sessionName) ? UiText.Get("SessionLabel") + sessionName
            : !string.IsNullOrWhiteSpace(sessionPreview) ? IdeContext.Limit(sessionPreview!.Replace("\r", " ").Replace("\n", " "), 100)
            : UiText.Get("UnnamedSession");
        SessionNameLabel.ToolTip = SessionNameLabel.Text + (tracker.ThreadId == null ? "" : "\n" + tracker.ThreadId);
    }
    private void NewChat_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); ResetChat(); attachments.Clear(); UpdateAttachments(); StatusLabel.Text = UiText.Get("NewChatReady"); await Task.CompletedTask;
    });
    private void History_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); cursor = null; history.Clear(); await LoadHistoryAsync(); Tabs.SelectedIndex = 2;
    });
    private void MoreHistory_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); if (cursor != null) await LoadHistoryAsync();
    });
    private async Task LoadHistoryAsync()
    {
        var result = await Rpc.RequestAsync("thread/list", new JObject { ["cwd"] = workspace, ["limit"] = 40, ["cursor"] = cursor, ["sortKey"] = "updated_at", ["archived"] = ArchivedBox.IsChecked == true, ["sourceKinds"] = new JArray("cli", "vscode", "appServer") });
        ApplyHistoryPage((JArray?)result["data"] ?? new JArray());
        cursor = (string?)result["nextCursor"];
        StatusLabel.Text = history.Count + UiText.Get("SessionsInWorkspace") + (cursor == null ? "." : UiText.Get("MoreAvailable"));
    }
    private void ApplyHistoryPage(JArray page)
    {
        var selectedId = (HistoryList.SelectedItem as Choice)?.Id;
        foreach (var thread in page.OfType<JObject>())
        {
            var id = (string)thread["id"]!;
            var existing = history.FirstOrDefault(x => x.Id == id);
            if (existing != null) history.Remove(existing);
            var timestamp = HistoryUpdatedAt(thread);
            string date;
            try { date = timestamp == long.MinValue ? UiText.Get("DateUnavailable") : DateTimeOffset.FromUnixTimeSeconds(timestamp).ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture); }
            catch (ArgumentOutOfRangeException) { date = UiText.Get("DateUnavailable"); }
            history.Add(new Choice(id, date + " · " + IdeContext.Limit((string?)thread["name"] ?? UserMessageContext.Preview((string?)thread["preview"] ?? id), 100), thread));
        }
        var sorted = history.OrderByDescending(x => HistoryUpdatedAt(x.Data)).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();
        for (var i = 0; i < sorted.Length; i++) history.Move(history.IndexOf(sorted[i]), i);
        if (selectedId != null) HistoryList.SelectedItem = history.FirstOrDefault(x => x.Id == selectedId);
    }
    private static long HistoryUpdatedAt(JObject thread) => thread["updatedAt"]?.Type == JTokenType.Integer ? (long)thread["updatedAt"]! : long.MinValue;
    private void Resume_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); if (HistoryList.SelectedItem is Choice choice) await ResumeAsync(choice.Id);
    });
    private void ResumeId_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); var id = SessionIdBox.Text.Trim();
        if (id.Length == 0) throw new InvalidOperationException(UiText.Get("EnterASessionID"));
        await ResumeAsync(id);
    });
    private async Task ResumeAsync(string id)
    {
        // Inspect the stored cwd before resuming: never silently retarget a thread to another project.
        var read = await Rpc.RequestAsync("thread/read", new JObject { ["threadId"] = id, ["includeTurns"] = false });
        var cwd = (string?)read["thread"]?["cwd"];
        if (cwd == null || !string.Equals(SessionPolicy.ValidateWorkspace(cwd), workspace, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(UiText.Get("ThisSessionBelongsToAnotherWorkspaceOpenIts"));
        var p = SessionPolicy.ThreadOptions(workspace, Permissions, Model); p["threadId"] = id;
        var response = await Rpc.RequestAsync("thread/resume", p);
        LoadThread((JObject)response["thread"]!);
    }
    private void LoadThread(JObject thread)
    {
        ResetChat(); tracker.SelectThread((string)thread["id"]!); SessionIdBox.Text = tracker.ThreadId;
        UpdateSessionHeader(thread);
        foreach (var turn in (JArray?)thread["turns"] ?? new JArray())
        {
            foreach (var item in (JArray?)turn["items"] ?? new JArray()) UpsertItem((JObject)item);
            if ((string?)turn["status"] == "inProgress") tracker.Started(tracker.ThreadId!, (string)turn["id"]!);
        }
        Tabs.SelectedIndex = 0; StatusLabel.Text = UiText.Get("SessionLabel") + tracker.ThreadId; UpdateControls();
    }
    private void Fork_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); if (tracker.ThreadId == null) return;
        var p = SessionPolicy.ThreadOptions(workspace, Permissions, Model); p["threadId"] = tracker.ThreadId;
        var result = await Rpc.RequestAsync("thread/fork", p); LoadThread((JObject)result["thread"]!);
    });
    private void Rename_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); if (HistoryList.SelectedItem is not Choice selected) return;
        await RenameSessionAsync(selected.Id, (string?)selected.Data["name"] ?? (string?)selected.Data["preview"] ?? selected.Id);
    });
    private void RenameCurrentSession_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); if (tracker.ThreadId == null) return;
        await RenameSessionAsync(tracker.ThreadId, sessionName ?? sessionPreview ?? "");
    });
    private async Task RenameSessionAsync(string id, string currentName)
    {
        var name = TextDialog(UiText.Get("RenameSession"), currentName);
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name!.Trim();
        await Rpc.RequestAsync("thread/name/set", new JObject { ["threadId"] = id, ["name"] = name });
        if (tracker.ThreadId == id) { sessionName = name; UpdateSessionHeader(); }
        var selected = history.FirstOrDefault(x => x.Id == id);
        if (selected != null)
        {
            selected.Data["name"] = name;
            ApplyHistoryPage(new JArray(selected.Data));
        }
        StatusLabel.Text = UiText.Get("SessionRenamed");
    }
    private void Archive_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); if (HistoryList.SelectedItem is not Choice selected) return;
        await Rpc.RequestAsync("thread/archive", new JObject { ["threadId"] = selected.Id });
        if (tracker.ThreadId == selected.Id) ResetChat();
        history.Remove(selected);
    });
    private void Unarchive_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); if (HistoryList.SelectedItem is not Choice selected) return;
        await Rpc.RequestAsync("thread/unarchive", new JObject { ["threadId"] = selected.Id });
        cursor = null; history.Clear(); await LoadHistoryAsync();
    });
    private void DeleteSession_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); if (HistoryList.SelectedItem is not Choice selected) return;
        if (MessageBox.Show(UiText.Get("PermanentlyDeleteThisSessionAndItsDescendants") + selected.Label + "\n" + selected.Id, UiText.Get("DeleteCodexSession"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        await Rpc.RequestAsync("thread/delete", new JObject { ["threadId"] = selected.Id });
        if (tracker.ThreadId == selected.Id) ResetChat();
        history.Remove(selected);
    });
    private void Compact_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); if (tracker.ThreadId == null) return;
        await Rpc.RequestAsync("thread/compact/start", new JObject { ["threadId"] = tracker.ThreadId });
        StatusLabel.Text = UiText.Get("CompactionRequested");
    });
    private void Review_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle(); await EnsureThreadAsync(); tracker.Begin(); UpdateControls();
        try {
            var result = await Rpc.RequestAsync("review/start", new JObject { ["threadId"] = tracker.ThreadId, ["delivery"] = "inline", ["target"] = new JObject { ["type"] = "uncommittedChanges" } });
            tracker.Acknowledge((string)result["turn"]!["id"]!, (string?)result["turn"]!["status"] ?? "");
        }
        catch { tracker.FailedToStart(); throw; }
        StatusLabel.Text = UiText.Get("ReviewUncommittedChanges");
    });
    private void Usage_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        await ReadRateLimitsAsync();
        AddEntry(UiText.Get("AccountQuotas"), TokenLabel.ToolTip?.ToString() ?? TokenLabel.Text); Tabs.SelectedIndex = 0;
    });
    private void Capabilities_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        CheckWorkspace();
        var skills = await Rpc.RequestAsync("skills/list", new JObject { ["cwds"] = new JArray(workspace) });
        AddEntry(UiText.Get("SkillsInvokeWithName"), skills.ToString());
        var mcp = await Rpc.RequestAsync("mcpServerStatus/list", new JObject { ["limit"] = 100 });
        AddEntry(UiText.Get("ConfiguredMCPServers"), mcp.ToString()); Tabs.SelectedIndex = 0;
    });
    private void Sandbox_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle();
        if (MessageBox.Show(UiText.Get("SetUpTheWindowsSandboxManagedByThe"), "Codex", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        await Rpc.RequestAsync("windowsSandbox/setupStart", new JObject { ["mode"] = "unelevated" });
        StatusLabel.Text = UiText.Get("SandboxSetupStarted");
    });
    private void Logout_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        RequireIdle();
        if (MessageBox.Show(UiText.Get("SignOutOfTheAccountSharedWithCodex"), "Codex", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        await Rpc.RequestAsync("account/logout"); await ReadAccountAsync(); ResetChat();
    });
    private void Options_Click(object sender, RoutedEventArgs e) => WorkbenchPackage.Instance?.ShowOptionPage(typeof(WorkbenchOptions));
    private void Config_Click(object sender, RoutedEventArgs e)
    {
        try {
            var root = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (string.IsNullOrWhiteSpace(root)) root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            var path = Path.Combine(root, "config.toml");
            if (!File.Exists(path)) throw new FileNotFoundException(UiText.Get("ConfigTomlDoesNotExistYetCreateIt"));
            VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, path);
        } catch (Exception ex) { StatusLabel.Text = ex.Message; }
    }
    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.ContextMenu != null) { b.ContextMenu.PlacementTarget = b; b.ContextMenu.IsOpen = true; }
    }
    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try { CheckWorkspace(); IdeContext.OpenFile(workspace, FilePathBox.Text.Trim()); }
        catch (Exception ex) { StatusLabel.Text = ex.Message; }
    }
    private void Compare_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        CheckWorkspace(); await GitComparison.OpenAsync(workspace, FilePathBox.Text.Trim());
    });
    private static string? TextDialog(string title, string initial)
    {
        var dialog = new Window { Title = title, Width = 420, Height = 160, WindowStartupLocation = WindowStartupLocation.CenterScreen, ResizeMode = ResizeMode.NoResize };
        var body = new StackPanel { Margin = new Thickness(14) }; var box = new TextBox { Text = initial, Margin = new Thickness(0,0,0,12) };
        var button = new Button { Content = UiText.Get("Save"), IsDefault = true, Padding = new Thickness(10,5,10,5) };
        button.Click += (_, _) => dialog.DialogResult = true; body.Children.Add(box); body.Children.Add(button); dialog.Content = body;
        return dialog.ShowDialog() == true ? box.Text : null;
    }
}
