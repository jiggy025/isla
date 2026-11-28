using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Widgets;

namespace Isla.Island;

/// <summary>
/// The island's "brain": which state it's in, which widget shows in the collapsed
/// pill, and which widget is selected when expanded. No WPF window code here,
/// so all of it is unit-tested; IslandWindow just reacts to it.
/// </summary>
public sealed class IslandViewModel : ObservableObject
{
    public IslandViewModel(IEnumerable<IWidget> widgets)
    {
        Widgets = new ObservableCollection<IWidget>(widgets);
        foreach (var w in Widgets)
        {
            // Observer pattern: when a widget's IsActive/Priority changes,
            // re-decide who owns the collapsed pill.
            w.PropertyChanged += OnWidgetPropertyChanged;

            // Widgets that can ask for a peek (e.g. a new song) get wired up here.
            if (w is IPeekSource peeker)
            {
                var widget = w;
                peeker.PeekRequested += (_, _) => Peek(widget);
            }
        }

        ExpandCommand = new RelayCommand(Expand);
        CollapseCommand = new RelayCommand(() =>
        {
            if (State is IslandState.Expanded or IslandState.Peek)
            {
                SetState(IslandState.Collapsed);
            }
        });
        HideForNowCommand = new RelayCommand(() => SetState(IslandState.Hidden));
        RestoreCommand = new RelayCommand(() => { if (State == IslandState.Hidden) SetState(IslandState.Collapsed); });
        NextWidgetCommand = new RelayCommand(() => Move(+1));
        PreviousWidgetCommand = new RelayCommand(() => Move(-1));

        RecomputeCollapsedWidget();
    }

    public ObservableCollection<IWidget> Widgets { get; }

    public IRelayCommand ExpandCommand { get; }
    public IRelayCommand CollapseCommand { get; }
    public IRelayCommand HideForNowCommand { get; }
    public IRelayCommand RestoreCommand { get; }
    public IRelayCommand NextWidgetCommand { get; }
    public IRelayCommand PreviousWidgetCommand { get; }

    /// <summary>Raised after every real state change; the window animates on it.</summary>
    public event EventHandler<IslandState>? StateChanged;

    private IslandState state = IslandState.Collapsed;
    public IslandState State { get => state; private set => SetProperty(ref state, value); }

    private int selectedIndex;
    public int SelectedIndex
    {
        get => selectedIndex;
        private set
        {
            if (SetProperty(ref selectedIndex, value))
            {
                OnPropertyChanged(nameof(SelectedWidget));
            }
        }
    }

    public IWidget? SelectedWidget => Widgets.Count == 0 ? null : Widgets[SelectedIndex];

    private IWidget? collapsedWidget;
    public IWidget? CollapsedWidget { get => collapsedWidget; private set => SetProperty(ref collapsedWidget, value); }

    private IWidget? peekWidget;
    /// <summary>The widget shown while <see cref="IslandState.Peek"/>.</summary>
    public IWidget? PeekWidget { get => peekWidget; private set => SetProperty(ref peekWidget, value); }

    /// <summary>
    /// Briefly grow to show <paramref name="widget"/>. Ignored while the user has
    /// the island open (don't yank their view) or hidden (they asked for quiet).
    /// The window ends the peek after a few seconds by calling <see cref="EndPeek"/>.
    /// </summary>
    public void Peek(IWidget widget)
    {
        if (State is not (IslandState.Collapsed or IslandState.Peek))
        {
            return;
        }

        PeekWidget = widget;
        State = IslandState.Peek;
        StateChanged?.Invoke(this, IslandState.Peek); // raised even when already peeking: restarts the timer
    }

    /// <summary>Peek time is over: shrink back, unless the user opened it meanwhile.</summary>
    public void EndPeek()
    {
        if (State == IslandState.Peek)
        {
            SetState(IslandState.Collapsed);
        }
    }

    private void Expand()
    {
        if (State == IslandState.Peek && PeekWidget is not null)
        {
            // Clicking a peek opens the island on what it was showing.
            var index = Widgets.IndexOf(PeekWidget);
            if (index >= 0)
            {
                SelectedIndex = index;
            }
            SetState(IslandState.Expanded);
        }
        else if (State == IslandState.Collapsed)
        {
            // Open on what the pill is showing (e.g. the song), not the last page viewed.
            var index = CollapsedWidget is null ? -1 : Widgets.IndexOf(CollapsedWidget);
            if (index >= 0)
            {
                SelectedIndex = index;
            }
            SetState(IslandState.Expanded);
        }
    }

    /// <summary>
    /// Something is being dragged over the island: open it on the widget that
    /// accepts drops. Returns false when there is no such widget or the island is hidden.
    /// </summary>
    public bool BeginDrag()
    {
        var index = DropTargetIndex();
        if (index < 0 || State == IslandState.Hidden)
        {
            return false;
        }

        SelectedIndex = index;
        SetState(IslandState.Expanded);
        return true;
    }

    /// <summary>Hands dropped paths/links to the drop widget. Returns how many were added.</summary>
    public int Drop(IReadOnlyList<string> paths)
    {
        var index = DropTargetIndex();
        return index < 0 ? 0 : ((IFileDropTarget)Widgets[index]).AddPaths(paths);
    }

    private int DropTargetIndex()
    {
        for (var i = 0; i < Widgets.Count; i++)
        {
            if (Widgets[i] is IFileDropTarget)
            {
                return i;
            }
        }
        return -1;
    }

    private void SetState(IslandState next)
    {
        if (State == next)
        {
            return;
        }
        State = next;
        StateChanged?.Invoke(this, next);
    }

    private void Move(int delta)
    {
        if (Widgets.Count == 0)
        {
            return;
        }
        // "+ Count" before "%" keeps the result positive when going left from 0.
        SelectedIndex = (SelectedIndex + delta + Widgets.Count) % Widgets.Count;
    }

    private void OnWidgetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IWidget.IsActive) or nameof(IWidget.Priority))
        {
            RecomputeCollapsedWidget();
        }
    }

    private void RecomputeCollapsedWidget()
    {
        IWidget? best = null;
        foreach (var w in Widgets)
        {
            // Strictly greater, so on a tie the earlier widget keeps the pill.
            if (w.IsActive && (best is null || w.Priority > best.Priority))
            {
                best = w;
            }
        }
        CollapsedWidget = best;
    }
}
