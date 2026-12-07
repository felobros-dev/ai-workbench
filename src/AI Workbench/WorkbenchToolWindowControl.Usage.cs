using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using AIWorkbench.Core;
using Newtonsoft.Json;

namespace AIWorkbench;

public partial class WorkbenchToolWindowControl
{
    private string usageProfile = "";
    private int balanceEpoch;
    private Task? balanceReadTask;
    private CancellationTokenSource? balanceCancellation;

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
                : Providers.HasBalanceApi(service) ? "UsageNotLoaded" : Providers.Terminal(service) ? "UsageInTerminal" : "UsageInPortal");
            ProviderUsageLabel.ToolTip = ProviderUsageLabel.Text;
        }
        TokenLabel.Visibility = Show(service == AiService.Codex);
        ProviderUsageLabel.Visibility = Show(service != AiService.Codex);
        UsagePortalButton.Visibility = Show(Providers.UsageUrl(service, profile.Endpoint).Length > 0);
        UsageRefreshButton.Visibility = Show(service == AiService.Codex || Providers.HasBalanceApi(service));
        UsageRefreshButton.IsEnabled = service == AiService.Codex
            ? subscriptionAccount && process != null && !process.Rpc.IsClosed
            : balanceReadTask == null || balanceReadTask.IsCompleted;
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

    private void UsagePortal_Click(object sender, RoutedEventArgs e) => _ = RunAsync(() => {
        var url = Providers.UsageUrl(preferences.Service, Profile(preferences.Service).Endpoint);
        if (url.Length > 0) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        return Task.CompletedTask;
    });
}
