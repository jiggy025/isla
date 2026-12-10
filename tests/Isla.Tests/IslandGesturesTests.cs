using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Isla.Interop;
using Isla.Island;

namespace Isla.Tests;

public class IslandGesturesTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, -3)] // hand jitter
    [InlineData(-3, 2)]
    public void Small_move_is_a_click(double dx, double dy) =>
        Assert.Equal(GestureResult.Click, IslandGestures.Classify(IslandState.Collapsed, dx, dy, released: true));

    [Fact]
    public void Drag_up_only_hides_when_collapsed_or_peeking()
    {
        Assert.Equal(GestureResult.HideUp, IslandGestures.Classify(IslandState.Collapsed, 0, -14, released: false));
        Assert.Equal(GestureResult.HideUp, IslandGestures.Classify(IslandState.Peek, 3, -20, released: false));
        Assert.Equal(GestureResult.None, IslandGestures.Classify(IslandState.Expanded, 0, -30, released: false));
        Assert.Equal(GestureResult.None, IslandGestures.Classify(IslandState.Hidden, 0, -30, released: false));
    }

    [Fact]
    public void Drag_down_on_bump_reveals()
    {
        Assert.Equal(GestureResult.RevealDown, IslandGestures.Classify(IslandState.Hidden, 0, 8, released: false));
        Assert.Equal(GestureResult.None, IslandGestures.Classify(IslandState.Collapsed, 0, 30, released: false));
    }

    [Fact]
    public void Small_drag_is_not_a_gesture_yet()
    {
        Assert.Equal(GestureResult.None, IslandGestures.Classify(IslandState.Hidden, 0, 6, released: false));
        Assert.Equal(GestureResult.None, IslandGestures.Classify(IslandState.Collapsed, 0, -10, released: false));
        Assert.Equal(GestureResult.None, IslandGestures.Classify(IslandState.Collapsed, 10, 0, released: true)); // sideways drag
    }

    [Fact]
    public void Hide_again_after_delay_only_when_not_hovered()
    {
        Assert.True(HoverPolicy.ShouldHideAgain(IslandState.Collapsed, mouseOver: false, TimeSpan.FromSeconds(5), seconds: 5));
        Assert.False(HoverPolicy.ShouldHideAgain(IslandState.Collapsed, mouseOver: true, TimeSpan.FromSeconds(9), seconds: 5));
        Assert.False(HoverPolicy.ShouldHideAgain(IslandState.Collapsed, mouseOver: false, TimeSpan.FromSeconds(4), seconds: 5));
        Assert.False(HoverPolicy.ShouldHideAgain(IslandState.Expanded, mouseOver: false, TimeSpan.FromSeconds(9), seconds: 5));
    }

    [Fact]
    public void Peek_stays_open_while_hovered_or_dragged()
    {
        Assert.True(HoverPolicy.ShouldEndPeek(mouseOver: false, dragging: false));
        Assert.False(HoverPolicy.ShouldEndPeek(mouseOver: true, dragging: false));
        Assert.False(HoverPolicy.ShouldEndPeek(mouseOver: false, dragging: true));
    }

    [Fact]
    public void Peek_lingers_briefly_after_the_mouse_leaves() =>
        Assert.True(HoverPolicy.PeekLingerAfterHover < HoverPolicy.PeekDuration);

    [Fact]
    public void Hide_again_off_when_zero() =>
        Assert.False(HoverPolicy.ShouldHideAgain(IslandState.Collapsed, mouseOver: false, TimeSpan.FromHours(1), seconds: 0));

    [Theory]
    [InlineData(IslandState.Collapsed, 3, true)]
    [InlineData(IslandState.Collapsed, 1, true)]
    [InlineData(IslandState.Collapsed, 0, false)]
    [InlineData(IslandState.Expanded, 3, false)]
    [InlineData(IslandState.Peek, 3, false)]
    [InlineData(IslandState.Hidden, 3, false)]
    public void ShouldArmAutoHide_arms_on_collapsed_whenever_timeout_positive(
        IslandState state,
        int seconds,
        bool expected)
    {
        Assert.Equal(expected, HoverPolicy.ShouldArmAutoHide(state, seconds));
    }

    [Fact]
    public void Notch_drag_up_hides_while_down_or_sideways_detaches_to_free_drag()
    {
        Assert.Equal(
            DragStartAction.HideUp,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Notch, dxDip: 0, dyDip: -14, released: false));
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Notch, dxDip: 0, dyDip: 10, released: false));
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Notch, dxDip: 14, dyDip: 0, released: false));
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Peek, IslandShape.Notch, dxDip: -15, dyDip: 2, released: false));
        Assert.Equal(
            DragStartAction.Click,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Notch, dxDip: 2, dyDip: 2, released: true));
    }

    [Fact]
    public void Floating_drag_starts_free_drag_in_any_direction_and_never_hides_up()
    {
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Floating, dxDip: 0, dyDip: -20, released: false));
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Floating, dxDip: 5, dyDip: 0, released: false));
        Assert.Equal(
            DragStartAction.Click,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Floating, dxDip: 1, dyDip: -1, released: true));
    }

    [Fact]
    public void Expanded_header_drag_detaches_or_moves_but_never_clicks_or_hides()
    {
        Assert.Equal(
            DragStartAction.None,
            IslandDragRules.ClassifyDragStart(IslandState.Expanded, IslandShape.Notch, dxDip: 0, dyDip: -25, released: false));
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Expanded, IslandShape.Notch, dxDip: 0, dyDip: 12, released: false));
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Expanded, IslandShape.Floating, dxDip: 0, dyDip: -6, released: false));
        Assert.Equal(
            DragStartAction.None,
            IslandDragRules.ClassifyDragStart(IslandState.Expanded, IslandShape.Floating, dxDip: 1, dyDip: 1, released: true));
    }

    [Fact]
    public void Magnetic_snap_uses_hysteresis_and_respects_canSnap_gate()
    {
        Assert.False(IslandDragRules.ShouldSnapToNotch(pillTopLocalDip: 10, currentlySnapped: false, canSnap: false));
        Assert.False(IslandDragRules.ShouldSnapToNotch(pillTopLocalDip: 25, currentlySnapped: false, canSnap: true));
        Assert.True(IslandDragRules.ShouldSnapToNotch(pillTopLocalDip: 24, currentlySnapped: false, canSnap: true));
        Assert.True(IslandDragRules.ShouldSnapToNotch(pillTopLocalDip: 35, currentlySnapped: true, canSnap: true));
        Assert.False(IslandDragRules.ShouldSnapToNotch(pillTopLocalDip: 44, currentlySnapped: true, canSnap: true));
    }

    [Fact]
    public void FindMonitorAtPoint_matches_containing_or_nearest_monitor()
    {
        var primary = new MonitorInfo(@"\\.\DISPLAY1", new Int32Rect(0, 0, 1920, 1080), true, 1.0);
        var secondary = new MonitorInfo(@"\\.\DISPLAY2", new Int32Rect(1920, 0, 1280, 720), false, 1.0);

        Assert.Same(primary, IslandDragRules.FindMonitorAtPoint([primary, secondary], 500, 200, secondary));
        Assert.Same(secondary, IslandDragRules.FindMonitorAtPoint([primary, secondary], 2200, 100, primary));
        Assert.Same(secondary, IslandDragRules.FindMonitorAtPoint([primary, secondary], 2200, 900, primary));
        Assert.Same(primary, IslandDragRules.FindMonitorAtPoint([], 500, 200, primary));
    }

    [Theory]
    [InlineData(false, 0x01)]
    [InlineData(true, 0x02)]
    public void PrimaryMouseButtonVirtualKey_respects_windows_button_swap(bool swapped, int expectedVk) =>
        Assert.Equal(expectedVk, IslandDragRules.PrimaryMouseButtonVirtualKey(swapped));

    [Fact]
    public void Auto_hide_is_skipped_while_floating()
    {
        Assert.False(HoverPolicy.ShouldArmAutoHide(IslandState.Collapsed, seconds: 3, shape: IslandShape.Floating));
        Assert.False(HoverPolicy.ShouldHideAgain(IslandState.Collapsed, mouseOver: false, TimeSpan.FromSeconds(10), seconds: 3, shape: IslandShape.Floating));

        Assert.True(HoverPolicy.ShouldArmAutoHide(IslandState.Collapsed, seconds: 3, shape: IslandShape.Notch));
        Assert.True(HoverPolicy.ShouldHideAgain(IslandState.Collapsed, mouseOver: false, TimeSpan.FromSeconds(3), seconds: 3, shape: IslandShape.Notch));
    }

    [Theory]
    [InlineData(IslandShape.Notch, IslandShape.Floating, IslandState.Hidden, true)]
    [InlineData(IslandShape.Floating, IslandShape.Floating, IslandState.Hidden, false)]
    [InlineData(IslandShape.Floating, IslandShape.Notch, IslandState.Hidden, false)]
    [InlineData(IslandShape.Notch, IslandShape.Floating, IslandState.Collapsed, false)]
    [InlineData(IslandShape.Notch, IslandShape.Floating, IslandState.Expanded, false)]
    public void ShouldRevealOnShapeChange_only_unhides_when_switching_to_floating_from_hidden(
        IslandShape previousShape,
        IslandShape newShape,
        IslandState state,
        bool expected)
    {
        Assert.Equal(expected, HoverPolicy.ShouldRevealOnShapeChange(previousShape, newShape, state));
    }

    [Fact]
    public void ResolveCommittedMonitorDeviceName_saves_target_when_dragged_to_another_monitor()
    {
        var primary2 = new MonitorInfo(@"\\.\DISPLAY2", new Int32Rect(0, 0, 1920, 1080), true, 1.0);
        var secondary1 = new MonitorInfo(@"\\.\DISPLAY1", new Int32Rect(1920, 0, 1920, 1080), false, 1.0);

        // Dragging from Primary (saved as null) onto Secondary saves Secondary's device name.
        Assert.Equal(
            @"\\.\DISPLAY1",
            IslandDragRules.ResolveCommittedMonitorDeviceName(null, primary2.DeviceName, secondary1));

        // Dragging within Primary while saved as null keeps null ("Primary monitor").
        Assert.Null(
            IslandDragRules.ResolveCommittedMonitorDeviceName(null, primary2.DeviceName, primary2));

        // Dragging from Secondary onto Primary when saved was null still records Primary explicitly.
        Assert.Equal(
            @"\\.\DISPLAY2",
            IslandDragRules.ResolveCommittedMonitorDeviceName(null, secondary1.DeviceName, primary2));

        // Dragging from Secondary onto Primary when saved was Secondary records Primary.
        Assert.Equal(
            @"\\.\DISPLAY2",
            IslandDragRules.ResolveCommittedMonitorDeviceName(secondary1.DeviceName, secondary1.DeviceName, primary2));
    }

    [Theory]
    [InlineData(IslandState.Expanded, Key.Left, ModifierKeys.None, false, false, PageKeyAction.PreviousPage)]
    [InlineData(IslandState.Expanded, Key.Right, ModifierKeys.None, false, false, PageKeyAction.NextPage)]
    [InlineData(IslandState.Expanded, Key.Up, ModifierKeys.None, false, false, PageKeyAction.None)]
    [InlineData(IslandState.Collapsed, Key.Right, ModifierKeys.None, false, false, PageKeyAction.None)]
    [InlineData(IslandState.Peek, Key.Left, ModifierKeys.None, false, false, PageKeyAction.None)]
    [InlineData(IslandState.Hidden, Key.Right, ModifierKeys.None, false, false, PageKeyAction.None)]
    [InlineData(IslandState.Expanded, Key.Right, ModifierKeys.Control, false, false, PageKeyAction.None)]
    [InlineData(IslandState.Expanded, Key.Left, ModifierKeys.None, true, false, PageKeyAction.None)]
    [InlineData(IslandState.Expanded, Key.Right, ModifierKeys.None, false, true, PageKeyAction.None)]
    public void ClassifyPageKey_switches_pages_only_when_expanded_unmodified_and_outside_inputs(
        IslandState state,
        Key key,
        ModifierKeys modifiers,
        bool inputFocused,
        bool dragging,
        PageKeyAction expected)
    {
        Assert.Equal(
            expected,
            IslandKeyboardRules.ClassifyPageKey(state, key, modifiers, inputFocused, dragging));
    }

    [Fact]
    public void IsTextOrRangeInput_protects_text_boxes_and_sliders_but_not_buttons()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Assert.True(IslandKeyboardRules.IsTextOrRangeInput(new TextBox()));
                Assert.True(IslandKeyboardRules.IsTextOrRangeInput(new RichTextBox()));
                Assert.True(IslandKeyboardRules.IsTextOrRangeInput(new PasswordBox()));
                Assert.True(IslandKeyboardRules.IsTextOrRangeInput(new Slider()));
                Assert.False(IslandKeyboardRules.IsTextOrRangeInput(new Button()));
                Assert.False(IslandKeyboardRules.IsTextOrRangeInput(new TextBlock()));
                Assert.False(IslandKeyboardRules.IsTextOrRangeInput(null));

                // Lists and dropdowns use Left/Right/Up/Down to move their selection.
                Assert.True(IslandKeyboardRules.IsTextOrRangeInput(new ListBox()));
                Assert.True(IslandKeyboardRules.IsTextOrRangeInput(new ComboBox()));
                var row = new TextBlock();
                new ListBox().Items.Add(row); // an element inside a list (logical child)
                Assert.True(IslandKeyboardRules.IsTextOrRangeInput(row));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw failure;
        }
    }

    [Fact]
    public void ShouldEndPeek_returns_false_while_keepOpen_is_true()
    {
        Assert.True(HoverPolicy.ShouldEndPeek(mouseOver: false, dragging: false));
        Assert.True(HoverPolicy.ShouldEndPeek(mouseOver: false, dragging: false, keepOpen: false));
        Assert.False(HoverPolicy.ShouldEndPeek(mouseOver: false, dragging: false, keepOpen: true));
    }
}
