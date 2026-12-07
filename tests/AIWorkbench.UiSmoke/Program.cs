using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Globalization;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--terminal-probe")
        {
            if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected) return 1;
            Console.Error.WriteLine("TERMINAL_READY");
            Console.WriteLine("RECEIVED_" + Console.ReadLine());
            return 0;
        }
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("it-IT");
        var vs = args.Length > 0 ? args[0] : @"C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE";
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) => {
            var filename = new AssemblyName(e.Name).Name + ".dll";
            foreach (var sub in new[] { "PublicAssemblies", "PrivateAssemblies" })
            {
                var folder = Path.Combine(vs, sub);
                var file = Directory.EnumerateFiles(folder, filename, SearchOption.AllDirectories).FirstOrDefault();
                if (file != null) return Assembly.LoadFrom(file);
            }
            return null;
        };
        try { Run(); return 0; } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Run()
    {
        var app = new Application();
        var colors = Type.GetType("Microsoft.VisualStudio.PlatformUI.EnvironmentColors, Microsoft.VisualStudio.Shell.15.0", true)!;
        app.Resources[colors.GetProperty("ToolWindowBackgroundBrushKey")!.GetValue(null)] = new SolidColorBrush(Color.FromRgb(30,30,30));
        app.Resources[colors.GetProperty("ToolWindowTextBrushKey")!.GetValue(null)] = Brushes.Gainsboro;
        var control = new AIWorkbenchForVisualStudio.WorkbenchToolWindowControl();
        RegressionChecks.Run(control);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var notify = control.GetType().GetMethod("OnNotification", flags)!;
        var tracker = control.GetType().GetField("tracker", flags)!.GetValue(control)!;
        tracker.GetType().GetMethod("SelectThread")!.Invoke(tracker, new object[] { "test-thread" });
        notify.Invoke(control, new object[] { JObject.Parse("{'method':'item/completed','params':{'threadId':'test-thread','item':{'id':'msg','type':'agentMessage','text':'**Codex connesso**\\n\\nPosso analizzare la soluzione, modificare i file ed eseguire build e test.'}}}") });
        var request = control.GetType().GetMethod("RequestAsync", flags)!;
        var answer = (System.Threading.Tasks.Task<JToken>)request.Invoke(control, new object[] { JObject.Parse("{'id':'r1','method':'item/commandExecution/requestApproval','params':{'threadId':'test-thread','turnId':'turn','itemId':'cmd','command':'dotnet test','cwd':'C:/progetto'}}") })!;
        if (answer.IsCompleted) throw new Exception("Approval granted automatically");
        control.Measure(new Size(460,900)); control.Arrange(new Rect(0,0,460,900)); control.UpdateLayout();
        var image = new RenderTargetBitmap(460,900,96,96,PixelFormats.Pbgra32);
        image.Render(control);
        Directory.CreateDirectory("artifacts");
        using (var output = File.Create("artifacts/ui-smoke.png"))
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); encoder.Save(output);
        }
        control.GetType().GetMethod("CancelRequests", flags)!.Invoke(control, null);
        if ((string?)answer.GetAwaiter().GetResult()["decision"] != "cancel") throw new Exception("Approval cancellation missing");
        using (var resources = new System.Resources.ResourceReader(control.GetType().Assembly.GetManifestResourceStream("VSPackage.resources")
            ?? throw new Exception("VSPackage.resources missing: the menu is not in the standard VS package resource container.")))
        {
            var found = false; var enumerator = resources.GetEnumerator();
            while (enumerator.MoveNext()) if ((string)enumerator.Key == "Menus.ctmenu") found = true;
            if (!found) throw new Exception("Menu resource absent");
        }
        var resourceManager = new System.Resources.ResourceManager("VSPackage", control.GetType().Assembly);
        var englishMenu = (byte[])resourceManager.GetObject("Menus.ctmenu", CultureInfo.InvariantCulture)!;
        var originalCulture = CultureInfo.CurrentUICulture;
        var assembly = control.GetType().Assembly;
        var strings = new System.Resources.ResourceManager("AIWorkbench.Localization.Strings", assembly);
        var keys = strings.GetResourceSet(CultureInfo.InvariantCulture, true, false)!.Cast<System.Collections.DictionaryEntry>().Select(x => (string)x.Key).ToArray();
        foreach (var sample in new[] { ("en-US", "Send"), ("it-IT", "Invia"), ("es-MX", "Enviar"), ("fr-CA", "Envoyer"), ("de-DE", "Send") })
        {
            var culture = CultureInfo.GetCultureInfo(sample.Item1);
            CultureInfo.CurrentUICulture = culture;
            using (var pane = new AIWorkbenchForVisualStudio.WorkbenchToolWindowControl())
            {
                if (!Equals(((Button)pane.FindName("SendButton")).Content, sample.Item2))
                    throw new Exception("Incorrect Send caption for " + culture);
            }
            var menu = (byte[])resourceManager.GetObject("Menus.ctmenu", culture)!;
            var translated = sample.Item2 != "Send";
            if (englishMenu.SequenceEqual(menu) == translated) throw new Exception("Incorrect menu for " + culture);
            if (translated)
            {
                var entries = strings.GetResourceSet(culture.Parent, true, false)!;
                if (keys.Any(key => string.IsNullOrWhiteSpace(entries.GetString(key))))
                    throw new Exception("Missing translation for " + culture);
            }
        }
        CultureInfo.CurrentUICulture = originalCulture;
        var select = assembly.GetType("AIWorkbenchForVisualStudio.UiText", true)!.GetMethod("Select", BindingFlags.Static | BindingFlags.NonPublic)!;
        select.Invoke(null, new object[] { "es" });
        using (var pane = new AIWorkbenchForVisualStudio.WorkbenchToolWindowControl())
            if (!Equals(((Button)pane.FindName("SendButton")).Content, "Enviar"))
                throw new Exception("Explicit panel language was ignored");
        select.Invoke(null, new object[] { "auto" });
        resourceManager.ReleaseAllResources();
        VerifyRegistrationSource();
        TerminalChecks.Run();
        control.Dispose();
        Console.WriteLine("PASS WPF/XAML, approvals, VSPackage localized menus and panel (en/it/es/fr, fallback and override), VSCT placement, canonical command and version consistency. Snapshot: artifacts/ui-smoke.png");
        app.Shutdown();
    }
    private static void VerifyRegistrationSource()
    {
        var root = Path.Combine(Directory.GetCurrentDirectory(), "src", "AI Workbench");
        XNamespace ns = "http://schemas.microsoft.com/VisualStudio/2005-10-18/CommandTable";
        var table = XDocument.Load(Path.Combine(root, "Commands.vsct"));
        var button = table.Descendants(ns + "Button").Single(x => (string?)x.Attribute("id") == "ShowAIWorkbench");
        var parent = button.Element(ns + "Parent")!;
        if ((string?)parent.Attribute("guid") != "guidSHLMainMenu" || (string?)parent.Attribute("id") != "IDG_VS_WNDO_OTRWNDWS1")
            throw new Exception("ShowAIWorkbench must be placed directly in the Other Windows group.");
        if ((string?)button.Element(ns + "Strings")?.Element(ns + "CanonicalName") != ".View.AIWorkbench")
            throw new Exception("Stable View.AIWorkbench command name missing.");
        if (!table.Descendants(ns + "CommandPlacement").Any(x => (string?)x.Attribute("id") == "ShowAIWorkbench" &&
            (string?)x.Element(ns + "Parent")?.Attribute("id") == "ToolsGroup"))
            throw new Exception("Tools-menu fallback missing.");
        var project = XDocument.Load(Path.Combine(root, "AI Workbench.csproj"));
        XNamespace manifestNs = "http://schemas.microsoft.com/developer/vsx-schema/2011";
        var manifest = XDocument.Load(Path.Combine(root, "source.extension.vsixmanifest"));
        var version = (string?)project.Root?.Element("PropertyGroup")?.Element("Version");
        if (version != (string?)manifest.Descendants(manifestNs + "Identity").Single().Attribute("Version"))
            throw new Exception("Assembly and VSIX package versions differ.");
        if (!manifest.Descendants(manifestNs + "InstallationTarget").Any(x => (string?)x.Attribute("Id") == "Microsoft.VisualStudio.Community"))
            throw new Exception("Visual Studio Community target missing.");
    }
}
