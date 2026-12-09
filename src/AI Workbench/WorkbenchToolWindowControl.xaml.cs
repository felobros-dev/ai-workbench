using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AIWorkbench.Core;
using AIWorkbench.Ui;
using Microsoft.VisualStudio.Shell;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace AIWorkbench;

public partial class WorkbenchToolWindowControl : UserControl, IDisposable
{
    private CodexProcess? process;
    private RpcConnection Rpc => process?.Rpc ?? throw new InvalidOperationException(UiText.Get("SelectConnect"));
    private readonly TurnTracker tracker = new();
    private readonly ObservableCollection<ChatEntry> entries = new();
    private readonly ObservableCollection<Choice> history = new();
    private readonly Dictionary<string, ChatEntry> entryIndex = new();
    private readonly Dictionary<string, JObject> items = new();
    private readonly Dictionary<string, string> deltas = new();
    private readonly Dictionary<string, RequestCard> requests = new();
    private readonly JArray attachments = new();
    private readonly AccountUsage accountUsage = new();
    private readonly DispatcherTimer usageTimer;
    private bool subscriptionAccount;
    private int usageEpoch;
    private int usageRevision;
    private int usageReadEpoch = -1;
    private Task? usageReadTask;
    private string workspace = "";
    private string? cursor;
    private string? loginId;
    private bool actionBusy;
    private bool disposed;
    private int generation;
    private bool chatScrollPending;
    private bool deltaFlushPending;
    private string? sessionName;
    private string? sessionPreview;
    private bool startupRestoreAttempted;
    private PermissionMode Permissions => (PermissionMode)Math.Max(0, PermissionBox.SelectedIndex);
    private string Model => (ModelBox.SelectedItem as Choice)?.Id ?? throw new InvalidOperationException(UiText.Get("SelectAModel"));
    private string? Effort => EffortBox.SelectedItem as string;

#pragma warning disable VSTHRD010 // Constructor initializer: ReadPreferences itself asserts the UI thread before accessing VS.
    public WorkbenchToolWindowControl() : this(ReadPreferences(), StorePreferences) { }
#pragma warning restore VSTHRD010
    internal WorkbenchToolWindowControl(ClientPreferences preferences, Action<ClientPreferences>? savePreferences)
        : this(preferences, savePreferences, null) { }
    internal WorkbenchToolWindowControl(ClientPreferences preferences, Action<ClientPreferences>? savePreferences,
        Func<AiService, InferenceProfile, Task>? connectProvider)
    {
        this.preferences = preferences;
        this.savePreferences = savePreferences;
        this.connectProvider = connectProvider;
        InitializeComponent();
        AddHandler(ToolTipService.ToolTipOpeningEvent, new ToolTipEventHandler((_, e) => {
            if (e.OriginalSource is DependencyObject owner) ToolTipService.SetShowDuration(owner, 3000);
        }));
        ChatList.ItemsSource = entries; HistoryList.ItemsSource = history;
        InitializePreferences();
        usageTimer = new DispatcherTimer(TimeSpan.FromMinutes(2), DispatcherPriority.Background, (_, _) => _ = RefreshProviderUsageAsync(), Dispatcher);
        usageTimer.Stop();
        ResetAccountUsage(UiText.Get("SubscriptionQuotaConnectCodex"));
        InitializeAi();
        Loaded += (_, _) => {
            if (disposed) return;
            _ = RestoreSavedProviderAsync();
            StartBalanceRefresh();
        };
        AddEntry(UiText.Get("Welcome"), UiText.Get("OpenAIToSelectAProviderAndModel"));
    }

    internal static bool HasSavedProvider(ClientPreferences value) => value.Service == AiService.Codex
        ? !string.IsNullOrWhiteSpace(value.Model) || value.LastAccess[AiService.Codex.ToString()] != null
        : value.Profiles[value.Service.ToString()] is JObject profile && profile["Model"]?.Type == JTokenType.String
            && !string.IsNullOrWhiteSpace((string?)profile["Model"]);

    internal bool StartupRestoreAttempted => startupRestoreAttempted;

    internal async Task RestoreSavedProviderAsync()
    {
        if (disposed || startupRestoreAttempted || !HasSavedProvider(preferences)) return;
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (disposed) return;
        var workspaceReady = false;
        if (Providers.Terminal(preferences.Service) || preferences.Service == AiService.Codex) {
            try { workspaceReady = System.IO.Directory.Exists(CurrentWorkspace()); }
            catch (Exception ex) when (ex is ArgumentException || ex is System.IO.IOException || ex is InvalidOperationException || ex is System.Runtime.InteropServices.COMException) { }
        }
        await RestoreSavedProviderCoreAsync(workspaceReady);
    }

