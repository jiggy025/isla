using CommunityToolkit.Mvvm.ComponentModel;
using Isla.Island;
using Isla.Widgets;

namespace Isla.Tests;

public class IslandViewModelTests
{
    private sealed class FakeWidget(string id, int priority, bool isActive) : ObservableObject, IWidget
    {
        private bool active = isActive;
        public string Id { get; } = id;
        public string Title => Id;
        public int Priority { get; } = priority;
        public bool IsActive { get => active; set => SetProperty(ref active, value); }
    }

    private static FakeWidget W(string id) => new(id, 10, true);

    private sealed class FakeDropWidget(
        string id = "drop",
        Func<IReadOnlyList<string>, bool>? canAccept = null,
        int dropPriority = 0)
        : ObservableObject, IWidget, IFileDropTarget
    {
        public List<string> Received { get; } = [];
        public string Id => id;
        public string Title => id;
        public int Priority => 0;
        public bool IsActive => false;
        public int DropPriority => dropPriority;

        public bool CanAccept(IReadOnlyList<string> paths) => canAccept?.Invoke(paths) ?? paths.Count > 0;

        public int AddPaths(IReadOnlyList<string> paths)
        {
            Received.AddRange(paths);
            return paths.Count;
        }
    }

    private sealed class FakePeekWidget() : ObservableObject, IWidget, IPeekSource
    {
        public event EventHandler? PeekRequested;
        public string Id => "peeker";
        public string Title => "Peeker";
        public int Priority => 0;
        public bool IsActive => false;
        public void RaisePeek() => PeekRequested?.Invoke(this, EventArgs.Empty);
    }

    [Fact]
    public void Peek_from_collapsed_shows_that_widget_then_EndPeek_collapses()
    {
        var vm = new IslandViewModel([W("clock"), W("media")]);
        var media = vm.Widgets[1];

        vm.Peek(media);
        Assert.Equal(IslandState.Peek, vm.State);
        Assert.Same(media, vm.PeekWidget);

        vm.EndPeek();
        Assert.Equal(IslandState.Collapsed, vm.State);
    }

    [Fact]
    public void Peek_is_ignored_when_expanded_or_hidden()
    {
        var vm = new IslandViewModel([W("a"), W("b")]);

        vm.ExpandCommand.Execute(null);
        vm.Peek(vm.Widgets[1]);
        Assert.Equal(IslandState.Expanded, vm.State);

        vm.HideForNowCommand.Execute(null);
        vm.Peek(vm.Widgets[1]);
        Assert.Equal(IslandState.Hidden, vm.State);
    }

    [Fact]
    public void Peek_from_auto_hidden_shows_then_tucks_away_again()
    {
        var vm = new IslandViewModel([W("clock"), W("media")]);
        var media = vm.Widgets[1];
        vm.AutoHideCommand.Execute(null);
        Assert.Equal(IslandState.Hidden, vm.State);

        vm.Peek(media);
        Assert.Equal(IslandState.Peek, vm.State);
        Assert.Same(media, vm.PeekWidget);

        vm.EndPeek();
        Assert.Equal(IslandState.Hidden, vm.State); // back where it was, not left out as a pill
    }

    [Fact]
    public void Peek_after_restoring_and_hiding_for_now_is_ignored()
    {
        var vm = new IslandViewModel([W("clock"), W("media")]);
        vm.AutoHideCommand.Execute(null);
        vm.RestoreCommand.Execute(null);
        vm.HideForNowCommand.Execute(null); // the user asked for quiet this time

        vm.Peek(vm.Widgets[1]);

        Assert.Equal(IslandState.Hidden, vm.State);
    }

    [Fact]
    public void Hiding_for_now_during_an_auto_hidden_peek_stays_quiet()
    {
        var vm = new IslandViewModel([W("clock"), W("media")]);
        vm.AutoHideCommand.Execute(null);
        vm.Peek(vm.Widgets[1]);

        vm.HideForNowCommand.Execute(null); // e.g. pulled the peek up into the edge
        vm.Peek(vm.Widgets[1]);

        Assert.Equal(IslandState.Hidden, vm.State);
    }

    [Fact]
    public void Clicking_an_auto_hidden_peek_opens_it_and_closing_gives_the_pill()
    {
        var vm = new IslandViewModel([W("clock"), W("media")]);
        vm.AutoHideCommand.Execute(null);
        vm.Peek(vm.Widgets[1]);

        vm.ExpandCommand.Execute(null);
        Assert.Equal(IslandState.Expanded, vm.State);
        Assert.Equal("media", vm.SelectedWidget?.Id);

        vm.CollapseCommand.Execute(null);
        Assert.Equal(IslandState.Collapsed, vm.State); // the idle timer tucks it again later
    }

