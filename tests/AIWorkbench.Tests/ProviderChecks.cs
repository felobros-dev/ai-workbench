using AIWorkbench.Core;
using Newtonsoft.Json.Linq;
using System.Net;
using System.Text;

internal static class ProviderChecks
{
    internal static async Task Run()
    {
        foreach (var service in new[] { AiService.Compatible, AiService.AnthropicApi }) {
            var profile = InferenceProfile.Default(service);
            profile.Model = "selected"; profile.KeyVariable = ""; profile.FileAccess = 2;
            var isLan = service == AiService.Compatible;
            if (isLan) profile.Endpoint = "http://192.168.10.8:8888/v1";
            var server = new Endpoint(service == AiService.AnthropicApi);
            using var http = new HttpClient(server);
            var client = new InferenceClient(service, profile, http, "test-key");
            if (!(await client.ModelsAsync(default)).SequenceEqual(new[] { "selected" })) throw new Exception("Catalog");
            var reply = await client.ReplyAsync(new JArray(new JObject { ["role"] = "user", ["content"] = "Inspect" }), default,
                (name, args) => name == "read_file" && (string?)args["path"] == "a.cs" ? "file contents" : throw new Exception(name));
            if (reply != "done" || server.Requests != 3) throw new Exception("Conversation routing");
        }
        await HostedProvidersAsync();
        await DiagnosticsAsync();
        var publicHttp = new InferenceProfile { Endpoint = "http://203.0.113.1/v1" };
        try { _ = new InferenceClient(AiService.Compatible, publicHttp, apiKey: "test-key"); throw new Exception("Public HTTP accepted a key"); }
        catch (ArgumentException) { }
        var dir = Directory.CreateTempSubdirectory();
        try {
            var path = Path.Combine(dir.FullName, "a.cs");
            File.WriteAllText(path, "old\r\n", new UTF8Encoding(true));
            var files = new WorkspaceFiles(dir.FullName);
            if (files.Read("a.cs") != "old\r\n") throw new Exception("Read");
            var edit = files.Propose("a.cs", "old", "new");
            if (!File.ReadAllText(path).StartsWith("old")) throw new Exception("Unapproved write");
            files.Apply(edit);
            if (File.ReadAllText(path) != "new\r\n" || File.ReadAllBytes(path)[0] != 0xef) throw new Exception("Apply");
            try { files.Apply(edit); throw new Exception("Stale proposal accepted"); } catch (IOException) { }
            try { files.Read("../outside.cs"); throw new Exception("Traversal accepted"); } catch (IOException) { }
        } finally { dir.Delete(true); }
    }

