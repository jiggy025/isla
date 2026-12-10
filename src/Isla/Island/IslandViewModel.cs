using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Settings;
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
        Widgets = new ObservableCollection<IWidget>(AllWidgets.Where(w => w.HasPage));
        // Until settings say otherwise, page-less widgets may alert (today's behaviour).
        foreach (var w in AllWidgets.Where(w => !w.HasPage))
        {
            alertOnly.Add(w);
        }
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
            if (State == IslandState.Expanded && FindPersistentPeekWidget() is { } persistent)
            {
                PeekWidget = persistent;
                SetState(IslandState.Peek);
            }
            else if (State is IslandState.Expanded or IslandState.Peek)
            {
                SetState(IslandState.Collapsed);
            }
        });
        HideForNowCommand = new RelayCommand(() =>
        {
            hiddenByIdle = false; // the user asked for quiet: no peeks until they bring it back
            SetState(IslandState.Hidden);
        });
        AutoHideCommand = new RelayCommand(() =>
        {
            if (State == IslandState.Collapsed)
            {
                hiddenByIdle = true; // only tucked away to save space: peeks may still show
                SetState(IslandState.Hidden);
            }
        });
        RestoreCommand = new RelayCommand(() =>
        {
            if (State != IslandState.Hidden)
            {
                return;
            }

            if (FindPersistentPeekWidget() is { } persistent)
            {
                peekFromHidden = false;
                PeekWidget = persistent;
                SetState(IslandState.Peek);
            }
            else
            {
                SetState(IslandState.Collapsed);
            }
        });
        NextWidgetCommand = new RelayCommand(() => Move(+1));
        PreviousWidgetCommand = new RelayCommand(() => Move(-1));
        SelectWidgetCommand = new RelayCommand<IWidget>(SelectWidget);

        RecomputeCollapsedWidget();
    }

    /// <summary>Every widget Isla has, shown or not.</summary>
    public IReadOnlyList<IWidget> AllWidgets { get; }

    // Page-less widgets currently allowed to take the pill and to peek.
    private readonly HashSet<IWidget> alertOnly = [];

    /// <summary>
    /// The page opened when you click the pill or a peek owned by a page-less widget
    /// (General, where AI sessions are listed). Falls back to the first page.
    /// </summary>
    public string PagelessTargetId { get; set; } = WidgetIds.Clock;

    /// <summary>
    /// Raised after the island opened because of a page-less widget, so App can tell the
    /// target page what to show (e.g. General opens that agent's session list).
    /// </summary>
    public event EventHandler<IWidget>? PagelessWidgetOpened;

    /// <summary>The widgets currently shown, in the user's order (see <see cref="SetVisibleWidgets"/>).</summary>
    public ObservableCollection<IWidget> Widgets { get; }

    /// <summary>
    /// Shows only these widgets as pages, in this order (ids as in IWidget.Id; unknown
    /// ids and page-less widgets are skipped). Keeps the selected page if it's still shown.
    /// </summary>
    /// <param name="alertOnlyIds">Page-less widgets allowed to take the collapsed pill and
    /// to peek (e.g. AI session alerts when switched on). Null keeps the current set.</param>
    public void SetVisibleWidgets(IReadOnlyList<string> orderedIds, IReadOnlyList<string>? alertOnlyIds = null)
    {
        var selected = SelectedWidget;
        Widgets.Clear();
        foreach (var id in orderedIds)
        {
            var widget = AllWidgets.FirstOrDefault(w => w.Id == id);
            if (widget is not null && widget.HasPage && !Widgets.Contains(widget))
            {
                Widgets.Add(widget);
            }
        }

        if (alertOnlyIds is not null)
        {
            alertOnly.Clear();
            foreach (var widget in AllWidgets)
            {
                if (!widget.HasPage && alertOnlyIds.Contains(widget.Id))
                {
                    alertOnly.Add(widget);
                }
            }
        }

        var index = selected is null ? -1 : Widgets.IndexOf(selected);
        selectedIndex = -1; // force the change notification below
        SelectedIndex = Math.Max(index, 0);
        RecomputeCollapsedWidget();
    }

    public IRelayCommand ExpandCommand { get; }
    public IRelayCommand CollapseCommand { get; }
    /// <summary>"Hide for now" (menu or pull-up): the user wants quiet, so peeks are ignored.</summary>
    public IRelayCommand HideForNowCommand { get; }

    /// <summary>
    /// The idle "auto-hide after" timer tucks the pill away. Looks the same as
    /// <see cref="HideForNowCommand"/>, but the user didn't ask for quiet, so peeks still show.
    /// </summary>
    public IRelayCommand AutoHideCommand { get; }

    public IRelayCommand RestoreCommand { get; }

    // True while Hidden only because of the idle timer (not "Hide for now").
    private bool hiddenByIdle;

    // True while a peek is showing that grew out of the auto-hidden bump,
    // so EndPeek tucks it away again instead of leaving a pill out.
    private bool peekFromHidden;
    public IRelayCommand NextWidgetCommand { get; }
    public IRelayCommand PreviousWidgetCommand { get; }
    public IRelayCommand<IWidget> SelectWidgetCommand { get; }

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
    /// the island open (don't yank their view) or chose "Hide for now" (they asked
    /// for quiet). Peeks DO show when the idle timer merely tucked the pill away.
    /// The window ends the peek after a few seconds by calling <see cref="EndPeek"/>.
    /// </summary>
    public void Peek(IWidget widget)
    {
        var autoHidden = State == IslandState.Hidden && hiddenByIdle;
        if (!(State is IslandState.Collapsed or IslandState.Peek || autoHidden)
            || !(Widgets.Contains(widget) || alertOnly.Contains(widget)))
        {
            return; // open, hidden for now, or the widget is switched off in settings
        }

        // Don't let a transient peek (e.g. next song or volume tweak) bury a pending approval prompt.
        if (State == IslandState.Peek
            && PeekWidget is IPeekSource { KeepPeekOpen: true }
            && !ReferenceEquals(PeekWidget, widget)
            && widget is not IPeekSource { KeepPeekOpen: true })
        {
            return;
        }

        if (State != IslandState.Peek)
        {
            peekFromHidden = autoHidden; // a peek that restarts keeps where it came from
        }
        PeekWidget = widget;
        State = IslandState.Peek;
        StateChanged?.Invoke(this, IslandState.Peek); // raised even when already peeking: restarts the timer
    }

    /// <summary>
    /// Peek time is over: shrink back to where it came from (the pill, or the tucked
    /// bump if the idle timer had hidden it), unless the user opened it meanwhile.
    /// </summary>
    public void EndPeek()
    {
        if (State == IslandState.Peek)
        {
            SetState(peekFromHidden ? IslandState.Hidden : IslandState.Collapsed);
        }
    }

    private void Expand()
    {
        // The pill or peek belongs to a page-less widget: open its target page instead.
        var source = State == IslandState.Peek ? PeekWidget : State == IslandState.Collapsed ? CollapsedWidget : null;
        if (source is { HasPage: false })
        {
            var target = Widgets.FirstOrDefault(w => w.Id == PagelessTargetId);
            SelectedIndex = target is null ? 0 : Widgets.IndexOf(target);
            SetState(IslandState.Expanded);
            PagelessWidgetOpened?.Invoke(this, source);
            return;
        }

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

    private void SelectWidget(IWidget? widget)
    {
        if (widget is null)
        {
            return;
        }
        var index = Widgets.IndexOf(widget);
        if (index >= 0)
        {
            SelectedIndex = index;
        }
    }

    private void OnWidgetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IWidget.IsActive) or nameof(IWidget.Priority))
        {
            RecomputeCollapsedWidget();
        }
    }

    private IWidget? FindPersistentPeekWidget() =>
        Widgets.Concat(alertOnly).FirstOrDefault(w => w is IPeekSource { KeepPeekOpen: true });

    private void RecomputeCollapsedWidget()
    {
        IWidget? best = null;
        // Pages first, then alert-only widgets, so on a tie a page keeps the pill.
        foreach (var w in Widgets.Concat(alertOnly))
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
