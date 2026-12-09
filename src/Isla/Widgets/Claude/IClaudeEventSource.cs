namespace Isla.Widgets.Claude;

/// <summary>
/// Event stream of parsed Claude Code hook events. The live implementation
/// listens on a local Windows named pipe; tests can substitute a fake.
/// </summary>
public interface IClaudeEventSource
{
    /// <summary>
    /// Raised for each valid event (on the captured UI <see cref="SynchronizationContext"/>
    /// when one was available at construction time).
    /// </summary>
    event EventHandler<ClaudeHookEvent>? EventReceived;

    /// <summary>
    /// Raised (in addition to <see cref="EventReceived"/>) for a Claude permission request whose
    /// hook is waiting for an answer from the island.
    /// </summary>
    event EventHandler<PendingPermission>? PermissionRequested;
}
