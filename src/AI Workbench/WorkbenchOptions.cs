using System.ComponentModel;
using Microsoft.VisualStudio.Shell;

namespace AIWorkbenchForVisualStudio;

public sealed class WorkbenchOptions : DialogPage
{
    [Category("AI Workbench"), LocalName("InterfaceLanguage"), LocalDescription("PanelLanguageAfterRestartingVisualStudio"), TypeConverter(typeof(LanguageChoices))]
    public string InterfaceLanguage { get; set; } = "auto";

    [Category("Codex"), LocalName("CodexExePath"), LocalDescription("LeaveEmptyToSearchPATHAndTheOfficial")]
    public string ExecutablePath { get; set; } = "";
    [Category("Workspace"), LocalName("FallbackDirectory"), LocalDescription("UsedWhenNoSolutionOrFolderIsOpen")]
    public string WorkspacePath { get; set; } = "";
    [Browsable(false)]
    public string ChatPreferences { get; set; } = "";
}
