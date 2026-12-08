using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;

namespace AIWorkbench.Ui;

internal sealed class RequestCard : Border
{
    private readonly TaskCompletionSource<JToken> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<JToken> Answer => completion.Task;
    public string RequestId { get; }
    public string? ThreadId { get; }
    public string? TurnId { get; }
    public event Action<RequestCard>? Resolved;
    private readonly JObject p;
    private readonly string method;
    private readonly StackPanel body = new();

    public RequestCard(JObject request, JObject? item)
    {
        RequestId = request["id"]!.ToString();
        p = (JObject?)request["params"] ?? new JObject(); method = (string?)request["method"] ?? "";
        ThreadId = (string?)p["threadId"]; TurnId = (string?)p["turnId"];
        BorderBrush = Brushes.DarkGoldenrod; BorderThickness = new Thickness(1); Padding = new Thickness(8); Margin = new Thickness(0,6,0,6); Child = body;
        body.Children.Add(new TextBlock { Text = UiText.Get(method == "workbench/file/requestApproval" ? "FileChangeApproval" : "CodexNeedsYourInput"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (method == "item/tool/requestUserInput") BuildQuestions();
        else if (method == "mcpServer/elicitation/request") BuildMcp();
        else if (method == "workbench/file/requestApproval" || method == "item/commandExecution/requestApproval" || method == "item/fileChange/requestApproval" || method == "item/permissions/requestApproval")
        {
            var description = (string?)p["reason"] ?? "";
            if (p["command"] != null) description += UiText.Get("Command") + p["command"];
            if (p["cwd"] != null) description += UiText.Get("Directory") + p["cwd"];
            if (p["networkApprovalContext"] is JObject network) description += UiText.Get("NetworkAccess") + network["protocol"] + "://" + network["host"];
            if (p["grantRoot"] != null) description += UiText.Get("DirectoryPermission") + p["grantRoot"];
            if (p["permissions"] != null) description += UiText.Get("PermissionsRequestedForThisTurn") + p["permissions"];
            if (p["additionalPermissions"] != null) description += UiText.Get("AdditionalPermissions") + p["additionalPermissions"];
            if (item?["changes"] is JArray changes) description += "\n" + string.Join("\n", changes.Select(x => x["path"] + "\n" + x["diff"]));
            body.Children.Add(new TextBox { Text = description.Trim(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var row = new WrapPanel(); body.Children.Add(row);
            if (p["availableDecisions"] is not JArray decisions || decisions.Any(x => x.Type == JTokenType.String && (string?)x == "accept"))
                AddButton(row, UiText.Get("AllowOnce"), () => Finish(method == "item/permissions/requestApproval"
                ? new JObject { ["permissions"] = p["permissions"]!.DeepClone(), ["scope"] = "turn" }
                : new JObject { ["decision"] = "accept" }));
            AddButton(row, UiText.Get("Decline"), Cancel);
        }
        else throw new NotSupportedException(method);
    }
    private void BuildQuestions()
    {
        var fields = new Dictionary<string, Func<string>>();
        Button? submit = null;
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SandyBrown };
        bool IsComplete() => fields.Count > 0 && fields.Values.All(read => !string.IsNullOrWhiteSpace(read()));
        void Validate()
        {
            if (submit != null) submit.IsEnabled = IsComplete();
            error.Text = "";
        }
        foreach (var question in (JArray?)p["questions"] ?? new JArray())
        {
            var header = (string?)question["header"];
            body.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(header) ? (string?)question["question"] : header, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,2) });
            if (!string.IsNullOrWhiteSpace(header))
                body.Children.Add(new TextBlock { Text = (string?)question["question"], TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0,0,0,4) });
            if ((bool?)question["isSecret"] == true)
            {
                var secret = new PasswordBox(); body.Children.Add(secret); fields[question["id"]!.ToString()] = () => secret.Password;
                secret.PasswordChanged += (_, _) => Validate();
            }
            else if (question["options"] is JArray options && options.Count > 0)
            {
                var group = Guid.NewGuid().ToString("N");
                var choices = new List<RadioButton>();
                foreach (var option in options)
                {
                    var label = (string?)option["label"] ?? "";
                    var choice = new RadioButton { GroupName = group, Tag = label, ToolTip = (string?)option["description"] };
                    System.Windows.Automation.AutomationProperties.SetName(choice, label);
                    var choiceContent = new StackPanel();
                    choiceContent.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                    if (!string.IsNullOrWhiteSpace((string?)option["description"]))
                        choiceContent.Children.Add(new TextBlock { Text = (string?)option["description"], Opacity = 0.8, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,1,0,0) });
                    choice.Content = choiceContent;
                    choice.Checked += (_, _) => Validate();
                    choice.Unchecked += (_, _) => Validate();
                    choices.Add(choice); body.Children.Add(choice);
                }
                string Selected() => choices.FirstOrDefault(x => x.IsChecked == true)?.Tag as string ?? "";
                fields[question["id"]!.ToString()] = Selected;
                if ((bool?)question["isOther"] == true)
                {
                    var otherChoice = new RadioButton { GroupName = group, Content = UiText.Get("OtherAnswer") };
                    var other = new TextBox { Margin = new Thickness(0,4,0,0), ToolTip = UiText.Get("OtherAnswer") };
                    System.Windows.Automation.AutomationProperties.SetName(other, UiText.Get("OtherAnswer"));
                    body.Children.Add(otherChoice); body.Children.Add(other);
                    fields[question["id"]!.ToString()] = () => otherChoice.IsChecked == true ? other.Text : Selected();
                    otherChoice.Checked += (_, _) => Validate();
                    otherChoice.Unchecked += (_, _) => Validate();
                    other.GotKeyboardFocus += (_, _) => otherChoice.IsChecked = true;
                    other.TextChanged += (_, _) => { otherChoice.IsChecked = true; Validate(); };
                }
            }
            else
            {
                var input = new TextBox { TextWrapping = TextWrapping.Wrap };
                body.Children.Add(input); fields[question["id"]!.ToString()] = () => input.Text;
                input.TextChanged += (_, _) => Validate();
            }
        }
        body.Children.Add(error);
        var row = new WrapPanel(); body.Children.Add(row);
        submit = AddButton(row, UiText.Get("SubmitAnswers"), () => {
            if (!IsComplete()) { error.Text = UiText.Get("AnswerEveryQuestionOrSelectSkip"); return; }
            var answers = new JObject();
            foreach (var field in fields) answers[field.Key] = new JObject { ["answers"] = new JArray(field.Value()) };
            Finish(new JObject { ["answers"] = answers });
        });
        Validate();
        AddButton(row, UiText.Get("Skip"), Cancel);
    }
    private void BuildMcp()
    {
        body.Children.Add(new TextBlock { Text = p["serverName"] + ": " + p["message"], TextWrapping = TextWrapping.Wrap });
        var input = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 50, Text = "{}" };
        if ((string?)p["mode"] == "url")
            body.Children.Add(new TextBox { Text = (string?)p["url"], IsReadOnly = true, TextWrapping = TextWrapping.Wrap });
        else
        {
            body.Children.Add(new TextBox { Text = p["requestedSchema"]?.ToString(), IsReadOnly = true, MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            body.Children.Add(input);
        }
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap }; body.Children.Add(error);
        var row = new WrapPanel(); body.Children.Add(row);
        AddButton(row, UiText.Get("Confirm"), () => {
            try { Finish(new JObject { ["action"] = "accept", ["content"] = (string?)p["mode"] == "url" ? null : JObject.Parse(input.Text) }); }
            catch (Exception) { error.Text = UiText.Get("EnterAValidJSONObjectThatMatchesThe"); }
        });
        AddButton(row, UiText.Get("Decline"), Cancel);
    }
    private static Button AddButton(Panel panel, string title, Action action)
    {
        var button = new Button { Content = title, Margin = new Thickness(0,5,4,0) };
        button.Click += (_, _) => action(); panel.Children.Add(button);
        return button;
    }
    public void Cancel()
    {
        Finish(method == "item/tool/requestUserInput" ? new JObject { ["answers"] = new JObject() }
            : method == "item/permissions/requestApproval" ? new JObject { ["permissions"] = new JObject(), ["scope"] = "turn" }
            : method == "mcpServer/elicitation/request" ? new JObject { ["action"] = "cancel" }
            : new JObject { ["decision"] = "cancel" });
    }
    public void ApproveFileChange()
    {
        if (method != "workbench/file/requestApproval") throw new InvalidOperationException();
        Finish(new JObject { ["decision"] = "accept" });
    }
    private void Finish(JToken result) { if (completion.TrySetResult(result)) { IsEnabled = false; Resolved?.Invoke(this); } }
}