    [Fact]
    public void Auto_hide_while_open_is_ignored()
    {
        var vm = new IslandViewModel([W("a")]);
        vm.ExpandCommand.Execute(null);

        vm.AutoHideCommand.Execute(null);

        Assert.Equal(IslandState.Expanded, vm.State);
    }

    [Fact]
    public void Expand_during_peek_opens_on_the_peeked_widget()
    {
        var vm = new IslandViewModel([W("a"), W("b")]);
        vm.Peek(vm.Widgets[1]);

        vm.ExpandCommand.Execute(null);

        Assert.Equal(IslandState.Expanded, vm.State);
        Assert.Equal(1, vm.SelectedIndex);
    }

    // Review fix: clicking the pill while it shows the song must open on the song,
    // not on whatever page was last viewed.
    [Fact]
    public void Expand_from_collapsed_opens_on_the_widget_the_pill_shows()
    {
        var clock = new FakeWidget("clock", 10, true);
        var media = new FakeWidget("media", 60, false);
        var launcher = new FakeWidget("launcher", 0, false);
        var vm = new IslandViewModel([clock, media, launcher]);
        vm.ExpandCommand.Execute(null);
        vm.PreviousWidgetCommand.Execute(null); // user wheels to the launcher (index 2)
        vm.CollapseCommand.Execute(null);

        media.IsActive = true; // music starts: the pill now shows the song
        vm.ExpandCommand.Execute(null);

        Assert.Same(media, vm.SelectedWidget);
    }

    [Fact]
    public void EndPeek_after_user_expanded_does_nothing()
    {
        var vm = new IslandViewModel([W("a")]);
        vm.Peek(vm.Widgets[0]);
        vm.ExpandCommand.Execute(null);

        vm.EndPeek();

        Assert.Equal(IslandState.Expanded, vm.State);
    }

    [Fact]
    public void Peek_while_peeking_swaps_widget_and_raises_StateChanged_again()
    {
        var vm = new IslandViewModel([W("a"), W("b")]);
        var raised = 0;
        vm.StateChanged += (_, s) => { if (s == IslandState.Peek) raised++; };

        vm.Peek(vm.Widgets[0]);
        vm.Peek(vm.Widgets[1]);

        Assert.Same(vm.Widgets[1], vm.PeekWidget);
        Assert.Equal(2, raised);
    }

    [Fact]
    public void PeekRequested_from_a_widget_triggers_peek()
    {
        var src = new FakePeekWidget();
        var vm = new IslandViewModel([W("a"), src]);

        src.RaisePeek();

        Assert.Same(src, vm.PeekWidget);
        Assert.Equal(IslandState.Peek, vm.State);
    }

    // ---- Stage 3b: chosen, ordered widgets ----

    // ---- Page-less, alert-only widgets (AI sessions merged into General) ----

    /// <summary>Like the AI sessions engine: no page, top priority, can peek.</summary>
    private sealed class FakePagelessWidget : ObservableObject, IWidget, IPeekSource
    {
        private bool active;
        private bool keepPeekOpen;
        public event EventHandler? PeekRequested;
        public string Id => "claude";
        public string Title => "AI sessions";
        public int Priority => 100;
        public bool HasPage => false;
        public bool IsActive { get => active; set => SetProperty(ref active, value); }
        public bool KeepPeekOpen { get => keepPeekOpen; set => SetProperty(ref keepPeekOpen, value); }
        public void RaisePeek() => PeekRequested?.Invoke(this, EventArgs.Empty);
    }

    private static (IslandViewModel Vm, FakePagelessWidget Ai) MakeWithPageless(bool alertsOn = true, params string[] pages)
    {
        var ai = new FakePagelessWidget();
        var vm = new IslandViewModel([W("clock"), W("media"), ai]);
        vm.SetVisibleWidgets(pages.Length > 0 ? pages : ["clock", "media", "claude"], alertsOn ? ["claude"] : []);
        return (vm, ai);
    }

    [Fact]
    public void Pageless_widget_never_becomes_a_page()
    {
        var (vm, _) = MakeWithPageless();

        Assert.Equal(["clock", "media"], vm.Widgets.Select(w => w.Id)); // listed as a page, still no page
    }

