using System;
using System.Diagnostics;
using System.Windows.Media;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using AIWorkbench.Core;
using AIWorkbench.Ui;
using Newtonsoft.Json.Linq;

namespace AIWorkbench;

public partial class WorkbenchToolWindowControl
{
    private static string[] ServiceNames => Enum.GetValues(typeof(AiService)).Cast<AiService>()
        .Select(service => service == AiService.Compatible ? UiText.Get("LocalFamily") : Providers.Get(service).Name +
            (Providers.Terminal(service) || service == AiService.Codex || service == AiService.KimiCode ||
             service == AiService.QwenToken || service == AiService.QwenCoding ? " · " + UiText.Get("RememberedAccess") : "")).ToArray();
    private readonly JArray apiHistory = new();
    private CancellationTokenSource? inferenceRequest;
    private string protectedDraftKey = "";
    private bool restoringEndpoint;
    private bool claudeAuthenticated;
    private int claudeStatusRevision;
    private Process? claudeLoginProcess;
    private AiService? verifiedApiService;
    private InferenceProfile? verifiedApiProfile;
    private readonly Func<AiService, InferenceProfile, Task>? connectProvider;
    private AiService? connectingService;
    private string claudeConnectionStatus = "Disconnected";

    private bool ApiIsVerified(AiService service, InferenceProfile profile) =>
        verifiedApiService == service && verifiedApiProfile != null && verifiedApiProfile.Model == profile.Model
        && verifiedApiProfile.TenantId == profile.TenantId && verifiedApiProfile.ClientId == profile.ClientId
        && verifiedApiProfile.Endpoint == profile.Endpoint && verifiedApiProfile.KeyVariable == profile.KeyVariable
        && verifiedApiProfile.WorkspaceId == profile.WorkspaceId && verifiedApiProfile.ProtectedApiKey == profile.ProtectedApiKey;

    private AiService DraftService => AccessModeBox.SelectedItem is Choice selection
        ? (AiService)Enum.Parse(typeof(AiService), selection.Id) : preferences.Service;

