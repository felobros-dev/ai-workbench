using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using AIWorkbench;
using AIWorkbench.Core;
using AIWorkbench.Ui;
using Newtonsoft.Json.Linq;

internal static class PreferencesChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Invoke(object target, string method, params object[] args) => target.GetType().GetMethod(method, Private)!.Invoke(target, args);
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static T Named<T>(WorkbenchToolWindowControl control, string name) => (T)control.FindName(name);
    private static WorkbenchToolWindowControl Create(ClientPreferences preferences, Action<ClientPreferences>? save = null)
        => (WorkbenchToolWindowControl)Activator.CreateInstance(typeof(WorkbenchToolWindowControl), Private, null, new object?[] { preferences, save }, null)!;

    public static void Run()
    {
        HostedProfilePersistence();
        TimeoutPersistence();
        var stored = "";
        var saves = 0;
        var legacy = new ClientPreferences { ClaudeFont = "Lucida Sans Unicode", ClaudeFontSize = 17 };
        using (var pane = Create(legacy))
        {
            var fonts = (ComboBox)pane.FindName("ClaudeFontBox");
            if (fonts.Items.Contains("Lucida Sans Unicode") || fonts.Items.Contains("Arial") ||
                !Equals(fonts.SelectedItem, "Lucida Console") || legacy.ClaudeFont != "Lucida Console" ||
                !Equals(((ComboBox)pane.FindName("ClaudeSizeBox")).SelectedItem, 17))
                throw new Exception("Legacy proportional font must migrate to a fixed-width face and preserve point size");
        }
        var initial = new ClientPreferences { Model = "model-b", Effort = "high", Mode = InteractionMode.Auto,
            Permissions = PermissionMode.FullAccess, Fast = true, Think = true, ShowArchived = true };
        using (var control = Create(initial, p => { stored = p.Serialize(); saves++; }))
        {
            Check(Named<ComboBox>(control, "ModeBox").SelectedIndex == 2, "Auto not restored");
            Check(Named<ComboBox>(control, "PermissionBox").SelectedIndex == 2, "Confirmed permission not restored");
            Check(Named<CheckBox>(control, "ThinkBox").IsChecked == true, "Think not restored");
            Check(saves == 0, "Construction overwrote saved settings");
            Models(control, true);
            Check(SelectedModel(control) == "model-b", "Saved model lost to server default");
            Check((string?)Named<ComboBox>(control, "EffortBox").SelectedItem == "high", "Saved effort lost to server default");
            Check(Named<CheckBox>(control, "FastBox").IsChecked == true && Named<CheckBox>(control, "FastBox").IsEnabled, "Fast preference not applied");
            Models(control, false);
            Check(SelectedModel(control) == "model-a", "Missing model did not fall back");
            Check(!Named<CheckBox>(control, "FastBox").IsEnabled, "Unsupported Fast enabled");
            Check(initial.Model == "model-b" && initial.Effort == "high" && initial.Fast && saves == 0, "Catalog refresh erased preferences");
            Models(control, true);
            Check(SelectedModel(control) == "model-b", "Returning model not restored");
            Named<ComboBox>(control, "EffortBox").SelectedItem = "low";
            Named<ComboBox>(control, "ModeBox").SelectedIndex = 1;
            Named<ComboBox>(control, "PermissionBox").SelectedIndex = 1;
            Named<CheckBox>(control, "FastBox").IsChecked = false;
            Named<CheckBox>(control, "ThinkBox").IsChecked = false;
            Named<CheckBox>(control, "ArchivedBox").IsChecked = false;
            Check(saves == 6, "Not all selection changes were persisted immediately");
            Invoke(control, "ResetChat");
            Invoke(control, "LoadThread", JObject.Parse("{'id':'resume-test','turns':[]}"));
            Models(control, true);
            Check((string?)Named<ComboBox>(control, "EffortBox").SelectedItem == "low" && Named<ComboBox>(control, "ModeBox").SelectedIndex == 1, "Resume/reset/reconnect erased selections");
        }
        using (var reopened = Create(ClientPreferences.Parse(stored)))
        {
            Models(reopened, true);
            Check(SelectedModel(reopened) == "model-b" && (string?)Named<ComboBox>(reopened, "EffortBox").SelectedItem == "low", "Reopened pane lost model/effort");
            Check(Named<ComboBox>(reopened, "ModeBox").SelectedIndex == 1 && Named<ComboBox>(reopened, "PermissionBox").SelectedIndex == 1, "Reopened pane lost mode/permissions");
            Check(Named<CheckBox>(reopened, "FastBox").IsChecked == false && Named<CheckBox>(reopened, "ThinkBox").IsChecked == false && Named<CheckBox>(reopened, "ArchivedBox").IsChecked == false, "Reopened pane lost checkboxes");
            Named<ComboBox>(reopened, "ModelBox").SelectedIndex = 0;
            Check((string?)Named<ComboBox>(reopened, "EffortBox").SelectedItem == "medium", "Unsupported effort did not fall back safely");
            Thinking(reopened);
        }
        using (var failingStore = Create(new ClientPreferences(), _ => throw new InvalidOperationException("test storage unavailable")))
        {
            Named<CheckBox>(failingStore, "ThinkBox").IsChecked = true;
            Check(Named<TextBlock>(failingStore, "StatusLabel").Text.Contains("Preferenze non salvate"), "Storage failure was hidden");
        }
        Console.WriteLine("PASS persistent selections, catalog fallback, reopened pane, storage failure, Think history/streaming and toggling while busy.");
    }

    private static void TimeoutPersistence()
    {
        string stored = "";
        using (var pane = Create(new ClientPreferences { Service = AiService.Compatible }, p => stored = p.Serialize())) {
            var timeout = Named<TextBox>(pane, "ResponseTimeoutBox");
            var ai = Named<Button>(pane, "AiButton");
            void Toggle() => ai.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Toggle();
            Check(timeout.Text == "5" && timeout.ToolTip?.ToString()?.Contains("0") == true && timeout.ToolTip.ToString()!.Contains("Stop"),
                "Timeout must default to five minutes and explain zero and Stop in its tooltip.");
            Named<ComboBox>(pane, "ExternalModel").Text = "local-test";
            timeout.Text = "30";
            Toggle();
            Check((double?)ClientPreferences.Parse(stored).Profiles[AiService.Compatible.ToString()]?["ResponseTimeoutMinutes"] == 30,
                "Local response timeout was not saved.");
            Toggle();
            Named<ComboBox>(pane, "ProviderBox").SelectedItem = "Mistral AI";
            Check(timeout.Text == "5", "Local timeout leaked to a different provider.");
            Named<ComboBox>(pane, "ProviderBox").SelectedIndex = 2;
            Check(timeout.Text == "30", "Local timeout was lost when returning to the provider.");
            timeout.Text = "0";
            Toggle();
            Toggle();
            timeout.Text = 0.5d.ToString(System.Globalization.CultureInfo.CurrentCulture);
            Toggle();
            Check((double?)ClientPreferences.Parse(stored).Profiles[AiService.Compatible.ToString()]?["ResponseTimeoutMinutes"] == 0.5,
                "Fractional minutes must follow the current locale and survive saving.");
            Toggle();
            timeout.Text = "0";
            Toggle();
            var saved = stored;
            foreach (var invalid in new[] { "-1", "1441", "NaN", "", "abc" }) {
                if (Named<ScrollViewer>(pane, "AiPanel").Visibility != Visibility.Visible) Toggle();
                timeout.Text = invalid;
                Toggle();
                Check(stored == saved && Named<ScrollViewer>(pane, "AiPanel").Visibility == Visibility.Visible,
                    "Invalid timeout must not replace the active saved profile.");
            }
        }
        using (var reopened = Create(ClientPreferences.Parse(stored)))
            Check(Named<TextBox>(reopened, "ResponseTimeoutBox").Text == "0", "Unlimited response timeout did not survive reopening.");
        Console.WriteLine("PASS timeout preference, zero tooltip, provider isolation, validation and reopen persistence.");
    }

    private static void HostedProfilePersistence()
    {
        string stored = "";
        using (var pane = Create(new ClientPreferences(), p => stored = p.Serialize())) {
            var ai = Named<Button>(pane, "AiButton");
            void Toggle() => ai.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Toggle();
            var provider = Named<ComboBox>(pane, "ProviderBox");
            var mode = Named<ComboBox>(pane, "AccessModeBox");
            var model = Named<ComboBox>(pane, "ExternalModel");
            var key = Named<PasswordBox>(pane, "DirectKeyBox");
            var endpoint = Named<TextBox>(pane, "EndpointBox");
            provider.SelectedItem = "Kimi";
            mode.SelectedIndex = 1;
            model.Text = "k3";
            key.Password = "test-kimi-subscription";
            Toggle();
            Check(!stored.Contains("test-kimi-subscription") && ClientPreferences.Parse(stored).Service == AiService.KimiCode, "Kimi plan saved");
            Toggle();
            mode.SelectedIndex = 0;
            Check(key.Password.Length == 0 && endpoint.Text == "https://api.moonshot.ai/v1" && model.Text.Length == 0, "API/plan isolation");
            provider.SelectedItem = "Microsoft · Azure OpenAI";
            mode.SelectedIndex = 1;
            var tenant = Named<TextBox>(pane, "AzureTenantBox");
            var app = Named<TextBox>(pane, "AzureClientBox");
            endpoint.Text = "https://resource.openai.azure.com";
            model.Text = "production-deployment";
            key.Password = "test-app-secret";
            Toggle();
            Check(Named<ScrollViewer>(pane, "AiPanel").Visibility == Visibility.Visible && ClientPreferences.Parse(stored).Service == AiService.KimiCode,
                "Invalid Entra tenant must not overwrite the active profile");
            tenant.Text = "10000000-0000-0000-0000-000000000001";
            app.Text = "10000000-0000-0000-0000-000000000002";
            Toggle();
            Check(!stored.Contains("test-app-secret") && ClientPreferences.Parse(stored).Service == AiService.AzureEntra, "Entra identity saved");
        }
        using (var pane = Create(ClientPreferences.Parse(stored))) {
            var provider = Named<ComboBox>(pane, "ProviderBox");
            var model = Named<ComboBox>(pane, "ExternalModel");
            var key = Named<PasswordBox>(pane, "DirectKeyBox");
            var mode = Named<ComboBox>(pane, "AccessModeBox");
            Check(mode.SelectedIndex == 1 && model.Text == "production-deployment" && key.Password == "test-app-secret",
                "Azure deployment, identity and secret must survive reopening");
            provider.SelectedItem = "Kimi";
            Check(mode.SelectedIndex == 1 && model.Text == "k3" && key.Password == "test-kimi-subscription",
                "Returning to Kimi must restore last access mode and per-mode secret");
            var region = Named<ComboBox>(pane, "RegionAddress");
            region.SelectedIndex = 1;
            Check(key.Password.Length == 0 && model.Text.Length == 0 && Named<TextBox>(pane, "EndpointBox").Text == "https://api.kimi.com/coding/v1",
                "Switching region must clear previous credentials and model");
        }
    }

    private static void Models(WorkbenchToolWindowControl control, bool includeSaved)
    {
        var type = typeof(WorkbenchToolWindowControl).GetNestedType("Choice", BindingFlags.NonPublic)!;
        var choices = (IList)Activator.CreateInstance(typeof(System.Collections.Generic.List<>).MakeGenericType(type))!;
        choices.Add(Activator.CreateInstance(type, "model-a", "Default model", JObject.Parse("{'isDefault':true,'supportedReasoningEfforts':[{'reasoningEffort':'medium'}],'defaultReasoningEffort':'medium'}")));
        if (includeSaved) choices.Add(Activator.CreateInstance(type, "model-b", "Saved model", JObject.Parse("{'additionalSpeedTiers':['fast'],'supportedReasoningEfforts':[{'reasoningEffort':'low'},{'reasoningEffort':'high'}],'defaultReasoningEffort':'low'}")));
        Invoke(control, "SetModels", choices);
    }

    private static string? SelectedModel(WorkbenchToolWindowControl control)
    {
        var selected = Named<ComboBox>(control, "ModelBox").SelectedItem;
        return (string?)selected?.GetType().GetProperty("Id")!.GetValue(selected);
    }

    private static void Thinking(WorkbenchToolWindowControl control)
    {
        var chat = Named<ListBox>(control, "ChatList");
        var think = Named<CheckBox>(control, "ThinkBox");
        Check(think.IsChecked == false, "Think must initially be off in this test");
        Invoke(control, "LoadThread", JObject.Parse("{'id':'think-test','turns':[{'id':'old','status':'completed','items':[{'id':'r','type':'reasoning','summary':['Riepilogo di prova']},{'id':'p','type':'plan','text':'Piano visibile'},{'id':'a','type':'agentMessage','text':'Risposta visibile'}]}]}"));
        Check(chat.Items.Count == 2 && chat.Items.Cast<ChatEntry>().All(e => !e.IsReasoning), "Hidden history reasoning left a blank row or hid normal content");
        think.IsChecked = true;
        Check(chat.Items.Count == 3, "Think did not restore history reasoning");
        think.IsChecked = false;
        Invoke(control, "OnNotification", JObject.Parse("{'method':'item/reasoning/summaryTextDelta','params':{'threadId':'think-test','itemId':'stream','delta':'Prima parte'}}"));
        Invoke(control, "FlushDeltas");
        Check(chat.Items.Count == 2, "Delta-before-start leaked hidden reasoning");
        think.IsChecked = true;
        Check(chat.Items.Cast<ChatEntry>().Single(e => e.Id == "stream").Text == "Prima parte", "Hidden delta lost");
        think.IsChecked = false;
        Invoke(control, "OnNotification", JObject.Parse("{'method':'item/completed','params':{'threadId':'think-test','item':{'id':'stream','type':'reasoning','summary':['Riepilogo completo']}}}"));
        var tracker = (TurnTracker)control.GetType().GetField("tracker", Private)!.GetValue(control)!;
        tracker.Begin();
        Invoke(control, "UpdateControls");
        Check(think.IsEnabled && !Named<ComboBox>(control, "ModeBox").IsEnabled, "Think disabled while busy or mode changes allowed mid-turn");
        think.IsChecked = true;
        Check(chat.Items.Cast<ChatEntry>().Single(e => e.Id == "stream").Text == "Riepilogo completo", "Completed reasoning not restored");
        tracker.FailedToStart();
        Invoke(control, "UpdateControls");
    }
}