    private Task RestoreSavedProviderCoreAsync(bool workspaceReady)
    {
        if (disposed || startupRestoreAttempted || !HasSavedProvider(preferences) || actionBusy || tracker.Busy || EditingAi)
            return Task.CompletedTask;
        if ((Providers.Terminal(preferences.Service) || preferences.Service == AiService.Codex) && !workspaceReady) {
            StatusLabel.Text = UiText.Get("StartupWaitingForSolution");
            return Task.CompletedTask;
        }
        startupRestoreAttempted = true;
        return ReconnectCurrentProviderAsync();
    }
    private async Task RunAsync(Func<Task> action)
    {
        if (actionBusy || disposed) return;
        actionBusy = true; UpdateControls();
        try { await action(); }
        catch (Exception ex)
        {
            StatusLabel.Text = ex.Message;
            AddEntry(UiText.Get("Error"), ex.Message);
            if (ex is TimeoutException) { CloseConnection(); StatusLabel.Text = ex.Message; }
        }
        finally { actionBusy = false; if (!disposed) UpdateControls(); }
    }
    private void UpdateControls()
    {
        var connected = process != null && !process.Rpc.IsClosed;
        ConnectButton.IsEnabled = !actionBusy && !tracker.Busy;
        LoginButton.IsEnabled = !actionBusy && !tracker.Busy;
        var idle = !actionBusy && !tracker.Busy;
        RenameCurrentSessionButton.IsEnabled = connected && idle && tracker.ThreadId != null;
        SessionButtons.IsEnabled = idle;
        ModelBox.IsEnabled = idle; EffortBox.IsEnabled = idle;
        ModeBox.IsEnabled = idle; PermissionBox.IsEnabled = idle;
        FastBox.IsEnabled = idle && fastSupported;
        SendButton.IsEnabled = connected && !actionBusy && !tracker.Starting && ModelBox.SelectedItem != null;
        SendButton.Content = tracker.Busy ? UiText.Get("AddInstructions") : UiText.Get("Send");
        StopButton.IsEnabled = connected && tracker.TurnId != null;
        ConnectButton.Content = connected ? UiText.Get("Reconnect") : UiText.Get("Connect");
        UpdateProviderControls();
    }
    private async Task ConnectAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (tracker.Busy) throw new InvalidOperationException(UiText.Get("StopTheTaskBeforeReconnecting"));
        var options = WorkbenchPackage.Instance?.Options ?? new WorkbenchOptions();
        var root = IdeContext.Workspace(options.WorkspacePath);
        var exe = CodexProcess.FindExecutable(options.ExecutablePath);
        var resume = string.Equals(root, workspace, StringComparison.OrdinalIgnoreCase) ? tracker.ThreadId : null;
        CloseConnection();
        if (resume == null) ResetChat();
        workspace = root; WorkspaceLabel.Text = workspace; StatusLabel.Text = UiText.Get("StartingCodex");
        var local = new CodexProcess(exe, workspace, autoQuestions: Interaction == InteractionMode.Auto); process = local;
        var epoch = ++generation;
#pragma warning disable VSTHRD001 // FIFO asynchronous Dispatcher posts preserve protocol event order; no synchronous Invoke.
        local.Rpc.Notification += msg => _ = Dispatcher.BeginInvoke(new Action(() => { if (!disposed && epoch == generation) OnNotification(msg); }));
        local.Rpc.Disconnected += ex => _ = Dispatcher.BeginInvoke(new Action(() => {
            if (!disposed && epoch == generation) { tracker.Disconnect(); CancelRequests(); usageTimer.Stop(); ResetAccountUsage(UiText.Get("SubscriptionQuotaDisconnected")); StatusLabel.Text = ex.Message; UpdateControls(); }
        }));
        local.Rpc.HandleRequest = async req => {
            var responseTask = await Dispatcher.InvokeAsync(() => {
                if (disposed || epoch != generation) throw new ObjectDisposedException("Codex");
                return RequestAsync(req);
            });
            return await responseTask;
        };
#pragma warning restore VSTHRD001
        _ = local.Rpc.ReadLoopAsync();
        try
        {
            await Rpc.RequestAsync("initialize", new JObject {
                ["clientInfo"] = new JObject { ["name"] = "ai_workbench", ["title"] = "AI Workbench", ["version"] = "0.3.24" },
                ["capabilities"] = new JObject { ["experimentalApi"] = true }
            });
            await Rpc.NotifyAsync("initialized");
            await ReadAccountAsync();
            await LoadModelsAsync();
            if (resume != null) await ResumeAsync(resume);
            StatusLabel.Text = UiText.Get("CodexConnected") + Path.GetFileName(exe);
            usageTimer.Start();
            _ = ReadRateLimitsAsync();
        }
        catch { CloseConnection(); throw; }
    }
    private void Connect_Click(object sender, RoutedEventArgs e) => _ = RunAsync(() => WithConnectionAttemptAsync(AiService.Codex, ConnectAsync));
    private async Task ReadAccountAsync()
    {
        var epoch = generation;
        var accountEpoch = usageEpoch;
        var result = await Rpc.RequestAsync("account/read", new JObject { ["refreshToken"] = false });
        if (disposed || epoch != generation || accountEpoch != usageEpoch) return;
        var a = result["account"];
        AccountLabel.Text = a == null || a.Type == JTokenType.Null ? UiText.Get("SignedOutSignInWithChatGPT") :
            a["type"] + " · " + (a["email"] ?? a["planType"] ?? new JValue(UiText.Get("AccountConfigured")));
        SetUsageAccount((string?)(a as JObject)?["type"]);
    }
    private void SetUsageAccount(string? authMode)
    {
        var eligible = authMode == "chatgpt" || authMode == "chatgptAuthTokens";
        ResetAccountUsage(eligible ? UiText.Get("SubscriptionQuotaRefreshing") : string.IsNullOrEmpty(authMode)
            ? UiText.Get("SubscriptionQuotaSignInWithChatGPT") : UiText.Get("SubscriptionQuotaUnavailableForThisAccount"));
        subscriptionAccount = eligible;
    }
    private void ResetAccountUsage(string message)
    {
        usageEpoch++; usageRevision++;
        subscriptionAccount = false;
        accountUsage.Clear();
        TokenLabel.Text = message; TokenLabel.ToolTip = message;
    }
    private Task ReadRateLimitsAsync()
    {
        if (disposed || !subscriptionAccount || process == null || process.Rpc.IsClosed) return Task.CompletedTask;
        if (usageReadEpoch == usageEpoch && usageReadTask != null && !usageReadTask.IsCompleted) return usageReadTask;
        usageReadEpoch = usageEpoch;
        return usageReadTask = ReadRateLimitsCoreAsync(process.Rpc, generation, usageEpoch, usageRevision);
    }
    private async Task ReadRateLimitsCoreAsync(RpcConnection rpc, int connectionEpoch, int accountEpoch, int revision)
    {
        try
        {
            var result = await rpc.RequestAsync("account/rateLimits/read", timeoutMs: 10000);
            // A delayed read from an earlier account/connection must not overwrite live data.
            if (disposed || connectionEpoch != generation || accountEpoch != usageEpoch || revision != usageRevision) return;
            if (result is not JObject snapshot) throw new InvalidOperationException(UiText.Get("QuotaDataUnavailable"));
            UpdateRateLimits(snapshot, false);
        }
        catch (Exception)
        {
            if (disposed || connectionEpoch != generation || accountEpoch != usageEpoch || revision != usageRevision) return;
            TokenLabel.Text = accountUsage.HasData ? accountUsage.Text + UiText.Get("OutOfDate") : UiText.Get("SubscriptionQuotaUnavailable");
            TokenLabel.ToolTip = accountUsage.Details + UiText.Get("RefreshFailedRetryFromAccountQuotasAutomaticRetry");
        }
    }
    private void UpdateRateLimits(JObject update, bool merge)
    {
        accountUsage.Apply(update, merge); usageRevision++;
        TokenLabel.Text = accountUsage.Text;
        TokenLabel.ToolTip = accountUsage.Details + UiText.Get("UpdatedAt") + DateTime.Now.ToString("T") + UiText.Get("RemainingSubscriptionPercentages");
    }
    private async Task LoadModelsAsync()
    {
        var choices = new List<Choice>(); string? next = null;
        do {
            var result = await Rpc.RequestAsync("model/list", new JObject { ["cursor"] = next, ["limit"] = 100 });
            foreach (var model in (JArray?)result["data"] ?? new JArray())
                if ((bool?)model["hidden"] != true) choices.Add(new Choice((string?)model["model"] ?? (string)model["id"]!, (string?)model["displayName"] ?? model["id"]!.ToString(), (JObject)model));
            next = (string?)result["nextCursor"];
        } while (next != null);
        SetModels(choices);
    }
    private void Login_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (process == null || process.Rpc.IsClosed) await ConnectAsync();
        if (loginId != null) await Rpc.RequestAsync("account/login/cancel", new JObject { ["loginId"] = loginId });
        var result = await Rpc.RequestAsync("account/login/start", new JObject { ["type"] = "chatgpt" });
        loginId = (string?)result["loginId"];
        var url = (string?)result["authUrl"] ?? throw new InvalidOperationException(UiText.Get("NoSignInURLReturned"));
        var uri = new Uri(url);
        if (uri.Scheme != "https" || !(uri.Host == "auth.openai.com" || uri.Host == "chatgpt.com" || uri.Host.EndsWith(".chatgpt.com", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(UiText.Get("UnexpectedAuthenticationURLRunCodexLoginInA"));
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        StatusLabel.Text = UiText.Get("CompleteSignInInYourBrowser");
    });
    private async Task EnsureThreadAsync()
    {
        if (tracker.ThreadId != null) return;
        var options = SessionPolicy.ThreadOptions(workspace, Permissions, Model);
        options["developerInstructions"] = UiText.Get("ChatLanguagePreference");
        var result = await Rpc.RequestAsync("thread/start", options);
        tracker.SelectThread((string?)result["thread"]?["id"] ?? throw new IOException(UiText.Get("MissingSessionID")));
        UpdateSessionHeader((JObject)result["thread"]!);
        SessionIdBox.Text = tracker.ThreadId;
    }
    private void CheckWorkspace()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var root = IdeContext.Workspace(WorkbenchPackage.Instance?.Options.WorkspacePath ?? "");
        if (!string.Equals(root, workspace, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(UiText.Get("TheSolutionChangedReconnectToUseTheNew"));
    }
    private void Send_Click(object sender, RoutedEventArgs e) => _ = RunAsync(SendAsync);
    private async Task SendAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (EditingAi) return;
        if (preferences.Service != AiService.Codex) { await SendExternalAsync(); return; }
        var prompt = PromptBox.Text.Trim();
        if (attachments.Count == 0 && await HandleSlashAsync(prompt)) { PromptBox.Clear(); return; }
        if (prompt.Length == 0 && attachments.Count == 0) return;
        if (!subscriptionAccount) throw new InvalidOperationException(UiText.Get("SignInWithChatGPTInTheAIPanel"));
        CheckWorkspace();
        // The experimental switch is process-local. Reload only at an idle turn boundary;
        // Agent/Plan keep the original CLI configuration, and the same thread is resumed.
        if (!tracker.Busy && process != null && process.AutoQuestionsEnabled != (Interaction == InteractionMode.Auto))
            await ConnectAsync();
        if (Permissions != PermissionMode.ReadOnly)
        {
            var dirty = IdeContext.DirtyFiles(workspace);
            if (dirty.Length > 0) throw new InvalidOperationException(UiText.Get("SaveYourEditorChangesFirst") + dirty);
        }
        await EnsureThreadAsync();
        if (string.IsNullOrWhiteSpace(sessionPreview)) { sessionPreview = prompt; UpdateSessionHeader(); }
        if (!tracker.Busy && Interaction == InteractionMode.Auto) await AutoInteraction.EnsureSupportedAsync(Rpc, tracker.ThreadId);
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var input = UserMessageContext.Input(prompt, IdeContext.Summary(), attachments);
        if (tracker.TurnId != null)
        {
            await Rpc.RequestAsync("turn/steer", new JObject { ["threadId"] = tracker.ThreadId, ["expectedTurnId"] = tracker.TurnId, ["input"] = input });
        }
        else
        {
            tracker.Begin(); UpdateControls(); DiffBox.Clear();
            var p = SessionPolicy.TurnOptions(tracker.ThreadId!, workspace, Permissions, Model, Effort, Interaction, fastSupported && FastBox.IsChecked == true);
            p["input"] = input;
            try {
                var response = await Rpc.RequestAsync("turn/start", p);
                tracker.Acknowledge((string)response["turn"]!["id"]!, (string?)response["turn"]!["status"] ?? "");
            }
            catch { tracker.FailedToStart(); throw; }
        }
        PromptBox.Clear(); attachments.Clear(); UpdateAttachments(); Tabs.SelectedIndex = 0;
        StatusLabel.Text = tracker.Busy ? UiText.Get("CodexIsWorking") : UiText.Get("TurnFinished");
    }
    private void Stop_Click(object sender, RoutedEventArgs e) => _ = StopAsync();
    private async Task StopAsync()
    {
        try {
            if (inferenceRequest != null) { inferenceRequest.Cancel(); return; }
            CancelRequests();
            if (tracker.TurnId != null) await Rpc.RequestAsync("turn/interrupt", new JObject { ["threadId"] = tracker.ThreadId, ["turnId"] = tracker.TurnId });
        } catch (Exception ex) { StatusLabel.Text = ex.Message; }
    }
    private void Prompt_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.Shift) {
            e.Handled = true;
            var caret = PromptBox.SelectionStart;
            PromptBox.SelectedText = Environment.NewLine;
            PromptBox.Select(caret + Environment.NewLine.Length, 0);
        } else if (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Control) {
            e.Handled = true;
            if (!e.IsRepeat && SendButton.IsEnabled) Send_Click(sender, e);
        }
    }
    private void Selection_Click(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try { attachments.Add(new JObject { ["type"] = "text", ["text"] = IdeContext.ActiveSelection() }); UpdateAttachments(); }
        catch (Exception ex) { StatusLabel.Text = ex.Message; }
    }
    private void Attach_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = UiText.Get("AttachFilesOrImages"), CheckFileExists = true };
        if (dialog.ShowDialog() != true) return;
        foreach (var path in dialog.FileNames)
        {
            var image = new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif" }.Contains(Path.GetExtension(path).ToLowerInvariant());
            attachments.Add(image ? new JObject { ["type"] = "localImage", ["path"] = path } : new JObject { ["type"] = "text", ["text"] = UiText.Get("FileAttachedByUser") + path });
        }
        UpdateAttachments();
    }
    private void ClearAttachments_Click(object sender, RoutedEventArgs e) { attachments.Clear(); UpdateAttachments(); }
    private void UpdateAttachments() => AttachmentLabel.Text = attachments.Count == 0 ? "" : string.Join("\n", attachments.Select(x => IdeContext.Limit((string?)x["path"] ?? (string?)x["text"] ?? "", 120)));
    private void Permission_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (restoringPreferences || PermissionBox == null) return;
        if (PermissionBox.SelectedIndex == 2 && MessageBox.Show(UiText.Get("AllowCodexToRunCommandsEditOutsideThe"), UiText.Get("FullAccess"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            restoringPreferences = true;
            try { PermissionBox.SelectedIndex = (int)preferences.Permissions; }
            finally { restoringPreferences = false; }
            return;
        }
        preferences.Permissions = Permissions;
        SavePreferences();
    }
    internal void AddEditorContext(bool explain)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        attachments.Add(new JObject { ["type"] = "text", ["text"] = IdeContext.ActiveSelection() }); UpdateAttachments();
        if (explain) PromptBox.Text = UiText.Get("ExplainThisCodeAndHighlightPotentialProblems");
        PromptBox.Focus();
    }
    private void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try { attachments.Add(new JObject { ["type"] = "text", ["text"] = IdeContext.Diagnostics() }); UpdateAttachments(); }
        catch (Exception ex) { StatusLabel.Text = ex.Message; }
    }
    private void AddEntry(string title, string text)
    {
        entries.Add(new ChatEntry { Id = Guid.NewGuid().ToString(), Title = title, Text = text });
        QueueChatScroll();
    }
    private void CancelRequests()
    {
        foreach (var card in requests.Values.ToArray()) card.Cancel();
        requests.Clear(); ApprovalHost.Children.Clear();
    }
    private void CloseConnection()
    {
        usageTimer.Stop(); ResetAccountUsage(UiText.Get("SubscriptionQuotaDisconnected"));
        generation++; CancelRequests(); process?.Dispose(); process = null; tracker.Disconnect(); loginId = null;
        FlushDeltas();
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; CancelBalanceRead(); claudeLoginProcess?.Dispose(); claudeLoginProcess = null; StopClaude(); inferenceRequest?.Cancel(); CloseConnection();
    }
    internal sealed class Choice
    {
        public string Id { get; }
        public string Label { get; }
        public JObject Data { get; }
        public Choice(string id, string label, JObject data) { Id = id; Label = label; Data = data; }
    }
}
