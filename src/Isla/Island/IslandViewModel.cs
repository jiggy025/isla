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
        AllWidgets = widgets.ToList();
        Widgets = new ObservableCollection<IWidget>(AllWidgets);
        foreach (var w in AllWidgets)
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

    /// <summary>Every widget Isla has, shown or not.</summary>
    public IReadOnlyList<IWidget> AllWidgets { get; }

    /// <summary>The widgets currently shown, in the user's order (see <see cref="SetVisibleWidgets"/>).</summary>
    public ObservableCollection<IWidget> Widgets { get; }

    /// <summary>
    /// Shows only these widgets, in this order (ids as in IWidget.Id; unknown ids
    /// are skipped). Keeps the selected page if it's still shown.
    /// </summary>
    public void SetVisibleWidgets(IReadOnlyList<string> orderedIds)
    {
        var selected = SelectedWidget;
        Widgets.Clear();
        foreach (var id in orderedIds)
        {
            var widget = AllWidgets.FirstOrDefault(w => w.Id == id);
            if (widget is not null && !Widgets.Contains(widget))
            {
                Widgets.Add(widget);
            }
        }

        var index = selected is null ? -1 : Widgets.IndexOf(selected);
        selectedIndex = -1; // force the change notification below
        SelectedIndex = Math.Max(index, 0);
        RecomputeCollapsedWidget();
    }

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

    public IWidget? SelectedWidget =>
        SelectedIndex >= 0 && SelectedIndex < Widgets.Count ? Widgets[SelectedIndex] : null;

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
        if (State is not (IslandState.Collapsed or IslandState.Peek) || !Widgets.Contains(widget))
        {
            return; // open, hidden, or the widget is switched off in settings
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
    /// accepts drops. Returns false when there is no such widget or the island is
    /// hidden (unless <paramref name="allowWakeFromHidden"/> is true).
    /// </summary>
    public bool BeginDrag(IReadOnlyList<string>? paths = null, bool allowWakeFromHidden = false)
    {
        var index = DropTargetIndex(paths);
        if (index < 0 || (State == IslandState.Hidden && !allowWakeFromHidden))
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
        var index = DropTargetIndex(paths);
        return index < 0 ? 0 : ((IFileDropTarget)Widgets[index]).AddPaths(paths);
    }

    private int DropTargetIndex(IReadOnlyList<string>? paths = null)
    {
        if (State == IslandState.Expanded
            && SelectedWidget is IFileDropTarget selectedDrop
            && (paths is null || selectedDrop.CanAccept(paths)))
        {
            return SelectedIndex;
        }

        var bestIndex = -1;
        var bestPriority = int.MinValue;
        for (var i = 0; i < Widgets.Count; i++)
        {
            if (Widgets[i] is IFileDropTarget dropTarget && (paths is null || dropTarget.CanAccept(paths)))
            {
                if (bestIndex < 0 || dropTarget.DropPriority > bestPriority)
                {
                    bestIndex = i;
                    bestPriority = dropTarget.DropPriority;
                }
            }
        }
        return bestIndex;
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
