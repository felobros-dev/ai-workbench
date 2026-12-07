using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using AIWorkbench.Core;
using Newtonsoft.Json;

namespace AIWorkbench;

public partial class WorkbenchToolWindowControl
{
    private string usageProfile = "";
    private int balanceEpoch;
    private Task? balanceReadTask;
    private CancellationTokenSource? balanceCancellation;
    private ClaudeUsageCollector? claudeUsageCollector;
    private ClaudeUsageSnapshot? claudeUsageSnapshot;
    private DispatcherTimer? claudeUsageExpiry;
    private bool claudeUsageSuspended;
    private string? claudeUsageError;

    private void CancelBalanceRead()
    {
        balanceEpoch++;
        balanceCancellation?.Cancel();
        balanceCancellation = null;
        balanceReadTask = null;
    }

    private void ConfigureUsageFooter(AiService service)
    {
        var profile = Profile(service);
        var key = service + ":" + JsonConvert.SerializeObject(profile);
        if (usageProfile != key) {
            CancelBalanceRead();
            usageProfile = key;
            ProviderUsageLabel.Text = UiText.Get(service == AiService.Compatible ? "LocalQuotaUnavailable"
                : service == AiService.ClaudeWeb ? "ClaudeUsageWaiting"
                : Providers.HasBalanceApi(service) ? "UsageNotLoaded" : Providers.Terminal(service) ? "UsageInTerminal" : "UsageInPortal");
            ProviderUsageLabel.ToolTip = ProviderUsageLabel.Text;
        }
        TokenLabel.Visibility = Show(service == AiService.Codex);
        ProviderUsageLabel.Visibility = Show(service != AiService.Codex);
        UsagePortalButton.Visibility = Show(Providers.UsageUrl(service, profile.Endpoint).Length > 0);
        UsageRefreshButton.Visibility = Show(service == AiService.Codex || service == AiService.ClaudeWeb || Providers.HasBalanceApi(service));
        UsageRefreshButton.IsEnabled = service == AiService.Codex
            ? subscriptionAccount && process != null && !process.Rpc.IsClosed
            : service == AiService.ClaudeWeb ? claudeUsageCollector != null && !claudeUsageSuspended
            : balanceReadTask == null || balanceReadTask.IsCompleted;
        if (service == AiService.ClaudeWeb) UpdateClaudeUsageDisplay();
    }

    private void StartBalanceRefresh()
    {
        if (!disposed && Providers.HasBalanceApi(preferences.Service)) {
            usageTimer.Start();
            _ = RefreshProviderUsageAsync();
        }
    }

    private Task RefreshProviderUsageAsync()
    {
        if (disposed) return Task.CompletedTask;
        var service = preferences.Service;
        if (service == AiService.Codex) return ReadRateLimitsAsync();
        if (service == AiService.ClaudeWeb) {
            claudeUsageCollector?.Refresh();
            UpdateClaudeUsageDisplay();
            return Task.CompletedTask;
        }
        if (!Providers.HasBalanceApi(service)) return Task.CompletedTask;
        if (balanceReadTask != null && !balanceReadTask.IsCompleted) return balanceReadTask;
        return balanceReadTask = ReadBalanceAsync(service, Profile(service), balanceEpoch);
    }