    internal static async Task BalancesAsync()
    {
        foreach (var culture in new[] { "en-US", "it-IT" }) {
            var before = System.Globalization.CultureInfo.CurrentCulture;
            try {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(culture);
                foreach (var sample in new[] {
                    (AiService.DeepSeek, "https://api.deepseek.com", "user/balance", "{'is_available':true,'balance_infos':[{'currency':'USD','total_balance':'12.34567'}]}", "USD"),
                    (AiService.KimiApi, "https://api.moonshot.ai/v1", "users/me/balance", "{'code':0,'status':true,'data':{'available_balance':12.34567,'cash_balance':-3,'voucher_balance':99}}", "USD"),
                    (AiService.KimiApi, "https://api.moonshot.cn/v1", "users/me/balance", "{'code':0,'status':true,'data':{'available_balance':12.34567}}", "CNY")
                }) {
                    var profile = InferenceProfile.Default(sample.Item1);
                    profile.Endpoint = sample.Item2;
                    var calls = 0;
                    using var http = new HttpClient(new ContractHandler(req => {
                        if (req.Method != HttpMethod.Get || req.RequestUri!.AbsoluteUri != sample.Item2 + "/" + sample.Item3 ||
                            req.Headers.Authorization?.ToString() != "Bearer balance-secret" || req.Content != null)
                            throw new Exception("Balance requests must only read the selected provider with its own key.");
                        calls++;
                        return Task.FromResult(sample.Item4);
                    }));
                    var text = await new InferenceClient(sample.Item1, profile, http, "balance-secret").BalanceAsync(default);
                    if (text != AIWorkbench.UiText.Get("AvailableBalance") + 12.34567m.ToString("0.########") + " " + sample.Item5 || calls != 1)
                        throw new Exception("Wrong available balance, currency or culture.");
                }
            } finally { System.Globalization.CultureInfo.CurrentCulture = before; }
        }
        foreach (var sample in new[] {
            (AiService.DeepSeek, "{'balance_infos':[]}"),
            (AiService.DeepSeek, "{'balance_infos':[{'currency':'USD'}]}"),
            (AiService.DeepSeek, "{'balance_infos':[{'currency':'USD','total_balance':'NaN'}]}"),
            (AiService.KimiApi, "{'code':1,'status':false,'data':{'available_balance':100}}"),
            (AiService.KimiApi, "{'code':0,'data':{}}"),
            (AiService.KimiApi, "{'data':{'available_balance':100}}")
        }) {
            using var http = new HttpClient(new FixedResponse(sample.Item2, HttpStatusCode.OK));
            try {
                await new InferenceClient(sample.Item1, InferenceProfile.Default(sample.Item1), http, "balance-secret").BalanceAsync(default);
                throw new Exception("Invalid balance must not be shown as zero or as a successful quota.");
            } catch (InvalidOperationException) { }
        }
        using (var http = new HttpClient(new FixedResponse("{'balance_infos':[{'currency':'USD','total_balance':'0'},{'currency':'CNY','total_balance':'-2'}]}", HttpStatusCode.OK))) {
            var text = await new InferenceClient(AiService.DeepSeek, InferenceProfile.Default(AiService.DeepSeek), http, "balance-secret").BalanceAsync(default);
            if (!text.Contains("0 USD") || !text.Contains("-2 CNY")) throw new Exception("Zero, negative balances or separate currencies were lost.");
        }
        using (var http = new HttpClient(new FixedResponse("{'error':{'message':'balance-secret'}}", HttpStatusCode.Unauthorized))) {
            try {
                await new InferenceClient(AiService.DeepSeek, InferenceProfile.Default(AiService.DeepSeek), http, "balance-secret").BalanceAsync(default);
                throw new Exception("Authentication failure ignored.");
            } catch (HttpRequestException ex) { if (ex.Message.Contains("balance-secret")) throw new Exception("Balance error leaked the API key."); }
        }
        foreach (var service in Enum.GetValues<AiService>()) {
            var url = Providers.UsageUrl(service, InferenceProfile.Default(service).Endpoint);
            if (service != AiService.Codex && service != AiService.Compatible && !url.StartsWith("https://"))
                throw new Exception("Missing official usage portal for " + service);
            if (!Providers.HasBalanceApi(service) && !Providers.Terminal(service) && service != AiService.Codex) {
                using var http = new HttpClient(new ContractHandler(_ => throw new Exception("Unsupported quota lookup sent a request.")));
                var profile = InferenceProfile.Default(service);
                if (Providers.IsAzure(service)) profile.Endpoint = "https://test.openai.azure.com/";
                if (service == AiService.AzureEntra) {
                    profile.TenantId = "00000000-0000-0000-0000-000000000001";
                    profile.ClientId = "00000000-0000-0000-0000-000000000002";
                }
                try { await new InferenceClient(service, profile, http, "balance-secret").BalanceAsync(default); throw new Exception("Unsupported quota accepted."); }
                catch (InvalidOperationException) { }
            }
        }
        if (!Providers.UsageUrl(AiService.KimiApi, "https://api.moonshot.cn/v1").Contains("platform.kimi.com") ||
            Providers.UsageUrl(AiService.KimiApi, "https://api.moonshot.ai/v1").Contains("platform.kimi.com"))
            throw new Exception("Regional Kimi balances must use the matching portal.");
    }

