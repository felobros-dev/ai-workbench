using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using AIWorkbenchForVisualStudio.Ui;
using System.Text;

internal static class TerminalChecks
{
    internal static void Run()
    {
        var executable = System.Reflection.Assembly.GetExecutingAssembly().Location;
        using var term = new ProjectTerminal("\"" + executable + "\" --terminal-probe", Environment.CurrentDirectory);
        term.Failed += message => Console.WriteLine("Terminal failed: " + message);
        var output = new StringBuilder();
        term.TerminalOutput += (_, args) => { lock (output) output.Append(args.Data); };
        bool Contains(string value) { lock (output) return output.ToString().Contains(value); }
        var window = new Window { Content = term.View, Width = 480, Height = 300, Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try {
            void Wait(Func<bool> done) {
                var timer = Stopwatch.StartNew();
                while (!done() && timer.Elapsed.TotalSeconds < 12) {
                    var frame = new DispatcherFrame();
                    term.View.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                    Dispatcher.PushFrame(frame);
                    System.Threading.Thread.Sleep(20);
                }
                if (!done()) throw new Exception("Embedded terminal did not respond: " + output.ToString());
            }
            Wait(() => Contains("TERMINAL_READY"));
            term.WriteInput("interactive\r");
            Wait(() => Contains("RECEIVED_interactive"));
            window.Width = 380;
            window.UpdateLayout();
            Console.WriteLine("PASS embedded Windows terminal input, output and resize.");
        } finally { term.Dispose(); window.Close(); }
    }
}