    private void Family_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ProviderBox.SelectedIndex < 0) return;
        var family = Providers.Families[ProviderBox.SelectedIndex];
        var remembered = (string?)preferences.LastAccess[family[0].ToString()];
        var service = family.Contains(preferences.Service) ? preferences.Service :
            Enum.TryParse<AiService>(remembered, out var saved) && family.Contains(saved) ? saved : family[0];
        AccessModePanel.Visibility = Show(family.Length > 1);
        AccessModeBox.ItemsSource = family.Select(mode => new Choice(mode.ToString(), ServiceNames[(int)mode], new JObject())).ToArray();
        AccessModeBox.SelectedIndex = Array.IndexOf(family, service);
    }
    private bool EditingAi => AiPanel.Visibility == Visibility.Visible;
    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private InferenceProfile Profile(AiService service) => preferences.Profiles[service.ToString()] is JObject saved
        ? saved.ToObject<InferenceProfile>() ?? InferenceProfile.Default(service) : InferenceProfile.Default(service);

    private void InitializeAi()
    {
        ClaudeSizeBox.ItemsSource = Enumerable.Range(8, 25);
        ClaudeSizeBox.SelectedItem = preferences.ClaudeFontSize;
        preferences.ClaudeFont = TerminalFonts.Resolve(preferences.ClaudeFont);
        ClaudeFontBox.ItemsSource = TerminalFonts.Families;
        ClaudeFontBox.SelectedItem = preferences.ClaudeFont;
        ProviderBox.ItemsSource = new[] { "ChatGPT (OpenAI)", "Claude (Anthropic)", UiText.Get("LocalFamily"), "DeepSeek", "xAI · Grok",
            "Kimi", "Google · Gemini", "Mistral AI", "Alibaba Cloud · Qwen", "Microsoft · Azure OpenAI" };
        ProviderBox.SelectedIndex = Array.FindIndex(Providers.Families, family => family.Contains(preferences.Service));
        UpdateControls();
    }

    private void ClaudeFont_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ClaudeFontBox.SelectedItem is string family && ClaudeSizeBox.SelectedItem is int points) {
            ClaudeFontSample.FontSize = points * 96.0 / 72.0;
            activeTerminal?.SetFont(family, points);
        }
    }

    private static byte[] KeyScope(string endpoint) => Encoding.UTF8.GetBytes(endpoint.Trim().TrimEnd('/'));

    private static string UnprotectKey(InferenceProfile profile)
    {
        if (profile.ProtectedApiKey.Length == 0) return "";
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(profile.ProtectedApiKey),
            KeyScope(profile.Endpoint), DataProtectionScope.CurrentUser));
    }

    private static InferenceClient CreateInferenceClient(AiService service, InferenceProfile profile) =>
        new InferenceClient(service, profile, apiKey: UnprotectKey(profile));

    private void DirectKey_Changed(object sender, RoutedEventArgs e) => protectedDraftKey = "";

    private void Endpoint_Changed(object sender, TextChangedEventArgs e)
    {
        if (restoringEndpoint || DirectKeyBox == null || !Providers.CustomAddress(DraftService) && Providers.Get(DraftService).Endpoints.Length < 2) return;
        if (!Equals(RegionAddress.SelectedItem, EndpointBox.Text)) RegionAddress.SelectedIndex = -1;
        DirectKeyBox.Clear();
        KeyVariableBox.Clear();
        ExternalModel.ItemsSource = null;
        ExternalModel.Text = "";
        protectedDraftKey = "";
    }

    private void RegionAddress_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!restoringEndpoint && RegionAddress.SelectedItem is string address) EndpointBox.Text = address;
    }

    private void ProviderConsole_Click(object sender, RoutedEventArgs e) => _ = RunAsync(() => {
        var url = Providers.Get(DraftService).ConsoleUrl;
        if (url.Length > 0) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        return Task.CompletedTask;
    });

    private void AgentLogin_Click(object sender, RoutedEventArgs e) => _ = RunAsync(() => {
        OfficialAgent.Login(DraftService);
        return Task.CompletedTask;
    });

    private void Provider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (AccessModeBox.SelectedItem == null) return;
        var service = DraftService;
        var profile = Profile(service);
        var web = Providers.Terminal(service);
        CodexPanel.Visibility = Show(service == AiService.Codex);
        ExternalPanel.Visibility = Show(service != AiService.Codex);
        HttpOptions.Visibility = Show(!web);
        ApiModelPanel.Visibility = Visibility.Visible;
        ClaudeOptions.Visibility = Show(service == AiService.ClaudeWeb);
        AgentLogin.Visibility = Show(Providers.OfficialCli(service));
        ProviderConsole.Visibility = Show(Providers.Get(service).ConsoleUrl.Length > 0);
        string? hint = service switch {
            AiService.Azure or AiService.AzureEntra => "AzureEndpointHint",
            AiService.Mistral => "MistralQuotaHint",
            AiService.Qwen => "QwenRegionHint",
            AiService.KimiCode or AiService.QwenToken or AiService.QwenCoding => "PlanKeyHint",
            AiService.GrokBuild or AiService.Antigravity => "AgentHint",
            _ => null
        };
        ProviderHint.Visibility = Show(hint != null);
        ProviderHint.Text = hint == null ? "" : UiText.Get(hint);
        ProviderModelLabel.Text = UiText.Get(Providers.IsAzure(service) ? "DeploymentName" : "Model");
        ProbeModel.Visibility = Show(!web);
        RetrieveModelsButton.Visibility = Show(!Providers.IsAzure(service));
        WorkspaceIdPanel.Visibility = Show(service == AiService.AnthropicApi);
        AzureIdentityPanel.Visibility = Show(service == AiService.AzureEntra);
        SecretLabel.Text = UiText.Get(service == AiService.AzureEntra ? "ClientSecretLabel" : "DirectApiKey");
        AzureTenantBox.Text = profile.TenantId;
        AzureClientBox.Text = profile.ClientId;
        FileAccessBox.SelectedIndex = profile.FileAccess;
        InterventionBox.SelectedIndex = Enum.IsDefined(typeof(FileIntervention), profile.Intervention) ? (int)profile.Intervention : 0;
        EndpointBox.IsReadOnly = !Providers.CustomAddress(service);
        restoringEndpoint = true;
        try {
            var addresses = Providers.Get(service).Endpoints;
            RegionAddress.ItemsSource = addresses;
            RegionAddress.SelectedItem = profile.Endpoint;
            RegionAddress.Visibility = Show(addresses.Length > 1);
            EndpointBox.Text = profile.Endpoint;
        }
        finally { restoringEndpoint = false; }
        DirectKeyPanel.Visibility = Show(!web);
        DirectKeyBox.Clear();
        protectedDraftKey = "";
        if (!web) {
            try {
                DirectKeyBox.Password = UnprotectKey(profile);
                protectedDraftKey = profile.ProtectedApiKey;
            } catch (Exception ex) when (ex is CryptographicException || ex is FormatException) {
                StatusLabel.Text = UiText.Get("ReenterApiKey");
            }
            if (service == AiService.Compatible && profile.KeyVariable.StartsWith("sk-", StringComparison.OrdinalIgnoreCase)) {
                DirectKeyBox.Password = profile.KeyVariable;
                profile.KeyVariable = "";
            }
        }
        KeyVariableBox.Text = profile.KeyVariable;
        ApiWorkspaceBox.Text = profile.WorkspaceId;
        OutputTokensBox.Text = profile.OutputTokens.ToString();
        ResponseTimeoutBox.Text = profile.ResponseTimeoutMinutes.ToString(System.Globalization.CultureInfo.CurrentCulture);
        ExternalModel.Text = "";
        ExternalModel.IsEditable = Providers.ManualModel(service);
        ExternalModel.ToolTip = UiText.Get(Providers.IsAzure(service) ? "AzureDeploymentHint" : ExternalModel.IsEditable ? "ManualModelHint" : "ModelSelectionHint");
        ExternalModel.ItemsSource = profile.Model.Length == 0 ? Array.Empty<string>() : new[] { profile.Model };
        ExternalModel.SelectedItem = profile.Model;
        if (ExternalModel.IsEditable) ExternalModel.Text = profile.Model;
        if (service == AiService.ClaudeWeb && EditingAi) _ = RefreshClaudeStatusAsync();
    }

    private InferenceProfile ReadProfile()
    {
        if (Providers.Terminal(DraftService)) return new InferenceProfile {
            Model = ExternalModel.IsEditable ? ExternalModel.Text.Trim() : ExternalModel.SelectedItem as string ?? ""
        };
        if (!int.TryParse(OutputTokensBox.Text, out var tokens) || tokens < 1)
            throw new ArgumentException(UiText.Get("EnterAPositiveOutputTokenLimit"));
        if (!double.TryParse(ResponseTimeoutBox.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var timeoutMinutes) ||
            double.IsNaN(timeoutMinutes) || double.IsInfinity(timeoutMinutes) || timeoutMinutes < 0 || timeoutMinutes > 1440)
            throw new ArgumentException(UiText.Get("InvalidResponseTimeout"));
        var profile = new InferenceProfile { Model = ExternalModel.IsEditable ? ExternalModel.Text.Trim() : ExternalModel.SelectedItem as string ?? "", Endpoint = EndpointBox.Text.Trim(),
            TenantId = AzureTenantBox.Text.Trim(), ClientId = AzureClientBox.Text.Trim(), KeyVariable = KeyVariableBox.Text.Trim(), OutputTokens = tokens, ResponseTimeoutMinutes = timeoutMinutes,
            FileAccess = FileAccessBox.SelectedIndex, Intervention = (FileIntervention)Math.Max(0, InterventionBox.SelectedIndex), WorkspaceId = ApiWorkspaceBox.Text.Trim() };
        if (profile.KeyVariable.Length != 0 && !System.Text.RegularExpressions.Regex.IsMatch(profile.KeyVariable, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
            throw new ArgumentException(UiText.Get("PasteInApiKey"));
        if (DirectKeyBox.Password.Trim().Length != 0) {
            if (protectedDraftKey.Length == 0)
                protectedDraftKey = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(DirectKeyBox.Password.Trim()),
                    KeyScope(profile.Endpoint), DataProtectionScope.CurrentUser));
            profile.ProtectedApiKey = protectedDraftKey;
        }
        if (DraftService != AiService.Compatible && profile.ProtectedApiKey.Length == 0 && profile.KeyVariable.Length == 0)
            throw new ArgumentException(UiText.Get("EnterProviderKey"));
        return profile;
    }

    private void ToggleAi_Click(object sender, RoutedEventArgs e)
    {
        if (actionBusy || tracker.Busy) return;
        if (!EditingAi) {
            AiPanel.Visibility = Visibility.Visible;
            if (DraftService == AiService.ClaudeWeb) _ = RefreshClaudeStatusAsync();
            UpdateControls();
            return;
        }
        try {
            var next = DraftService;
            var changed = next != preferences.Service || next == AiService.ClaudeWeb && claudeUsageSuspended;
            var profiles = (JObject)preferences.Profiles.DeepClone();
            if (next != AiService.Codex) {
                var profile = ReadProfile();
                if (next == AiService.ClaudeWeb) {
                    _ = ClaudeSession.Executable();
                    CheckClaudeModel(profile.Model);
                } else if (Providers.OfficialCli(next)) {
                    _ = OfficialAgent.Command(next, profile.Model);
                } else {
                    _ = CreateInferenceClient(next, profile);
                    if (!Providers.AcceptsModel(next, profile.Model)) throw new ArgumentException(UiText.Get("SelectOrEnterAModel"));
                }
                if (profile.Model.Length == 0) throw new ArgumentException(UiText.Get("SelectOrEnterAModel"));
                profiles[next.ToString()] = JObject.FromObject(profile);
                changed |= !JToken.DeepEquals(JObject.FromObject(Profile(next)), profiles[next.ToString()]);
            }
            var previous = preferences.Service;
            var oldProfiles = preferences.Profiles;
            var previousFont = preferences.ClaudeFont;
            var previousSize = preferences.ClaudeFontSize;
            if (next == AiService.ClaudeWeb) {
                preferences.ClaudeFont = ClaudeFontBox.SelectedItem as string ?? previousFont;
                preferences.ClaudeFontSize = ClaudeSizeBox.SelectedItem as int? ?? previousSize;
            }
            var previousAccess = preferences.LastAccess;
            preferences.LastAccess = (JObject)previousAccess.DeepClone();
            preferences.LastAccess[Providers.Families[ProviderBox.SelectedIndex][0].ToString()] = next.ToString();
            preferences.Service = next;
            preferences.Profiles = profiles;
            try { savePreferences?.Invoke(preferences); }
            catch {
                preferences.LastAccess = previousAccess; preferences.Service = previous; preferences.Profiles = oldProfiles;
                preferences.ClaudeFont = previousFont; preferences.ClaudeFontSize = previousSize;
                throw;
            }
            if (changed) {
                if (next != AiService.Codex || process == null) CloseConnection();
                StopClaude(); ClearProposals();
                ResetChat(); history.Clear(); apiHistory.Clear(); attachments.Clear(); UpdateAttachments();
                PromptBox.Clear(); Tabs.SelectedIndex = 0;
            }
            AiPanel.Visibility = Visibility.Collapsed;
            StatusLabel.Text = UiText.Get("AISettingsSaved");
            UpdateControls();
            StartBalanceRefresh();
            _ = ReconnectCurrentProviderAsync();
        } catch (Exception ex) { StatusLabel.Text = ex.Message; }
    }

    private void Retrieve_Click(object sender, RoutedEventArgs e) => _ = RunAsync(async () => {
        var service = DraftService;
        var profile = ReadProfile();
        using var request = new CancellationTokenSource();
        inferenceRequest = request;
        try {
            var models = service == AiService.ClaudeWeb ? await ClaudeSession.ModelsAsync(request.Token) :
                Providers.OfficialCli(service) ? await OfficialAgent.ModelsAsync(service, request.Token) :
                await CreateInferenceClient(service, profile).ModelsAsync(request.Token);
            if (disposed) return;
            ExternalModel.ItemsSource = models;
            var selected = models.Contains(profile.Model) ? profile.Model : models.FirstOrDefault();
            ExternalModel.SelectedItem = selected;
            if (ExternalModel.IsEditable) ExternalModel.Text = selected ?? profile.Model;
            StatusLabel.Text = models.Length + UiText.Get("ModelsAvailable");
        } catch {
            if (service == verifiedApiService) verifiedApiService = null;
            throw;
        } finally { inferenceRequest = null; }
    });

    private void ProbeModel_Click(object sender, RoutedEventArgs e) => _ = RunAsync(() =>
        WithConnectionAttemptAsync(DraftService, () => ProbeApiAsync(DraftService, ReadProfile())));

    private void Reconnect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && !button.IsEnabled) return;
        _ = ReconnectCurrentProviderAsync();
    }

    private bool ProviderIsReady(AiService service) => service == AiService.Codex
        ? subscriptionAccount && process != null && !process.Rpc.IsClosed && ModelBox.SelectedItem != null
        : service == AiService.ClaudeWeb ? claudeAuthenticated && activeTerminal?.IsRunning == true
        : Providers.Terminal(service) ? activeTerminal?.IsRunning == true : ApiIsVerified(service, Profile(service));

    private bool ProviderIsConnecting(AiService service) => connectingService == service
        || Providers.Terminal(service) && startingTerminal != null
        || service == AiService.ClaudeWeb && (claudeConnectionStatus == "CheckingLogin" || claudeConnectionStatus == "PendingLogin");

    private Task ReconnectCurrentProviderAsync()
    {
        var service = preferences.Service;
        // A passive Claude sign-in check must not suppress starting the newly saved session.
        if (ProviderIsReady(service) || connectingService == service || Providers.Terminal(service) && startingTerminal != null)
            return Task.CompletedTask;
        return RunAsync(() => WithConnectionAttemptAsync(service, async () => {
            StatusLabel.Text = UiText.Get("Reconnecting");
            if (connectProvider != null) {
                var profile = Profile(service);
                await connectProvider(service, profile);
                if (!disposed && !Providers.Terminal(service) && service != AiService.Codex) {
                    verifiedApiService = service; verifiedApiProfile = profile;
                }
                if (!disposed) StatusLabel.Text = UiText.Get("Completed");
                return;
            }
            if (service == AiService.Codex) { await ConnectAsync(); return; }
            if (Providers.Terminal(service)) {
                if (service == AiService.ClaudeWeb && activeTerminal?.IsRunning == true) {
                    await RefreshClaudeStatusAsync();
                    StatusLabel.Text = UiText.Get(claudeAuthenticated ? "Completed" : "Disconnected");
                    return;
                }
                StopClaude();
                await StartTerminalAsync();
                StatusLabel.Text = UiText.Get("Completed");
                return;
            }
            await ProbeApiAsync(service, Profile(service));
        }));
    }

    private async Task WithConnectionAttemptAsync(AiService service, Func<Task> connect)
    {
        connectingService = service;
        UpdateProviderControls();
        try { await connect(); }
        catch (Exception ex) {
            if (!disposed && service == AiService.ClaudeWeb) ShowClaudeStatus("Disconnected", false, ex.Message);
            throw;
        }
        finally {
            connectingService = null;
            if (!disposed) UpdateProviderControls();
        }
    }

    private async Task ProbeApiAsync(AiService service, InferenceProfile profile)
    {
        using var request = new CancellationTokenSource();
        inferenceRequest = request;
        StopButton.IsEnabled = true;
        try {
            var client = CreateInferenceClient(service, profile);
            await client.ReplyAsync(new JArray(new JObject { ["role"] = "user", ["content"] = "Reply with OK." }), request.Token);
            if (disposed) return;
            verifiedApiService = service;
            verifiedApiProfile = profile;
            StatusLabel.Text = UiText.Get("Completed") + " · " + profile.Model;
        } catch (OperationCanceledException) when (request.IsCancellationRequested) {
            if (verifiedApiService == service) verifiedApiService = null;
            if (!disposed) StatusLabel.Text = UiText.Get("RequestInterrupted");
        } catch {
            if (verifiedApiService == service) verifiedApiService = null;
            throw;
        } finally { inferenceRequest = null; }
    }

    private static void OpenClaude(string path) => Process.Start(new ProcessStartInfo("https://claude.ai/" + path) { UseShellExecute = true })?.Dispose();
    private void ShowClaudeStatus(string key, bool authenticated, string? detail = null)
    {
        claudeAuthenticated = authenticated;
        claudeConnectionStatus = key;
        ClaudeStatusDot.Fill = key == "CheckingLogin" || key == "PendingLogin" ? Brushes.Orange
            : authenticated ? Brushes.LimeGreen : new SolidColorBrush(Color.FromRgb(239,83,80));
        var state = UiText.Get(key);
        ClaudeStatusButton.ToolTip = state + (string.IsNullOrEmpty(detail) ? "" : "\n" + detail)
            + (!authenticated && claudeLoginProcess == null && preferences.Service == AiService.ClaudeWeb ? "\n" + UiText.Get("ReconnectHint") : "");
        System.Windows.Automation.AutomationProperties.SetName(ClaudeStatusButton, state);
        UpdateProviderControls();
    }

    private async Task RefreshClaudeStatusAsync()
    {
        if (claudeLoginProcess != null) return;
        var revision = ++claudeStatusRevision;
        ShowClaudeStatus("CheckingLogin", false);
        try {
            await ClaudeSession.VerifyAccountAsync(CancellationToken.None);
            if (!disposed && revision == claudeStatusRevision) ShowClaudeStatus("Connected", true);
        } catch (Exception ex) {
            if (!disposed && revision == claudeStatusRevision) ShowClaudeStatus("Disconnected", false, ex.Message);
        }
    }

    private void ClaudeLogin_Click(object sender, RoutedEventArgs e)
    {
        if (claudeLoginProcess != null) return;
        try {
            var login = new Process { StartInfo = new ProcessStartInfo(ClaudeSession.Executable(), "auth login --claudeai") { UseShellExecute = true } };
            claudeLoginProcess = login;
            claudeStatusRevision++;
            login.EnableRaisingEvents = true;
            #pragma warning disable VSTHRD001 // Post the exit event to the pane dispatcher.
            login.Exited += (senderProcess, args) => { _ = Dispatcher.InvokeAsync(() => {
                if (claudeLoginProcess != login) return;
                claudeLoginProcess = null;
                login.Dispose();
                if (!disposed) _ = RefreshClaudeStatusAsync();
            }); };
#pragma warning restore VSTHRD001
            if (!login.Start()) throw new InvalidOperationException(UiText.Get("CouldNotStartClaudeCode"));
            SuspendClaudeUsage();
            ShowClaudeStatus("PendingLogin", false);
        } catch (Exception ex) {
            claudeLoginProcess?.Dispose(); claudeLoginProcess = null;
            ShowClaudeStatus("Disconnected", false, ex.Message);
            StatusLabel.Text = ex.Message;
        }
    }
    private void ClaudeUsage_Click(object sender, RoutedEventArgs e) => _ = RunAsync(() => { OpenClaude("settings/usage"); return Task.CompletedTask; });
    private void ApiNew_Click(object sender, RoutedEventArgs e) { apiHistory.Clear(); ClearProposals(); ResetChat(); }

    private void UpdateProviderControls()
    {
        var service = preferences.Service;
        var codex = service == AiService.Codex;
        var web = Providers.Terminal(service);
        var model = codex ? (ModelBox.SelectedItem as Choice)?.Id ?? preferences.Model : Profile(service).Model;
        ConfigureUsageFooter(service);
        AiSummary.Text = ServiceNames[(int)service] + (model.Length == 0 ? "" : " · " + model);
        var ready = ProviderIsReady(service);
        var connecting = ProviderIsConnecting(service);
        ConnectionStatusDot.Fill = connecting ? Brushes.Orange : ready ? Brushes.LimeGreen : new SolidColorBrush(Color.FromRgb(239,83,80));
        var connectionState = UiText.Get(connecting ? "Reconnecting" : ready ? "Connected" : "Disconnected");
        ConnectionStatusButton.ToolTip = connectionState + (ready || connecting ? "" : "\n" + UiText.Get(!codex && !web ? "ReconnectApiHint" : "ReconnectHint"));
        System.Windows.Automation.AutomationProperties.SetName(ConnectionStatusButton, connectionState);
        ConnectionStatusButton.IsEnabled = !ready && !connecting && !actionBusy && !tracker.Busy
            && (service != AiService.ClaudeWeb || claudeLoginProcess == null);
        ClaudeStatusButton.IsEnabled = !claudeAuthenticated && preferences.Service == AiService.ClaudeWeb
            && !connecting && !actionBusy && !tracker.Busy && claudeLoginProcess == null;
        ClaudeLogin.IsEnabled = claudeLoginProcess == null;
        AiPanel.IsEnabled = AiButton.IsEnabled = !connecting && !actionBusy && !tracker.Busy;
        SessionButtons.Visibility = Show(codex);
        ApiNewChat.Visibility = Show(!codex && !web);
        ApiNewChat.IsEnabled = !actionBusy && !EditingAi;
        ProposalPanel.IsEnabled = !EditingAi;
        ((TabItem)Tabs.Items[1]).IsEnabled = codex || !web && Profile(service).FileAccess == 2;
        ((TabItem)Tabs.Items[2]).IsEnabled = codex;
        ClaudeHost.Visibility = Show(web);
        ConversationArea.Visibility = PromptArea.Visibility = PromptSplitter.Visibility = Show(!web);
        if (!codex) {
            SendButton.IsEnabled = !actionBusy && (web || model.Length > 0);
            SendButton.Content = UiText.Get("Send");
            StopButton.IsEnabled = inferenceRequest != null;
        }
        if (EditingAi) SendButton.IsEnabled = false;
        PromptBox.IsEnabled = !web;
        AttachButtons.IsEnabled = !web;
    }

    private async Task SendExternalAsync()
    {
        await Microsoft.VisualStudio.Shell.ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (Providers.Terminal(preferences.Service)) return;
        var prompt = PromptBox.Text.Trim();
        if (attachments.Any(x => (string?)x["type"] != "text"))
            throw new InvalidOperationException(UiText.Get("ThisChatSupportsTextAttachmentsRemoveImagesBefore"));
        var content = string.Join("\n\n", new[] { prompt }.Concat(attachments.Select(x => (string?)x["text"])).Where(s => !string.IsNullOrWhiteSpace(s)));
        if (content.Length == 0) return;
        var profile = Profile(preferences.Service);
        WorkspaceFiles? files = null;
        if (profile.FileAccess > 0) {
            var root = CurrentWorkspace();
            if (workspace != root) { apiHistory.Clear(); ClearProposals(); ResetChat(); workspace = root; }
            files = new WorkspaceFiles(root);
        }
        var messages = (JArray)apiHistory.DeepClone();
        var user = new JObject { ["role"] = "user", ["content"] = content };
        messages.Add(user);
        using var request = new CancellationTokenSource();
        inferenceRequest = request;
        StopButton.IsEnabled = true;
        AddEntry(UiText.Get("You"), content);
        PromptBox.Clear(); attachments.Clear(); UpdateAttachments();
        StatusLabel.Text = UiText.Get("WaitingFor") + profile.Model;
        try {
            ReplyPending.Visibility = Visibility.Visible;
            JArray? completed = null;
            var reply = await CreateInferenceClient(preferences.Service, profile).ReplyAsync(messages, request.Token,
                commitHistory: transcript => completed = transcript,
                executeAsync: files == null ? null : (name, args) => CreateFileAgent(files, profile).ExecuteAsync(name, args, request.Token));
            if (disposed) return;
            verifiedApiService = preferences.Service;
            verifiedApiProfile = profile;
            apiHistory.Clear();
            if (completed != null) foreach (var item in completed) apiHistory.Add(item.DeepClone());
            AddEntry(profile.Model, reply);
            StatusLabel.Text = UiText.Get("Completed");
        } catch (OperationCanceledException) when (request.IsCancellationRequested) {
            if (!disposed) StatusLabel.Text = UiText.Get("RequestInterrupted");
        } catch { verifiedApiService = null; throw; }
        finally {
            ReplyPending.Visibility = Visibility.Collapsed;
            inferenceRequest = null;
            if (!disposed) _ = RefreshProviderUsageAsync();
        }
    }
}