    private static async Task HostedProvidersAsync()
    {
        const string gemini = "https://generativelanguage.googleapis.com/v1beta";
        var matrix = new[] {
            (AiService.DeepSeek, "https://api.deepseek.com", "deepseek-v4-pro"),
            (AiService.GrokApi, "https://api.x.ai/v1", "grok-test"),
            (AiService.KimiApi, "https://api.moonshot.ai/v1", "kimi-test"),
            (AiService.KimiCode, "https://api.kimi.ai/coding/v1", "k3"),
            (AiService.Gemini, gemini + "/openai", "gemini-test"),
            (AiService.Mistral, "https://api.mistral.ai/v1", "mistral-test"),
            (AiService.Qwen, "https://dashscope-intl.aliyuncs.com/compatible-mode/v1", "qwen-test"),
            (AiService.QwenCoding, "https://coding-intl.dashscope.aliyuncs.com/v1", "qwen-test"),
            (AiService.QwenToken, "https://token-plan.ap-southeast-1.maas.aliyuncs.com/compatible-mode/v1", "qwen-test"),
            (AiService.Azure, "https://test.openai.azure.com/openai/v1", "company-deployment"),
            (AiService.AzureEntra, "https://test.openai.azure.com/openai/v1", "company-deployment"),
            (AiService.OpenAiApi, "https://api.openai.com/v1", "gpt-test")
        };
        foreach (var (service, root, model) in matrix) {
            var profile = InferenceProfile.Default(service);
            if (Providers.IsAzure(service)) profile.Endpoint = "https://test.openai.azure.com/";
            else if (profile.Endpoint != root) throw new Exception(service + " default URL");
            profile.TenantId = "00000000-0000-0000-0000-000000000001";
            profile.ClientId = "00000000-0000-0000-0000-000000000002";
            profile.Model = model;
            profile.FileAccess = 2;
            int turns = 0, tokens = 0;
            using var http = new HttpClient(new ContractHandler(async req => {
                string url = req.RequestUri!.AbsoluteUri;
                if (url.StartsWith("https://login.microsoftonline.com/")) {
                    if (url != "https://login.microsoftonline.com/" + profile.TenantId + "/oauth2/v2.0/token" ||
                        !((await req.Content!.ReadAsStringAsync()).Contains("client_secret=contract-secret"))) throw new Exception("Entra request");
                    tokens++;
                    return "{'access_token':'contract-token','expires_in':3600}";
                }
                var header = service == AiService.Azure ? "api-key" :
                    service == AiService.Gemini && req.Method == HttpMethod.Get ? "x-goog-api-key" : "Authorization";
                var credential = header == "Authorization" ? "Bearer " + (service == AiService.AzureEntra ? "contract-token" : "contract-secret") : "contract-secret";
                if (req.Headers.GetValues(header).Single() != credential) throw new Exception(service + " credential");
                if (req.Method == HttpMethod.Get) {
                    if (service == AiService.Gemini) {
                        if (url == gemini + "/models?pageSize=100") return "{'models':[{'name':'models/gemini-embedding','supportedGenerationMethods':['embedContent']}],'nextPageToken':'p1'}";
                        if (url == gemini + "/models?pageSize=100&pageToken=p1") return "{'models':[{'name':'models/gemini-test','supportedGenerationMethods':['generateContent']}]}";
                    }
                    if (service == AiService.GrokApi && url == root + "/language-models") return "{'models':[{'id':'grok-test'}]}";
                    if (url != root + "/models") throw new Exception(service + " model catalog URL");
                    var foreign = Providers.IsQwen(service) ? ",{'id':'other-vendor'}" : "";
                    return "{'data':[{'id':'" + model + "'},{'id':'retired','lifecycle':'retired'}" + foreign + "]}";
                }
                bool responses = service == AiService.GrokApi;
                if (url != root + (responses ? "/responses" : "/chat/completions")) throw new Exception(service + " inference URL");
                var body = JObject.Parse(await req.Content!.ReadAsStringAsync());
                var limit = responses ? "max_output_tokens" : Providers.IsAzure(service) || service == AiService.OpenAiApi ? "max_completion_tokens" : "max_tokens";
                if ((string?)body["model"] != model || (int?)body[limit] != profile.OutputTokens || body["tools"]?.Count() != 5)
                    throw new Exception(service + " model, limit or file tools");
                if (++turns == 1) return responses ?
                    "{'output':[{'type':'reasoning','encrypted_content':'signature'},{'type':'function_call','call_id':'call','name':'read_file','arguments':'{\"path\":\"a.cs\"}'}]}" :
                    "{'choices':[{'message':{'role':'assistant','reasoning_content':'signature','tool_calls':[{'id':'call','type':'function','function':{'name':'read_file','arguments':'{\"path\":\"a.cs\"}'}}]}}]}";
                var transcript = body[responses ? "input" : "messages"]!.ToString();
                if (!transcript.Contains("signature") || !transcript.Contains("file contents")) throw new Exception(service + " multi-round context");
                return responses ? "{'output':[{'type':'message','content':[{'type':'output_text','text':'done'}]}]}" :
                    "{'choices':[{'message':{'content':'done'}}]}";
            }));
            var client = new InferenceClient(service, profile, http, "contract-secret");
            if (!Providers.IsAzure(service) && !(await client.ModelsAsync(default)).SequenceEqual(new[] { model }))
                throw new Exception(service + " catalog filtering");
            JArray? history = null;
            var answer = await client.ReplyAsync(new JArray(new JObject { ["role"] = "user", ["content"] = "Inspect" }), default,
                (name, args) => name == "read_file" && (string?)args["path"] == "a.cs" ? "file contents" : throw new Exception("tool"), transcript => history = transcript);
            if (history == null || !history.ToString().Contains("signature") || !history.ToString().Contains("file contents") ||
                (string?)history.First?["role"] != "user") throw new Exception(service + " committed history");
            if (answer != "done" || turns != 2 || tokens != (service == AiService.AzureEntra ? 1 : 0)) throw new Exception(service + " response");
        }
        foreach (var service in new[] { AiService.Azure, AiService.QwenToken, AiService.Qwen, AiService.KimiCode }) {
            try { Providers.EndpointFor(service, "https://example.org/v1"); throw new Exception(service + " unexpected remote host"); }
            catch (ArgumentException) { }
        }
        if (Providers.AcceptsModel(AiService.QwenCoding, "kimi-k2") || Providers.AcceptsModel(AiService.Antigravity, "claude-opus") ||
            Providers.AcceptsModel(AiService.GrokBuild, "gemini-pro")) throw new Exception("Provider isolation");
        if (Providers.Families.SelectMany(f => f).Distinct().Count() != Enum.GetValues<AiService>().Length) throw new Exception("Unreachable service");
    }

