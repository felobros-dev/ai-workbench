using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Microsoft.VisualStudio.Shell;

namespace AIWorkbenchForVisualStudio;

public partial class WorkbenchToolWindowControl
{
    private async Task<bool> HandleSlashAsync(string prompt)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        switch (prompt)
        {
            case "/new":
            case "/clear":
                RequireIdle(); ResetChat(); StatusLabel.Text = UiText.Get("NewChatLabel"); return true;
            case "/compact":
                RequireIdle();
                if (tracker.ThreadId != null) await Rpc.RequestAsync("thread/compact/start", new JObject { ["threadId"] = tracker.ThreadId });
                return true;
            case "/plan":
                RequireIdle(); ModeBox.SelectedIndex = 1; StatusLabel.Text = UiText.Get("PlanMode"); return true;
            case "/agent":
                RequireIdle(); ModeBox.SelectedIndex = 0; StatusLabel.Text = UiText.Get("AgentMode"); return true;
            case "/auto":
                RequireIdle(); ModeBox.SelectedIndex = 2; StatusLabel.Text = UiText.Get("AutoModeInteractiveQuestionsWhenNeeded"); return true;
            case "/status":
                AddEntry(UiText.Get("Status"), UiText.Get("Workspace") + workspace + UiText.Get("Session") + tracker.ThreadId + UiText.Get("ModelLabel") + Model + UiText.Get("Permissions") + Permissions + "\n" + TokenLabel.Text);
                return true;
            case "/resume":
                RequireIdle(); cursor = null; history.Clear(); await LoadHistoryAsync(); Tabs.SelectedIndex = 2; return true;
        }
        if (prompt.StartsWith("/resume ", StringComparison.Ordinal))
        {
            RequireIdle(); await ResumeAsync(prompt.Substring(8).Trim()); return true;
        }
        return false;
    }
}
