using System;
using System.Collections.Generic;
using System.Linq;

namespace AIWorkbench.Core;

public enum AiService {
    Codex, OpenAiApi, ClaudeWeb, AnthropicApi, Compatible, DeepSeek, GrokApi, GrokBuild,
    KimiApi, KimiCode, Gemini, Antigravity, Mistral, Qwen, QwenToken, QwenCoding, Azure, AzureEntra
}

internal sealed class Provider
{
    internal string Name { get; }
    internal string Variable { get; }
    internal string[] Endpoints { get; }
    internal string Endpoint => Endpoints.FirstOrDefault() ?? "";
    internal string ConsoleUrl { get; }
    internal Provider(string name, string variable = "", string console = "", params string[] endpoints)
    {
        Name = name;
        Variable = variable;
        ConsoleUrl = console;
        Endpoints = endpoints;
    }
}

internal static class Providers
{
    private static readonly Dictionary<AiService, Provider> definitions = new() {
        [AiService.Codex] = new("ChatGPT (OpenAI) · Codex"),
        [AiService.ClaudeWeb] = new("Claude (Anthropic) · Claude Code"),
        [AiService.OpenAiApi] = new("ChatGPT (OpenAI) · API", "OPENAI_API_KEY", "https://platform.openai.com/usage", "https://api.openai.com/v1"),
        [AiService.AnthropicApi] = new("Claude (Anthropic) · API", "ANTHROPIC_API_KEY", "https://platform.claude.com/", "https://api.anthropic.com/v1"),
        [AiService.Compatible] = new("", "", "", "http://localhost:1234/v1"),
        [AiService.DeepSeek] = new("DeepSeek · API", "DEEPSEEK_API_KEY", "https://platform.deepseek.com/", "https://api.deepseek.com"),
        [AiService.GrokApi] = new("xAI · Grok API", "XAI_API_KEY", "https://console.x.ai/", "https://api.x.ai/v1"),
        [AiService.GrokBuild] = new("xAI · Grok Build", "", "https://docs.grok.com/build/overview"),
        [AiService.KimiApi] = new("Kimi · Moonshot API", "MOONSHOT_API_KEY", "https://platform.moonshot.ai/", "https://api.moonshot.ai/v1", "https://api.moonshot.cn/v1"),
        [AiService.KimiCode] = new("Kimi · Kimi Code", "KIMI_CODE_API_KEY", "https://www.kimi.com/code/console", "https://api.kimi.ai/coding/v1", "https://api.kimi.com/coding/v1"),
        [AiService.Gemini] = new("Google · Gemini API", "GEMINI_API_KEY", "https://aistudio.google.com/", "https://generativelanguage.googleapis.com/v1beta/openai"),
        [AiService.Antigravity] = new("Google · Antigravity", "", "https://antigravity.google/docs/cli/"),
        [AiService.Mistral] = new("Mistral AI · API", "MISTRAL_API_KEY", "https://console.mistral.ai/", "https://api.mistral.ai/v1"),
        [AiService.Qwen] = new("Alibaba · Qwen API", "DASHSCOPE_API_KEY", "https://modelstudio.console.alibabacloud.com/",
            "https://dashscope-intl.aliyuncs.com/compatible-mode/v1", "https://dashscope-us.aliyuncs.com/compatible-mode/v1",
            "https://dashscope.aliyuncs.com/compatible-mode/v1", "https://cn-hongkong.dashscope.aliyuncs.com/compatible-mode/v1"),
        [AiService.QwenToken] = new("Alibaba · Qwen Token Plan", "QWEN_TOKEN_PLAN_API_KEY", "https://modelstudio.console.alibabacloud.com/",
            "https://token-plan.ap-southeast-1.maas.aliyuncs.com/compatible-mode/v1", "https://token-plan.cn-beijing.maas.aliyuncs.com/compatible-mode/v1"),
        [AiService.QwenCoding] = new("Alibaba · Qwen Coding Plan", "QWEN_CODING_PLAN_API_KEY", "https://modelstudio.console.alibabacloud.com/",
            "https://coding-intl.dashscope.aliyuncs.com/v1", "https://coding.dashscope.aliyuncs.com/v1"),
        [AiService.AzureEntra] = new("Microsoft · Azure OpenAI (Entra ID)", "AZURE_CLIENT_SECRET", "https://ai.azure.com/"),
        [AiService.Azure] = new("Microsoft · Azure OpenAI (API key)", "AZURE_OPENAI_API_KEY", "https://ai.azure.com/")
    };

