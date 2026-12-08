using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AIWorkbench.Core;

internal sealed class WorkspaceFiles
{
    private static readonly HashSet<string> skipped = new HashSet<string>(
        new[] { ".git", ".vs", ".svn", "bin", "obj", "packages", "node_modules", "artifacts", "secrets.json" }, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> snapshots = new(StringComparer.OrdinalIgnoreCase);
    public string Root { get; }
    public WorkspaceFiles(string root) { Root = SessionPolicy.ValidateWorkspace(root); }

    private static bool Allowed(string part) => part.Length > 0 && part != "." && part != ".."
        && !skipped.Contains(part) && !part.EndsWith(" ", StringComparison.Ordinal) && !part.EndsWith(".", StringComparison.Ordinal)
        && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase);

    private string Resolve(string relative, bool allowMissing = false)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new IOException(UiText.Get("PathOrFormatNotAllowed"));
        var parts = relative.Replace('/', '\\').Split('\\');
        if (parts.Any(p => !Allowed(p))) throw new IOException(UiText.Get("PathOrFormatNotAllowed"));
        ValidateRoot();
        var path = Root;
        for (var i = 0; i < parts.Length; i++) {
            path = Path.Combine(path, parts[i]);
            try {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(UiText.Get("LinksAreNotAllowed"));
                if (i < parts.Length - 1 && (attributes & FileAttributes.Directory) == 0)
                    throw new IOException(UiText.Get("PathOrFormatNotAllowed"));
                if (i == parts.Length - 1 && (attributes & FileAttributes.Directory) != 0)
                    throw new IOException(UiText.Get("PathOrFormatNotAllowed"));
            } catch (FileNotFoundException) { if (!allowMissing) throw; }
              catch (DirectoryNotFoundException) { if (!allowMissing) throw; }
        }
        if (!SessionPolicy.IsInside(Root, path)) throw new IOException(UiText.Get("PathOrFormatNotAllowed"));
        return path;
    }

    private void ValidateRoot()
    {
        for (var current = new DirectoryInfo(Root); current != null; current = current.Parent)
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(UiText.Get("LinksAreNotAllowed"));
    }

    public string Listing(string filter)
    {
        ValidateRoot();
        var paths = new List<string>();
        var dirs = new Stack<string>();
        dirs.Push(Root);
        var visited = 0;
        while (dirs.Count > 0 && paths.Count < 300 && visited++ < 2500) {
            foreach (var item in new DirectoryInfo(dirs.Pop()).EnumerateFileSystemInfos()) {
                if (!Allowed(item.Name) || (item.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (item is DirectoryInfo) { dirs.Push(item.FullName); continue; }
                var relative = item.FullName.Substring(Root.Length + 1);
                if (relative.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) paths.Add(relative);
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
        if (before.Length == 0 && original.TrimStart('\uFEFF').Length == 0 && after.Length > 0)
            return new Edit(relative, before, after, original, CheckedContent(original + after));
        var at = original.IndexOf(before, StringComparison.Ordinal);
        if (before.Length == 0 || before == after || at < 0 || at != original.LastIndexOf(before, StringComparison.Ordinal))
            throw new IOException(UiText.Get("TheEditMustIdentifyExactlyOneExistingBlock"));
        return new Edit(relative, before, after, original, CheckedContent(original.Remove(at, before.Length).Insert(at, after)));
    }

    private static string CheckedContent(string content)
    {
        if (content.Contains("\0")) throw new IOException(UiText.Get("UnsupportedBinaryFormat"));
        if (new UTF8Encoding(false, true).GetByteCount(content) > 128000) throw new IOException(UiText.Get("FileTooLarge"));
        return content;
    }

    public Edit Create(string relative, string content)
    {
        var path = Resolve(relative, true);
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException(UiText.Get("FileAlreadyExists"));
        return new Edit(relative, "", content, "", CheckedContent(content), FileOperation.Create);
    }

    public Edit Delete(string relative)
    {
        var path = Resolve(relative);
        var hash = Fingerprint(path);
        string preview;
        try { preview = TextAt(path).TrimStart('\uFEFF'); }
        catch (Exception ex) when (ex is IOException || ex is DecoderFallbackException) { preview = UiText.Get("BinaryOrLargeFile"); }
        return new Edit(relative, preview, "", "", "", FileOperation.Delete, hash);
    }

    private static string Fingerprint(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var sha = SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(stream));
    }

    public void Apply(Edit edit)
    {
        var path = Resolve(edit.Path, edit.Kind == FileOperation.Create);
        if (edit.Kind == FileOperation.Create) {
            var parent = Path.GetDirectoryName(path)!;
            var relativeParent = parent.Substring(Root.Length).TrimStart('\\');
            var current = Root;
            foreach (var part in relativeParent.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries)) {
                current = Path.Combine(current, part);
                if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(UiText.Get("LinksAreNotAllowed"));
                Directory.CreateDirectory(current);
            }
            path = Resolve(edit.Path, true);
            var pending = Path.Combine(parent, Guid.NewGuid().ToString("N") + ".tmp");
            try {
                File.WriteAllText(pending, edit.Result, new UTF8Encoding(false, true));
                File.Move(pending, Resolve(edit.Path, true)); // Move refuses to overwrite a concurrently created file.
            } finally { if (File.Exists(pending)) File.Delete(pending); }
            snapshots[path] = edit.Result;
            return;
        }
        if (edit.Kind == FileOperation.Delete) {
            var pending = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".tmp");
            File.Move(Resolve(edit.Path), pending);
            try {
                if (Fingerprint(pending) != edit.OriginalHash) throw new IOException(UiText.Get("FileChangedRequestANewProposal"));
                File.Delete(pending);
            } catch {
                if (File.Exists(pending) && !File.Exists(path)) File.Move(pending, path);
                throw;
            }
            snapshots.Remove(path);
            return;
        }
        if (TextAt(path) != edit.Original) throw new IOException(UiText.Get("FileChangedRequestANewProposal"));
        var temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".tmp");
        try {
            File.WriteAllText(temp, edit.Result, new UTF8Encoding(false, true));
            if (TextAt(Resolve(edit.Path)) != edit.Original) throw new IOException(UiText.Get("FileChanged"));
            File.Replace(temp, path, null);
            snapshots[path] = edit.Result;
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal enum FileOperation { Edit, Create, Delete }
    internal sealed class Edit
    {
        public readonly string Path, Before, After, Original, Result;
        public readonly FileOperation Kind;
        public readonly string? OriginalHash;
        public Edit(string path, string before, string after, string original, string result,
            FileOperation kind = FileOperation.Edit, string? originalHash = null)
        { Path = path; Before = before; After = after; Original = original; Result = result; Kind = kind; OriginalHash = originalHash; }
    }
}
