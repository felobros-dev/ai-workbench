using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AIWorkbench.Core;


public sealed class InferenceProfile
{
    public string Endpoint { get; set; } = "";
    public string Model { get; set; } = "";
    public string KeyVariable { get; set; } = "";
    public string ProtectedApiKey { get; set; } = "";
    public int FileAccess { get; set; }
    public FileIntervention Intervention { get; set; } = FileIntervention.AskForApproval;
    public int OutputTokens { get; set; } = 4096;
    public double ResponseTimeoutMinutes { get; set; } = 5;
    public string TenantId { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string WorkspaceId { get; set; } = "";

    public static InferenceProfile Default(AiService service) => new InferenceProfile {
        Endpoint = Providers.Get(service).Endpoint, KeyVariable = Providers.Get(service).Variable
    };
}

internal sealed class InferenceClient
{
    private static readonly HttpClient shared = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) {
        Timeout = System.Threading.Timeout.InfiniteTimeSpan
    };
    private readonly HttpClient client;
    private readonly Uri root;
    private readonly InferenceProfile profile;
    private readonly bool anthropic;
    private readonly AiService service;
    private readonly string apiKey;
    private readonly TimeSpan responseTimeout;
    private static readonly HttpClient lan = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) {
        Timeout = System.Threading.Timeout.InfiniteTimeSpan
    };

    private static bool IsPrivateAddress(Uri address)
    {
        if (!IPAddress.TryParse(address.DnsSafeHost, out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var bytes = ip.GetAddressBytes();
        if (bytes.Length == 16) return (bytes[0] & 0xfe) == 0xfc;
        return bytes[0] == 10 || bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31 ||
            bytes[0] == 192 && bytes[1] == 168;
    }

    public InferenceClient(AiService service, InferenceProfile profile, HttpClient? client = null, string apiKey = "")
    {
        if (double.IsNaN(profile.ResponseTimeoutMinutes) || double.IsInfinity(profile.ResponseTimeoutMinutes) ||
            profile.ResponseTimeoutMinutes < 0 || profile.ResponseTimeoutMinutes > 1440)
            throw new ArgumentException(UiText.Get("InvalidResponseTimeout"));
        responseTimeout = profile.ResponseTimeoutMinutes == 0 ? System.Threading.Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(profile.ResponseTimeoutMinutes);
        if (service == AiService.AzureEntra && (!Guid.TryParseExact(profile.TenantId, "D", out _) ||
            !Guid.TryParseExact(profile.ClientId, "D", out _))) throw new ArgumentException(UiText.Get("AzureIdentityHint"));
        this.apiKey = apiKey;
        this.service = service;
        this.profile = profile;
        anthropic = service == AiService.AnthropicApi;
        var endpoint = Providers.EndpointFor(service, profile.Endpoint);
        if (!Uri.TryCreate(endpoint.TrimEnd('/') + "/", UriKind.Absolute, out var address) ||
            !(address.Scheme == "https" || address.Scheme == "http" && (address.IsLoopback || IsPrivateAddress(address) || (profile.KeyVariable.Length == 0 && apiKey.Length == 0 && profile.ProtectedApiKey.Length == 0))) ||
            address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
            throw new ArgumentException(UiText.Get("EnterTheAPIBaseURLIncludingPortAnd"));
        root = address;
        this.client = client ?? (address.IsLoopback || IsPrivateAddress(address) ? lan : shared);
    }

    private string accessToken = "";
    private DateTime tokenExpires;

    private async Task<string> AzureAccessTokenAsync(string secret, CancellationToken token)
    {
        if (accessToken.Length != 0 && tokenExpires > DateTime.UtcNow.AddMinutes(2)) return accessToken;
        string login = root.Host.EndsWith(".azure.us", StringComparison.OrdinalIgnoreCase) ? "login.microsoftonline.us" :
            root.Host.EndsWith(".azure.cn", StringComparison.OrdinalIgnoreCase) ? "login.chinacloudapi.cn" : "login.microsoftonline.com";
        string scope = login == "login.microsoftonline.us" ? "https://cognitiveservices.azure.us/.default" :
            login == "login.chinacloudapi.cn" ? "https://cognitiveservices.azure.cn/.default" : "https://cognitiveservices.azure.com/.default";
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> {
            ["grant_type"] = "client_credentials", ["client_id"] = profile.ClientId, ["client_secret"] = secret, ["scope"] = scope
        });
        using var response = await client.PostAsync("https://" + login + "/" + profile.TenantId + "/oauth2/v2.0/token", form, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Microsoft Entra ID · HTTP " + (int)response.StatusCode + " · " + UiText.Get("AzureIdentityHint"));
        var result = JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        accessToken = (string?)result["access_token"] ?? throw new HttpRequestException(UiText.Get("ApiAccessDenied"));
        tokenExpires = DateTime.UtcNow.AddSeconds((int?)result["expires_in"] ?? 0);
        return accessToken;
    }

    private async Task<JObject> RequestAsync(string route, JObject? body, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (responseTimeout != System.Threading.Timeout.InfiniteTimeSpan) deadline.CancelAfter(responseTimeout);
        try {
            return await RequestCoreAsync(route, body, deadline.Token).ConfigureAwait(false);
        } catch (OperationCanceledException ex) when (!token.IsCancellationRequested) {
            var duration = responseTimeout == System.Threading.Timeout.InfiniteTimeSpan ? "" :
                " (" + responseTimeout.TotalMinutes.ToString("0.###", CultureInfo.CurrentCulture) + " min)";
            var operation = (body == null ? "GET " : "POST ") + new Uri(root, route).GetLeftPart(UriPartial.Path);
            throw new HttpRequestException(UiText.Get("InferenceTimedOut") + duration + " (" + operation + ")", ex);
        }
    }

    private async Task<JObject> RequestCoreAsync(string route, JObject? body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, new Uri(root, route));
        var key = apiKey;
        if (key.Length == 0 && profile.KeyVariable.Length > 0) {
            key = Environment.GetEnvironmentVariable(profile.KeyVariable) ?? Environment.GetEnvironmentVariable(profile.KeyVariable, EnvironmentVariableTarget.User);
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException(UiText.Get("MissingApiSecret"));
        }
        if (string.IsNullOrWhiteSpace(key) && service != AiService.Compatible) throw new InvalidOperationException(UiText.Get("MissingApiSecret"));
        request.Headers.UserAgent.ParseAdd("AIWorkbench/" + typeof(InferenceClient).Assembly.GetName().Version);
        if (!string.IsNullOrEmpty(key)) {
            if (service == AiService.Gemini && body == null) request.Headers.Add("x-goog-api-key", key);
            else if (service == AiService.Azure) request.Headers.Add("api-key", key);
            else if (service == AiService.AzureEntra) request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", await AzureAccessTokenAsync(key!, token).ConfigureAwait(false));
            else if (anthropic) request.Headers.Add("x-api-key", key);
            else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        if (anthropic) {
            request.Headers.Add("anthropic-version", "2023-06-01");
            if (!string.IsNullOrEmpty(profile.WorkspaceId)) request.Headers.Add("anthropic-workspace-id", profile.WorkspaceId);
        }
        if (body != null) request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
        var operation = request.Method + " " + request.RequestUri!.GetLeftPart(UriPartial.Path);
        HttpResponseMessage response;
        try {
            response = await client.SendAsync(request, token).ConfigureAwait(false);
        } catch (HttpRequestException ex) {
            throw new HttpRequestException(UiText.Get("InferenceConnectionFailure") + " (" + operation + ") " + ex.GetBaseException().Message, ex);
        }
        using (response) {
            var raw = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            JObject? json = null;
            try { json = JObject.Parse(raw); } catch (JsonReaderException) { }
            var status = "HTTP " + (int)response.StatusCode + " · " + operation;
            var error = json?["error"];
            if (!response.IsSuccessStatusCode || error != null && error.Type != JTokenType.Null) {
                var info = error as JObject;
                var fields = new[] { info?["type"], info?["code"], info?["message"], error as JValue, json?["detail"] as JValue };
                var detail = string.Join(" · ", fields.OfType<JValue>().Select(v => v.ToString()).Where(v => v.Length > 0).Distinct());
                if (!string.IsNullOrEmpty(key)) detail = detail.Replace(key!, "•••");
                if (accessToken.Length != 0) detail = detail.Replace(accessToken, "•••");
                if (detail.Length > 500) detail = detail.Substring(0, 500) + "…";
                var summary = response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden
                    ? UiText.Get("ApiAccessDenied") : UiText.Get("InferenceServerError");
                throw new HttpRequestException(summary + " (" + status + ")" + (detail.Length == 0 ? "" : " " + detail));
            }
            return json ?? throw new InvalidOperationException(UiText.Get("InferenceInvalidJson") + " (" + status + ")");
        }
    }

    public async Task<string> BalanceAsync(CancellationToken token)
    {
        if (!Providers.HasBalanceApi(service)) throw new InvalidOperationException(UiText.Get("UsageInPortal"));
        var result = await RequestAsync(service == AiService.DeepSeek ? "user/balance" : "users/me/balance", null, token).ConfigureAwait(false);
        string Amount(JToken? value, string currency) {
            if (value is not JValue || value.Type != JTokenType.Float && value.Type != JTokenType.Integer && value.Type != JTokenType.String ||
                !decimal.TryParse(value.Type == JTokenType.String ? (string?)value : value.ToString(Formatting.None), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                    CultureInfo.InvariantCulture, out var amount) || string.IsNullOrWhiteSpace(currency))
                throw new InvalidOperationException(UiText.Get("QuotaDataUnavailable"));
            return amount.ToString("0.########", CultureInfo.CurrentCulture) + " " + currency;
        }
        if (service == AiService.KimiApi) {
            if (result["code"]?.Type != JTokenType.Integer || (int?)result["code"] != 0 ||
                result["status"]?.Type == JTokenType.Boolean && (bool?)result["status"] == false)
                throw new InvalidOperationException(UiText.Get("QuotaDataUnavailable"));
            var balance = Amount((result["data"] as JObject)?["available_balance"], root.Host == "api.moonshot.cn" ? "CNY" : "USD");
            return UiText.Get("AvailableBalance") + balance;
        }
        if (result["balance_infos"] is not JArray rows || rows.Count == 0)
            throw new InvalidOperationException(UiText.Get("QuotaDataUnavailable"));
        var balances = rows.Select(row => Amount((row as JObject)?["total_balance"], (string?)(row as JObject)?["currency"] ?? "")).ToArray();
        return UiText.Get("AvailableBalance") + string.Join(" · ", balances);
    }

    public async Task<string[]> ModelsAsync(CancellationToken token)
    {
        if (Providers.IsAzure(service)) throw new InvalidOperationException(UiText.Get("AzureEndpointHint"));
        var ids = new List<string>();
        var cursors = new HashSet<string>();
        const string geminiModels = "https://generativelanguage.googleapis.com/v1beta/models?pageSize=100";
        string route = service == AiService.Gemini ? geminiModels : service == AiService.GrokApi ? "language-models" : "models";
        while (true) {
            var page = await RequestAsync(route, null, token).ConfigureAwait(false);
            if (service == AiService.Gemini) {
                if (page["models"] is not JArray catalog) throw new InvalidOperationException(UiText.Get("InvalidModelCatalog"));
                foreach (var model in catalog.OfType<JObject>()) {
                    var name = (string?)model["name"] ?? "";
                    if (name.StartsWith("models/", StringComparison.Ordinal)) name = name.Substring(7);
                    if (model["supportedGenerationMethods"] is JArray methods && methods.Values<string>().Contains("generateContent") &&
                        Providers.AcceptsModel(service, name)) ids.Add(name);
                }
                var next = (string?)page["nextPageToken"];
                if (string.IsNullOrEmpty(next)) break;
                if (!cursors.Add(next!)) throw new InvalidOperationException(UiText.Get("InvalidCatalogPagination"));
                route = geminiModels + "&pageToken=" + Uri.EscapeDataString(next!);
                continue;
            }
            if (page[service == AiService.GrokApi ? "models" : "data"] is not JArray rows) throw new InvalidOperationException(UiText.Get("InvalidModelCatalog"));
            foreach (var row in rows.OfType<JObject>()) {
                var id = (string?)row["id"] ?? "";
                if ((string?)row["lifecycle"] == "retired" || (bool?)(row["capabilities"] as JObject)?["completion_chat"] == false) continue;
                if (Providers.AcceptsModel(service, id)) ids.Add(id);
            }
            if ((bool?)page["has_more"] != true) break;
            var cursor = (string?)page["last_id"];
            if (string.IsNullOrEmpty(cursor) || !cursors.Add(cursor!)) throw new InvalidOperationException(UiText.Get("InvalidCatalogPagination"));
            route = "models?after_id=" + Uri.EscapeDataString(cursor!);
        }
        return ids.Distinct().OrderBy(x => x).ToArray();
    }

    public async Task<string> ReplyAsync(JArray messages, CancellationToken token, Func<string, JObject, string>? execute = null,
        Action<JArray>? commitHistory = null, Func<string, JObject, Task<string>>? executeAsync = null)
    {
        if (!Providers.AcceptsModel(service, profile.Model)) throw new ArgumentException(UiText.Get("SelectOrEnterAModel"));
        var body = new JObject { ["model"] = profile.Model, ["messages"] = messages.DeepClone() };
        var language = UiText.Get("ChatLanguagePreference");
        if (anthropic) body["system"] = language;
        else ((JArray)body["messages"]!).Insert(0, new JObject { ["role"] = "system", ["content"] = language });
        body[service == AiService.OpenAiApi || Providers.IsAzure(service) || service == AiService.GrokApi ? "max_completion_tokens" : "max_tokens"] = profile.OutputTokens;
        if (execute != null || executeAsync != null) {
            var tools = new JArray();
            void Tool(string name, string description, params string[] fields) {
                var props = new JObject();
                foreach (var field in fields) props[field] = new JObject { ["type"] = "string" };
                var definition = new JObject { ["name"] = name, ["description"] = description,
                    [anthropic ? "input_schema" : "parameters"] = new JObject { ["type"] = "object", ["properties"] = props, ["required"] = new JArray(fields) } };
                tools.Add(anthropic ? definition : new JObject { ["type"] = "function", ["function"] = definition });
            }
            Tool("list_files", "List project source files by relative path substring. Use empty filter for all.", "filter");
            Tool("read_file", "Read a project text file.", "path");
            if (profile.FileAccess == 2) {
                Tool("propose_edit", "Replace one exact block in a file. Read first. Follow the tool result to know whether the change was approved and applied. Do not retry a declined operation without a new user request.", "path", "before", "after");
                Tool("create_file", "Create a new project text file, including parent directories. Never overwrite an existing file. Follow the tool result for approval status.", "path", "content");
                Tool("delete_file", "Delete the specific project file requested by the user. Never delete a directory. Follow the tool result for approval status; do not retry a declined operation.", "path");
            }
            body["tools"] = tools;
        }
        if (service == AiService.GrokApi) return await GrokReplyAsync(messages, body["tools"] as JArray, execute, executeAsync, commitHistory, token).ConfigureAwait(false);
        for (var round = 0; round < 20; round++) {
        token.ThrowIfCancellationRequested();
        var result = await RequestAsync(anthropic ? "messages" : "chat/completions", body, token).ConfigureAwait(false);
        var choice = (result["choices"] as JArray)?.First as JObject;
        var assistant = anthropic ? result : choice?["message"] as JObject;
        if (assistant == null || anthropic && assistant["content"] is not JArray)
            throw new InvalidOperationException(UiText.Get("InferenceUnexpectedFormat") + " (" +
                (anthropic ? "content" : "choices[0].message") + " · " + profile.Model + ")");
        var calls = anthropic ? (assistant["content"] as JArray)?.OfType<JObject>().Where(x => (string?)x["type"] == "tool_use").ToArray()
            : (assistant["tool_calls"] as JArray)?.OfType<JObject>().ToArray();
        if (calls != null && calls.Length > 0) {
            if (execute == null && executeAsync == null || calls.Length > 32) throw new InvalidOperationException(UiText.Get("ToolRequestNotAllowed"));
            var dialog = (JArray)body["messages"]!;
            dialog.Add(anthropic ? new JObject { ["role"] = "assistant", ["content"] = assistant["content"] } : assistant);
            var results = new JArray();
            foreach (var call in calls) {
                token.ThrowIfCancellationRequested();
                var fn = anthropic ? call : (JObject)call["function"]!;
                string output;
                try {
                    var args = anthropic ? (JObject)fn["input"]! : JObject.Parse((string)fn["arguments"]!);
                    output = executeAsync != null ? await executeAsync((string)fn["name"]!, args).ConfigureAwait(false) : execute!((string)fn["name"]!, args);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex) { output = UiText.Get("ToolError") + ex.Message; }
                if (anthropic) results.Add(new JObject { ["type"] = "tool_result", ["tool_use_id"] = call["id"], ["content"] = output });
                else dialog.Add(new JObject { ["role"] = "tool", ["tool_call_id"] = call["id"], ["content"] = output });
            }
            if (anthropic) dialog.Add(new JObject { ["role"] = "user", ["content"] = results });
            continue;
        }
        var content = assistant["content"];
        var blocks = (content as JArray)?.OfType<JObject>().ToArray() ?? Array.Empty<JObject>();
        var answer = content?.Type == JTokenType.String ? (string?)content : string.Join("\n", blocks
            .Where(block => (string?)block["type"] == "text" || (string?)block["type"] == "output_text")
            .Select(block => block["text"] as JValue));
        if (!string.IsNullOrWhiteSpace(answer)) {
            if (commitHistory != null) {
                var history = (JArray)body["messages"]!;
                if (!anthropic) history.RemoveAt(0); // The localized system instruction is added on each request.
                history.Add(anthropic ? new JObject { ["role"] = "assistant", ["content"] = content } : assistant);
                if (history.Last is JObject last && last["role"] == null) last["role"] = "assistant";
                commitHistory(history);
            }
            return answer!;
        }
        var reason = (anthropic ? result["stop_reason"] : choice?["finish_reason"]) as JValue;
        var reasonText = reason?.ToString();
        string issue;
        switch (reasonText) {
            case "length": case "max_tokens": issue = "InferenceTokenLimit"; break;
            case "model_context_window_exceeded": issue = "InferenceContextLimit"; break;
            case "content_filter": case "refusal": issue = "InferenceFiltered"; break;
            case "tool_calls": case "tool_use": case "function_call": issue = "InferenceMissingTool"; break;
            default:
                if (!string.IsNullOrWhiteSpace((assistant["refusal"] as JValue)?.ToString())) issue = "InferenceFiltered";
                else if (HasReasoning(assistant, blocks)) issue = "InferenceReasoningOnly";
                else if ((content != null && content.Type != JTokenType.Null && content.Type != JTokenType.String && !(content is JArray))
                    || (content is JArray parts && parts.Count != blocks.Length)
                    || blocks.Any(block => (string?)block["type"] != "text" && (string?)block["type"] != "output_text"))
                    issue = "InferenceUnexpectedFormat";
                else issue = "InferenceEmptyUnknown";
                break;
        }
        var detail = new List<string> { profile.Model };
        if (!string.IsNullOrEmpty(reasonText)) detail.Add((anthropic ? "stop_reason=" : "finish_reason=") + reasonText);
        var usage = result["usage"] as JObject;
        var tokenField = anthropic ? "output_tokens" : "completion_tokens";
        if (usage?[tokenField]?.Type == JTokenType.Integer) detail.Add(tokenField + "=" + usage[tokenField]);
        if (issue == "InferenceTokenLimit") detail.Add("max_tokens=" + profile.OutputTokens);
        throw new InvalidOperationException(UiText.Get(issue) + " (" + string.Join(" · ", detail) + ")");

        }
        throw new InvalidOperationException(UiText.Get("ToolOperationLimitReachedForThisRequest"));
    }
    private async Task<string> GrokReplyAsync(JArray messages, JArray? tools, Func<string, JObject, string>? execute,
        Func<string, JObject, Task<string>>? executeAsync, Action<JArray>? commitHistory, CancellationToken token)
    {
        var input = (JArray)messages.DeepClone();
        var body = new JObject {
            ["model"] = profile.Model, ["instructions"] = UiText.Get("ChatLanguagePreference"),
            ["max_output_tokens"] = profile.OutputTokens, ["store"] = false,
            ["include"] = new JArray("reasoning.encrypted_content"), ["input"] = input
        };
        if (tools != null) {
            var definitions = new JArray();
            foreach (var tool in tools) {
                var function = (JObject)tool["function"]!.DeepClone();
                function["type"] = "function";
                definitions.Add(function);
            }
            body["tools"] = definitions;
        }
        for (var round = 0; round < 20; round++) {
            var reply = await RequestAsync("responses", body, token).ConfigureAwait(false);
            if (reply["output"] is not JArray output) throw new InvalidOperationException(UiText.Get("InferenceUnexpectedFormat"));
            var calls = output.OfType<JObject>().Where(item => (string?)item["type"] == "function_call").ToArray();
            if (calls.Length == 0) {
                var text = string.Join("\n", output.OfType<JObject>().Where(item => (string?)item["type"] == "message")
                    .SelectMany(item => (item["content"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                    .Where(part => (string?)part["type"] == "output_text").Select(part => (string?)part["text"]));
                if (!string.IsNullOrWhiteSpace(text)) {
                    if (commitHistory != null) {
                        foreach (var item in output) input.Add(item.DeepClone());
                        commitHistory(input);
                    }
                    return text;
                }
                var reason = (string?)reply["incomplete_details"]?["reason"];
                throw new InvalidOperationException(UiText.Get(reason == "max_output_tokens" ? "InferenceTokenLimit" : "InferenceEmptyUnknown") +
                    " (" + (reason ?? (string?)reply["status"] ?? profile.Model) + ")");
            }
            if (execute == null && executeAsync == null || calls.Length > 32) throw new InvalidOperationException(UiText.Get("ToolRequestNotAllowed"));
            foreach (var item in output) input.Add(item.DeepClone());
            foreach (var call in calls) {
                token.ThrowIfCancellationRequested();
                string result;
                try {
                    var args = JObject.Parse((string)call["arguments"]!);
                    result = executeAsync != null ? await executeAsync((string)call["name"]!, args).ConfigureAwait(false) : execute!((string)call["name"]!, args);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex) { result = UiText.Get("ToolError") + ex.Message; }
                input.Add(new JObject { ["type"] = "function_call_output", ["call_id"] = call["call_id"], ["output"] = result });
            }
        }
        throw new InvalidOperationException(UiText.Get("ToolOperationLimitReachedForThisRequest"));
    }

    private static bool HasReasoning(JObject message, JObject[] blocks) =>
        !string.IsNullOrWhiteSpace((message["reasoning_content"] as JValue)?.ToString()) ||
        !string.IsNullOrWhiteSpace((message["reasoning"] as JValue)?.ToString()) ||
        blocks.Any(block => (string?)block["type"] == "thinking" || (string?)block["type"] == "redacted_thinking");

}
