using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using EnvDTE;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using AIWorkbenchForVisualStudio.Core;

namespace AIWorkbenchForVisualStudio;

internal static class IdeContext
{
    private static DTE? Dte { get { ThreadHelper.ThrowIfNotOnUIThread(); return Package.GetGlobalService(typeof(SDTE)) as DTE; } }
    public static string Workspace(string fallback)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var solution = Package.GetGlobalService(typeof(SVsSolution)) as IVsSolution;
        if (solution != null && ErrorHandler.Succeeded(solution.GetSolutionInfo(out var directory, out _, out _)) && !string.IsNullOrEmpty(directory))
            return SessionPolicy.ValidateWorkspace(directory);
        var filename = Dte?.Solution?.FullName;
        return SessionPolicy.ValidateWorkspace(!string.IsNullOrEmpty(filename) ? Path.GetDirectoryName(filename)! : fallback);
    }
    public static string Summary()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var dte = Dte;
        var text = new StringBuilder("Visual Studio solution: " + dte?.Solution?.FullName);
        if (dte?.Solution?.Projects != null)
        {
            var count = 0;
            foreach (Project project in dte.Solution.Projects)
            {
                if (++count > 50) break;
                text.AppendLine().Append("Project: ").Append(project.Name);
            }
        }
        return text.ToString();
    }
    public static string ActiveSelection()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var doc = Dte?.ActiveDocument ?? throw new InvalidOperationException(UiText.Get("OpenAFileInTheEditor"));
        if (doc.Selection is not TextSelection selection || string.IsNullOrEmpty(selection.Text))
            return "File attivo: " + doc.FullName;
        return "Selezione da " + doc.FullName + " (riga " + selection.TopPoint.Line + "):\n" + Limit(selection.Text, 32000);
    }
    public static string DirtyFiles(string root)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var names = new List<string>();
        var dte = Dte;
        if (dte == null) return "";
        foreach (Document document in dte.Documents)
            if (!document.Saved && !string.IsNullOrEmpty(document.FullName) && SessionPolicy.IsInside(root, document.FullName)) names.Add(document.Name);
        return string.Join(", ", names);
    }
    public static string Diagnostics()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var dte = Dte as EnvDTE80.DTE2 ?? throw new InvalidOperationException(UiText.Get("IDEServicesUnavailable"));
        var errors = dte.ToolWindows.ErrorList.ErrorItems;
        var text = new StringBuilder("Diagnostica Visual Studio:\n");
        for (var i = 1; i <= Math.Min(errors.Count, 100); i++)
        {
            var item = errors.Item(i);
            text.Append(item.FileName).Append(':').Append(item.Line).Append(" · ").AppendLine(item.Description);
        }
        return text.ToString();
    }
    public static void OpenFile(string workspace, string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var absolute = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(workspace, path));
        if (!SessionPolicy.IsInside(workspace, absolute) || !File.Exists(absolute)) throw new IOException(UiText.Get("TheFileMustExistInTheCurrentSolution"));
        VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, absolute);
    }
    public static string Limit(string text, int limit) => text.Length <= limit ? text : text.Substring(0, limit) + UiText.Get("ContentTruncated");
}