    [Fact]
    public void Alert_only_widget_takes_the_pill_by_priority()
    {
        var (vm, ai) = MakeWithPageless();

        ai.IsActive = true;

        Assert.Same(ai, vm.CollapsedWidget);
    }

    [Fact]
    public void Alert_only_widget_is_ignored_when_not_enabled()
    {
        var (vm, ai) = MakeWithPageless(alertsOn: false);

        ai.IsActive = true;
        ai.RaisePeek();

        Assert.NotSame(ai, vm.CollapsedWidget);
        Assert.Equal(IslandState.Collapsed, vm.State);
    }

    [Fact]
    public void Alert_only_widget_can_peek()
    {
        var (vm, ai) = MakeWithPageless();

        ai.RaisePeek();

        Assert.Equal(IslandState.Peek, vm.State);
        Assert.Same(ai, vm.PeekWidget);
    }

    [Fact]
    public void Opening_pageless_widget_selects_general_and_raises_event()
    {
        var (vm, ai) = MakeWithPageless(true, "media", "clock");
        var opened = new List<IWidget>();
        vm.PagelessWidgetOpened += (_, w) => opened.Add(w);

        ai.IsActive = true;                  // pill shows "needs you"
        vm.ExpandCommand.Execute(null);      // click the pill

        Assert.Equal(IslandState.Expanded, vm.State);
        Assert.Equal("clock", vm.SelectedWidget?.Id);
        Assert.Equal([ai], opened);

        vm.CollapseCommand.Execute(null);
        ai.RaisePeek();
        vm.ExpandCommand.Execute(null);      // click the peek
        Assert.Equal("clock", vm.SelectedWidget?.Id);
        Assert.Equal(2, opened.Count);
    }

    [Fact]
    public void Opening_pageless_widget_falls_back_to_first_page_without_general()
    {
        var (vm, ai) = MakeWithPageless(true, "media");

        ai.IsActive = true;
        vm.ExpandCommand.Execute(null);

        Assert.Equal(IslandState.Expanded, vm.State);
        Assert.Equal("media", vm.SelectedWidget?.Id);
    }

    [Fact]
    public void SetVisibleWidgets_orders_and_hides()
    {
        var vm = new IslandViewModel([W("a"), W("b"), W("c")]);

        vm.SetVisibleWidgets(["c", "a"]);

        Assert.Equal(["c", "a"], vm.Widgets.Select(w => w.Id));
        Assert.Equal(3, vm.AllWidgets.Count);
    }

    [Fact]
    public void Hidden_widget_never_takes_the_pill()
    {
        var clock = new FakeWidget("clock", 10, true);
        var timer = new FakeWidget("timer", 80, true);
        var vm = new IslandViewModel([clock, timer]);
        Assert.Same(timer, vm.CollapsedWidget);

        vm.SetVisibleWidgets(["clock"]);

        Assert.Same(clock, vm.CollapsedWidget);
    }

    [Fact]
    public void Peek_from_hidden_widget_is_ignored()
    {
        var src = new FakePeekWidget();
        var vm = new IslandViewModel([W("a"), src]);
        vm.SetVisibleWidgets(["a"]);

        src.RaisePeek();

        Assert.Equal(IslandState.Collapsed, vm.State);
    }

    [Fact]
    public void Selection_survives_reorder_and_falls_back_when_hidden()
    {
        var vm = new IslandViewModel([W("a"), W("b"), W("c")]);
        vm.NextWidgetCommand.Execute(null); // "b"

        vm.SetVisibleWidgets(["c", "b", "a"]);
        Assert.Equal("b", vm.SelectedWidget?.Id);

        vm.SetVisibleWidgets(["c", "a"]);
        Assert.Equal("c", vm.SelectedWidget?.Id); // fell back to the first
    }

    [Fact]
    public void Hidden_launcher_is_not_a_drop_target()
    {
        var vm = new IslandViewModel([W("a"), new FakeDropWidget()]);
        vm.SetVisibleWidgets(["a"]);

        Assert.False(vm.BeginDrag());
        Assert.Equal(0, vm.Drop([@"C:\x.exe"]));
    }

    [Fact]
    public void BeginDrag_expands_and_selects_the_drop_widget()
    {
        var drop = new FakeDropWidget();
        var vm = new IslandViewModel([W("clock"), drop]);

        Assert.True(vm.BeginDrag());

        Assert.Equal(IslandState.Expanded, vm.State);
        Assert.Same(drop, vm.SelectedWidget);
    }

