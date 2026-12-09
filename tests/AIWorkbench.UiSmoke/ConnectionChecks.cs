using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AIWorkbench;
using AIWorkbench.Core;
using Newtonsoft.Json.Linq;

internal static class ConnectionChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    internal static WorkbenchToolWindowControl CreateWithoutNetwork(ClientPreferences preferences, Action<ClientPreferences>? save = null) =>
        (WorkbenchToolWindowControl)Activator.CreateInstance(typeof(WorkbenchToolWindowControl), Private, null,
            new object?[] { preferences, save, new Func<AiService, InferenceProfile, Task>((_, _) => Task.CompletedTask) }, null)!;
    private static void Wait(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (!done() && DateTime.UtcNow < deadline) {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame); Thread.Sleep(10);
        }
        Check(done(), "Connection check did not finish.");
    }

    internal static void Run()
    {
        StartupRestore();
        FailedSaveDoesNotConnect();
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var bodies = new List<JObject>();
        var received = 0;
        var releaseServer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstResponse = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondResponse = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = Task.Run(async () => {
            for (var turn = 0; turn < 3; turn++) {
                using var socket = await listener.AcceptTcpClientAsync();
                using var stream = socket.GetStream();
                var header = new StringBuilder(); var one = new byte[1];
                while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) {
                    if (await stream.ReadAsync(one,0,1) == 0) throw new Exception("Unexpected HTTP EOF");
                    header.Append((char)one[0]);
                }
                var length = 0;
                foreach (var line in header.ToString().Split('\n'))
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(line.Substring(15).Trim(), CultureInfo.InvariantCulture);
                var bytes = new byte[length]; var read = 0;
                while (read < length) {
                    var count = await stream.ReadAsync(bytes,read,length-read);
                    if (count == 0) throw new Exception("Unexpected request EOF");
                    read += count;
                }
                bodies.Add(JObject.Parse(Encoding.UTF8.GetString(bytes)));
                Interlocked.Increment(ref received);
                if (turn == 2) { await releaseServer.Task; return; }
                await (turn == 0 ? firstResponse.Task : secondResponse.Task);
                var json = turn == 0 ? "{\"error\":{\"message\":\"test unavailable\"}}" : "{\"choices\":[{\"message\":{\"content\":\"OK\"}}]}";
                var payload = Encoding.UTF8.GetBytes(json);
                var reply = Encoding.ASCII.GetBytes("HTTP/1.1 " + (turn == 0 ? "503 Service Unavailable" : "200 OK") +
                    "\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: " + payload.Length + "\r\n\r\n");
                await stream.WriteAsync(reply,0,reply.Length); await stream.WriteAsync(payload,0,payload.Length);
            }
        });
        try {
            var prefs = new ClientPreferences { Service = AiService.Compatible };
            var profile = InferenceProfile.Default(AiService.Compatible);
            profile.Endpoint = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/v1";
            profile.Model = "saved-model";
            prefs.Profiles[AiService.Compatible.ToString()] = JObject.FromObject(profile);
            using var pane = (WorkbenchToolWindowControl)Activator.CreateInstance(typeof(WorkbenchToolWindowControl), Private, null, new object?[] { prefs, null }, null)!;
            var button = (Button)pane.FindName("ConnectionStatusButton");
            var dot = (Ellipse)pane.FindName("ConnectionStatusDot");
            bool Busy() => (bool)pane.GetType().GetField("actionBusy", Private)!.GetValue(pane)!;
            bool Green() => ((SolidColorBrush)dot.Fill).Color == Colors.LimeGreen;
            bool Orange() => ((SolidColorBrush)dot.Fill).Color == Colors.Orange;
            Check(!Green() && button.IsEnabled, "Unverified API connection must start red and retryable.");
            ((ScrollViewer)pane.FindName("AiPanel")).Visibility = Visibility.Visible;
            var ai = (Button)pane.FindName("AiButton");
            ai.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // Save must start a retry automatically.
            Check(Orange() && !button.IsEnabled && ((ScrollViewer)pane.FindName("AiPanel")).Visibility == Visibility.Collapsed,
                "Saving an unverified profile must automatically retry and display orange.");
            Wait(() => Volatile.Read(ref received) == 1);
            Check(Orange(), "Indicator must stay orange throughout a pending request.");
            firstResponse.SetResult(true);
            Wait(() => !Busy());
            Check(!Green() && !Orange() && button.IsEnabled && ((TextBlock)pane.FindName("StatusLabel")).Text.Contains("503"), "Failed retry must turn red and report its error.");
            ((ScrollViewer)pane.FindName("AiPanel")).Visibility = Visibility.Visible;
            ((ComboBox)pane.FindName("ProviderBox")).SelectedIndex = 0; // Unsaved cloud draft must not redirect the local retry.
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // No duplicate request while busy.
            Wait(() => Volatile.Read(ref received) == 2);
            Check(Orange() && !button.IsEnabled, "Manual retry must also show orange and block duplicate clicks.");
            secondResponse.SetResult(true);
            Wait(() => !Busy());
            Check(Green() && !button.IsEnabled && bodies.Count == 2, "Successful retry must turn green and block redundant attempts.");
            Check(bodies.TrueForAll(b => (string?)b["model"] == "saved-model" && b["tools"] == null), "Retry must use the saved model without workspace tools.");
            Check(prefs.Service == AiService.Compatible && ((ComboBox)pane.FindName("ProviderBox")).SelectedIndex == 0,
                "Reconnect must not save or discard the draft provider selection.");
            ((ComboBox)pane.FindName("ProviderBox")).SelectedIndex = 2;
            ai.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Green() && !Busy() && Volatile.Read(ref received) == 2, "Saving an already connected profile must not send another test request.");
            Check(!((TextBlock)pane.FindName("AiSummary")).Text.Contains("Connesso"), "Provider summary must use the dot instead of a connection caption.");
            pane.GetType().GetField("verifiedApiService", Private)!.SetValue(pane, null);
            pane.GetType().GetMethod("UpdateProviderControls", Private)!.Invoke(pane, null);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => Volatile.Read(ref received) == 3);
            var stop = (Button)pane.FindName("StopButton");
            Check(stop.IsEnabled, "Long reconnect requests must remain interruptible.");
            stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => !Busy());
            var interrupted = new System.Resources.ResourceManager("AIWorkbench.Localization.Strings", pane.GetType().Assembly)
                .GetString("RequestInterrupted", CultureInfo.CurrentUICulture);
            Check(!Green() && button.IsEnabled && ((TextBlock)pane.FindName("StatusLabel")).Text == interrupted,
                "Stop must cancel the retry and preserve a retryable red indicator.");
            releaseServer.SetResult(true); Wait(() => server.IsCompleted); server.GetAwaiter().GetResult();
            pane.GetType().GetMethod("ShowClaudeStatus", Private)!.Invoke(pane, new object?[] { "Disconnected", false, "test detail" });
            Check(((SolidColorBrush)((Ellipse)pane.FindName("ClaudeStatusDot")).Fill).Color != Colors.LimeGreen, "Claude disconnected dot must be red.");
            pane.GetType().GetMethod("ShowClaudeStatus", Private)!.Invoke(pane, new object?[] { "Connected", true, null });
            Check(((SolidColorBrush)((Ellipse)pane.FindName("ClaudeStatusDot")).Fill).Color == Colors.LimeGreen, "Claude verified sign-in dot must be green.");
            pane.GetType().GetMethod("ShowClaudeStatus", Private)!.Invoke(pane, new object?[] { "CheckingLogin", false, null });
            Check(((SolidColorBrush)((Ellipse)pane.FindName("ClaudeStatusDot")).Fill).Color == Colors.Orange, "Claude sign-in checks must display orange.");
        } finally { firstResponse.TrySetResult(true); secondResponse.TrySetResult(true); releaseServer.TrySetResult(true); listener.Stop(); }
        Console.WriteLine("PASS automatic retry after save, orange pending state, saved-provider reconnect, errors, success, Stop and duplicate-click protection.");
    }

    private static void FailedSaveDoesNotConnect()
    {
        var prefs = new ClientPreferences { Service = AiService.Compatible };
        var profile = InferenceProfile.Default(AiService.Compatible); profile.Model = "test-save";
        prefs.Profiles[AiService.Compatible.ToString()] = JObject.FromObject(profile);
        var original = prefs.Serialize(); var attempts = 0;
        Action<ClientPreferences> fail = _ => throw new System.IO.IOException("test save failure");
        Func<AiService, InferenceProfile, Task> connect = (_, _) => { attempts++; return Task.CompletedTask; };
        using var pane = (WorkbenchToolWindowControl)Activator.CreateInstance(typeof(WorkbenchToolWindowControl), Private, null,
            new object?[] { prefs, fail, connect }, null)!;
        var panel = (ScrollViewer)pane.FindName("AiPanel"); panel.Visibility = Visibility.Visible;
        var model = (ComboBox)pane.FindName("ExternalModel"); model.Text = "";
        var ai = (Button)pane.FindName("AiButton"); ai.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(attempts == 0 && panel.Visibility == Visibility.Visible, "Invalid settings must not trigger a connection attempt.");
        model.Text = "test-save"; ai.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(attempts == 0 && panel.Visibility == Visibility.Visible && prefs.Serialize() == original
            && ((TextBlock)pane.FindName("StatusLabel")).Text.Contains("test save failure"),
            "Storage failure must preserve the previous profile and must not trigger a connection attempt.");
    }

    private static void StartupRestore()
    {
        foreach (var service in (AiService[])Enum.GetValues(typeof(AiService))) {
            var prefs = new ClientPreferences { Service = service, Model = service == AiService.Codex ? "saved-codex" : "" };
            var profile = InferenceProfile.Default(service); profile.Model = "saved-" + service;
            prefs.Profiles[service.ToString()] = JObject.FromObject(profile);
            var calls = 0;
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<AiService, InferenceProfile, Task> connect = (selected, saved) => {
                Check(selected == service && (service == AiService.Codex || saved.Model == profile.Model), "Startup selected a different provider or model.");
                calls++; return gate.Task;
            };
            using var pane = (WorkbenchToolWindowControl)Activator.CreateInstance(typeof(WorkbenchToolWindowControl), Private, null,
                new object?[] { ClientPreferences.Parse(prefs.Serialize()), null, connect }, null)!;
            var restore = pane.GetType().GetMethod("RestoreSavedProviderCoreAsync", Private)!;
            var native = service == AiService.Codex || service == AiService.ClaudeWeb || service == AiService.GrokBuild || service == AiService.Antigravity;
            var first = (Task)restore.Invoke(pane, new object[] { false })!;
            if (native) {
                Check(first.IsCompleted && calls == 0, "CLI startup must wait for an available workspace.");
                first = (Task)restore.Invoke(pane, new object[] { true })!;
            }
            Check(calls == 1 && ((SolidColorBrush)((Ellipse)pane.FindName("ConnectionStatusDot")).Fill).Color == Colors.Orange,
                "Saved provider must start once and display orange, including Claude Code.");
            restore.Invoke(pane, new object[] { true });
            Check(calls == 1, "Repeated startup callbacks duplicated a pending connection.");
            if (service == AiService.Compatible) gate.SetException(new InvalidOperationException("test startup failure"));
            else gate.SetResult(true);
            Wait(() => first.IsCompleted);
            restore.Invoke(pane, new object[] { true });
            Check(calls == 1, "Reloading a pane must not repeat its initial attempt or an initial failure.");
            if (service == AiService.Compatible)
                Check(((TextBlock)pane.FindName("StatusLabel")).Text.Contains("test startup failure"), "Startup failure was hidden.");
        }
        var emptyCalls = 0;
        Func<AiService, InferenceProfile, Task> noConnection = (_, _) => { emptyCalls++; return Task.CompletedTask; };
        using (var pane = (WorkbenchToolWindowControl)Activator.CreateInstance(typeof(WorkbenchToolWindowControl), Private, null,
            new object?[] { new ClientPreferences(), null, noConnection }, null)!) {
            pane.GetType().GetMethod("RestoreSavedProviderCoreAsync", Private)!.Invoke(pane, new object[] { true });
            Check(emptyCalls == 0, "A new installation must not connect an unconfigured provider.");
        }
        Console.WriteLine("PASS startup restores every saved provider/model once, waits for CLI workspace readiness, preserves Claude Code mode, and avoids retries on pane reload.");
    }
}
