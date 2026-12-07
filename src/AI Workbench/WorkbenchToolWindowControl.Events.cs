using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AIWorkbenchForVisualStudio.Ui;
using Newtonsoft.Json.Linq;

namespace AIWorkbenchForVisualStudio;

public partial class WorkbenchToolWindowControl
{
    private Task<JToken> RequestAsync(JObject request)
    {
        var p = (JObject?)request["params"] ?? new JObject();
        var thread = (string?)p["threadId"];
        if (thread != null && thread != tracker.ThreadId) throw new NotSupportedException("Inactive thread");
        items.TryGetValue((string?)p["itemId"] ?? "", out var item);
        var card = new RequestCard(request, item);
        card.Resolved += resolved => {
            requests.Remove(resolved.RequestId); ApprovalHost.Children.Remove(resolved);
            if (requests.Count == 0 && StatusLabel.Text == UiText.Get("WaitingForYourAnswer"))
                StatusLabel.Text = tracker.Busy ? UiText.Get("CodexIsWorking") : "";
        };
        requests[card.RequestId] = card; ApprovalHost.Children.Add(card);
        StatusLabel.Text = UiText.Get("WaitingForYourAnswer");
        return card.Answer;
    }
    private void OnNotification(JObject message)
    {
        try
        {
            var method = (string?)message["method"];
            var p = (JObject?)message["params"] ?? new JObject();
            if (method == "account/login/completed")
            {
                loginId = null;
                StatusLabel.Text = (bool?)p["success"] == true ? UiText.Get("SignedInReconnectToRefreshModels") : UiText.Get("SignInFailed") + p["error"];
                return;
            }
            if (method == "account/updated")
            {
                AccountLabel.Text = p["authMode"] + " · " + p["planType"];
                SetUsageAccount((string?)p["authMode"]);
                UpdateProviderControls();
                _ = ReadRateLimitsAsync();
                return;
            }
            if (method == "account/rateLimits/updated") { if (subscriptionAccount) UpdateRateLimits(p, true); return; }
            if (method == "windowsSandbox/setupCompleted") { StatusLabel.Text = (bool?)p["success"] == true ? UiText.Get("SandboxConfigured") : "Sandbox: " + p["error"]; return; }
            if (method == "configWarning" || method == "warning") { AddEntry(UiText.Get("CodexWarning"), (string?)p["message"] ?? (string?)p["summary"] ?? p.ToString()); return; }
            if (method == "serverRequest/resolved")
            {
                if (requests.TryGetValue(p["requestId"]?.ToString() ?? "", out var card)) card.Cancel();
                return;
            }
            if (p["threadId"] != null && (string?)p["threadId"] != tracker.ThreadId) return;
            switch (method)
            {
                case "thread/name/updated":
                    if ((string?)p["threadId"] == tracker.ThreadId) { sessionName = (string?)p["threadName"] ?? (string?)p["name"]; UpdateSessionHeader(); }
                    break;
                case "turn/started":
                    tracker.Started((string?)p["threadId"] ?? "", (string)p["turn"]!["id"]!);
                    StatusLabel.Text = UiText.Get("CodexIsWorking"); UpdateControls(); break;
                case "turn/completed":
                    tracker.Completed((string?)p["threadId"] ?? "", (string)p["turn"]!["id"]!);
                    CancelRequests(); FlushDeltas();
                    var status = (string?)p["turn"]?["status"];
                    StatusLabel.Text = status == "completed" ? UiText.Get("Completed") : status == "interrupted" ? UiText.Get("Interrupted") : UiText.Get("TaskFailed");
                    if (p["turn"]?["error"] is JObject error) AddEntry(UiText.Get("TaskError"), (string?)error["message"] ?? error.ToString());
                    UpdateControls(); break;
                case "item/started":
                case "item/completed":
                    FlushDeltas(); UpsertItem((JObject)p["item"]!, method == "item/completed"); break;
                case "item/agentMessage/delta":
                case "item/plan/delta":
                case "item/reasoning/summaryTextDelta":
                case "item/commandExecution/outputDelta":
                    var id = (string?)p["itemId"] ?? "";
                    if (!entryIndex.ContainsKey(id))
                    {
                        var reasoning = method.Contains("reasoning");
                        var entry = new ChatEntry { Id = id, IsReasoning = reasoning, IsCommand = reasoning || method.Contains("command"), IsExpanded = preferences.Ops,
                            Title = reasoning ? UiText.Get("ReasoningSummary") : method.Contains("command") ? UiText.Get("RunningExecutingCommand") : "Codex" };
                        entryIndex[id] = entry; entries.Add(entry);
                    }
                    deltas[id] = (deltas.TryGetValue(id, out var buffered) ? buffered : "") + (string?)p["delta"];
                    QueueDeltaFlush();
                    break;
                case "turn/diff/updated": DiffBox.Text = (string?)p["diff"] ?? ""; break;
                case "turn/plan/updated":
                    var plan = (JArray?)p["plan"] ?? new JArray();
                    SetEntry("plan-" + p["turnId"], UiText.Get("PlanLabel"), string.Join("\n", plan.Select(x => x["status"] + " · " + x["step"])));
                    break;
                case "thread/tokenUsage/updated": break;
                case "error": AddEntry(UiText.Get("CodexError"), (string?)p["error"]?["message"] ?? UiText.Get("BackendError")); break;
                case "model/rerouted": AddEntry(UiText.Get("Model"), p["fromModel"] + " → " + p["toModel"] + "\n" + p["reason"]); break;
            }
        }
        catch (Exception ex) { StatusLabel.Text = UiText.Get("CouldNotDisplayCodexEvent") + ex.Message; }
    }
    private void QueueDeltaFlush()
    {
        if (deltaFlushPending || disposed) return;
        deltaFlushPending = true;
#pragma warning disable VSTHRD001 // Batch incoming deltas on the UI dispatcher only when new content arrives.
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
            deltaFlushPending = false;
            if (!disposed) FlushDeltas();
        }));
