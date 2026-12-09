using AIWorkbench;
using AIWorkbench.Core;
using Newtonsoft.Json.Linq;

internal static class ContextChecks
{
    internal static Task Run()
    {
        void Check(bool value, string message) { if (!value) throw new Exception(message); }
        JObject Text(string value) => new() { ["type"] = "text", ["text"] = value };
        var summary = "Visual Studio solution: Example.slnx\r\nProject: Example";
        var attachments = new JArray(Text("Keep this attached note."), new JObject { ["type"] = "localImage", ["path"] = "image.png" });
        var originalAttachments = attachments.DeepClone();
        var question = "Chi sei?";
        var input = UserMessageContext.Input(question, summary, attachments);
        Check((string?)input[0]?["text"] == question && ((string)input.Last!["text"]!).Contains("Project: Example"), "IDE context must remain in the model input, separate from the exact prompt.");
        Check(JToken.DeepEquals(attachments, originalAttachments), "Building input mutated the attachments.");
        Check(UserMessageContext.Display(input) == question + "\nKeep this attached note.\n" + UiText.Get("AttachmentPlaceholder"), "User text or attachments were lost when hiding context.");
        var legacy = Text(question + "\n\n[IDE context]\n" + summary.Replace("\r\n", "\n"));
        Check(UserMessageContext.Display(new JArray(legacy, Text("Attached details"))) == question + "\nAttached details", "Old history context suffix was not hidden, or its attachment was removed.");
        Check(UserMessageContext.Preview(question + "\n\n[IDE context]\nVisual Studio solution: Example.slnx\nProj") == question,
            "Truncated server previews must not expose automatic IDE context.");
        foreach (var literal in new[] {
            "Explain [IDE context] to me.",
            "Example:\n```\n[IDE context]\nVisual Studio solution: Example.slnx\nProject: Example\n```",
            "[AI Workbench IDE context]\nVisual Studio solution: Example.slnx\nProject: Example\n[/AI Workbench IDE context]",
            "[AI Workbench IDE context]\n[/AI Workbench IDE context]"
        }) {
            Check(UserMessageContext.Display(UserMessageContext.Input(literal, summary, new JArray())) == literal, "Literal context text in the user's prompt was hidden.");
        }
        var merged = question + "\n" + input.Last!["text"];
        Check(UserMessageContext.Display(new JArray(Text(merged))) == question, "Flattened provider context suffix was not hidden.");
        Check(UserMessageContext.Display(new JArray()) == "", "Empty user message failed.");
        return Task.CompletedTask;
    }
}
