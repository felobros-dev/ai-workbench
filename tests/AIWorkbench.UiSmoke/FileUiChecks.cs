using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIWorkbench;
using AIWorkbench.Core;
using AIWorkbench.Ui;
using Newtonsoft.Json.Linq;

internal static class FileUiChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static object? Invoke(object target, string name, params object?[] args) => target.GetType().GetMethod(name, Private)!.Invoke(target, args);
    private static T Named<T>(WorkbenchToolWindowControl pane, string name) => (T)pane.FindName(name);
    private static WorkbenchToolWindowControl Create(ClientPreferences preferences, Action<ClientPreferences>? save = null) =>
        (WorkbenchToolWindowControl)Activator.CreateInstance(typeof(WorkbenchToolWindowControl), Private, null, new object?[] { preferences, save }, null)!;
    private static void Pump(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < deadline) {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame); Thread.Sleep(10);
        }
        Check(task.IsCompleted, "Approval did not complete.");
    }

    internal static void Run()
    {
        var stored = "";
        using (var pane = Create(new ClientPreferences { Service = AiService.Compatible }, p => stored = p.Serialize())) {
            var ai = Named<Button>(pane, "AiButton");
            void Toggle() => ai.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Toggle();
            Named<ComboBox>(pane, "FileAccessBox").SelectedIndex = 2;
            Check(Named<StackPanel>(pane, "InterventionPanel").Visibility == Visibility.Visible, "Intervention choices hidden for file writes.");
            var modes = Named<ComboBox>(pane, "InterventionBox");
            Check(modes.SelectedIndex == 0 && modes.Items.Count == 3, "Existing profiles must default to Ask for approval.");
            modes.SelectedIndex = 1;
            Named<ComboBox>(pane, "ExternalModel").Text = "local-test";
            Toggle();
            Check((int?)ClientPreferences.Parse(stored).Profiles[AiService.Compatible.ToString()]?["Intervention"] == 1, "Intervention mode not saved.");
        }
        using (var pane = Create(ClientPreferences.Parse(stored))) {
            Check(Named<ComboBox>(pane, "InterventionBox").SelectedIndex == 1, "Intervention choice lost after reopening.");
            var dir = Path.Combine(Path.GetTempPath(), "AIWorkbench-approval-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                var type = pane.GetType().Assembly.GetType("AIWorkbench.Core.WorkspaceFiles", true)!;
                var files = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { dir }, null)!;
                var edit = type.GetMethod("Create")!.Invoke(files, new object[] { "new.txt", "proposed" })!;
                var approval = (Task<bool>)Invoke(pane, "ApproveFileChangeAsync", files, edit, CancellationToken.None)!;
                Check(!approval.IsCompleted && !File.Exists(Path.Combine(dir, "new.txt")), "UI approval ran the operation early.");
                Invoke(pane, "ApplyProposal_Click", pane, new RoutedEventArgs());
                Pump(approval); Check(approval.Result, "Apply in Changes did not approve the pending operation.");
                approval = (Task<bool>)Invoke(pane, "ApproveFileChangeAsync", files, edit, CancellationToken.None)!;
                Invoke(pane, "DiscardProposal_Click", pane, new RoutedEventArgs());
                Pump(approval); Check(!approval.Result, "Discard did not decline the pending operation.");
                using var stop = new CancellationTokenSource();
                approval = (Task<bool>)Invoke(pane, "ApproveFileChangeAsync", files, edit, stop.Token)!;
                stop.Cancel(); Pump(approval);
                Check(approval.IsCanceled && Named<StackPanel>(pane, "ApprovalHost").Children.Count == 0 && Named<ComboBox>(pane, "ProposalsBox").Items.Count == 0,
                    "Stop did not cancel and remove pending file approvals.");
            } finally { Directory.Delete(dir); }
        }
        CodeBlocks();
        Console.WriteLine("PASS file approval UI, decline/Stop, intervention persistence, framed code and copy without Markdown fences.");
    }

    private static void CodeBlocks()
    {
        var fence = new string((char)96, 3);
        var view = new MarkdownView { Text = "Ordinary **text**\n" + fence + "csharp\n  int value = 1;\n  value++;\n" + fence +
            "\nOther text\n~~~sql\nselect 1;\n~~~\n" + fence + "python\nprint('streaming')" };
        view.Measure(new Size(450, 700)); view.Arrange(new Rect(0,0,450,700)); view.UpdateLayout();
        var blocks = view.Document.Blocks.OfType<BlockUIContainer>().ToArray();
        Check(blocks.Length == 3 && view.IsReadOnly && view.IsDocumentEnabled, "Closed and streamed code fences were not recognized.");
        var border = (Border)blocks[0].Child;
        Check(border.BorderThickness.Left == 1, "Code frame must be permanently visible.");
        var body = (StackPanel)border.Child;
        var text = body.Children.OfType<TextBox>().Single();
        var copy = ((DockPanel)body.Children[0]).Children.OfType<Button>().Single();
        Check(text.IsReadOnly && text.FontFamily.Source == "Consolas" && text.Text == "  int value = 1;\n  value++;", "Code indentation or literal text was changed.");
        string? copied = null;
        DataObject.AddCopyingHandler(text, (_, e) => { copied = e.DataObject.GetData(DataFormats.UnicodeText) as string; e.CancelCommand(); });
        text.Select(2, 3);
        var selectionChanges = 0;
        text.SelectionChanged += (_, _) => selectionChanges++;
        copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(copied?.Replace("\r\n", "\n") == text.Text && text.SelectionStart == 2 && text.SelectionLength == 3 && selectionChanges == 0,
            "Copy code must copy only this block without temporarily changing the selection.");
        var image = new RenderTargetBitmap(450,700,96,96,PixelFormats.Pbgra32); image.Render(view);
        Directory.CreateDirectory("artifacts");
        using (var file = File.Create("artifacts/code-blocks.png")) {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); encoder.Save(file);
        }
        CopyScroll();
    }

    private static void CopyScroll()
    {
        var fence = new string((char)96, 3);
        var code = string.Join("\n", Enumerable.Range(1, 200).Select(i => "  line_" + i + " = 'code';"));
        var view = new MarkdownView { Text = string.Join("\n", Enumerable.Repeat("Earlier message", 25)) + "\n" + fence + "python\n" + code + "\n" + fence };
        var scroll = new ScrollViewer { Content = view, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var window = new Window { Content = scroll, Width = 480, Height = 300, Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try {
            window.Show();
            void Settle() { Pump(Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.Background).Task); window.UpdateLayout(); }
            Settle();
            var frame = (Border)view.Document.Blocks.OfType<BlockUIContainer>().Single().Child;
            var body = (StackPanel)frame.Child;
            var text = body.Children.OfType<TextBox>().Single();
            var copy = ((DockPanel)body.Children[0]).Children.OfType<Button>().Single();
            text.Focus(); text.Select(code.Length - 8, 3); Settle();
            scroll.ScrollToVerticalOffset(frame.TranslatePoint(new Point(), view).Y - 30); Settle();
            var offset = scroll.VerticalOffset;
            Check(offset > 0 && offset < scroll.ScrollableHeight - 100, "Copy scroll fixture needs an intermediate scroll position.");
            var changes = 0;
            text.SelectionChanged += (_, _) => changes++;
            string? copied = null;
            DataObject.AddCopyingHandler(text, (_, e) => { copied = e.DataObject.GetData(DataFormats.UnicodeText) as string; e.CancelCommand(); });
            copy.Focus(); copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Settle();
            Check(Math.Abs(scroll.VerticalOffset - offset) < 0.1 && changes == 0 && copied == code,
                $"Copying a long code block must preserve chat scroll and selection, including focus changes (offset {offset} -> {scroll.VerticalOffset}, selection changes {changes}, copied {copied == code}).");
        } finally { window.Close(); Application.Current.ShutdownMode = shutdown; }
        Console.WriteLine("PASS copy icon preserves chat scroll and selection for a long code block.");
    }
}
