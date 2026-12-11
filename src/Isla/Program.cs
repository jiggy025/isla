using Velopack;
using Isla.Interop;
using Isla.Settings;
using Isla.Widgets.AiLimits;
using Isla.Widgets.General;

namespace Isla;

/// <summary>
/// Explicit WPF entry point so Velopack installer/updater hooks execute before
/// any WPF window or single-instance mutex is initialized.
/// </summary>
internal static class EntryPoint
{
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build()
            // Give the installed Isla its package identity (needed for the Inbox) before
            // Velopack launches it, so the very next start can read notifications.
            .OnAfterInstallFastCallback(_ => RegisterIdentity())
            .OnAfterUpdateFastCallback(_ => RegisterIdentity())
            // Runs just before the files are deleted (Velopack exits the process right after,
            // and allows 30 s). Never let a cleanup error block the uninstall.
            .OnBeforeUninstallFastCallback(_ =>
            {
                try
                {
                    SparsePackageSetup.Remove(new WindowsPackageRegistry());
                }
                catch (Exception)
                {
                }

                try
                {
                    UninstallCleanup.Run(new FileAiHookController(), new FileAiStatusLineController());
                }
                catch (Exception)
                {
                }
            })
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    // Installer hooks must never fail the install: log and carry on (the Inbox then stays off,
    // and startup repair tries again).
    private static void RegisterIdentity()
    {
        try
        {
            SparsePackageSetup.Install(AppContext.BaseDirectory, new WindowsPackageRegistry());
        }
        catch (Exception ex)
        {
            new ErrorLog(SettingsService.DefaultFolder).Append(ex);
        }
    }
}
