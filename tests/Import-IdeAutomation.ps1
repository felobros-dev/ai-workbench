# Use the typed VS automation interface for Windows. PowerShell's late-bound
# COM adapter does not consistently expose its Count/Item members in VS 2026.
if ('WorkbenchIdeSmokeRot' -as [type]) { return }
$repo = Split-Path $PSScriptRoot -Parent
$assets = Get-Content -LiteralPath (Join-Path $repo 'src\AI Workbench\obj\project.assets.json') -Raw | ConvertFrom-Json
$interopKey = @($assets.libraries.PSObject.Properties.Name | Where-Object { $_ -like 'Microsoft.VisualStudio.Interop/*' })[0]
$packageRoot = @($assets.packageFolders.PSObject.Properties.Name)[0]
$interopPath = Join-Path $packageRoot ($interopKey.ToLowerInvariant() + '/lib/net472/Microsoft.VisualStudio.Interop.dll')
[Reflection.Assembly]::LoadFrom($interopPath) | Out-Null
Add-Type -ReferencedAssemblies @($interopPath, 'Accessibility.dll') -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
public static class WorkbenchIdeSmokeRot {
    public static string[] WorkbenchMenuPaths(object automation) {
        var report = new List<string>();
        var bars = (Microsoft.VisualStudio.CommandBars.CommandBars)((EnvDTE.DTE)automation).CommandBars;
        ReadMenu(bars["MenuBar"].Controls, "", 0, report);
        return report.ToArray();
    }
    private static void ReadMenu(Microsoft.VisualStudio.CommandBars.CommandBarControls controls,
        string parent, int depth, List<string> report) {
        if (depth > 6) return;
        for (int i = 1; i <= controls.Count; i++) {
            var control = controls[i];
            var caption = control.Caption.Replace("&", "");
            var path = parent.Length == 0 ? caption : parent + " > " + caption;
            if (caption == "AI Workbench" && control.Visible && control.Enabled) report.Add(path);
            var popup = control as Microsoft.VisualStudio.CommandBars.CommandBarPopup;
            if (popup != null) ReadMenu(popup.Controls, path, depth + 1, report);
        }
    }
    public static bool WorkbenchVisible(object automation) {
        var windows = ((EnvDTE.DTE)automation).Windows;
        for (int i = 1; i <= windows.Count; i++) {
            var window = windows.Item(i);
            if (window.Caption == "AI Workbench" && window.Visible) return true;
        }
        return false;
    }
    public static string[] WindowReport(object automation) {
        var report = new List<string>();
        var windows = ((EnvDTE.DTE)automation).Windows;
        for (int i = 1; i <= windows.Count; i++) {
            try {
                var window = windows.Item(i);
                report.Add(window.Caption + " (visible=" + window.Visible + ")");
            } catch (Exception ex) { report.Add(ex.Message); }
        }
        return report.ToArray();
    }
    [DllImport("ole32.dll")] private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable table);
    [DllImport("ole32.dll")] private static extern int CreateBindCtx(int reserved, out IBindCtx context);
    public static object Find(int processId) {
        IRunningObjectTable table; IBindCtx context;
        Marshal.ThrowExceptionForHR(GetRunningObjectTable(0, out table));
        Marshal.ThrowExceptionForHR(CreateBindCtx(0, out context));
        IEnumMoniker iterator = null;
        try {
            table.EnumRunning(out iterator);
            var monikers = new IMoniker[1];
            while (iterator.Next(1, monikers, IntPtr.Zero) == 0) {
                try {
                    string name;
                    monikers[0].GetDisplayName(context, null, out name);
                    if (name.StartsWith("!VisualStudio.DTE.", StringComparison.Ordinal) &&
                        name.EndsWith(":" + processId, StringComparison.Ordinal)) {
                        object value; table.GetObject(monikers[0], out value); return value;
                    }
                } catch (COMException) { }
                finally { Marshal.ReleaseComObject(monikers[0]); }
            }
            return null;
        } finally {
            if (iterator != null) Marshal.ReleaseComObject(iterator);
            Marshal.ReleaseComObject(context); Marshal.ReleaseComObject(table);
        }
    }
}
'@
