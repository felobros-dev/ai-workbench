using System.Threading.Channels;
using AIWorkbench.Core;
using Newtonsoft.Json.Linq;

internal static class Program
{
    private static int passed;
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Throws<T>(Func<Task> action) where T : Exception { try { await action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }

    public static async Task<int> Main(string[] args)
    {
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("it-IT");
            await Test("Responses may arrive out of order", Correlation);
            await Test("JSON-RPC errors propagate", Errors);
            await Test("Unknown server requests fail closed", Unsupported);
            await Test("Approval waits do not block notifications or responses", Approval);
            await Test("EOF faults pending requests", Disconnect);
            await Test("Malformed JSON fails the connection", Malformed);
            await Test("Requests time out and late results are ignored", Timeout);
            await Test("Cancellation removes pending requests", Cancellation);
            await Test("Pre-cancelled operations are never sent", CancelBeforeSending);
            await Test("Turn completion before acknowledgement stays idle", CompletionRace);
            await Test("Workspace boundaries and permissions", Policies);
            await Test("Auto preserves sandbox and manual mode instructions", AutoPolicies);
            await Test("Preferences round-trip and invalid values fail safely", Preferences);
            await Test("Auto capability detection handles pagination and unavailable tools", AutoCapabilities);
            await Test("Account quota windows tolerate nulls and show remaining usage", QuotaWindows);
            await Test("Sparse quota updates stay isolated by limit id", QuotaUpdates);
            await Test("Full quota snapshots clear obsolete data", QuotaSnapshots);
            await Test("Provider routing, tools and reviewed workspace edits", ProviderChecks.Run);
            await Test("Provider balances, currency, errors and usage portal isolation", ProviderChecks.BalancesAsync);
            await Test("Claude status-line quotas, missing fields and reset expiry", ClaudeUsageChecks.Snapshots);
            await Test("Claude PowerShell collector, notifications, privacy and session isolation", ClaudeUsageChecks.Collector);
            await Test("Per-profile response deadlines, unlimited wait and manual cancellation", TimeoutChecks.Run);
            await Test("Project file creation, edits, deletion, approvals and boundaries", FileAgentChecks.Operations);
            await Test("Asynchronous file operations across API protocol formats", FileAgentChecks.Protocols);
            await Test("Automatic IDE context hidden while preserving prompts, attachments and legacy history", ContextChecks.Run);
            if (args.Contains("--smoke"))
            {
                await Test("Real Codex stdio handshake in isolated home", () => Smoke(false));
                await Test("Real Auto feature enabled only in isolated child process", () => Smoke(true));
                await Test("Agent feature configuration unchanged after Auto process", () => Smoke(false));
            }
            Console.WriteLine($"PASS: {passed} tests");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private static async Task Test(string name, Func<Task> action)
    {
        await action(); passed++; Console.WriteLine("PASS " + name);
    }
    private static async Task Correlation()
    {
        using var h = new Harness();
        var first = h.Rpc.RequestAsync("first"); var second = h.Rpc.RequestAsync("second");
        var a = await h.Sent(); var b = await h.Sent();
        h.Response(b, new JValue("two")); h.Response(a, new JValue("one"));
        Check((string?)await first == "one" && (string?)await second == "two", "Wrong response correlation");
    }
    private static async Task Errors()
    {
        using var h = new Harness();
        var pending = h.Rpc.RequestAsync("bad"); var sent = await h.Sent();
        h.In.Send(new JObject { ["id"] = sent["id"], ["error"] = new JObject { ["code"] = -32602, ["message"] = "Invalid params" } });
        await Throws<RpcException>(async () => await pending);
    }
    private static async Task Unsupported()
    {
        using var h = new Harness();
        h.In.Send(new JObject { ["id"] = "approval-x", ["method"] = "unknown/mutate", ["params"] = new JObject() });
        var response = await h.Sent();
        Check((string?)response["id"] == "approval-x" && (int?)response["error"]?["code"] == -32601, "Unsupported request was not rejected");
    }
    private static async Task Approval()
    {
        using var h = new Harness();
        var consent = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Rpc.HandleRequest = _ => consent.Task;
        var seen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Rpc.Notification += _ => seen.TrySetResult(true);
        h.In.Send(new JObject { ["id"] = "consent", ["method"] = "item/commandExecution/requestApproval", ["params"] = new JObject() });
        h.In.Send(new JObject { ["method"] = "turn/started", ["params"] = new JObject() });
        var request = h.Rpc.RequestAsync("model/list"); var sent = await h.Sent(); h.Response(sent, new JObject());
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(3)); await request;
        Check(!consent.Task.IsCompleted, "Consent answered without user");
        consent.SetResult(new JObject { ["decision"] = "decline" });
        var reply = await h.Sent(); Check((string?)reply["result"]?["decision"] == "decline", "Decline lost");
    }
    private static async Task Disconnect()
    {
        using var h = new Harness();
        var pending = h.Rpc.RequestAsync("wait"); await h.Sent(); h.In.End();
        await Throws<EndOfStreamException>(async () => await pending);
    }
    private static async Task Malformed()
    {
        using var h = new Harness();
        var pending = h.Rpc.RequestAsync("wait"); await h.Sent(); h.In.Raw("not-json");
        await Throws<Newtonsoft.Json.JsonReaderException>(async () => await pending);
        Check(h.Rpc.IsClosed, "Malformed protocol did not close");
    }
    private static async Task Timeout()
    {
        using var h = new Harness();
        var pending = h.Rpc.RequestAsync("slow", timeoutMs: 50); var sent = await h.Sent();
        await Throws<TimeoutException>(async () => await pending);
        h.Response(sent, new JValue("late"));
        var valid = h.Rpc.RequestAsync("next"); h.Response(await h.Sent(), new JValue("ok"));
        Check((string?)await valid == "ok", "Late response corrupted next request");
    }
    private static async Task Cancellation()
    {
        using var h = new Harness(); using var cts = new CancellationTokenSource();
        var request = h.Rpc.RequestAsync("wait", cancellation: cts.Token); await h.Sent(); cts.Cancel();
        await Throws<TaskCanceledException>(async () => await request);
    }
    private static async Task CancelBeforeSending()
    {
        using var h = new Harness(); using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Throws<OperationCanceledException>(async () => await h.Rpc.RequestAsync("thread/delete", cancellation: cts.Token));
        var next = h.Rpc.RequestAsync("account/read");
        var sent = await h.Sent();
        Check((string?)sent["method"] == "account/read", "Cancelled mutation was sent");
        h.Response(sent, new JObject()); await next;
    }
    private static Task CompletionRace()
    {
        var state = new TurnTracker(); state.SelectThread("a"); state.Begin(); state.Started("a","turn1");
        state.Completed("other","turn1"); Check(state.Busy,"Other thread completed current turn");
        state.Completed("a","turn1"); state.Acknowledge("turn1","inProgress");
        Check(!state.Busy,"Completed turn resurrected by delayed response");
        state.Begin(); state.Acknowledge("turn2","inProgress"); Check(state.Busy,"Acknowledged turn should be busy");
        state.Completed("a","turn1"); Check(state.Busy,"Older completion cleared active turn");
        state.Completed("a","turn2"); Check(!state.Busy,"Turn stuck busy");
        return Task.CompletedTask;
    }
    private static Task Policies()
    {
        var root = Directory.GetCurrentDirectory();
        Check(SessionPolicy.IsInside(root, Path.Combine(root,"a.cs")), "Child rejected");
        Check(!SessionPolicy.IsInside(root, Path.Combine(root,"..","outside.cs")), "Traversal accepted");
        Check(!SessionPolicy.IsInside(root, root+"-other\\a.cs"), "Sibling prefix accepted");
        var p = SessionPolicy.TurnOptions("t", root, PermissionMode.Workspace,"example-model", "medium",InteractionMode.Plan,false);
        Check((bool?)p["sandboxPolicy"]?["networkAccess"] == false,"Network enabled");
        Check((string?)p["approvalPolicy"] == "on-request", "Wrong protocol enum");
        Check((string?)p["collaborationMode"]?["mode"] == "plan","Plan missing");
        Check((string?)p["approvalsReviewer"] == "user","User approvals replaced");
        var read = SessionPolicy.TurnOptions("t",root,PermissionMode.ReadOnly,"example-model",null,InteractionMode.Agent,false);
        Check((string?)read["sandboxPolicy"]?["type"] == "readOnly","Read-only mode escalated");
        return Task.CompletedTask;
    }
    private static Task AutoPolicies()
    {
        foreach (var permission in Enum.GetValues<PermissionMode>())
        {
            var root = Directory.GetCurrentDirectory();
            var auto = SessionPolicy.TurnOptions("t", root, permission, "model", "low", InteractionMode.Auto, true);
            var agent = SessionPolicy.TurnOptions("t", root, permission, "model", "low", InteractionMode.Agent, false);
            var plan = SessionPolicy.TurnOptions("t", root, permission, "model", "low", InteractionMode.Plan, false);
            Check(JToken.DeepEquals(auto["sandboxPolicy"], agent["sandboxPolicy"]), "Auto changed permissions");
            Check((string?)auto["approvalsReviewer"] == "user" && (string?)auto["approvalPolicy"] == "on-request", "Auto changed approvals");
            Check((string?)auto["collaborationMode"]?["mode"] == "default", "Sent unsupported Auto protocol mode");
            Check((string?)auto["collaborationMode"]?["settings"]?["developer_instructions"] == AutoInteraction.Instructions, "Auto instructions missing");
            Check(agent["collaborationMode"]?["settings"]?["developer_instructions"]?.Type == JTokenType.Null, "Agent instructions changed");
            Check(plan["collaborationMode"]?["settings"]?["developer_instructions"]?.Type == JTokenType.Null, "Plan instructions changed");
            Check((string?)auto["serviceTier"] == "fast" && (string?)agent["serviceTier"] == "default", "Fast mode lost");
        }
        return Task.CompletedTask;
    }
    private static Task Preferences()
    {
        var original = new ClientPreferences { Model = "example", Effort = "high", Mode = InteractionMode.Auto,
            Permissions = PermissionMode.Workspace, Fast = true, Think = true, Ops = true, ShowArchived = true };
        Check(ClientPreferences.Parse(original.Serialize()).Serialize() == original.Serialize(), "Preferences lost on restart");
        foreach (var json in new[] { "", "broken", "[]", "null", "{'mode':'future','permissions':100,'fast':'true','think':1}", "{'permissions':'99'}", "{'permissions':'2'}" })
        {
            var p = ClientPreferences.Parse(json);
            Check(p.Permissions == PermissionMode.ReadOnly && p.Mode == InteractionMode.Agent && !p.Think && !p.Fast, "Invalid settings enabled unsafe behavior");
        }
        Check(ClientPreferences.Parse("{'mode':'Plan','permissions':'FullAccess'}").Permissions == PermissionMode.FullAccess, "Confirmed permission choice not remembered");
        return Task.CompletedTask;
    }
    private static async Task AutoCapabilities()
    {
        using var h = new Harness();
        var supported = AutoInteraction.EnsureSupportedAsync(h.Rpc, "thread");
        var first = await h.Sent();
        Check((string?)first["params"]?["threadId"] == "thread", "Feature check not scoped to active thread");
        h.Response(first, JObject.Parse("{'data':[],'nextCursor':'page2'}"));
        var second = await h.Sent();
        Check((string?)second["params"]?["cursor"] == "page2", "Feature pagination missing");
        h.Response(second, JObject.Parse("{'data':[{'name':'default_mode_request_user_input','enabled':true,'stage':'underDevelopment'}]}"));
        await supported;
        foreach (var data in new[] { "{'data':[]}", "{'data':[{'name':'default_mode_request_user_input','enabled':false}]}", "{'data':[{'name':'default_mode_request_user_input','enabled':true,'stage':'removed'}]}" })
        {
            var missing = AutoInteraction.EnsureSupportedAsync(h.Rpc);
            h.Response(await h.Sent(), JObject.Parse(data));
            await Throws<InvalidOperationException>(() => missing);
            Check(!h.Rpc.IsClosed, "Unsupported Auto must not break manual modes");
        }
        var oldCli = AutoInteraction.EnsureSupportedAsync(h.Rpc);
        var sent = await h.Sent();
        h.In.Send(new JObject { ["id"] = sent["id"], ["error"] = new JObject { ["code"] = -32601, ["message"] = "Unknown method" } });
        await Throws<InvalidOperationException>(() => oldCli);
    }
    private static Task QuotaWindows()
    {
        var usage = new AccountUsage();
        usage.Apply(JObject.Parse("{'rateLimits':{'primary':{'usedPercent':25,'windowDurationMins':300,'resetsAt':2000000000},'secondary':null}}"), false);
        Check(usage.Text.Contains("5 h: 75%"), "Primary-only quota missing");
        Check(usage.Details.Contains("ripristino: "), "Reset time missing");
        usage.Apply(JObject.Parse("{'rateLimits':{'primary':null,'secondary':{'usedPercent':40,'windowDurationMins':10080}}}"), false);
        Check(usage.Text.Contains("7 g: 60%"), "Secondary-only quota missing");
        usage.Apply(JObject.Parse("{'rateLimits':{'primary':{'usedPercent':150},'secondary':{'usedPercent':-10}}}"), false);
        Check(usage.Text.Contains("principale: 0%") && usage.Text.Contains("finestra: 100%"), "Remaining percentage not clamped");
        usage.Apply(JObject.Parse("{'rateLimits':{'primary':null,'secondary':null}}"), false);
        Check(usage.Text.Contains("non disponibile") && !usage.Text.Contains("100%"), "Missing quota invented as 100%");
        usage.Apply(JObject.Parse("{'rateLimits':{'primary':{'usedPercent':0,'resetsAt':999999999999999}}}"), false);
        Check(usage.Text.Contains("100%") && usage.Details.Contains("ripristino non disponibile"), "Zero usage or invalid timestamp handling");
        return Task.CompletedTask;
    }
    private static Task QuotaUpdates()
    {
        var usage = new AccountUsage();
        usage.Apply(JObject.Parse("{'rateLimits':{'limitId':'codex','primary':{'usedPercent':20},'secondary':{'usedPercent':40}}}"), false);
        usage.Apply(JObject.Parse("{'rateLimits':{'limitId':'other','primary':{'usedPercent':90},'secondary':null}}"), true);
        var lines = usage.Text.Split('\n');
        Check(lines.Length == 2 && lines[0].Contains("80%") && lines[0].Contains("60%"), "Codex quota overwritten by another bucket");
        Check(lines[1].Contains("10%") && !lines[1].Contains("60%"), "Windows leaked between quota buckets");
        usage.Apply(JObject.Parse("{'rateLimits':{'limitId':'codex','primary':{'usedPercent':30},'secondary':null,'planType':null}}"), true);
        Check(usage.Text.Split('\n')[0].Contains("70%") && usage.Text.Split('\n')[0].Contains("60%"), "Sparse update cleared known secondary window");
        usage.Apply(JObject.Parse("{'rateLimits':{'limitId':'other','secondary':{'usedPercent':50}}}"), true);
        Check(usage.Text.Split('\n')[1].Contains("10%") && usage.Text.Split('\n')[1].Contains("50%"), "Sparse secondary update lost primary");
        return Task.CompletedTask;
    }
    private static Task QuotaSnapshots()
    {
        var usage = new AccountUsage();
        usage.Apply(JObject.Parse("{'rateLimits':{'primary':{'usedPercent':10}},'rateLimitsByLimitId':{'codex':{'primary':{'usedPercent':20}},'other':{'secondary':{'usedPercent':40}}}}"), false);
        Check(usage.Text.Split('\n').Length == 2 && usage.Text.Contains("80%") && !usage.Text.Contains("90%"), "Canonical buckets not used");
        usage.Apply(JObject.Parse("{'rateLimits':{'primary':{'usedPercent':0},'secondary':null}}"), false);
        Check(usage.Text.Split('\n').Length == 1 && !usage.Text.Contains("60%"), "Full refresh kept obsolete quota");
        usage.Clear();
        Check(!usage.HasData && !usage.Text.Contains("%"), "Account change retained old percentages");
        return Task.CompletedTask;
    }
    private static async Task Smoke(bool auto)
    {
        var home = Path.Combine(Directory.GetCurrentDirectory(), "artifacts","smoke-home");
        Directory.CreateDirectory(home);
        using var p = new CodexProcess(CodexProcess.FindExecutable(null), Directory.GetCurrentDirectory(), home, auto);
        var loop = p.Rpc.ReadLoopAsync();
        await p.Rpc.RequestAsync("initialize", new JObject {
            ["clientInfo"] = new JObject { ["name"] = "codex_vs_protocol_test", ["version"] = "0.2.3" },
            ["capabilities"] = new JObject { ["experimentalApi"] = true }
        }, timeoutMs:15000);
        await p.Rpc.NotifyAsync("initialized");
        var account = await p.Rpc.RequestAsync("account/read", new JObject { ["refreshToken"] = false });
        Check(account["account"]?.Type == JTokenType.Null, "Smoke must not use user credentials");
        await Throws<RpcException>(async () => await p.Rpc.RequestAsync("account/rateLimits/read", timeoutMs:15000));
        Check(!p.Rpc.IsClosed, "Unavailable account quotas broke the login connection");
        var models = await p.Rpc.RequestAsync("model/list", new JObject { ["limit"] = 100 }, timeoutMs:20000);
        Check(models["data"] is JArray, "Model catalog shape incompatible with client");
        var opts = SessionPolicy.ThreadOptions(Directory.GetCurrentDirectory(), PermissionMode.ReadOnly, null); opts["ephemeral"] = true;
        var thread = await p.Rpc.RequestAsync("thread/start", opts, timeoutMs:20000);
        Check(!string.IsNullOrEmpty((string?)thread["thread"]?["id"]), "No thread id");
        if (auto) await AutoInteraction.EnsureSupportedAsync(p.Rpc, (string?)thread["thread"]?["id"]);
        else await Throws<InvalidOperationException>(() => AutoInteraction.EnsureSupportedAsync(p.Rpc, (string?)thread["thread"]?["id"]));
        Console.WriteLine("Real protocol: initialized, account isolated, models listed, ephemeral thread created. No inference requested.");
    }

    private sealed class Harness : IDisposable
    {
        public readonly Input In = new();
        private readonly Output output = new();
        public RpcConnection Rpc { get; }
        public Harness() { Rpc = new RpcConnection(In, output); _ = Rpc.ReadLoopAsync(); }
        public Task<JObject> Sent() => output.Messages.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        public void Response(JObject request, JToken result) => In.Send(new JObject { ["id"] = request["id"]!.DeepClone(), ["result"] = result });
        public void Dispose() { In.End(); Rpc.Dispose(); }
    }
    private sealed class Input : TextReader
    {
        private readonly Channel<string> lines = Channel.CreateUnbounded<string>();
        public void Send(JObject value) => Raw(value.ToString(Newtonsoft.Json.Formatting.None));
        public void Raw(string value) => lines.Writer.TryWrite(value);
        public void End() => lines.Writer.TryComplete();
        public override async Task<string?> ReadLineAsync() { try { return await lines.Reader.ReadAsync(); } catch (ChannelClosedException) { return null; } }
    }
    private sealed class Output : StringWriter
    {
        public readonly Channel<JObject> Messages = Channel.CreateUnbounded<JObject>();
        public override Task WriteLineAsync(string? value) { Messages.Writer.TryWrite(JObject.Parse(value!)); return Task.CompletedTask; }
    }
}