    private async Task ReadBalanceAsync(AiService service, InferenceProfile profile, int epoch)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        balanceCancellation = cancellation;
        UsageRefreshButton.IsEnabled = false;
        ProviderUsageLabel.Text = UiText.Get("AccountUsageRefreshing");
        try {
            var balance = await CreateInferenceClient(service, profile).BalanceAsync(cancellation.Token);
            if (disposed || epoch != balanceEpoch) return;
            ProviderUsageLabel.Text = balance;
            ProviderUsageLabel.ToolTip = balance + UiText.Get("UpdatedAt") + DateTime.Now.ToString("T");
        } catch (Exception ex) {
            if (disposed || epoch != balanceEpoch) return;
            ProviderUsageLabel.Text = UiText.Get("AccountUsageUnavailable");
            ProviderUsageLabel.ToolTip = ProviderUsageLabel.Text + "\n" + ex.Message;
        } finally {
            if (!disposed && epoch == balanceEpoch) {
                balanceCancellation = null;
                UsageRefreshButton.IsEnabled = true;
            }
        }
    }

    private void UsageRefresh_Click(object sender, RoutedEventArgs e) => _ = RefreshProviderUsageAsync();

    private string PrepareClaudeUsage()
    {
        StopClaudeUsage();
        try {
            var collector = new ClaudeUsageCollector();
            claudeUsageCollector = collector;
#pragma warning disable VSTHRD001 // File notifications are delivered on a worker; only dispatch a UI update.
            collector.Updated += sample => {
                try {
                    if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.InvokeAsync(() => ApplyClaudeUsage(collector, sample));
                } catch (InvalidOperationException) { /* The IDE dispatcher is shutting down. */ }
            };
#pragma warning restore VSTHRD001
            UpdateClaudeUsageDisplay();
            return " --settings \"" + collector.SettingsPath + "\"";
        } catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is ArgumentException) {
            claudeUsageError = ex.Message;
            UpdateClaudeUsageDisplay();
            return "";
        }
    }

    private void ApplyClaudeUsage(ClaudeUsageCollector collector, ClaudeUsageSnapshot? sample)
    {
        if (disposed || claudeUsageCollector != collector || claudeUsageSuspended || preferences.Service != AiService.ClaudeWeb) return;
        claudeUsageSnapshot = sample;
        UpdateClaudeUsageDisplay();
    }

    private void SuspendClaudeUsage()
    {
        claudeUsageSuspended = true;
        claudeUsageSnapshot = null;
        claudeUsageExpiry?.Stop();
        UpdateClaudeUsageDisplay();
    }

    private void StopClaudeUsage()
    {
        claudeUsageExpiry?.Stop();
        var collector = claudeUsageCollector;
        claudeUsageCollector = null;
        collector?.Dispose();
        claudeUsageSnapshot = null;
        claudeUsageError = null;
        claudeUsageSuspended = false;
        UpdateClaudeUsageDisplay();
    }

    private void UpdateClaudeUsageDisplay()
    {
        if (disposed || preferences.Service != AiService.ClaudeWeb) return;
        UsageRefreshButton.IsEnabled = claudeUsageCollector != null && !claudeUsageSuspended;
        claudeUsageExpiry?.Stop();
        var now = DateTimeOffset.UtcNow;
        var usage = !claudeUsageSuspended && claudeAuthenticated ? claudeUsageSnapshot?.Usage(now) : null;
        ProviderUsageLabel.Text = usage?.HasData == true ? usage.Text : UiText.Get(claudeUsageSuspended ? "ClaudeUsageAfterLogin"
            : claudeUsageError != null ? "AccountUsageUnavailable" : claudeUsageCollector == null ? "ClaudeUsageInactive" : "ClaudeUsageWaiting");
        ProviderUsageLabel.ToolTip = usage?.HasData == true
            ? usage.Details + UiText.Get("UpdatedAt") + claudeUsageSnapshot!.CapturedAt.ToLocalTime().ToString("g") + "\n" + UiText.Get("ClaudeUsageHint")
            : ProviderUsageLabel.Text + "\n" + (claudeUsageError ?? UiText.Get("ClaudeUsageHint"));
        if (!claudeUsageSuspended && claudeUsageSnapshot?.NextReset(now) is DateTimeOffset reset) {
            if (claudeUsageExpiry == null) {
                claudeUsageExpiry = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
                claudeUsageExpiry.Tick += (_, _) => UpdateClaudeUsageDisplay();
            }
            var delay = reset - now + TimeSpan.FromMilliseconds(100);
            claudeUsageExpiry.Interval = delay > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : delay;
            claudeUsageExpiry.Start();
        }
    }

    private void UsagePortal_Click(object sender, RoutedEventArgs e) => _ = RunAsync(() => {
        var url = Providers.UsageUrl(preferences.Service, Profile(preferences.Service).Endpoint);
        if (url.Length > 0) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        return Task.CompletedTask;
    });
}
