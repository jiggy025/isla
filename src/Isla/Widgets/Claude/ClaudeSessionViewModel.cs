using CommunityToolkit.Mvvm.ComponentModel;
using Isla.Widgets.General;

namespace Isla.Widgets.Claude;

/// <summary>One AI session (Claude Code, Antigravity, or generic hook) shown in the expanded list and peek card.</summary>
public sealed class ClaudeSessionViewModel : ObservableObject
{
    public ClaudeSessionViewModel(
        string sessionId,
        string cwd,
        string projectName,
        ClaudeSessionStatus status,
        string detail,
        DateTimeOffset updatedAt,
        long sequence = 0,
        string agent = "claude")
    {
        SessionId = sessionId;
        Agent = string.IsNullOrWhiteSpace(agent) ? "claude" : agent.Trim();
        AgentKey = AppTileMatcher.CanonicalKey(Agent);
        AgentDisplayName = FormatAgentDisplayName(Agent, AgentKey);
        this.cwd = cwd;
        this.projectName = projectName;
        this.status = status;
        this.detail = detail;
        this.updatedAt = updatedAt;
        Sequence = sequence;
    }

    public string SessionId { get; }
    public string Agent { get; }
    public string AgentKey { get; }
    public string AgentDisplayName { get; }

    private string cwd;
    public string Cwd { get => cwd; internal set => SetProperty(ref cwd, value); }

    private string projectName;
    public string ProjectName { get => projectName; internal set => SetProperty(ref projectName, value); }

    private ClaudeSessionStatus status;
    public ClaudeSessionStatus Status
    {
        get => status;
        internal set
        {
            if (SetProperty(ref status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(IsNeedsYou));
                OnPropertyChanged(nameof(IsWorking));
                OnPropertyChanged(nameof(IsDone));
            }
        }
    }

    public string StatusText => Status switch
    {
        ClaudeSessionStatus.NeedsYou => "Needs you",
        ClaudeSessionStatus.Working => "Working",
        _ => "Done",
    };

    private string detail;
    public string Detail { get => detail; internal set => SetProperty(ref detail, value); }

    private DateTimeOffset updatedAt;
    public DateTimeOffset UpdatedAt { get => updatedAt; internal set => SetProperty(ref updatedAt, value); }

    public bool IsNeedsYou => Status == ClaudeSessionStatus.NeedsYou;
    public bool IsWorking => Status == ClaudeSessionStatus.Working;
    public bool IsDone => Status == ClaudeSessionStatus.Done;

    internal long Sequence { get; set; }

    internal static string FormatAgentDisplayName(string agent, string agentKey) => agentKey switch
    {
        "claude" => "Claude",
        "antigravity" => "Antigravity",
        "codex" => "Codex",
        "orca" => "Orca",
        "cursor" => "Cursor",
        "openclaw" => "OpenClaw",
        _ => string.IsNullOrWhiteSpace(agent)
            ? "AI"
            : char.ToUpperInvariant(agent[0]) + agent[1..],
    };
}