    [Fact]
    public void BeginDrag_without_a_drop_widget_does_nothing()
    {
        var vm = new IslandViewModel([W("clock")]);

        Assert.False(vm.BeginDrag());
        Assert.Equal(IslandState.Collapsed, vm.State);
    }

    [Fact]
    public void BeginDrag_on_hidden_island_does_nothing()
    {
        var vm = new IslandViewModel([W("clock"), new FakeDropWidget()]);
        vm.HideForNowCommand.Execute(null);

        Assert.False(vm.BeginDrag());
        Assert.Equal(IslandState.Hidden, vm.State);
    }

    [Fact]
    public void Drop_forwards_paths_to_the_drop_widget()
    {
        var drop = new FakeDropWidget();
        var vm = new IslandViewModel([W("clock"), drop]);

        var added = vm.Drop([@"C:\a.exe", @"C:\b"]);

        Assert.Equal(2, added);
        Assert.Equal([@"C:\a.exe", @"C:\b"], drop.Received);
    }

    [Fact]
    public void Drop_prefers_selected_drop_target_when_expanded_and_routes_urls_via_CanAccept()
    {
        var shelf = new FakeDropWidget("shelf", paths => paths.Any(p => !p.StartsWith("https://", StringComparison.OrdinalIgnoreCase)));
        var launcher = new FakeDropWidget("launcher");
        var vm = new IslandViewModel([W("clock"), shelf, launcher]);

        // Dragging a file onto collapsed island opens Shelf (first matching target).
        Assert.True(vm.BeginDrag([@"C:\file.pdf"]));
        Assert.Same(shelf, vm.SelectedWidget);
        vm.CollapseCommand.Execute(null);

        // Dragging a URL onto collapsed island skips Shelf (CanAccept=false) and opens Launcher.
        Assert.True(vm.BeginDrag(["https://github.com/jiggy025/isla"]));
        Assert.Same(launcher, vm.SelectedWidget);
        Assert.Equal(1, vm.Drop(["https://github.com/jiggy025/isla"]));
        Assert.Single(launcher.Received);
        Assert.Empty(shelf.Received);

        // While already expanded on Launcher, dropping a file pins to Launcher instead of jumping to Shelf.
        Assert.Equal(1, vm.Drop([@"C:\app.exe"]));
        Assert.Equal(2, launcher.Received.Count);
        Assert.Empty(shelf.Received);
    }

    [Fact]
    public void Drop_prefers_higher_DropPriority_even_when_Launcher_comes_first_in_saved_widget_order()
    {
        var launcher = new FakeDropWidget("launcher", dropPriority: 0);
        var shelf = new FakeDropWidget("shelf", paths => paths.Any(p => !p.StartsWith("https://", StringComparison.OrdinalIgnoreCase)), dropPriority: 100);
        // Upgraded settings.json puts launcher BEFORE newly-appended shelf:
        var vm = new IslandViewModel([W("clock"), launcher, shelf]);

        Assert.True(vm.BeginDrag([@"C:\Folder"]));
        Assert.Same(shelf, vm.SelectedWidget);
        Assert.Equal(1, vm.Drop([@"C:\Folder"]));
        Assert.Single(shelf.Received);
        Assert.Empty(launcher.Received);
    }

    [Fact]
    public void BeginDrag_with_allowWakeFromHidden_expands_tucked_notch_into_drop_shelf()
    {
        var shelf = new FakeDropWidget("shelf", dropPriority: 100);
        var vm = new IslandViewModel([W("clock"), shelf]);
        vm.HideForNowCommand.Execute(null);
        Assert.Equal(IslandState.Hidden, vm.State);

        Assert.True(vm.BeginDrag([@"C:\Folder"], allowWakeFromHidden: true));
        Assert.Equal(IslandState.Expanded, vm.State);
        Assert.Same(shelf, vm.SelectedWidget);
    }

    [Fact]
    public void Collapsed_widget_is_highest_priority_active_one()
    {
        var clock = new FakeWidget("clock", 10, true);
        var timer = new FakeWidget("timer", 80, false);
        var vm = new IslandViewModel([clock, timer]);

        Assert.Same(clock, vm.CollapsedWidget);

        timer.IsActive = true; // raises PropertyChanged
        Assert.Same(timer, vm.CollapsedWidget);
    }

