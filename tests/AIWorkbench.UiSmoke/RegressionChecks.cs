using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIWorkbench;
using AIWorkbench.Core;
using Newtonsoft.Json.Linq;

internal static class RegressionChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Invoke(object target, string method, params object[] args)
    {
        var info = target.GetType().GetMethod(method, Private)!;
        var parameters = info.GetParameters();
        return info.Invoke(target, args.Concat(parameters.Skip(args.Length).Select(p => p.DefaultValue)).ToArray());
    }
    private static int Field(object target, string name) => (int)target.GetType().GetField(name, Private)!.GetValue(target)!;
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    public static void Run(WorkbenchToolWindowControl control)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProviderPanel();
        PreferencesChecks.Run();
        FileUiChecks.Run();
        ConnectionChecks.Run();
        SessionHeader(control);
        ContextDisplay(control);
        Usage(control);
        UsageFooter(control);
        ClaudeUsageChecks.Run();
        Questions(control);
        var ai = (Button)control.FindName("AiButton");
        ai.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Theme(control);
        ((ScrollViewer)control.FindName("AiPanel")).Visibility = Visibility.Collapsed;
        ChatLayout(control);
        CommandNodes(control);
        WebSearchAndTail(control);
        FileNodes(control);
        ActivityNodes(control);
        OperationsToggle(control);
        RequestStatus(control);
        HistoryDatesAndTooltips(control);
        Console.WriteLine("PASS quota nulls, errors without disconnect, account/connection races, chat persistence, exclusive choices, validation and dark templates.");
    }

    private static void ProviderPanel()
    {
        using var pane = ConnectionChecks.CreateWithoutNetwork(new ClientPreferences());
        var prompt = (TextBox)pane.FindName("PromptBox");
        var status = (TextBlock)pane.FindName("ProviderHint");
        var message = new AIWorkbench.Ui.MarkdownView { Text = "Chat" };
        var approvals = (StackPanel)pane.FindName("ApprovalHost");
        approvals.Children.Add(message);
        Check(prompt.FontFamily.Source == "Segoe UI" && prompt.FontSize == 13 &&
              status.FontFamily.Source == "Segoe UI" && status.FontSize == 13 &&
              message.Document.FontFamily.Source == "Segoe UI" && message.Document.FontSize == 13,
              "Messages, input and labels must match the VS Code chat typography");
        approvals.Children.Remove(message);
        var fonts = (ComboBox)pane.FindName("ClaudeFontBox");
        var sample = (TextBlock)pane.FindName("ClaudeFontSample");
        var family = fonts.Items.Cast<string>().First(name => name != fonts.SelectedItem as string);
        var fontRow = (TextBlock)fonts.ItemTemplate.LoadContent();
        fontRow.DataContext = family;
        fonts.SelectedItem = family;
        ((ComboBox)pane.FindName("ClaudeSizeBox")).SelectedItem = 18;
        pane.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Check(fontRow.Text == family && fontRow.FontFamily.Source == family, $"Expected {family}, got {fontRow.Text} rendered in {fontRow.FontFamily.Source}");
        Check(sample.FontSize == 24 && sample.FontFamily.Source == family, "Font preview must update before saving");
        var ai = (Button)pane.FindName("AiButton");
        var panel = (ScrollViewer)pane.FindName("AiPanel");
        var provider = (ComboBox)pane.FindName("ProviderBox");
        var model = (ComboBox)pane.FindName("ExternalModel");
        ai.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        provider.SelectedItem = provider.Items[2];
        Check(model.IsEditable, "A compatible server must allow manual model entry");
        var keyBox = (PasswordBox)pane.FindName("DirectKeyBox");
        var address = (TextBox)pane.FindName("EndpointBox");
        keyBox.Password = "first-test-key";
        address.Text = "http://192.168.10.9:8888/v1";
        Check(keyBox.Password.Length == 0, "Previous endpoint credentials must be cleared");
        keyBox.Password = "second-test-key";
        var profile = (InferenceProfile)Invoke(pane, "ReadProfile")!;
        Check(profile.ProtectedApiKey.Length != 0 && !JObject.FromObject(profile).ToString().Contains("second-test-key"),
            "The saved profile must not contain the plaintext API key");
        model.Text = "local-test";
        ai.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(panel.Visibility == Visibility.Collapsed && ((TextBlock)pane.FindName("AiSummary")).Text.Contains("local-test"),
            "AI must commit the selected local model and return space to the chat");
        ai.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        provider.SelectedItem = "Claude (Anthropic)";
        ((ComboBox)pane.FindName("AccessModeBox")).SelectedIndex = 1;
        Check(!model.IsEditable && model.SelectedItem == null && model.Text == "" && ((TextBox)pane.FindName("EndpointBox")).Text == "https://api.anthropic.com/v1", "Provider profiles must isolate model and endpoint");
        provider.SelectedItem = provider.Items[2];
        Check(keyBox.Password == "second-test-key", "Protected API key was not restored");
        Check(model.Text == "local-test", "Switching back must restore the saved local model");
    }

    private static void SessionHeader(WorkbenchToolWindowControl control)
    {
        var label = (TextBlock)control.FindName("SessionNameLabel");
        var rename = (Button)control.FindName("RenameCurrentSessionButton");
        Invoke(control, "LoadThread", JObject.Parse("{'id':'header-thread','name':'Correzione chat','preview':'Primo messaggio','turns':[]}"));
        Check(label.Text == "Sessione: Correzione chat" && ((string)label.ToolTip).Contains("header-thread"), "Header must show current session name and identify its thread");
        Invoke(control, "OnNotification", JObject.Parse("{'method':'thread/name/updated','params':{'threadId':'other-thread','threadName':'Altra sessione'}}"));
        Check(label.Text == "Sessione: Correzione chat", "Another thread must not change the header");
        Invoke(control, "OnNotification", JObject.Parse("{'method':'thread/name/updated','params':{'threadId':'header-thread','threadName':'Chat rinominata'}}"));
        Check(label.Text == "Sessione: Chat rinominata", "Rename notification must update the current header");
        Invoke(control, "LoadThread", JObject.Parse("{'id':'unnamed-thread','name':null,'preview':'Richiesta\\niniziale','turns':[]}"));
        Check(label.Text == "Richiesta iniziale", "Unnamed sessions must display their preview on one line");
        Invoke(control, "LoadThread", JObject.Parse("{'id':'empty-thread','turns':[]}"));
        Check(label.Text == "Sessione senza nome", "Empty sessions must have a readable fallback");
        Invoke(control, "ResetChat");
        Check(label.Text == "Nuova sessione" && !rename.IsEnabled, "New chat must clear the previous name and disable rename");
        Console.WriteLine("PASS current session header, rename notifications, preview fallback and reset.");
    }

    private static void ContextDisplay(WorkbenchToolWindowControl control)
    {
        var chat = (ListBox)control.FindName("ChatList");
        var legacy = new JObject { ["id"] = "legacy-context", ["type"] = "userMessage", ["content"] = new JArray(
            new JObject { ["type"] = "text", ["text"] = "Chi sei?\n\n[IDE context]\nVisual Studio solution: Example.slnx\nProject: Example" }) };
        var thread = new JObject { ["id"] = "context-thread", ["preview"] = legacy["content"]![0]!["text"]!.DeepClone(),
            ["turns"] = new JArray(new JObject { ["items"] = new JArray(legacy) }) };
        Invoke(control, "LoadThread", thread);
        Check(chat.Items.Cast<AIWorkbench.Ui.ChatEntry>().Single(x => x.Id == "legacy-context").Text == "Chi sei?", "Loaded history must hide automatic IDE context.");
        Check(((TextBlock)control.FindName("SessionNameLabel")).Text == "Chi sei?", "Session preview must hide automatic IDE context.");
        var live = new JObject { ["id"] = "live-context", ["type"] = "userMessage", ["content"] = new JArray(
            new JObject { ["type"] = "text", ["text"] = "Spiega il progetto" },
            new JObject { ["type"] = "text", ["text"] = "Attached note" },
            new JObject { ["type"] = "text", ["text"] = "[AI Workbench IDE context]\nVisual Studio solution: Example.slnx\nProject: Example\n[/AI Workbench IDE context]" }) };
        var original = live.DeepClone();
        Invoke(control, "OnNotification", new JObject { ["method"] = "item/started", ["params"] = new JObject { ["threadId"] = "context-thread", ["item"] = live } });
        Check(chat.Items.Cast<AIWorkbench.Ui.ChatEntry>().Single(x => x.Id == "live-context").Text == "Spiega il progetto\nAttached note" && JToken.DeepEquals(live, original),
            "Live user echo must hide context without changing the protocol item or attachments.");
        Invoke(control, "UpsertItem", new JObject { ["id"] = "context-answer", ["type"] = "agentMessage", ["text"] = "An explanation of [IDE context]." });
        Check(chat.Items.Cast<AIWorkbench.Ui.ChatEntry>().Single(x => x.Id == "context-answer").Text == "An explanation of [IDE context].", "Assistant answers must remain intact.");
        Invoke(control, "ResetChat");
        Console.WriteLine("PASS automatic IDE context hidden in live user echoes and loaded history; prompts, attachments and assistant answers preserved.");
    }

    private static void HistoryDatesAndTooltips(WorkbenchToolWindowControl control)
    {
        var history = (ListBox)control.FindName("HistoryList");
        Invoke(control, "ApplyHistoryPage", JArray.Parse("[{'id':'older','name':'Prima','updatedAt':1700000000},{'id':'newer','name':'Seconda','updatedAt':1700000300}]"));
        string Id(object value) => (string)value.GetType().GetProperty("Id")!.GetValue(value)!;
        string Label(object value) => (string)value.GetType().GetProperty("Label")!.GetValue(value)!;
        Check(Id(history.Items[0]) == "newer", "History must sort by updatedAt descending");
        var expected = DateTimeOffset.FromUnixTimeSeconds(1700000300).ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        Check(Label(history.Items[0]) == expected + " · Seconda", "History must prefix formatted local datetime");
        history.SelectedItem = history.Items[0];
        Invoke(control, "ApplyHistoryPage", JArray.Parse("[{'id':'older','name':'Aggiornata','updatedAt':1700000600},{'id':'missing','name':'Senza data'}]"));
        Check(history.Items.Count == 3 && Id(history.Items[0]) == "older" && Id(history.Items[2]) == "missing", "More pages must merge, reorder and place missing timestamps last");
        Check(Id(history.SelectedItem) == "newer", "History update must preserve selected session");
        foreach (var name in new[] { "ConnectButton", "ThinkBox", "OpsBox", "ModeBox", "WorkspaceLabel", "PromptBox", "TokenLabel", "HistoryList", "PromptSplitter" })
            Check(ToolTipService.GetShowDuration((DependencyObject)control.FindName(name)) == 3000, name + " tooltip must have three-second duration before opening");
        Console.WriteLine("PASS history datetime prefixes, pagination sorting and three-second tooltips.");
    }

    private static void RequestStatus(WorkbenchToolWindowControl control)
    {
        var status = (TextBlock)control.FindName("StatusLabel");
        var host = (StackPanel)control.FindName("ApprovalHost");
        JObject Request(string id) => JObject.Parse("{'id':'" + id + "','method':'item/commandExecution/requestApproval','params':{'command':'dotnet build'}}");
        var first = (Task<JToken>)Invoke(control, "RequestAsync", Request("status-first"))!;
        var second = (Task<JToken>)Invoke(control, "RequestAsync", Request("status-second"))!;
        Check(status.Text == "In attesa della tua risposta.", "Pending request must display waiting status");
        void AcceptFirst()
        {
            var button = Descendants(host.Children[0]).OfType<Button>().Single(b => (string?)b.Content == "Consenti una volta");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        AcceptFirst();
        Check(first.IsCompleted && status.Text == "In attesa della tua risposta.", "Another pending question must preserve waiting status");
        AcceptFirst();
        Check(second.IsCompleted && host.Children.Count == 0 && status.Text != "In attesa della tua risposta.", "Answering last request must clear waiting status");
        var third = (Task<JToken>)Invoke(control, "RequestAsync", Request("status-third"))!;
        status.Text = "Stato più recente";
        AcceptFirst();
        Check(third.IsCompleted && status.Text == "Stato più recente", "Resolving request must preserve a newer status");
        Console.WriteLine("PASS waiting status clears on response and preserves other pending requests.");
    }

    private static void OperationsToggle(WorkbenchToolWindowControl control)
    {
        Invoke(control, "ResetChat");
        var ops = (CheckBox)control.FindName("OpsBox");
        var index = (Dictionary<string, AIWorkbench.Ui.ChatEntry>)control.GetType().GetField("entryIndex", Private)!.GetValue(control)!;
        Check(!new ClientPreferences().Ops && !ClientPreferences.Parse("{}").Ops, "Ops must default to off for new and old settings");
        ops.IsChecked = false;
        foreach (var type in new[] { "commandExecution", "webSearch", "fileChange", "mcpToolCall", "reasoning" })
            Invoke(control, "UpsertItem", new JObject { ["id"] = type, ["type"] = type, ["status"] = "completed", ["summary"] = new JArray("Pensiero") });
        Check(index.Values.All(e => !e.IsExpanded), "Ops off must start activities collapsed");
        ops.IsChecked = true;
        Check(index.Values.All(e => e.IsExpanded), "Ops must expand all existing activities, including hidden reasoning");
        Invoke(control, "UpsertItem", JObject.Parse("{'id':'new-operation','type':'dynamicToolCall','status':'inProgress','tool':'test'}"));
        Check(index["new-operation"].IsExpanded, "Ops must expand incoming operations");
        Invoke(control, "OnNotification", JObject.Parse("{'method':'item/commandExecution/outputDelta','params':{'itemId':'delta-operation','delta':'output'}}"));
        Check(index["delta-operation"].IsExpanded, "Ops must expand operations first seen as deltas");
        ops.IsChecked = false;
        Check(index.Values.All(e => !e.IsExpanded), "Turning Ops off must collapse all operations");
        Check(ops.IsEnabled, "Ops must remain usable during processing");
        Invoke(control, "ResetChat");
        Console.WriteLine("PASS Ops defaults, expand/collapse all activities and incoming operations.");
    }

    private static void ActivityNodes(WorkbenchToolWindowControl control)
    {
        Invoke(control, "ResetChat");
        var index = (Dictionary<string, AIWorkbench.Ui.ChatEntry>)control.GetType().GetField("entryIndex", Private)!.GetValue(control)!;
        var activityTypes = new[] { "mcpToolCall", "dynamicToolCall", "functionCallOutput", "collabAgentToolCall", "subAgentActivity", "imageView", "imageGeneration", "sleep", "contextCompaction", "reasoning" };
        foreach (var type in activityTypes)
        {
            var item = new JObject { ["id"] = type, ["type"] = type, ["status"] = "inProgress", ["tool"] = "test", ["server"] = "server", ["summary"] = new JArray("Riepilogo") };
            Invoke(control, "UpsertItem", item, false);
            Check(index[type].IsCommand && !index[type].IsExpanded, type + " must default to a collapsed node");
            index[type].IsExpanded = true;
            item["status"] = "completed";
            Invoke(control, "UpsertItem", item, true);
            Check(index[type].IsExpanded, type + " completion must preserve expansion");
        }
        foreach (var type in new[] { "agentMessage", "userMessage", "plan", "hookPrompt", "enteredReviewMode", "exitedReviewMode", "unknownEvent" })
        {
            Invoke(control, "UpsertItem", new JObject { ["id"] = type, ["type"] = type, ["text"] = "Messaggio da leggere" });
            Check(!index[type].IsCommand, type + " must remain fully visible");
        }
        Invoke(control, "UpsertItem", JObject.Parse("{'id':'tool-failure','type':'dynamicToolCall','status':'completed','success':false,'tool':'test'}"));
        Check(index["tool-failure"].IsFailed, "Failed tool must use failure highlighting");
        Invoke(control, "ResetChat");
        Console.WriteLine("PASS processing activities collapsed; messages, plans and unknown events remain visible.");
    }

    private static void FileNodes(WorkbenchToolWindowControl control)
    {
        Invoke(control, "ResetChat");
        var chat = (ListBox)control.FindName("ChatList");
        var item = JObject.Parse("{'id':'create-file','type':'fileChange','status':'inProgress','changes':[{'path':'src/NewFile.cs','kind':{'type':'add'},'diff':'+class NewFile {}'}]}");
        Invoke(control, "UpsertItem", item);
        var entry = chat.Items.Cast<AIWorkbench.Ui.ChatEntry>().Single();
        Check(entry.IsCommand && !entry.IsExpanded && entry.Title == "Running - Creazione file: src/NewFile.cs", "File creation must start as a collapsed descriptive node");
        entry.IsExpanded = true;
        item["status"] = "completed";
        Invoke(control, "UpsertItem", item);
        Check(entry.IsExpanded && entry.Title == "Completed - Creazione file: src/NewFile.cs" && entry.Text.Contains("+class NewFile {}"), "File completion must preserve diff and expansion state");
        Check(((TextBox)control.FindName("FilePathBox")).Text == "src/NewFile.cs", "File node must preserve file-opening support");
        item["status"] = "failed";
        Invoke(control, "UpsertItem", item);
        Check(entry.IsFailed, "Failed file creation must be highlighted");
        item["id"] = "file-history"; item["status"] = "completed";
        Invoke(control, "UpsertItem", item);
        Check(!chat.Items.Cast<AIWorkbench.Ui.ChatEntry>().Single(e => e.Id == "file-history").IsExpanded, "History file changes must default to collapsed");
        Invoke(control, "ResetChat");
        Console.WriteLine("PASS collapsed file creation, diff preservation, completion and failure states.");
    }

    private static void WebSearchAndTail(WorkbenchToolWindowControl control)
    {
        Invoke(control, "ResetChat");
        var tracker = (TurnTracker)control.GetType().GetField("tracker", Private)!.GetValue(control)!;
        tracker.SelectThread("");
        Invoke(control, "OnNotification", JObject.Parse("{'method':'turn/started','params':{'turn':{'id':'scroll-turn'}}}"));
        var chat = (ListBox)control.FindName("ChatList");
        Invoke(control, "OnNotification", JObject.Parse("{'method':'item/started','params':{'item':{'id':'web','type':'webSearch','query':'documentazione WPF'}}}"));
        var web = chat.Items.Cast<AIWorkbench.Ui.ChatEntry>().Single();
        Check(web.IsCommand && !web.IsExpanded && web.Title == "Running - Ricerca web: documentazione WPF", "Web search must have collapsed running header");
        Invoke(control, "OnNotification", JObject.Parse("{'method':'item/completed','params':{'item':{'id':'web','type':'webSearch','query':'documentazione WPF','results':[{'url':'https://example.com'}]}}}"));
        Check(web.Title.StartsWith("Completed - ") && web.Text.Contains("https://example.com") && !web.IsExpanded, "Web completion must preserve results in collapsed node");
        Invoke(control, "UpsertItem", JObject.Parse("{'id':'failed','type':'commandExecution','command':'dotnet build','status':'completed','exitCode':1}"));
        var failed = chat.Items.Cast<AIWorkbench.Ui.ChatEntry>().Single(e => e.Id == "failed");
        Check(failed.IsFailed && failed.Title.StartsWith("Failed - "), "Nonzero exit must be marked failed");
        void Layout() { control.Measure(new Size(360, 940)); control.Arrange(new Rect(0, 0, 360, 940)); control.UpdateLayout(); }
        void Drain()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame); Layout();
        }
        Layout();
        var container = (ListBoxItem)chat.ItemContainerGenerator.ContainerFromItem(failed);
        var node = VisualDescendants(container).OfType<Expander>().Single();
        var header = VisualDescendants(node).OfType<TextBlock>().Single(t => t.Text == failed.Title);
        Check(((SolidColorBrush)header.Foreground).Color == Color.FromRgb(255, 128, 128), "Failed header must be bright red");
        Invoke(control, "UpsertItem", new JObject { ["id"] = "tail", ["type"] = "agentMessage", ["text"] = string.Join("\n", Enumerable.Range(1, 120).Select(i => "Riga lunga " + i)) });
        Layout(); Drain(); Drain();
        var scroll = VisualDescendants(chat).OfType<ScrollViewer>().First();
        Check(scroll.ScrollableHeight > 0 && Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1, "Long message must follow its last line");
        scroll.ScrollToTop(); Layout();
        Drain(); Drain();
        Check(scroll.VerticalOffset < 1, "A busy turn without new content must preserve manual scrolling");
        Invoke(control, "OnNotification", JObject.Parse("{'method':'item/agentMessage/delta','params':{'itemId':'tail','delta':'\\nNuova ultima riga'}}"));
        Layout(); Drain(); Drain();
        Check(Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1, "Streaming must return to the bottom even after manual scrolling");
        Drain(); Drain();
        Invoke(control, "OnNotification", JObject.Parse("{'method':'turn/completed','params':{'turn':{'id':'scroll-turn','status':'completed'}}}"));
        scroll.ScrollToTop(); Layout(); Drain(); Drain();
        Check(scroll.VerticalOffset < 1, "Completion without new content must preserve manual scrolling");
        Invoke(control, "OnNotification", JObject.Parse("{'method':'item/agentMessage/delta','params':{'itemId':'tail','delta':'\\nAggiornamento tardivo'}}"));
        Layout(); Drain(); Drain();
        Check(Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1, "Late content must scroll after completion as well");
        Invoke(control, "OnNotification", JObject.Parse("{'method':'turn/started','params':{'turn':{'id':'scroll-next'}}}"));
        Invoke(control, "OnNotification", JObject.Parse("{'method':'item/agentMessage/delta','params':{'itemId':'tail','delta':'\\nNuovo turno'}}"));
        Layout(); Drain(); Drain();
        Check(Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1, "The next turn must resume automatic scrolling");
        Invoke(control, "OnNotification", JObject.Parse("{'method':'turn/completed','params':{'turn':{'id':'scroll-next','status':'interrupted'}}}"));
        Invoke(control, "ResetChat");
        Console.WriteLine("PASS collapsed web search, red failures and automatic scrolling to last streamed line.");
    }

    private static void CommandNodes(WorkbenchToolWindowControl control)
    {
        Invoke(control, "ResetChat");
        var chat = (ListBox)control.FindName("ChatList");
        var item = JObject.Parse("{'id':'command-node','type':'commandExecution','status':'inProgress','command':'dotnet build app.csproj','aggregatedOutput':'Prima riga'}");
        Invoke(control, "UpsertItem", item);
        var entry = chat.Items.Cast<AIWorkbench.Ui.ChatEntry>().Single(e => e.Id == "command-node");
        Check(entry.IsCommand && !entry.IsExpanded && entry.Title == "Running - Compilazione del progetto", "Command must start collapsed with a short running description");
        control.Measure(new Size(360, 940)); control.Arrange(new Rect(0, 0, 360, 940)); control.UpdateLayout();
        var container = (ListBoxItem)chat.ItemContainerGenerator.ContainerFromItem(entry);
        var expander = VisualDescendants(container).OfType<Expander>().Single();
        Check(expander.Visibility == Visibility.Visible && !expander.IsExpanded && container.ActualHeight <= 30 && container.Margin.Top == 1 && container.Margin.Bottom == 1, "Collapsed command must occupy a compact header row");
        expander.IsExpanded = true; control.UpdateLayout();
        Check(entry.IsExpanded && expander.ActualHeight > 50, "Opening the command must show its contents and save expansion state");
        item["status"] = "completed"; item["aggregatedOutput"] = "Compilazione completata"; item["exitCode"] = 0;
        Invoke(control, "UpsertItem", item); control.UpdateLayout();
        Check(entry.IsExpanded && expander.IsExpanded && entry.Title == "Completed - Compilazione del progetto" && entry.Text.Contains("Compilazione completata"), "Completion must update output without closing an opened command");
        expander.IsExpanded = false;
        Check(!entry.IsExpanded, "Closing command must save collapsed state");
        item["id"] = "history-command";
        Invoke(control, "UpsertItem", item);
        Check(!chat.Items.Cast<AIWorkbench.Ui.ChatEntry>().Single(e => e.Id == "history-command").IsExpanded, "Completed history command must default to collapsed");
        Invoke(control, "UpsertItem", JObject.Parse("{'id':'regular-message','type':'agentMessage','text':'Risposta normale'}"));
        Check(!chat.Items.Cast<AIWorkbench.Ui.ChatEntry>().Single(e => e.Id == "regular-message").IsCommand, "Normal answers must remain visible messages");
        Invoke(control, "ResetChat");
        Console.WriteLine("PASS command nodes: one-line collapsed header, expansion, completion updates and history defaults.");
    }

    private static void ChatLayout(WorkbenchToolWindowControl control)
    {
        var chat = (ListBox)control.FindName("ChatList");
        var original = chat.ItemsSource;
        try
        {
            chat.ItemsSource = new[] { new { Title = "Codex", Text = string.Join("\n", Enumerable.Range(1, 180).Select(i => "Riga " + i + ": risposta lunga che deve essere leggibile fino in fondo.")) } };
            void Layout()
            {
                control.Measure(new Size(360, 940));
                control.Arrange(new Rect(0, 0, 360, 940));
                control.UpdateLayout();
            }
            Layout();
            var messageRow = (ListBoxItem)chat.ItemContainerGenerator.ContainerFromIndex(0);
            Check(VisualTreeHelper.GetChild(messageRow, 0) is ContentPresenter && messageRow.Template.Triggers.Count == 0,
                "The message row must not draw hover or selection chrome");
            var body = VisualDescendants(messageRow).OfType<AIWorkbench.Ui.MarkdownView>().First();
            var start = body.Document.ContentStart.GetNextInsertionPosition(System.Windows.Documents.LogicalDirection.Forward)!;
            body.Selection.Select(start, start.GetPositionAtOffset(4)!);
            string? copied = null;
            DataObject.AddCopyingHandler(body, (_, e) => {
                copied = e.DataObject.GetData(DataFormats.UnicodeText) as string;
                e.CancelCommand(); // Verify the copy payload without replacing the user's clipboard.
            });
            body.Copy();
            Check(copied == "Riga", "Copy must use only the selected characters in the answer");
            var scroll = VisualDescendants(chat).OfType<ScrollViewer>().First();
            Check(scroll.CanContentScroll && VirtualizingPanel.GetScrollUnit(chat) == ScrollUnit.Pixel, "Chat must scroll in pixels for oversized messages");
            Check(scroll.ScrollableHeight > scroll.ViewportHeight, "Long response did not create a scrollable extent");
            scroll.ScrollToEnd(); Layout();
            Check(Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1, "Last lines of oversized response are unreachable");

            var splitter = (GridSplitter)control.FindName("PromptSplitter");
            var grid = (Grid)splitter.Parent;
            var row = Grid.GetRow(splitter);
            Check(grid.RowDefinitions[row - 1].Height.IsStar && !grid.RowDefinitions[row + 1].Height.IsAuto,
                "Splitter must resize chat and prompt rows");
            var promptRow = grid.RowDefinitions[row + 1];
            var initial = promptRow.Height;
            var prompt = (TextBox)control.FindName("PromptBox");
            var height = prompt.ActualHeight;
            var chatHeight = chat.ActualHeight;
            promptRow.Height = new GridLength(promptRow.ActualHeight + 100);
            Layout();
            Check(prompt.ActualHeight > height + 90 && chat.ActualHeight < chatHeight - 90,
                "Resizing must grow prompt and shrink chat");
            scroll.ScrollToEnd(); Layout();
            Check(Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1, "Chat bottom unreachable after resizing");
            promptRow.Height = initial;
        }
        finally { chat.ItemsSource = original; }
    }

    private static void UsageFooter(WorkbenchToolWindowControl control)
    {
        var footer = (DockPanel)control.FindName("UsageFooter");
        var label = (TextBlock)control.FindName("TokenLabel");
        var provider = (TextBlock)control.FindName("ProviderUsageLabel");
        var refresh = (Button)control.FindName("UsageRefreshButton");
        var portal = (Button)control.FindName("UsagePortalButton");
        var panel = (ScrollViewer)control.FindName("AiPanel");
        var prompt = (Grid)control.FindName("PromptArea");
        panel.Visibility = Visibility.Collapsed;
        Check(footer.Parent == prompt.Parent && Grid.GetRow(footer) > Grid.GetRow(prompt) && !label.IsDescendantOf(panel),
            "Usage must stay below the bottom buttons outside the collapsible AI panel.");
        foreach (var service in Enum.GetValues(typeof(AiService)).Cast<AiService>()) {
            Invoke(control, "ConfigureUsageFooter", service);
            Check((label.Visibility == Visibility.Visible) == (service == AiService.Codex), "Codex quota leaked to another provider.");
            Check((provider.Visibility == Visibility.Visible) == (service != AiService.Codex), "Provider usage label missing.");
            Check((refresh.Visibility == Visibility.Visible) == (service == AiService.Codex || service == AiService.ClaudeWeb || service == AiService.DeepSeek || service == AiService.KimiApi),
                "Refresh must only be offered for supported quota APIs.");
            Check((portal.Visibility == Visibility.Visible) == (service != AiService.Codex && service != AiService.Compatible),
                "Usage portal must follow the selected provider.");
        }
        Invoke(control, "ConfigureUsageFooter", AiService.Codex);
        Console.WriteLine("PASS bottom usage footer outside AI settings, provider isolation, balance refresh and official portal visibility.");
    }

    private static void Usage(WorkbenchToolWindowControl control)
    {
        var label = (TextBlock)control.FindName("TokenLabel");
        Invoke(control, "SetUsageAccount", "chatgpt");
        Invoke(control, "UpdateRateLimits", JObject.Parse("{'rateLimits':{'primary':{'usedPercent':25,'windowDurationMins':300},'secondary':null}}"), false);
        Check(label.Text.Contains("5 h: 75%"), "Primary-only quota failed");
        var before = label.Text;
        Invoke(control, "ResetChat");
        Check(label.Text == before, "New chat erased account quota");
        Invoke(control, "LoadThread", JObject.Parse("{'id':'review-thread','turns':[]}"));
        Check(label.Text == before, "Resume/fork erased account quota");
        Invoke(control, "OnNotification", JObject.Parse("{'method':'thread/tokenUsage/updated','params':{'threadId':'review-thread','tokenUsage':{'last':{'totalTokens':100}}}}"));
        Check(label.Text == before, "Context usage overwrote subscription quota");

        using var input = new Input();
        using var rpc = new RpcConnection(input, new StringWriter());
        _ = rpc.ReadLoopAsync();
        Task Read() => (Task)Invoke(control, "ReadRateLimitsCoreAsync", rpc, Field(control, "generation"), Field(control, "usageEpoch"), Field(control, "usageRevision"))!;

        var failure = Read();
        input.Send("{'id':1,'error':{'code':-32600,'message':'authentication required'}}");
        Pump(failure);
        Check(!rpc.IsClosed && label.Text.Contains("non aggiornata"), "Quota error broke the connection or claimed fresh data");

        var missing = Read();
        input.Send("{'id':2,'result':{'rateLimits':{'primary':null,'secondary':{'usedPercent':40,'windowDurationMins':10080}}}}");
        Pump(missing);
        Check(label.Text.Contains("7 g: 60%"), "Secondary-only quota failed");

        var lateAccount = Read();
        Invoke(control, "SetUsageAccount", "apiKey");
        input.Send("{'id':3,'result':{'rateLimits':{'primary':{'usedPercent':1}}}}");
        Pump(lateAccount);
        Check(!label.Text.Contains("%"), "Previous account's quota was displayed");
        Invoke(control, "SetUsageAccount", "chatgpt");
        var stale = Read();
        Invoke(control, "OnNotification", JObject.Parse("{'method':'account/rateLimits/updated','params':{'rateLimits':{'primary':{'usedPercent':80}}}}"));
        input.Send("{'id':4,'result':{'rateLimits':{'primary':{'usedPercent':10}}}}");
        Pump(stale);
        Check(label.Text.Contains("20%") && !label.Text.Contains("90%"), "Older read overwrote live quota");

        var lateConnection = Read();
        Invoke(control, "CloseConnection");
        input.Send("{'id':5,'result':{'rateLimits':{'primary':{'usedPercent':1}}}}");
        Pump(lateConnection);
        Check(!label.Text.Contains("%"), "Disconnected connection restored old quota");
        Invoke(control, "SetUsageAccount", "chatgpt");
        var unavailable = Read();
        input.Send("{'id':6,'error':{'code':-32600,'message':'authentication required'}}");
        Pump(unavailable);
        Check(!rpc.IsClosed && label.Text.Contains("non disponibile"), "First quota error must be nonfatal");
        Invoke(control, "SetUsageAccount", new object[] { null! });
        Pump((Task)Invoke(control, "ReadRateLimitsAsync")!);
        Check(label.Text.Contains("accedi"), "Unauthenticated account must not need quota data");
    }

    private static void Questions(WorkbenchToolWindowControl control)
    {
        Invoke(control, "SetUsageAccount", "chatgpt");
        Invoke(control, "UpdateRateLimits", JObject.Parse("{'rateLimits':{'primary':{'usedPercent':25,'windowDurationMins':300},'secondary':{'usedPercent':40,'windowDurationMins':10080}}}"), false);
        var choiceType = control.GetType().GetNestedType("Choice", BindingFlags.NonPublic)!;
        var model = Activator.CreateInstance(choiceType, "test-model", "Modello di prova", JObject.Parse("{'supportedReasoningEfforts':[{'reasoningEffort':'medium'}],'defaultReasoningEffort':'medium'}"))!;
        var modelBox = (ComboBox)control.FindName("ModelBox");
        modelBox.ItemsSource = new[] { model }; modelBox.SelectedIndex = 0;
        ((ComboBox)control.FindName("ModeBox")).SelectedIndex = 2;
        var questions = JArray.Parse("[{'id':'q','header':'Scelta','question':'Come preferisci procedere?','isOther':true,'options':[{'label':'A','description':'Prima opzione, con una descrizione abbastanza lunga da verificare il ritorno a capo nel pannello stretto.'},{'label':'B','description':'Seconda opzione'}]}]");
        (Border card, Task<JToken> answer) Create(JArray q)
        {
            var request = new JObject { ["id"] = Guid.NewGuid().ToString(), ["method"] = "item/tool/requestUserInput", ["params"] = new JObject { ["questions"] = q.DeepClone() } };
            var answer = (Task<JToken>)Invoke(control, "RequestAsync", request)!;
            var card = ((StackPanel)control.FindName("ApprovalHost")).Children.OfType<Border>().Last();
            return (card, answer);
        }
        Button Submit(Border card) => Descendants(card).OfType<Button>().Single(b => (string?)b.Content == "Invia risposte");
        void Send(Border card) => Submit(card).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Cancel(Border card) => card.GetType().GetMethod("Cancel")!.Invoke(card, null);
        RadioButton Choice(Border card, string label) => Descendants(card).OfType<RadioButton>().Single(b => (string?)b.Tag == label);

        var first = Create(questions);
        Check(!Submit(first.card).IsEnabled && !first.answer.IsCompleted, "Unanswered questions submitted automatically");
        Send(first.card);
        Check(!first.answer.IsCompleted, "Empty answers accepted");
        var other = Descendants(first.card).OfType<TextBox>().Single();
        other.Text = "Risposta precedente";
        Choice(first.card, "B").IsChecked = true;
        Check(Descendants(first.card).OfType<RadioButton>().Count(x => x.IsChecked == true) == 1, "Choice was not exclusive");
        Check(Submit(first.card).IsEnabled, "Complete answer cannot be sent");
        Save(control, "artifacts/ui-choices.png", 460, 900);
        Save(control, "artifacts/ui-choices-narrow.png", 320, 800);
        Send(first.card);
        Check((string?)first.answer.Result["answers"]?["q"]?["answers"]?[0] == "B", "Old free text overrode clicked choice");

        var second = Create(questions);
        Choice(second.card, "A").IsChecked = true;
        Descendants(second.card).OfType<TextBox>().Single().Text = "Personalizzata";
        Send(second.card);
        Check((string?)second.answer.Result["answers"]?["q"]?["answers"]?[0] == "Personalizzata", "Free text did not replace choice");

        var multi = (JArray)questions.DeepClone();
        var secondQuestion = (JObject)questions[0]!.DeepClone(); secondQuestion["id"] = "q2"; multi.Add(secondQuestion);
        var multiple = Create(multi);
        var selections = Descendants(multiple.card).OfType<RadioButton>().Where(b => (string?)b.Tag == "A").ToArray();
        selections[0].IsChecked = true;
        Check(!Submit(multiple.card).IsEnabled, "Partially completed form accepted");
        selections[1].IsChecked = true;
        Check(selections.All(b => b.IsChecked == true) && Submit(multiple.card).IsEnabled, "Question groups interfered");
        Send(multiple.card);
        Check(((JObject)multiple.answer.Result["answers"]!).Count == 2, "Multiple answers not serialized");

        var text = Create(JArray.Parse("[{'id':'text','header':'Testo','question':'Risposta libera'},{'id':'secret','header':'Segreto','question':'Valore segreto','isSecret':true}]"));
        var free = Descendants(text.card).OfType<TextBox>().Single();
        free.Text = "   ";
        Descendants(text.card).OfType<PasswordBox>().Single().Password = "test-only";
        Check(!Submit(text.card).IsEnabled, "Whitespace accepted as an answer");
        free.Text = "Confermo";
        Check(Submit(text.card).IsEnabled, "Text/secret validation did not update");
        Send(text.card);
        Check((string?)text.answer.Result["answers"]?["secret"]?["answers"]?[0] == "test-only", "Secret answer missing");
        var skipped = Create(questions);
        Cancel(skipped.card);
        Check(((JObject)skipped.answer.Result["answers"]!).Count == 0, "Skip invented an answer");
    }

    private static void Theme(WorkbenchToolWindowControl control)
    {
        control.Measure(new Size(320, 800)); control.Arrange(new Rect(0, 0, 320, 800)); control.UpdateLayout();
        var combo = (ComboBox)control.FindName("ModeBox");
        combo.ApplyTemplate();
        var frame = (Border)combo.Template.FindName("ComboFrame", combo);
        Check(frame.Background is SolidColorBrush bg && bg.Color.R < 70, "Combo uses native light gradient");
        var popup = (Popup)combo.Template.FindName("PART_Popup", combo);
        Check(popup.Child is Border border && border.Background is SolidColorBrush pb && pb.Color.R < 70, "Dropdown background is light");
        Check(((Border)popup.Child).MinWidth >= combo.ActualWidth, "Dropdown width not bound to combo");
        combo.IsEnabled = false; control.UpdateLayout();
        Check(frame.Background is SolidColorBrush disabled && disabled.Color.R < 70, "Disabled combo has light background");
        combo.IsEnabled = true;
        var item = (ComboBoxItem)combo.Items[0];
        item.Measure(new Size(120, 30)); item.Arrange(new Rect(0, 0, 120, 30)); item.ApplyTemplate();
        var itemFrame = (Border)item.Template.FindName("ItemFrame", item);
        Check(itemFrame.Background is SolidColorBrush ib && ib.Color.R < 100, "Selected dropdown item has light background");
        Check(control.Foreground is SolidColorBrush text && text.Color.R > 180, "Dark surface text is unreadable");
        var modelBox = (ComboBox)control.FindName("ModelBox");
        var selection = (ContentPresenter)modelBox.Template.FindName("Selection", modelBox);
        Check(VisualDescendants(selection).OfType<TextBlock>().Any(t => t.Text == "Modello di prova"), "Selected model displays CLR type instead of DisplayMemberPath");
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var nested in VisualDescendants(child)) yield return nested;
        }
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
    private static void Save(FrameworkElement control, string path, int width, int height)
    {
        control.Measure(new Size(width, height)); control.Arrange(new Rect(0, 0, width, height)); control.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(control);
        Directory.CreateDirectory("artifacts");
        using var output = File.Create(path);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(output);
    }
    private static void Pump(Task task)
    {
        var frame = new DispatcherFrame();
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timeout.Tick += (_, _) => frame.Continue = false;
        var dispatcher = Dispatcher.CurrentDispatcher;
        _ = task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
        timeout.Start(); Dispatcher.PushFrame(frame); timeout.Stop();
        Check(task.IsCompleted, "UI regression timed out"); task.GetAwaiter().GetResult();
    }
    private sealed class Input : TextReader
    {
        private TaskCompletionSource<string> next = New();
        private static TaskCompletionSource<string> New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task<string> ReadLineAsync() => next.Task;
        public void Send(string message) { var pending = next; next = New(); pending.SetResult(message); }
    }
}