    internal static readonly AiService[][] Families = {
        new[] { AiService.Codex, AiService.OpenAiApi }, new[] { AiService.ClaudeWeb, AiService.AnthropicApi },
        new[] { AiService.Compatible }, new[] { AiService.DeepSeek }, new[] { AiService.GrokApi, AiService.GrokBuild },
        new[] { AiService.KimiApi, AiService.KimiCode }, new[] { AiService.Gemini, AiService.Antigravity },
        new[] { AiService.Mistral }, new[] { AiService.Qwen, AiService.QwenToken, AiService.QwenCoding },
        new[] { AiService.Azure, AiService.AzureEntra }
    };
    internal static Provider Get(AiService service) => definitions[service];
    internal static bool HasBalanceApi(AiService service) => service == AiService.DeepSeek || service == AiService.KimiApi;
    internal static string UsageUrl(AiService service, string endpoint) => service switch {
        AiService.Codex => "",
        AiService.ClaudeWeb => "https://claude.ai/settings/usage",
        AiService.AnthropicApi => "https://platform.claude.com/spending/api-usage",
        AiService.KimiApi => endpoint.TrimEnd('/').Equals("https://api.moonshot.cn/v1", StringComparison.OrdinalIgnoreCase)
            ? "https://platform.kimi.com/console/fee-detail" : "https://platform.kimi.ai/console/fee-detail",
        AiService.Gemini => "https://aistudio.google.com/usage",
        AiService.GrokBuild => "https://grok.com/dashboard/usage",
        AiService.Antigravity => "https://antigravity.google/docs/cli/commands/usage/",
        AiService.Azure or AiService.AzureEntra => "https://portal.azure.com/",
        _ => Get(service).ConsoleUrl
    };
    internal static bool OfficialCli(AiService service) => service == AiService.GrokBuild || service == AiService.Antigravity;
    internal static bool Terminal(AiService service) => OfficialCli(service) || service == AiService.ClaudeWeb;
    internal static bool IsAzure(AiService service) => service == AiService.Azure || service == AiService.AzureEntra;
    internal static bool CustomAddress(AiService service) => IsAzure(service) || service == AiService.Compatible ||
        service == AiService.Qwen || service == AiService.QwenToken;
    internal static bool ManualModel(AiService service) => service == AiService.Compatible || IsAzure(service) ||
        service == AiService.KimiCode || IsQwen(service) || OfficialCli(service);
    internal static bool IsQwen(AiService service) => service == AiService.Qwen || service == AiService.QwenToken || service == AiService.QwenCoding;
    internal static bool AcceptsModel(AiService service, string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        string model = id.ToLowerInvariant();
        if (IsQwen(service)) return model.StartsWith("qwen", StringComparison.Ordinal) && IsChatModel(model);
        if (service == AiService.Gemini || service == AiService.Antigravity)
            return model.StartsWith("gemini-", StringComparison.Ordinal) && IsChatModel(model) && !model.Contains("orchestrator");
        if (service == AiService.GrokApi || service == AiService.GrokBuild)
            return model.StartsWith("grok-", StringComparison.Ordinal) && IsChatModel(model);
        return true;
    }

    private static bool IsChatModel(string model) =>
        !new[] { "embedding", "rerank", "tts", "live", "realtime", "imagine", "image-gen", "-image", "-asr", "-transcribe" }.Any(model.Contains);

    internal static string EndpointFor(AiService service, string endpoint)
    {
        var provider = Get(service);
        if (Terminal(service) || service == AiService.Codex) throw new ArgumentException(nameof(service));
        if (service == AiService.Compatible) return endpoint;
        var url = endpoint.Trim().TrimEnd('/');
        if (provider.Endpoints.Contains(url, StringComparer.OrdinalIgnoreCase)) return url;
        if (!CustomAddress(service) && provider.Endpoints.Length == 1) return provider.Endpoint;
        if (Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme == "https" &&
            address.IsDefaultPort && address.UserInfo.Length == 0 && address.Query.Length == 0 && address.Fragment.Length == 0) {
            var path = address.AbsolutePath.TrimEnd('/');
            if (IsAzure(service) && new[] { ".openai.azure.com", ".services.ai.azure.com", ".cognitiveservices.azure.com",
                ".openai.azure.us", ".openai.azure.cn" }.Any(suffix => address.Host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) &&
                (path.Length == 0 || path == "/openai/v1")) return address.GetLeftPart(UriPartial.Authority) + "/openai/v1";
            if ((service == AiService.Qwen || service == AiService.QwenToken) && path == "/compatible-mode/v1" &&
                address.Host.EndsWith(".maas.aliyuncs.com", StringComparison.OrdinalIgnoreCase) &&
                address.Host.StartsWith("token-plan", StringComparison.OrdinalIgnoreCase) == (service == AiService.QwenToken)) return url;
        }
        throw new ArgumentException(UiText.Get(IsAzure(service) ? "AzureEndpointHint" : "ProviderEndpointHint"));
    }
}
