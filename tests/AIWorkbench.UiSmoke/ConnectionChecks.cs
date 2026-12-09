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
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var bodies = new List<JObject>();
        var received = 0;
        var releaseServer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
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
            Check(!Green() && button.IsEnabled, "Unverified API connection must start red and retryable.");
            ((ScrollViewer)pane.FindName("AiPanel")).Visibility = Visibility.Visible;
            ((ComboBox)pane.FindName("ProviderBox")).SelectedIndex = 0; // Unsaved cloud draft must not redirect the local retry.
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!button.IsEnabled, "Retry must disable the indicator while running.");
            Wait(() => !Busy());
            Check(!Green() && button.IsEnabled && ((TextBlock)pane.FindName("StatusLabel")).Text.Contains("503"), "Failed retry must stay red and report its error.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // No duplicate request while busy.
            Wait(() => !Busy());
            Check(Green() && !button.IsEnabled && bodies.Count == 2, "Successful retry must turn green and block redundant attempts.");
            Check(bodies.TrueForAll(b => (string?)b["model"] == "saved-model" && b["tools"] == null), "Retry must use the saved model without workspace tools.");
            Check(prefs.Service == AiService.Compatible && ((ComboBox)pane.FindName("ProviderBox")).SelectedIndex == 0,
                "Reconnect must not save or discard the draft provider selection.");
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
        } finally { releaseServer.TrySetResult(true); listener.Stop(); }
        Console.WriteLine("PASS connection indicators, saved-provider reconnect, errors, success and duplicate-click protection using a local mock server.");
    }
}