    [Fact]
    public void Equal_priority_tie_goes_to_earlier_widget()
    {
        var a = new FakeWidget("a", 10, true);
        var b = new FakeWidget("b", 10, true);

        Assert.Same(a, new IslandViewModel([a, b]).CollapsedWidget);
    }

    [Fact]
    public void Next_and_previous_wrap_around()
    {
        var vm = new IslandViewModel([W("a"), W("b"), W("c")]);

        vm.PreviousWidgetCommand.Execute(null);
        Assert.Equal(2, vm.SelectedIndex);
        Assert.Equal("c", vm.SelectedWidget?.Id);

        vm.NextWidgetCommand.Execute(null);
        Assert.Equal(0, vm.SelectedIndex);
    }

    [Fact]
    public void SelectWidgetCommand_jumps_to_widget_and_ignores_unknown_or_null()
    {
        var a = W("a");
        var b = W("b");
        var c = W("c");
        var hidden = W("hidden");
        var vm = new IslandViewModel([a, b, c, hidden]);
        vm.SetVisibleWidgets(["a", "b", "c"]);

        vm.SelectWidgetCommand.Execute(c);
        Assert.Same(c, vm.SelectedWidget);
        Assert.Equal(2, vm.SelectedIndex);

        vm.SelectWidgetCommand.Execute(a);
        Assert.Same(a, vm.SelectedWidget);
        Assert.Equal(0, vm.SelectedIndex);

        vm.SelectWidgetCommand.Execute(hidden);
        Assert.Same(a, vm.SelectedWidget);

        vm.SelectWidgetCommand.Execute(null);
        Assert.Same(a, vm.SelectedWidget);
    }

    [Fact]
    public void State_transitions_raise_StateChanged()
    {
        var vm = new IslandViewModel([W("a")]);
        var seen = new List<IslandState>();
        vm.StateChanged += (_, s) => seen.Add(s);

        vm.ExpandCommand.Execute(null);
        vm.CollapseCommand.Execute(null);
        vm.HideForNowCommand.Execute(null);
        vm.RestoreCommand.Execute(null);

        Assert.Equal([IslandState.Expanded, IslandState.Collapsed, IslandState.Hidden, IslandState.Collapsed], seen);
    }

    [Fact]
    public void Expand_while_hidden_is_ignored()
    {
        var vm = new IslandViewModel([W("a")]);
        vm.HideForNowCommand.Execute(null);

        vm.ExpandCommand.Execute(null);

        Assert.Equal(IslandState.Hidden, vm.State);
    }

    [Fact]
    public void Collapse_when_already_collapsed_raises_nothing()
    {
        var vm = new IslandViewModel([W("a")]);
        var count = 0;
        vm.StateChanged += (_, _) => count++;

        vm.CollapseCommand.Execute(null);

        Assert.Equal(0, count);
    }

    [Fact]
    public void Persistent_peek_is_not_displaced_by_transient_peek()
    {
        var (vm, ai) = MakeWithPageless();
        var media = vm.Widgets.Single(w => w.Id == "media");

        ai.IsActive = true;
        ai.KeepPeekOpen = true;
        ai.RaisePeek();
        Assert.Equal(IslandState.Peek, vm.State);
        Assert.Same(ai, vm.PeekWidget);

        vm.Peek(media);

        Assert.Equal(IslandState.Peek, vm.State);
        Assert.Same(ai, vm.PeekWidget);
    }

    [Fact]
    public void Collapse_and_restore_return_to_persistent_peek_while_action_is_pending()
    {
        var (vm, ai) = MakeWithPageless();
        ai.IsActive = true;
        ai.KeepPeekOpen = true;
        ai.RaisePeek();

        // Clicking the peek expands General; collapsing without answering returns to the approval peek.
        vm.ExpandCommand.Execute(null);
        Assert.Equal(IslandState.Expanded, vm.State);

        vm.CollapseCommand.Execute(null);
        Assert.Equal(IslandState.Peek, vm.State);
        Assert.Same(ai, vm.PeekWidget);

        // Explicit "Hide for now" still hides cleanly; restoring brings back the approval peek.
        vm.HideForNowCommand.Execute(null);
        Assert.Equal(IslandState.Hidden, vm.State);

        vm.RestoreCommand.Execute(null);
        Assert.Equal(IslandState.Peek, vm.State);
        Assert.Same(ai, vm.PeekWidget);

        // Once answered, EndPeek collapses cleanly (even after Restore).
        ai.KeepPeekOpen = false;
        vm.EndPeek();
        Assert.Equal(IslandState.Collapsed, vm.State);
    }
}
