using System.Text.RegularExpressions;

namespace AIWorkbenchForVisualStudio.Ui;

internal static class CommandSummary
{
    public static string Describe(string command)
    {
        // Recognize common operations; retain a short command excerpt for everything else.
        var operations = new[] {
            new[] { @"\bdotnet\s+test\b|\bvstest\b", UiText.Get("RunningTests") },
            new[] { @"\bdotnet\s+build\b|\bmsbuild(?:\.exe)?\b", UiText.Get("BuildingProject") },
            new[] { @"\bdotnet\s+restore\b", UiText.Get("RestoringDependencies") },
            new[] { @"\bgit\s+diff\b", UiText.Get("ComparingChanges") },
            new[] { @"\bgit\s+status\b", UiText.Get("GitFileStatus") },
            new[] { @"\bgit\s+log\b", UiText.Get("GitHistory") },
            new[] { @"\bGet-Content\b|\bcat\s", UiText.Get("ReadingFiles") },
            new[] { @"\bGet-ChildItem\b|\bls\b", UiText.Get("ListingFiles") },
            new[] { @"\brg\b|\bSelect-String\b", UiText.Get("SearchingFiles") },
        };
        foreach (var operation in operations)
            if (Regex.IsMatch(command, operation[0], RegexOptions.IgnoreCase)) return operation[1];
        var excerpt = Regex.Replace(command, @"\s+", " ").Trim();
        if (excerpt.Length == 0) return UiText.Get("RunningCommand");
        return excerpt.Length <= 80 ? excerpt : excerpt.Substring(0, 77) + "…";
    }
}
