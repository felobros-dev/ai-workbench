using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Terminal.Wpf;
using Microsoft.Win32.SafeHandles;

namespace AIWorkbenchForVisualStudio.Ui;

// The child receives an extended STARTUPINFO whose attribute list contains the pseudoconsole.
public sealed class ProjectTerminal : IDisposable, ITerminalConnection
{
    private readonly TerminalControl view = new TerminalControl { AutoResize = true };
    public FrameworkElement View => view;
    private readonly string command, directory;
    private IntPtr console;
    private Process? process;
    private StreamWriter? writer;
    private StreamReader? reader;
    private bool closed;
    public event EventHandler<TerminalOutputEventArgs>? TerminalOutput;
    public event Action<string>? Failed;
    public event Action? Started;
    public event Action? Exited;
    public bool IsRunning => !closed && process != null && !process.HasExited;
    private string fontFamily = "Consolas";
    private short fontPoints = 11;

    public void SetFont(string family, int points)
    {
        fontFamily = TerminalFonts.Resolve(family);
        fontPoints = (short)Math.Max(8, Math.Min(32, points));
        if (view.IsLoaded) ApplyFont();
    }

    private void ApplyFont()
    {
        // Windows console colors use COLORREF (BGR). Keep all 16 ANSI colors available to the CLI.
        var theme = new TerminalTheme {
            DefaultBackground = 0x1D1917, DefaultForeground = 0xEAE2DC, DefaultSelectionBackground = 0x665342,
            ColorTable = new uint[] { 0x0C0C0C, 0x1F0FC5, 0x0EA113, 0x009CC1, 0xDA3700, 0x981788, 0xDD963A, 0xCCCCCC,
                0x767676, 0x5648E7, 0x0CC616, 0xA5F1F9, 0xFF783B, 0x9E00B4, 0xD6D661, 0xF2F2F2 }
        };
        view.SetTheme(theme, fontFamily, fontPoints);
        if (view.ActualWidth > 0 && view.ActualHeight > 0)
            view.TriggerResize(view.RenderSize);
    }

    private readonly SortedDictionary<string, string>? environment;

    public ProjectTerminal(string command, string directory) : this(command, directory, null) { }

    internal ProjectTerminal(string command, string directory, SortedDictionary<string, string>? environment)
    {
        this.environment = environment;
        this.command = command; this.directory = directory;
        view.Loaded += Loaded;
    }
    private void Loaded(object sender, RoutedEventArgs args)
    {
        view.Loaded -= Loaded;
        try {
            ApplyFont();
            Launch(Math.Max(1, view.Columns), Math.Max(1, view.Rows));
            view.Connection = this;
            Start();
#pragma warning disable VSTHRD001 // Process exit is delivered on a worker thread.
            process!.Exited += (_, _) => { _ = view.Dispatcher.InvokeAsync(() => { if (!closed) Exited?.Invoke(); }); };
#pragma warning restore VSTHRD001
            process.EnableRaisingEvents = true;
            Started?.Invoke();
        } catch (Exception ex) { Dispose(); Failed?.Invoke(ex.Message); }
    }

    private const int StartfUseStdHandles = 0x100;