    private sealed class ContractHandler(Func<HttpRequestMessage, Task<string>> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token) =>
            new(HttpStatusCode.OK) { Content = new StringContent(await respond(req)) };
    }

    private static async Task DiagnosticsAsync()
    {
        const string secret = "test-diagnostic-secret";
        async Task<string> Reply(string json, HttpStatusCode status = HttpStatusCode.OK, bool anthropic = false) {
            var service = anthropic ? AiService.AnthropicApi : AiService.Compatible;
            var profile = InferenceProfile.Default(service);
            profile.Model = "sample-model";
            using var http = new HttpClient(new FixedResponse(json, status));
            return await new InferenceClient(service, profile, http, secret).ReplyAsync(new JArray(), default);
        }
        async Task Expect(string json, string resource, string detail, HttpStatusCode status = HttpStatusCode.OK, bool anthropic = false) {
            try { await Reply(json, status, anthropic); }
            catch (Exception ex) when (ex is HttpRequestException || ex is InvalidOperationException) {
                if (ex.Message.Contains(AIWorkbench.UiText.Get(resource)) && ex.Message.Contains(detail) &&
                    !ex.Message.Contains(secret) && !ex.Message.Contains("private reasoning")) return;
                throw;
            }
            throw new Exception("Missing diagnostic: " + resource);
        }
        await Expect("{'choices':[{'finish_reason':'length','message':{'content':null,'reasoning_content':'private reasoning'}}],'usage':{'completion_tokens':64}}",
            "InferenceTokenLimit", "completion_tokens=64");
        await Expect("{'stop_reason':'max_tokens','content':[]}", "InferenceTokenLimit", "stop_reason=max_tokens", anthropic: true);
        await Expect("{'choices':[{'message':{'content':'','reasoning_content':'private reasoning'}}]}", "InferenceReasoningOnly", "sample-model");
        await Expect("{'choices':[{'message':{'content':''},'finish_reason':'stop'}]}", "InferenceEmptyUnknown", "finish_reason=stop");
        await Expect("{'choices':[{'message':{},'finish_reason':'content_filter'}]}", "InferenceFiltered", "finish_reason=content_filter");
        await Expect("{'unexpected':true}", "InferenceUnexpectedFormat", "choices[0].message");
        await Expect("<html/>", "InferenceInvalidJson", "HTTP 200");
        await Expect("{'error':{'code':'context_length_exceeded','message':'test-diagnostic-secret'}}", "InferenceServerError",
            "context_length_exceeded", HttpStatusCode.BadRequest);
        await Expect("{'error':{'message':'model unavailable'}}", "InferenceServerError", "model unavailable");
        if (await Reply("{'choices':[{'message':{'content':[{'type':'text','text':'hello'}]}}]}") != "hello")
            throw new Exception("Text block was not displayed");
    }

    private sealed class FixedResponse(string body, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }

    private sealed class Endpoint(bool anthropic) : HttpMessageHandler
    {
        public int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            Requests++;
            if (req.RequestUri!.Host != (anthropic ? "api.anthropic.com" : "192.168.10.8")) throw new Exception("Unexpected host");
            if (!anthropic && req.Headers.Authorization?.ToString() != "Bearer test-key") throw new Exception("Missing bearer key");
            string json;
            if (Requests == 1 && req.RequestUri.AbsolutePath == "/v1/models") json = "{'data':[{'id':'selected'}]}";
            else {
                if (req.RequestUri.AbsolutePath != (anthropic ? "/v1/messages" : "/v1/chat/completions")) throw new Exception("Route");
                var body = JObject.Parse(await req.Content!.ReadAsStringAsync(token));
                if ((string?)body["model"] != "selected" || body["tools"]?.Count() != 5) throw new Exception("Model or tools");
                var instruction = anthropic ? body["system"] : body["messages"]![0]!["content"];
                if ((string?)instruction != AIWorkbench.UiText.Get("ChatLanguagePreference"))
                    throw new Exception("Conversation language missing");
                if (Requests == 2) json = anthropic
                    ? "{'content':[{'type':'tool_use','id':'call','name':'read_file','input':{'path':'a.cs'}}]}"
                    : "{'choices':[{'message':{'role':'assistant','tool_calls':[{'id':'call','function':{'name':'read_file','arguments':'{\"path\":\"a.cs\"}'}}]}}]}";
                else {
                    if (!body["messages"]!.Last!.ToString().Contains("file contents")) throw new Exception("Tool result missing");
                    json = anthropic ? "{'content':[{'type':'text','text':'done'}]}" : "{'choices':[{'message':{'content':'done'}}]}";
                }
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }
}
