using System.Diagnostics;

namespace Isla.Widgets.Launcher;

/// <summary>Starts a program/file/folder/URL. An interface so tests can use a spy.</summary>
public interface IProcessLauncher
{
    void Start(string target, string? arguments);
}

public sealed class ShellProcessLauncher : IProcessLauncher
{
    public void Start(string target, string? arguments)
    {
        // UseShellExecute = true means "open it like double-clicking in Explorer":
        // .exe runs, folders open in Explorer, URLs open in the default browser.
        using var _ = Process.Start(new ProcessStartInfo
        {
            FileName = target,
            Arguments = arguments ?? "",
            UseShellExecute = true,
        });
    }
}
