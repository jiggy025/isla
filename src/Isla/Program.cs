using Velopack;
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
            // Runs just before the files are deleted (Velopack exits the process right after,
            // and allows 30 s). Never let a cleanup error block the uninstall.
            .OnBeforeUninstallFastCallback(_ =>
            {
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
}
