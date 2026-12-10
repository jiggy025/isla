using CommunityToolkit.Mvvm.Input;

namespace Isla.Widgets.Claude;

/// <summary>
/// One pending permission request shown as a row on a session: what Claude wants to run and
/// the Approve / Deny buttons. It owns exactly one <see cref="PendingPermission"/>, so a button
/// press can only ever answer its own request.
/// </summary>
public sealed class PermissionRequestViewModel
{
    private readonly PendingPermission pending;
    private bool finished;

    public PermissionRequestViewModel(PendingPermission pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        this.pending = pending;
        pending.Closed += OnPendingClosed;

        ApproveCommand = new RelayCommand(Approve, () => CanApprove);
        DenyCommand = new RelayCommand(Deny);

        if (pending.IsClosed)
        {
            Finish();
        }
    }

    public string ToolName => pending.ToolName;

    /// <summary>The command / file the tool wants to act on, never shortened by the island.</summary>
    public string Summary => pending.Summary;

    /// <summary>Display header combining <see cref="ToolName"/> and <see cref="Summary"/> without leading colons.</summary>
    public string DisplayTitle => (string.IsNullOrWhiteSpace(ToolName), string.IsNullOrWhiteSpace(Summary)) switch
    {
        (true, true) => "Needs approval",
        (true, false) => Summary,
        (false, true) => ToolName,
        (false, false) => $"{ToolName}: {Summary}",
    };

    public string Cwd => pending.Cwd;

    /// <summary>
    /// The peek's headline: who is asking and in which project ("Claude needs you · Isla").
    /// The tool name stays out of it; the command itself is shown whole on the line below.
    /// Only Claude sends approvable requests (Antigravity keeps "needs you" only).
    /// </summary>
    /// <summary>Claude's own plain-language label for the command, when it gave one.</summary>
    public string? Description => pending.Description;

    /// <summary>
    /// The peek's second line: Claude's description ("Create an empty test folder") when there
    /// is one, else the command / file itself. The full command is always one hover away.
    /// </summary>
    public string PeekDetail => Description ?? Summary;

    public string PeekTitle => $"Claude needs you · {ClaudeCodeWidgetViewModel.ProjectNameFrom(Cwd, pending.SessionId)}";

    internal bool IsFinished => finished;

    /// <summary>
    /// False when the hook had to cut the summary: the user could not see the whole command, so
    /// only Deny (or answering in the terminal) is offered.
    /// </summary>
    public bool CanApprove => pending.SummaryComplete;

    public IRelayCommand ApproveCommand { get; }
    public IRelayCommand DenyCommand { get; }

    /// <summary>Raised once when the row is over (answered, hook gone, or cleared).</summary>
    public event EventHandler? Finished;

    /// <summary>
    /// Sends <paramref name="decision"/> and finishes the row. The row finishes even when the
    /// send fails (dead pipe), so a dead request never keeps live buttons.
    /// </summary>
    internal void Answer(string decision)
    {
        if (finished)
        {
            return;
        }

        pending.TrySend(decision);
        Finish();
    }

    private void Approve()
    {
        if (CanApprove)
        {
            Answer("allow");
        }
    }

    private void Deny() => Answer("deny");

    private void OnPendingClosed(object? sender, EventArgs e) => Finish();

    private void Finish()
    {
        if (finished)
        {
            return;
        }

        finished = true;
        pending.Closed -= OnPendingClosed;
        Finished?.Invoke(this, EventArgs.Empty);
    }
}
