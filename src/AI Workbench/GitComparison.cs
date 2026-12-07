using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using AIWorkbenchForVisualStudio.Core;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace AIWorkbenchForVisualStudio;

internal static class GitComparison
{
    public static async Task OpenAsync(string workspace, string path)
    {
        var absolute = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(workspace, path));
        if (!SessionPolicy.IsInside(workspace, absolute) || !File.Exists(absolute)) throw new IOException(UiText.Get("SelectAnExistingWorkspaceFile"));
        var root = (await GitAsync(workspace, "rev-parse --show-toplevel")).Trim();
        var relative = absolute.Substring(Path.GetFullPath(root).TrimEnd('\\','/').Length + 1).Replace('\\','/');
        if (relative.Contains("\"") || relative.Contains("\n")) throw new IOException(UiText.Get("PathUnsupportedForGitComparison"));
        var original = await GitAsync(workspace, "show \"HEAD:" + relative + "\"");
        var temporary = Path.Combine(Path.GetTempPath(), "CodexVS-" + Guid.NewGuid().ToString("N") + Path.GetExtension(path));
        File.WriteAllText(temporary, original, new UTF8Encoding(false));
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var service = Package.GetGlobalService(typeof(SVsDifferenceService)) as IVsDifferenceService;
        if (service == null) throw new InvalidOperationException(UiText.Get("VisualStudioComparisonServiceUnavailable"));
        service.OpenComparisonWindow2(temporary, absolute, UiText.Get("CodexHEADCurrentFile"), UiText.Get("CompareWithHEADIncludingChangesMadeBeforeThe"), "HEAD", "Workspace", null, null, (uint)__VSDIFFSERVICEOPTIONS.VSDIFFOPT_LeftFileIsTemporary);
    }
    private static async Task<string> GitAsync(string workspace, string args)
    {
        using var process = Process.Start(new ProcessStartInfo("git.exe", "--no-pager " + args) { WorkingDirectory = workspace, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 }) ?? throw new IOException(UiText.Get("GitUnavailable"));
        var outputTask = process.StandardOutput.ReadToEndAsync(); var errorTask = process.StandardError.ReadToEndAsync();
        var exit = Task.Run(() => process.WaitForExit(15000));
        if (!await exit) { process.Kill(); throw new TimeoutException(UiText.Get("GitIsNotResponding")); }
        var output = await outputTask; var error = await errorTask;
        if (process.ExitCode != 0) throw new IOException(UiText.Get("GitComparison") + error);
        return output;
    }
}
