using System.Net;
using AIWorkbench.Core;
using Newtonsoft.Json.Linq;

internal static class TimeoutChecks
{
    internal static async Task Run()
    {
        if (new InferenceProfile().ResponseTimeoutMinutes != 5 || JObject.Parse("{}").ToObject<InferenceProfile>()!.ResponseTimeoutMinutes != 5)
            throw new Exception("Existing profiles must keep the five-minute default.");
        foreach (var value in new[] { 0d, 0.5d, 30d, 1440d }) {
            var profile = new InferenceProfile { ResponseTimeoutMinutes = value };
            if (JObject.FromObject(profile).ToObject<InferenceProfile>()!.ResponseTimeoutMinutes != value)
                throw new Exception("Timeout preference did not round-trip.");
        }
        foreach (var value in new[] { -1d, 1441d, double.NaN, double.PositiveInfinity }) {
            try {
                _ = new InferenceClient(AiService.Compatible, new InferenceProfile { Endpoint = "http://localhost:1234/v1", ResponseTimeoutMinutes = value });
                throw new Exception("Invalid timeout accepted.");
            } catch (ArgumentException) { }
        }
        using var http = new HttpClient(new DelayedResponse()) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        InferenceClient Client(double timeout) => new InferenceClient(AiService.Compatible,
            new InferenceProfile { Endpoint = "http://localhost:1234/v1", Model = "local-test", ResponseTimeoutMinutes = timeout }, http);
        var brief = Client(0.002).ReplyAsync(new JArray(), default);
        var longer = Client(1).ReplyAsync(new JArray(), default);
        var unlimited = Client(0).ReplyAsync(new JArray(), default);
        try { await brief; throw new Exception("Configured response timeout was not enforced."); }
        catch (HttpRequestException ex) {
            if (!ex.Message.Contains(AIWorkbench.UiText.Get("InferenceTimedOut")) || !ex.Message.Contains(" min)") || ex.InnerException is not OperationCanceledException)
                throw new Exception("Timeout lost its localized diagnostic or cancellation cause.", ex);
        }
        if (await longer != "done" || await unlimited != "done") throw new Exception("A short profile timeout leaked into another profile.");
        using var cancellation = new CancellationTokenSource(50);
        try {
            await Client(0).ReplyAsync(new JArray(), cancellation.Token);
            throw new Exception("Unlimited requests ignored manual cancellation.");
        } catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    private sealed class DelayedResponse : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            await Task.Delay(500, token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"done\"}}]}") };
        }
    }
}
