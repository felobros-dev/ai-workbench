using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AIWorkbenchForVisualStudio.Core;

internal sealed class WorkspaceFiles
{
    private static readonly HashSet<string> extensions = new HashSet<string>(
        ".cs .vb .fs .cpp .h .c .hpp .xaml .xml .csproj .vbproj .fsproj .sln .slnx .py .ts .tsx .js .jsx .css .html .md .sql .razor .cshtml .java .rs .go .json .yaml .yml .toml .txt".Split(' '),
        StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> skipped = new HashSet<string>(
        new[] { "bin", "obj", "packages", "node_modules", "artifacts", "secrets.json" }, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> snapshots = new(StringComparer.OrdinalIgnoreCase);
    public string Root { get; }
    public WorkspaceFiles(string root) { Root = SessionPolicy.ValidateWorkspace(root); }

    private static bool Allowed(string part) => part.Length > 0 && !part.StartsWith(".", StringComparison.Ordinal)
        && !skipped.Contains(part) && !part.EndsWith(" ", StringComparison.Ordinal) && !part.EndsWith(".", StringComparison.Ordinal)
        && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase);

    private string Resolve(string relative)
    {
        var parts = relative.Replace('/', '\\').Split('\\');
        if (parts.Any(p => !Allowed(p)) || !extensions.Contains(Path.GetExtension(relative)))
            throw new IOException(UiText.Get("PathOrFormatNotAllowed"));
        var path = Root;
        foreach (var part in parts) {
            path = Path.Combine(path, part);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException(UiText.Get("LinksAreNotAllowed"));
        }
        return path;
    }

    public string Listing(string filter)
    {
        var paths = new List<string>();
        var dirs = new Stack<string>();
        dirs.Push(Root);
        var visited = 0;
        while (dirs.Count > 0 && paths.Count < 300 && visited++ < 2500) {
            foreach (var item in new DirectoryInfo(dirs.Pop()).EnumerateFileSystemInfos()) {
                if (!Allowed(item.Name) || (item.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden)) != 0) continue;
                if (item is DirectoryInfo) { dirs.Push(item.FullName); continue; }
                var relative = item.FullName.Substring(Root.Length + 1);
                if (extensions.Contains(item.Extension) && relative.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) paths.Add(relative);
                if (paths.Count == 300) break;
            }
        }
        return string.Join("\n", paths);
    }

    private static string TextAt(string path)
    {
        if (new FileInfo(path).Length > 128000) throw new IOException(UiText.Get("FileTooLarge"));
        var value = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(path));
        if (value.Contains("\0")) throw new IOException(UiText.Get("UnsupportedBinaryFormat"));
        return value;
    }
    public string Read(string relative)
    {
        var path = Resolve(relative);
        var value = TextAt(path);
        snapshots[path] = value;
        return value.TrimStart('\uFEFF');
    }

    public Edit Propose(string relative, string before, string after)
    {
        var path = Resolve(relative);
        if (!snapshots.TryGetValue(path, out var original)) throw new IOException(UiText.Get("ReadTheFileBeforeProposingAnEdit"));
        string Normalize(string s) => original.Contains("\r\n") ? s.Replace("\r\n", "\n").Replace("\n", "\r\n") : s.Replace("\r\n", "\n");
        before = Normalize(before); after = Normalize(after);
        var at = original.IndexOf(before, StringComparison.Ordinal);
        if (before.Length == 0 || before == after || at < 0 || at != original.LastIndexOf(before, StringComparison.Ordinal))
            throw new IOException(UiText.Get("TheEditMustIdentifyExactlyOneExistingBlock"));
        return new Edit(relative, before, after, original, original.Remove(at, before.Length).Insert(at, after));
    }

    public void Apply(Edit edit)
    {
        var path = Resolve(edit.Path);
        if (TextAt(path) != edit.Original) throw new IOException(UiText.Get("FileChangedRequestANewProposal"));
        var temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".tmp");
        try {
            File.WriteAllText(temp, edit.Result, new UTF8Encoding(false, true));
            if (TextAt(Resolve(edit.Path)) != edit.Original) throw new IOException(UiText.Get("FileChanged"));
            File.Replace(temp, path, null);
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal sealed class Edit
    {
        public readonly string Path, Before, After, Original, Result;
        public Edit(string path, string before, string after, string original, string result)
        { Path = path; Before = before; After = after; Original = original; Result = result; }
    }
}