#pragma warning restore VSTHRD001
    }
    private void FlushDeltas()
    {
        var changed = deltas.Count != 0;
        foreach (var pair in deltas)
            if (entryIndex.TryGetValue(pair.Key, out var entry)) entry.Text = IdeContext.Limit(entry.Text + pair.Value, 100000);
        deltas.Clear();
        if (changed) QueueChatScroll();
    }
    private void QueueChatScroll()
    {
        if (chatScrollPending || disposed) return;
        chatScrollPending = true;
#pragma warning disable VSTHRD001 // Defer scrolling until WPF has applied bindings and layout; this is already on the UI thread.
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
            chatScrollPending = false;
            if (disposed) return;
            ChatList.UpdateLayout();
            FindChatScrollViewer(ChatList)?.ScrollToEnd();
        }));
#pragma warning restore VSTHRD001
    }
    private static ScrollViewer? FindChatScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer scroll) return scroll;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var result = FindChatScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (result != null) return result;
        }
        return null;
    }
    private void SetEntry(string id, string title, string text, bool reasoning = false)
    {
        if (!entryIndex.TryGetValue(id, out var entry))
        {
            entry = new ChatEntry { Id = id, IsReasoning = reasoning, IsExpanded = preferences.Ops }; entryIndex[id] = entry; entries.Add(entry);
            if (entries.Count > 1000)
            {
                var removed = entries[0]; entries.RemoveAt(0); entryIndex.Remove(removed.Id); items.Remove(removed.Id);
            }
        }
        if (entry.IsReasoning != reasoning)
        {
            entry.IsReasoning = reasoning;
            CollectionViewSource.GetDefaultView(entries).Refresh();
        }
        entry.Title = title; entry.Text = IdeContext.Limit(text, 100000);
        QueueChatScroll();
    }
    private void UpsertItem(JObject item, bool? completed = null)
    {
        var id = (string?)item["id"] ?? Guid.NewGuid().ToString();
        items[id] = item;
        var type = (string?)item["type"] ?? UiText.Get("Event");
        var fence = new string((char)96, 3);
        string title = type, text;
        switch (type)
        {
            case "userMessage":
                title = UiText.Get("You"); text = string.Join("\n", ((JArray?)item["content"] ?? new JArray()).Select(x => (string?)x["text"] ?? UiText.Get("AttachmentPlaceholder"))); break;
            case "agentMessage": title = "Codex"; text = (string?)item["text"] ?? ""; break;
            case "plan": title = UiText.Get("ProposedPlan"); text = (string?)item["text"] ?? ""; break;
            case "reasoning": title = UiText.Get("ReasoningSummary"); text = string.Join("\n", ((JArray?)item["summary"] ?? new JArray()).Select(x => x.ToString())); break;
            case "mcpToolCall":
                title = ActivityLabel(item, completed) + UiText.Get("MCPTool") + item["server"] + "/" + item["tool"];
                text = item.ToString(); break;
            case "dynamicToolCall":
                title = ActivityLabel(item, completed) + UiText.Get("Tool") + item["tool"];
                text = item.ToString(); break;
            case "functionCallOutput":
                title = UiText.Get("CompletedToolResult") + item["name"];
                text = item["output"]?.ToString() ?? item.ToString(); break;
            case "collabAgentToolCall":
                title = ActivityLabel(item, completed) + UiText.Get("AgentActivity") + item["tool"];
                text = item.ToString(); break;
            case "subAgentActivity":
                title = ActivityLabel(item, completed) + UiText.Get("AgentActivity") + item["agentPath"];
                text = item.ToString(); break;
            case "imageView":
                title = UiText.Get("CompletedImageInspection") + item["path"];
                text = item.ToString(); break;
            case "imageGeneration":
                title = ActivityLabel(item, completed) + UiText.Get("ImageGeneration");
                text = item.ToString(); break;
            case "sleep":
                title = ActivityLabel(item, completed) + UiText.Get("Waiting") + item["durationMs"] + " ms";
                text = item.ToString(); break;
            case "commandExecution":
                var commandStatus = (string?)item["status"];
                var commandLabel = commandStatus == "failed" || (item["exitCode"]?.Type == JTokenType.Integer && (int)item["exitCode"]! != 0) ? UiText.Get("Failed") : commandStatus == "completed" ? UiText.Get("CompletedLabel") : commandStatus == "declined" ? UiText.Get("Declined") : UiText.Get("Running");
                title = commandLabel + " - " + CommandSummary.Describe((string?)item["command"] ?? "");
                text = fence + "\n" + item["command"] + "\n" + item["aggregatedOutput"] + "\n" + fence + UiText.Get("Exit") + item["exitCode"]; break;
            case "webSearch":
                var action = item["action"] as JObject;
                var query = (string?)action?["query"] ?? (string?)item["query"];
                if (string.IsNullOrWhiteSpace(query) && action?["queries"] is JArray queries) query = string.Join("; ", queries.Select(q => q.ToString()));
                var operation = (string?)action?["type"];
                var description = operation == "openPage" ? UiText.Get("OpeningPage") + action?["url"]
                    : operation == "findInPage" ? UiText.Get("FindingOnPage") + action?["pattern"]
                    : UiText.Get("WebSearch") + (string.IsNullOrWhiteSpace(query) ? "" : ": " + query);
                var webStatus = (string?)item["status"];
                var webLabel = webStatus == "failed" ? UiText.Get("Failed") : completed == false || webStatus == "inProgress" ? UiText.Get("Running") : UiText.Get("CompletedLabel");
                title = webLabel + " - " + description;
                text = item.ToString(); break;
            case "fileChange":
                var changes = (JArray?)item["changes"] ?? new JArray();
                var fileStatus = (string?)item["status"];
                var fileLabel = fileStatus == "failed" ? UiText.Get("Failed") : fileStatus == "declined" ? UiText.Get("Declined")
                    : fileStatus == "completed" || (fileStatus == null && completed != false) ? UiText.Get("CompletedLabel") : UiText.Get("Running");
                var kinds = changes.Select(x => (string?)x["kind"]?["type"]).Distinct().ToArray();
                var fileOperation = kinds.Length == 1 && kinds[0] == "add" ? UiText.Get("CreatingFile")
                    : kinds.Length == 1 && kinds[0] == "delete" ? UiText.Get("DeletingFile") : UiText.Get("EditingFile");
                var firstPath = (string?)changes.FirstOrDefault()?["path"];
                title = fileLabel + " - " + fileOperation + (string.IsNullOrWhiteSpace(firstPath) ? "" : ": " + firstPath)
                    + (changes.Count > 1 ? " (+" + (changes.Count - 1) + UiText.Get("MoreLabel") : "");
                text = string.Join("\n\n", changes.Select(x => x["path"] + "\n" + fence + "\n" + x["diff"] + "\n" + fence));
                if (changes.FirstOrDefault()?["path"] != null) FilePathBox.Text = (string)changes[0]!["path"]!; break;
            case "contextCompaction": title = UiText.Get("Context"); text = UiText.Get("CompactingConversation"); break;
            default: text = item.ToString(); break;
        }
        SetEntry(id, title, text, type == "reasoning");
        entryIndex[id].IsCommand = IsActivity(type);
        entryIndex[id].IsFailed = title.StartsWith(UiText.Get("FailedLabel"), StringComparison.Ordinal);
    }
    private static bool IsActivity(string type)
    {
        switch (type)
        {
            case "commandExecution": case "webSearch": case "fileChange": case "reasoning":
            case "mcpToolCall": case "dynamicToolCall": case "functionCallOutput":
            case "collabAgentToolCall": case "subAgentActivity":
            case "imageView": case "imageGeneration": case "sleep": case "contextCompaction":
                return true;
            default: return false; // New or unknown events stay readable until explicitly classified.
        }
    }
    private static string ActivityLabel(JObject item, bool? completed)
    {
        var status = (string?)item["status"];
        if (status == "failed" || item["success"]?.Type == JTokenType.Boolean && (bool)item["success"]! == false
            || item["error"] is JObject || item["failure"]?.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string?)item["failure"])) return UiText.Get("Failed");
        if (status == "declined") return UiText.Get("Declined");
        if (status == "completed") return UiText.Get("CompletedLabel");
        return completed == false || status == "inProgress" ? UiText.Get("Running") : UiText.Get("CompletedLabel");
    }
}
