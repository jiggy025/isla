using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Audio;
using Isla.Settings;
using Isla.Widgets.ClockBattery;
using Isla.Widgets.General;

namespace Isla.Widgets.Claude;

/// <summary>
/// Tracks live Claude Code sessions from <see cref="IClaudeEventSource"/>, claims
/// the collapsed pill and requests a peek with chime whenever a session enters
/// <see cref="ClaudeSessionStatus.NeedsYou"/>, and keeps sessions sorted by urgency.
/// </summary>
public sealed class ClaudeCodeWidgetViewModel : ObservableObject, IWidget, IPeekSource
{
    private static readonly TimeSpan DoneMaxAge = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan AnyMaxAge = TimeSpan.FromHours(2);

    private readonly IClock clock;
    private readonly ISoundPlayer sound;
    private readonly Func<bool> alertSoundOn;
    private long nextSequence;
    private bool clearingPending;

    public ClaudeCodeWidgetViewModel(
        IClaudeEventSource source,
        IClock clock,
        ISoundPlayer sound,
        Func<bool> alertSoundOn)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(sound);
        ArgumentNullException.ThrowIfNull(alertSoundOn);

        this.clock = clock;
        this.sound = sound;
        this.alertSoundOn = alertSoundOn;

        DismissCommand = new RelayCommand<ClaudeSessionViewModel>(Dismiss);
        source.EventReceived += (_, evt) => OnEventReceived(evt);
        source.PermissionRequested += (_, pending) => OnPermissionRequested(pending);
    }

    public string Id => WidgetIds.Claude;
    public string Title => "AI Sessions";
    public int Priority => WidgetPriority.ClaudeNeedsYou;

    /// <summary>
    /// No page of its own: sessions are listed in General's per-app tiles. This widget
    /// still owns the "needs you" pill, the peek and the chime.
    /// </summary>
    public bool HasPage => false;

    /// <summary>
    /// Which agent's list General should open when you click this widget's pill or peek:
    /// the agent of the newest session that needs you, else of the newest session.
    /// </summary>
    public string? FocusAgentKey =>
        (Sessions.Where(NeedsAttention).MaxBy(s => s.UpdatedAt)
         ?? Sessions.MaxBy(s => s.UpdatedAt))?.AgentKey;

    public event EventHandler? PeekRequested;

    public ObservableCollection<ClaudeSessionViewModel> Sessions { get; } = [];

    public bool IsAlertingEnabled { get; set; } = true;

    private bool isApproveEnabled = true;

    /// <summary>
    /// When false, permission requests get no Approve/Deny row: they are answered "none" at once
    /// so Claude falls back to its normal prompt. Disabling while requests are waiting answers them
    /// immediately. Set from settings by the app.
    /// </summary>
    public bool IsApproveEnabled
    {
        get => isApproveEnabled;
        set
        {
            if (isApproveEnabled == value)
            {
                return;
            }

            isApproveEnabled = value;
            if (!value)
            {
                var changed = false;
                foreach (var session in Sessions.ToArray())
                {
                    if (session.PendingPermissions.Count > 0)
                    {
                        ClearPending(session);
                        MoveSorted(session);
                        changed = true;
                    }
                }

                if (changed)
                {
                    RefreshDerivedState(newlyNeedingSession: null);
                }
            }
        }
    }

    public IRelayCommand<ClaudeSessionViewModel> DismissCommand { get; }

    private bool isActive;
    public bool IsActive { get => isActive; private set => SetProperty(ref isActive, value); }

    private string collapsedText = "";
    public string CollapsedText { get => collapsedText; private set => SetProperty(ref collapsedText, value); }

    private ClaudeSessionViewModel? latestPeek;
    public ClaudeSessionViewModel? LatestPeek { get => latestPeek; private set => SetProperty(ref latestPeek, value); }

    private readonly List<PermissionRequestViewModel> openRequests = [];

    private PermissionRequestViewModel? latestPermission;

    /// <summary>The newest request still waiting for Approve / Deny, across all sessions.</summary>
    public PermissionRequestViewModel? LatestPermission
    {
        get => latestPermission;
        private set
        {
            if (SetProperty(ref latestPermission, value))
            {
                OnPropertyChanged(nameof(KeepPeekOpen));
            }
        }
    }

    public bool KeepPeekOpen => LatestPermission is not null;

    /// <summary>Removes Done sessions older than 30 min and any session older than 2 h.</summary>
    public void PruneStale()
    {
        var now = clock.Now;
        var removedAny = false;
        for (var i = Sessions.Count - 1; i >= 0; i--)
        {
            var session = Sessions[i];
            var age = now - session.UpdatedAt;
            var expired = session.Status == ClaudeSessionStatus.Done
                ? age > DoneMaxAge
                : age > AnyMaxAge;
            if (expired)
            {
                ClearPending(session);
                Sessions.RemoveAt(i);
                removedAny = true;
            }
        }

        if (removedAny)
        {
            RefreshDerivedState(newlyNeedingSession: null);
        }
    }

    /// <summary>Extracts a display project name from a working directory, falling back to session id.</summary>
    public static string ProjectNameFrom(string cwd, string sessionId)
    {
        if (!string.IsNullOrWhiteSpace(cwd))
        {
            var trimmed = cwd.Trim().TrimEnd('\\', '/');
            if (trimmed.Length > 0 && !trimmed.EndsWith(':'))
            {
                var sep = trimmed.LastIndexOfAny(['\\', '/']);
                var name = sep >= 0 ? trimmed[(sep + 1)..] : trimmed;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return name;
                }
            }
        }

        return string.IsNullOrWhiteSpace(sessionId) ? "Claude" : sessionId;
    }

    private void Dismiss(ClaudeSessionViewModel? session)
    {
        if (session is null || !Sessions.Contains(session))
        {
            return;
        }

        ClearPending(session);
        Sessions.Remove(session);

        RefreshDerivedState(newlyNeedingSession: null);
    }

    private void OnEventReceived(ClaudeHookEvent evt)
    {
        var agentKey = AppTileMatcher.CanonicalKey(evt.Agent);
        var existing = FindSession(agentKey, evt.SessionId);

        if (existing is not null && EndsTurn(evt.EventName))
        {
            // The turn moved on (or the terminal answered), so any open request is stale.
            ClearPending(existing);
        }

        if (evt.EventName == "SessionStart")
        {
            if (existing is null)
            {
                ApplyTransition(null, evt, ClaudeSessionStatus.Done, "Ready");
            }
            return;
        }

        if (evt.EventName == "SessionEnd")
        {
            if (existing is not null && Sessions.Remove(existing))
            {
                RefreshDerivedState(newlyNeedingSession: null);
            }
            return;
        }

        var transition = ResolveTransition(evt, existing);
        if (transition is null)
        {
            return;
        }

        ApplyTransition(existing, evt, transition.Value.Status, transition.Value.Detail);
    }

    private void OnPermissionRequested(PendingPermission pending)
    {
        if (pending.IsClosed)
        {
            return;
        }

        if (!IsApproveEnabled)
        {
            pending.TrySend("none");
            return;
        }

        // Same matching rule as hook events. Permission requests only come from Claude.
        var agentKey = AppTileMatcher.CanonicalKey("claude");
        var existing = FindSession(agentKey, pending.SessionId);
        var evt = new ClaudeHookEvent(
            pending.SessionId,
            pending.Cwd,
            "PermissionRequest",
            null,
            string.IsNullOrWhiteSpace(pending.ToolName) ? null : pending.ToolName,
            null,
            clock.Now);

        var row = new PermissionRequestViewModel(pending);
        if (row.IsFinished)
        {
            return;
        }

        var alerted = ApplyTransition(
            existing,
            evt,
            ClaudeSessionStatus.NeedsYou,
            FormatWithTool(evt.ToolName, "Approve", "Needs approval"),
            deferAlert: true);

        var session = FindSession(agentKey, pending.SessionId);
        if (session is null)
        {
            row.Answer("none");
            return;
        }

        EventHandler? onFinished = null;
        onFinished = (_, _) =>
        {
            row.Finished -= onFinished;
            session.PendingPermissions.Remove(row);
            openRequests.Remove(row);

            if (!clearingPending)
            {
                if (Sessions.Contains(session) && session.PendingPermissions.Count == 0)
                {
                    if (session.Status == ClaudeSessionStatus.NeedsYou)
                    {
                        session.Status = ClaudeSessionStatus.Working;
                        session.Detail = "Working";
                        session.UpdatedAt = clock.Now;
                        session.Sequence = ++nextSequence;
                    }

                    MoveSorted(session);
                }

                RefreshDerivedState(newlyNeedingSession: null);
            }

            LatestPermission = openRequests.Count > 0 ? openRequests[^1] : null;
        };
        row.Finished += onFinished;

        if (row.IsFinished)
        {
            row.Finished -= onFinished;
            if (Sessions.Contains(session) && session.PendingPermissions.Count == 0 && session.Status == ClaudeSessionStatus.NeedsYou)
            {
                session.Status = ClaudeSessionStatus.Working;
                session.Detail = "Working";
                session.UpdatedAt = clock.Now;
                session.Sequence = ++nextSequence;
                MoveSorted(session);
                RefreshDerivedState(newlyNeedingSession: null);
            }
            return;
        }

        session.PendingPermissions.Add(row);
        openRequests.Add(row);
        LatestPermission = row;

        if (alerted)
        {
            AlertUser();
        }
        else if (IsAlertingEnabled)
        {
            // Even when EventReceived already set NeedsYou (or another request arrived),
            // make sure the approval peek opens on the notch without chiming twice.
            PeekRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Answers every open request of the session "none" and removes its rows.</summary>
    private void ClearPending(ClaudeSessionViewModel session)
    {
        var wasClearing = clearingPending;
        clearingPending = true;
        try
        {
            var rows = session.PendingPermissions.ToArray();
            foreach (var row in rows)
            {
                row.Answer("none");
            }

            if (session.PendingPermissions.Count > 0)
            {
                session.PendingPermissions.Clear();
            }
        }
        finally
        {
            clearingPending = wasClearing;
        }
    }

    private static bool EndsTurn(string eventName) =>
        eventName is "Stop" or "StopFailure" or "SessionEnd" or "UserPromptSubmit";

    private static (ClaudeSessionStatus Status, string Detail)? ResolveTransition(
        ClaudeHookEvent evt,
        ClaudeSessionViewModel? existing) =>
        evt.EventName switch
        {
            "UserPromptSubmit" =>
                (ClaudeSessionStatus.Working, NonEmptyOr(evt.Message, "Working")),

            "PostToolUse" or "PostToolUseFailure" or "ElicitationResult" =>
                (ClaudeSessionStatus.Working, "Working"),

            "PreToolUse" =>
                (ClaudeSessionStatus.Working, FormatWithTool(evt.ToolName, "Running", "Working")),

            "PermissionRequest" =>
                (ClaudeSessionStatus.NeedsYou, FormatWithTool(evt.ToolName, "Approve", NonEmptyOr(evt.Message, "Needs approval"))),

            "Elicitation" =>
                (ClaudeSessionStatus.NeedsYou, NonEmptyOr(evt.Message, "Needs input")),

            "Notification" => ResolveNotification(evt, existing),

            "Stop" =>
                (ClaudeSessionStatus.Done, NonEmptyOr(evt.Message, "Finished")),

            "StopFailure" =>
                (ClaudeSessionStatus.NeedsYou, NonEmptyOr(evt.Message, "Stopped with error")),

            _ => null,
        };

    private static (ClaudeSessionStatus Status, string Detail)? ResolveNotification(
        ClaudeHookEvent evt,
        ClaudeSessionViewModel? existing) =>
        evt.NotificationType switch
        {
            "permission_prompt" =>
                (ClaudeSessionStatus.NeedsYou, NonEmptyOr(evt.Message, "Needs approval")),

            "elicitation_dialog" =>
                (ClaudeSessionStatus.NeedsYou, NonEmptyOr(evt.Message, "Needs input")),

            "idle_prompt" or "auth_success" => null,

            _ when !string.IsNullOrWhiteSpace(evt.Message) && existing?.Status == ClaudeSessionStatus.Working =>
                (ClaudeSessionStatus.NeedsYou, evt.Message),

            _ => null,
        };

    private bool ApplyTransition(
        ClaudeSessionViewModel? existing,
        ClaudeHookEvent evt,
        ClaudeSessionStatus nextStatus,
        string nextDetail,
        bool deferAlert = false)
    {
        var wasNeedsYou = existing is not null && existing.Status == ClaudeSessionStatus.NeedsYou;
        var becameNeedsYou = !wasNeedsYou && nextStatus == ClaudeSessionStatus.NeedsYou;
        var now = clock.Now;
        var seq = ++nextSequence;

        var isStop = string.Equals(evt.EventName, "Stop", StringComparison.Ordinal);

        ClaudeSessionViewModel session;
        if (existing is null)
        {
            var cwd = evt.Cwd ?? "";
            session = new ClaudeSessionViewModel(
                evt.SessionId,
                cwd,
                ProjectNameFrom(cwd, evt.SessionId),
                nextStatus,
                nextDetail,
                now,
                seq,
                evt.Agent,
                completedCount: isStop ? 1 : 0);
            InsertSorted(session);
        }
        else
        {
            session = existing;
            if (!string.IsNullOrWhiteSpace(evt.Cwd) && !string.Equals(session.Cwd, evt.Cwd, StringComparison.Ordinal))
            {
                session.Cwd = evt.Cwd;
                session.ProjectName = ProjectNameFrom(evt.Cwd, evt.SessionId);
            }

            session.Status = nextStatus;
            session.Detail = nextDetail;
            session.UpdatedAt = now;
            session.Sequence = seq;
            if (isStop)
            {
                session.CompletedCount++;
            }

            MoveSorted(session);
        }

        RefreshDerivedState(becameNeedsYou ? session : null);

        var shouldAlert = becameNeedsYou && IsAlertingEnabled;
        if (shouldAlert && !deferAlert)
        {
            AlertUser();
        }

        return shouldAlert;
    }

    private void AlertUser()
    {
        if (alertSoundOn())
        {
            sound.PlayChime();
        }

        PeekRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshDerivedState(ClaudeSessionViewModel? newlyNeedingSession)
    {
        ClaudeSessionViewModel? firstNeeding = null;
        var needingCount = 0;
        var allSameAgent = true;
        foreach (var session in Sessions)
        {
            if (NeedsAttention(session))
            {
                if (firstNeeding is null)
                {
                    firstNeeding = session;
                }
                else if (!string.Equals(firstNeeding.AgentKey, session.AgentKey, StringComparison.Ordinal))
                {
                    allSameAgent = false;
                }

                needingCount++;
            }
        }

        if (newlyNeedingSession is not null)
        {
            LatestPeek = newlyNeedingSession;
        }
        else if (LatestPeek is null || !Sessions.Contains(LatestPeek) || !NeedsAttention(LatestPeek))
        {
            LatestPeek = firstNeeding;
        }

        CollapsedText = needingCount switch
        {
            0 => "",
            1 => $"{firstNeeding!.ProjectName} needs you",
            _ => allSameAgent
                ? $"{firstNeeding!.AgentDisplayName} · {needingCount} need you"
                : $"AI · {needingCount} need you",
        };

        IsActive = needingCount > 0;
    }

    private ClaudeSessionViewModel? FindSession(string agentKey, string sessionId)
    {
        foreach (var session in Sessions)
        {
            if (string.Equals(session.AgentKey, agentKey, StringComparison.Ordinal)
                && string.Equals(session.SessionId, sessionId, StringComparison.Ordinal))
            {
                return session;
            }
        }

        return null;
    }

    private void InsertSorted(ClaudeSessionViewModel session)
    {
        for (var i = 0; i < Sessions.Count; i++)
        {
            if (CompareSessions(session, Sessions[i]) < 0)
            {
                Sessions.Insert(i, session);
                return;
            }
        }

        Sessions.Add(session);
    }

    private void MoveSorted(ClaudeSessionViewModel session)
    {
        var currentIndex = Sessions.IndexOf(session);
        if (currentIndex < 0)
        {
            return;
        }

        var targetIndex = 0;
        for (var i = 0; i < Sessions.Count; i++)
        {
            if (i == currentIndex)
            {
                continue;
            }

            if (CompareSessions(Sessions[i], session) < 0)
            {
                targetIndex++;
            }
        }

        if (targetIndex != currentIndex)
        {
            Sessions.Move(currentIndex, targetIndex);
        }
    }

    private static bool NeedsAttention(ClaudeSessionViewModel session) =>
        session.Status == ClaudeSessionStatus.NeedsYou || session.PendingPermissions.Count > 0;

    private static int CompareSessions(ClaudeSessionViewModel a, ClaudeSessionViewModel b)
    {
        var rankCmp = SessionRank(a).CompareTo(SessionRank(b));
        if (rankCmp != 0)
        {
            return rankCmp;
        }

        var timeCmp = b.UpdatedAt.CompareTo(a.UpdatedAt);
        if (timeCmp != 0)
        {
            return timeCmp;
        }

        return b.Sequence.CompareTo(a.Sequence);
    }

    private static int SessionRank(ClaudeSessionViewModel session) =>
        NeedsAttention(session) ? 0
        : session.Status == ClaudeSessionStatus.Working ? 1
        : 2;

    private static string FormatWithTool(string? toolName, string prefix, string fallback) =>
        string.IsNullOrWhiteSpace(toolName) ? fallback : $"{prefix} {toolName}";

    private static string NonEmptyOr(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;
}
