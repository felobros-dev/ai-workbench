using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace AIWorkbenchForVisualStudio.Core;

public static class AutoInteraction
{
    public const string Feature = "default_mode_request_user_input";
    // Auto is a client policy on top of default mode, not a new app-server mode.
    public const string Instructions = @"You are in Auto mode in a Visual Studio client.
Infer the requested scope from the user's prompt. For questions, explanations, reviews or requests for a plan, inspect and answer without implementing changes. Implement only when the user requests changes. Do not broaden the task or permissions.
When a meaningful unresolved decision belongs to the user, use request_user_input with concise selectable options and wait for their answer before doing work that depends on that decision. The same applies when the user explicitly requests clickable options, including a demonstration. Do not merely print a numbered or bulleted list and claim it is clickable.
If the request is clear, proceed without unnecessary questions. Asking to be informed of choices is a request to identify actual decisions, not to invent them. Follow the user's answer only within the authorized scope; a demonstration does not authorize project changes.
Use the structured question tool only when available. If unavailable, explain the limitation without pretending that text is interactive. Never use it as a substitute for security approvals; those remain separate. Respect the selected sandbox and approval policy.";

    public static async Task EnsureSupportedAsync(RpcConnection rpc, string? threadId = null)
    {
        try
        {
            string? cursor = null;
            var seen = new HashSet<string>();
            do
            {
                var result = await rpc.RequestAsync("experimentalFeature/list", new JObject {
                    ["cursor"] = cursor, ["limit"] = 100, ["threadId"] = threadId
                }, timeoutMs: 10000);
                var feature = ((JArray?)result["data"] ?? new JArray())
                    .FirstOrDefault(x => (string?)x["name"] == Feature);
                if (feature != null)
                {
                    if ((bool?)feature["enabled"] == true && (string?)feature["stage"] != "removed") return;
                    break;
                }
                var next = (string?)result["nextCursor"];
                if (next != null && !seen.Add(next)) break;
                cursor = next;
            } while (!string.IsNullOrEmpty(cursor));
        }
        catch (RpcException ex) { throw new InvalidOperationException(Unavailable, ex); }
        throw new InvalidOperationException(Unavailable);
    }

    private static string Unavailable => UiText.Get("AutoRequiresACLISupportingInteractiveQuestionsIn");
}
