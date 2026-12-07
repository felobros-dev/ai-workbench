using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;

namespace AIWorkbenchForVisualStudio;

[Guid("e7b4960e-31de-4d0b-a531-6c4ee1c7f0d1")]
public sealed class WorkbenchToolWindow : ToolWindowPane
{
    public WorkbenchToolWindow() : base(null)
    {
        Caption = "AI Workbench";
        Content = new WorkbenchToolWindowControl();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Content is WorkbenchToolWindowControl control) control.Dispose();
        base.Dispose(disposing);
    }
}
