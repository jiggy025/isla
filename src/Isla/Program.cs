using Velopack;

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
        VelopackApp.Build().Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