    private void Launch(int cols, int rows)
    {
        if (!CreatePipe(out var input, out var inputWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        using (input) using (inputWrite) {
            if (!CreatePipe(out var outputRead, out var output, IntPtr.Zero, 0)) throw new Win32Exception();
            using (outputRead) using (output) {
                Marshal.ThrowExceptionForHR(CreatePseudoConsole(Size(cols, rows), input, output, 0, out console));
                IntPtr bytes = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref bytes);
                var list = Marshal.AllocHGlobal(bytes);
                try {
                    if (!InitializeProcThreadAttributeList(list, 1, 0, ref bytes)) throw new Win32Exception();
                    try {
                        if (!UpdateProcThreadAttribute(list, 0, (IntPtr)0x20016, console, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();
                        // Leave all three standard handles null so ConPTY supplies console handles
                        // even when the host has redirected streams (as in Visual Studio).
                        var startup = new Startup { cb = Marshal.SizeOf(typeof(Startup)), attributes = list, flags = StartfUseStdHandles };
                        IntPtr block = environment == null ? IntPtr.Zero : Marshal.StringToHGlobalUni(
                            string.Join("\0", environment.Select(kv => kv.Key + "=" + kv.Value)) + "\0");
                        ProcessInfo info;
                        try {
                            if (!CreateProcess(null, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, false,
                                0x80000 | 0x400, block, directory, ref startup, out info)) throw new Win32Exception();
                        } finally { if (block != IntPtr.Zero) Marshal.FreeHGlobal(block); }
                        try { process = Process.GetProcessById(info.pid); }
                        finally { CloseHandle(info.thread); CloseHandle(info.process); }
                    } finally { DeleteProcThreadAttributeList(list); }
                } finally { Marshal.FreeHGlobal(list); }
                writer = new StreamWriter(new FileStream(Take(inputWrite), FileAccess.Write), new UTF8Encoding(false)) { AutoFlush = true };
                reader = new StreamReader(new FileStream(Take(outputRead), FileAccess.Read), Encoding.UTF8);
            }
        }
    }
    private static SafeFileHandle Take(SafeFileHandle source)
    {
        var handle = source.DangerousGetHandle();
        source.SetHandleAsInvalid();
        return new SafeFileHandle(handle, true);
    }
    private static int Size(int cols, int rows) => Math.Min(short.MaxValue, Math.Max(1, cols)) | Math.Min(short.MaxValue, Math.Max(1, rows)) << 16;
    public void Start()
    {
        var stream = reader;
        if (stream == null || Interlocked.Exchange(ref started, 1) != 0) return;
        _ = Task.Run(() => {
            var chars = new char[4096];
            try {
                int count;
                while ((count = stream.Read(chars, 0, chars.Length)) != 0)
                    TerminalOutput?.Invoke(this, new TerminalOutputEventArgs(new string(chars, 0, count)));
            } catch (IOException) { } catch (ObjectDisposedException) { }
        });
    }
    private int started;
    public void WriteInput(string data) { try { writer?.Write(data); } catch (IOException) { } }
    public void Resize(uint rows, uint cols) { if (console != IntPtr.Zero) ResizePseudoConsole(console, Size((int)cols, (int)rows)); }
    public void Close() => Dispose();
    public void Dispose()
    {
        if (closed) return;
        closed = true;
        view.Loaded -= Loaded;
        try { if (process?.HasExited == false) process.Kill(); } catch (InvalidOperationException) { }
        process?.Dispose();
        writer?.Dispose(); writer = null;
        var handle = console; console = IntPtr.Zero;
        var stream = reader;
        if (handle != IntPtr.Zero) _ = Task.Run(() => { ClosePseudoConsole(handle); stream?.Dispose(); });
    }

    [StructLayout(LayoutKind.Sequential)] private struct Startup {
        internal int cb; internal IntPtr reserved, desktop, title;
        internal int x, y, width, height, charsX, charsY, fill, flags;
        internal short show, reservedBytes; internal IntPtr reserved2, stdin, stdout, stderr, attributes;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { internal IntPtr process, thread; internal int pid, tid; }
    [DllImport("kernel32", SetLastError=true)] private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr security, int size);
    [DllImport("kernel32")] private static extern int CreatePseudoConsole(int size, SafeFileHandle input, SafeFileHandle output, int flags, out IntPtr console);
    [DllImport("kernel32")] private static extern int ResizePseudoConsole(IntPtr console, int size);
    [DllImport("kernel32")] private static extern void ClosePseudoConsole(IntPtr console);
    [DllImport("kernel32", SetLastError=true)] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr bytes);
    [DllImport("kernel32", SetLastError=true)] private static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32", CharSet=CharSet.Unicode, SetLastError=true, EntryPoint="CreateProcessW")] private static extern bool CreateProcess(string? app, StringBuilder cmd, IntPtr procSecurity, IntPtr threadSecurity, bool inherit, int flags, IntPtr env, string cwd, ref Startup startup, out ProcessInfo info);
    [DllImport("kernel32")] private static extern bool CloseHandle(IntPtr handle);
}
