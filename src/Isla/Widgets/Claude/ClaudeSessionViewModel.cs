using CommunityToolkit.Mvvm.ComponentModel;

namespace Isla.Widgets.Claude;

/// <summary>One Claude Code session shown in the expanded list and peek card.</summary>
public sealed class ClaudeSessionViewModel : ObservableObject
{
    public ClaudeSessionViewModel(
        string sessionId,
        string cwd,
        string projectName,
        ClaudeSessionStatus status,
        string detail,
        DateTimeOffset updatedAt,
        long sequence = 0)
    {
        SessionId = sessionId;
        this.cwd = cwd;
        this.projectName = projectName;
        this.status = status;
        this.detail = detail;
        this.updatedAt = updatedAt;
        Sequence = sequence;
    }

    public string SessionId { get; }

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
}
