using System.Net;
using AIWorkbench.Core;
using Newtonsoft.Json.Linq;

internal static class FileAgentChecks
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    internal static async Task Operations()
    {
        var root = Directory.CreateTempSubdirectory("AIWorkbench-files-");
        try {
            var files = new WorkspaceFiles(root.FullName);
            var creation = files.Create("nested/folder/test.html", "old");
            Check(!File.Exists(Path.Combine(root.FullName, creation.Path)), "Creation ran before approval.");
            files.Apply(creation);
            Check(files.Read(creation.Path) == "old", "Nested creation failed.");
            files.Apply(files.Propose(creation.Path, "old", "new"));
            Check(files.Read(creation.Path) == "new", "Created file could not be edited.");
            var deletion = files.Delete(creation.Path);
            File.WriteAllText(Path.Combine(root.FullName, creation.Path), "changed elsewhere");
            try { files.Apply(deletion); throw new Exception("Stale deletion removed a changed file."); } catch (IOException) { }
            files.Apply(files.Delete(creation.Path));
            Check(!File.Exists(Path.Combine(root.FullName, creation.Path)), "Deletion failed.");
            files.Apply(files.Create(".editorconfig", ""));
            files.Read(".editorconfig");
            files.Apply(files.Propose(".editorconfig", "", "root = true"));
            Check(files.Read(".editorconfig") == "root = true", "Empty files or project dotfiles cannot be edited.");
            var collision = files.Create("collision.txt", "proposed");
            File.WriteAllText(Path.Combine(root.FullName, "collision.txt"), "user content");
            try { files.Apply(collision); throw new Exception("Create overwrote an existing file."); } catch (IOException) { }
            Check(File.ReadAllText(Path.Combine(root.FullName, "collision.txt")) == "user content", "User content was replaced.");
            foreach (var path in new[] { "../outside.txt", "nested/../../outside.txt", ".git/config", "C:/outside.txt", "test.txt:stream", "NUL.txt", "folder./test.txt" }) {
                try { files.Create(path, "bad"); throw new Exception("Unsafe path accepted: " + path); } catch (IOException) { }
            }
            try { files.Delete("nested"); throw new Exception("Directory deletion accepted."); } catch (IOException) { }
            var staleEdit = files.Propose(".editorconfig", "root = true", "root = false");
            File.WriteAllText(Path.Combine(root.FullName, ".editorconfig"), "user update");
            try { files.Apply(staleEdit); throw new Exception("Stale edit overwrote a changed file."); } catch (IOException) { }
            Check(File.ReadAllText(Path.Combine(root.FullName, ".editorconfig")) == "user update", "Changed editor content was lost.");
            foreach (var content in new[] { "nul\0text", new string('x', 128001) }) {
                try { files.Create("invalid.txt", content); throw new Exception("Invalid file content accepted."); } catch (IOException) { }
            }
            File.WriteAllBytes(Path.Combine(root.FullName, "image.bin"), new byte[] { 0, 1, 255 });
            files.Apply(files.Delete("image.bin"));
            Check(!File.Exists(Path.Combine(root.FullName, "image.bin")), "Binary deletion failed.");
            using var cancel = new CancellationTokenSource();
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var prompts = 0;
            WorkspaceFileAgent Agent(FileIntervention mode, int access = 2) => new(files, access, mode,
                (_, token) => { prompts++; return gate.Task.WaitAsync(token); }, _ => Task.CompletedTask);
            var pending = Agent(FileIntervention.AskForApproval).ExecuteAsync("create_file", new JObject { ["path"] = "pending.txt", ["content"] = "approved" }, cancel.Token);
            Check(!pending.IsCompleted && !File.Exists(Path.Combine(root.FullName, "pending.txt")), "Ask wrote before approval.");
            gate.SetResult(true); await pending;
            gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var auto = Agent(FileIntervention.ApproveForMe);
            await auto.ExecuteAsync("create_file", new JObject { ["path"] = "auto.txt", ["content"] = "old" }, default);
            await auto.ExecuteAsync("propose_edit", new JObject { ["path"] = "auto.txt", ["before"] = "old", ["after"] = "new" }, default);
            Check(prompts == 1, "Approve for me asked for a normal creation/edit.");
            var delete = auto.ExecuteAsync("delete_file", new JObject { ["path"] = "auto.txt" }, default);
            Check(!delete.IsCompleted && File.Exists(Path.Combine(root.FullName, "auto.txt")), "Approve for me deleted without asking.");
            gate.SetResult(false); await delete;
            Check(File.Exists(Path.Combine(root.FullName, "auto.txt")), "Declined deletion was applied.");
            var full = Agent(FileIntervention.FullAccess);
            await full.ExecuteAsync("delete_file", new JObject { ["path"] = "auto.txt" }, default);
            Check(prompts == 2 && !File.Exists(Path.Combine(root.FullName, "auto.txt")), "Full access did not apply deletion automatically.");
            try { await Agent(FileIntervention.FullAccess, 1).ExecuteAsync("create_file", new JObject { ["path"] = "readonly.txt" }, default); throw new Exception("Read-only access wrote a file."); }
            catch (IOException) { }
            gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var canceled = Agent(FileIntervention.AskForApproval).ExecuteAsync("delete_file", new JObject { ["path"] = "pending.txt" }, cancel.Token);
            cancel.Cancel();
            try { await canceled; throw new Exception("Pending approval ignored Stop."); } catch (OperationCanceledException) { }
            Check(File.Exists(Path.Combine(root.FullName, "pending.txt")), "Canceled approval changed the file.");
            var blocked = new WorkspaceFileAgent(files, 2, FileIntervention.FullAccess,
                (_, _) => throw new Exception("Unexpected approval"), _ => throw new IOException("Workspace changed or unsaved editor"));
            try { await blocked.ExecuteAsync("create_file", new JObject { ["path"] = "blocked.txt", ["content"] = "bad" }, default); throw new Exception("Validation did not block a write."); }
            catch (IOException) { }
            Check(!File.Exists(Path.Combine(root.FullName, "blocked.txt")), "Validation failure still wrote a file.");
        } finally { root.Delete(true); }
    }

    internal static async Task Protocols()
    {
        foreach (var service in new[] { AiService.Compatible, AiService.AnthropicApi, AiService.GrokApi }) {
            var root = Directory.CreateTempSubdirectory("AIWorkbench-file-protocol-");
            try {
                var files = new WorkspaceFiles(root.FullName);
                var agent = new WorkspaceFileAgent(files, 2, FileIntervention.FullAccess, (_, _) => throw new Exception("Unexpected approval"), _ => Task.CompletedTask);
                var profile = InferenceProfile.Default(service); profile.Model = service == AiService.GrokApi ? "grok-test" : "test"; profile.FileAccess = 2;
                var round = 0;
                using var http = new HttpClient(new FileServer(async request => {
                    var body = JObject.Parse(await request.Content!.ReadAsStringAsync());
                    Check(body["tools"]?.Count() == 5, "Missing creation or deletion tool.");
                    if (round > 0 && round < 3) Check(files.Read("test.txt") == (round == 1 ? "old" : "new"), "Tool result sent before applying the file operation.");
                    if (round == 3) Check(!File.Exists(Path.Combine(root.FullName, "test.txt")), "Delete was not applied.");
                    var name = new[] { "create_file", "propose_edit", "delete_file", "done" }[round++];
                    if (name == "done") return service == AiService.AnthropicApi ? "{'content':[{'type':'text','text':'done'}]}" :
                        service == AiService.GrokApi ? "{'output':[{'type':'message','content':[{'type':'output_text','text':'done'}]}]}" : "{'choices':[{'message':{'content':'done'}}]}";
                    var args = new JObject { ["path"] = "test.txt", ["content"] = "old", ["before"] = "old", ["after"] = "new" };
                    return service == AiService.AnthropicApi ? new JObject { ["content"] = new JArray(new JObject { ["type"] = "tool_use", ["id"] = name, ["name"] = name, ["input"] = args }) }.ToString() :
                        service == AiService.GrokApi ? new JObject { ["output"] = new JArray(new JObject { ["type"] = "function_call", ["call_id"] = name, ["name"] = name, ["arguments"] = args.ToString() }) }.ToString() :
                        new JObject { ["choices"] = new JArray(new JObject { ["message"] = new JObject { ["role"] = "assistant", ["tool_calls"] = new JArray(new JObject { ["id"] = name, ["type"] = "function", ["function"] = new JObject { ["name"] = name, ["arguments"] = args.ToString() } }) } }) }.ToString();
                }));
                var result = await new InferenceClient(service, profile, http, "test-file-key").ReplyAsync(new JArray(), default,
                    executeAsync: (name, args) => agent.ExecuteAsync(name, args, default));
                Check(result == "done" && round == 4, "File tool loop failed for " + service);
            } finally { root.Delete(true); }
        }
    }

    private sealed class FileServer(Func<HttpRequestMessage, Task<string>> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token) =>
            new(HttpStatusCode.OK) { Content = new StringContent(await respond(req)) };
    }
}
