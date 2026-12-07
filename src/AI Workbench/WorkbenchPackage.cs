using System;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Task = System.Threading.Tasks.Task;

namespace AIWorkbenchForVisualStudio;

[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[ProvideMenuResource("Menus.ctmenu", 2)]
[ProvideToolWindow(typeof(WorkbenchToolWindow), Style = VsDockStyle.Tabbed, Window = "3ae79031-e1bc-11d0-8f78-00a0c9110057")]
[ProvideOptionPage(typeof(WorkbenchOptions), "AI Workbench", "General", 110, 111, true)]
[Guid(PackageGuid)]
public sealed class WorkbenchPackage : AsyncPackage
{
    public const string PackageGuid = "a51c54a6-6c03-43f8-a0c8-e3aa3aa7bfe3";
    internal static WorkbenchPackage? Instance { get; private set; }
    internal WorkbenchOptions Options => (WorkbenchOptions)GetDialogPage(typeof(WorkbenchOptions));
    private const int ShowWindowCommandId = 0x0100;
    private static readonly Guid CommandSet = new("f01358c3-76da-4825-8c99-6fb57d69e765");

    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        Instance = this;
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        UiText.Select(Options.InterfaceLanguage);
        var commandService = await GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
        if (commandService == null) throw new InvalidOperationException("Visual Studio menu command service is unavailable.");
        commandService.AddCommand(new MenuCommand(ShowToolWindow, new CommandID(CommandSet, ShowWindowCommandId)));
        commandService.AddCommand(new MenuCommand((_, _) => ShowWindowWithSelection(true), new CommandID(CommandSet, 0x0101)));
        commandService.AddCommand(new MenuCommand((_, _) => ShowWindowWithSelection(false), new CommandID(CommandSet, 0x0102)));
    }

    private void ShowToolWindow(object? sender, EventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ShowWindowWithSelection(null);
    }

    private void ShowWindowWithSelection(bool? explain)
    {
        _ = JoinableTaskFactory.RunAsync(async delegate
        {
            try
            {
                await JoinableTaskFactory.SwitchToMainThreadAsync();
                var window = await ShowToolWindowAsync(typeof(WorkbenchToolWindow), 0, true, DisposalToken);
                if (window?.Frame == null) throw new NotSupportedException("Unable to create AI Workbench tool window.");
                if (explain.HasValue && window.Content is WorkbenchToolWindowControl control)
                    control.AddEditorContext(explain.Value);
            }
            catch (Exception ex) { ActivityLog.LogError("AI Workbench", ex.Message); }
        });
    }
}
