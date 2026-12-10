using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Isla.Interop;

namespace Isla.Island;

public enum GestureResult
{
    /// <summary>Not a gesture (yet): keep watching the mouse.</summary>
    None,

    /// <summary>Released without really moving: a normal click.</summary>
    Click,

    /// <summary>Pulled up into the top edge: hide.</summary>
    HideUp,

    /// <summary>Pulled the hidden bump down: bring it back.</summary>
    RevealDown,
}

public enum DragStartAction
{
    None,
    Click,
    HideUp,
    RevealDown,
    BeginFreeDrag,
}

/// <summary>
/// The drag rules as a pure function: the window just reports how far the mouse
/// moved since the button went down. Keeping the rules here (not in mouse event
/// code) is what lets them be unit-tested without a mouse.
/// </summary>
public static class IslandGestures
{
    public const double ClickSlop = 4;   // smaller moves than this are hand jitter
    public const double HideDistance = 14;
    public const double RevealDistance = 8;

    /// <param name="dx">Horizontal movement in DIPs since mouse down.</param>
    /// <param name="dy">Vertical movement in DIPs; negative = up.</param>
    /// <param name="released">True when the mouse button was just released.</param>
    public static GestureResult Classify(IslandState state, double dx, double dy, bool released)
    {
        if (dy <= -HideDistance && state is IslandState.Collapsed or IslandState.Peek)
        {
            return GestureResult.HideUp; // never while expanded: you might be dragging a slider
        }
        if (dy >= RevealDistance && state == IslandState.Hidden)
        {
            return GestureResult.RevealDown;
        }
        if (released && Math.Abs(dx) < ClickSlop && Math.Abs(dy) < ClickSlop)
        {
            return GestureResult.Click;
        }
        return GestureResult.None;
    }
}

/// <summary>
/// Pure drag-detach, magnetic top-edge docking, and multi-monitor lookup rules.
/// </summary>
public static class IslandDragRules
{
    public const double DetachDownDistance = 10;
    public const double DetachSideDistance = 14;
    public const double DockSnapEnterDip = 24;
    public const double DockSnapExitDip = 44;

    public static DragStartAction ClassifyDragStart(
        IslandState state,
        IslandShape shape,
        double dxDip,
        double dyDip,
        bool released)
    {
        if (state == IslandState.Hidden)
        {
            if (dyDip >= IslandGestures.RevealDistance)
            {
                return DragStartAction.RevealDown;
            }
            return released && Math.Abs(dxDip) < IslandGestures.ClickSlop && Math.Abs(dyDip) < IslandGestures.ClickSlop
                ? DragStartAction.Click
                : DragStartAction.None;
        }

        if (shape == IslandShape.Notch)
        {
            if (state is IslandState.Collapsed or IslandState.Peek
                && dyDip <= -IslandGestures.HideDistance
                && Math.Abs(dxDip) < DetachSideDistance)
            {
                return DragStartAction.HideUp;
            }

            if (dyDip >= DetachDownDistance || Math.Abs(dxDip) >= DetachSideDistance)
            {
                return DragStartAction.BeginFreeDrag;
            }

            return released
                && state != IslandState.Expanded
                && Math.Abs(dxDip) < IslandGestures.ClickSlop
                && Math.Abs(dyDip) < IslandGestures.ClickSlop
                ? DragStartAction.Click
                : DragStartAction.None;
        }

        // Floating: dragging past ClickSlop in any direction starts free drag.
        if (Math.Abs(dxDip) >= IslandGestures.ClickSlop || Math.Abs(dyDip) >= IslandGestures.ClickSlop)
        {
            return DragStartAction.BeginFreeDrag;
        }

        return released && state != IslandState.Expanded
            ? DragStartAction.Click
            : DragStartAction.None;
    }

    /// <summary>
    /// Hysteresis check for magnetic top-edge docking: enters at &lt;= 24 DIPs from the
    /// monitor's top edge and stays snapped until pulled down to &gt;= 44 DIPs.
    /// </summary>
    public static bool ShouldSnapToNotch(double pillTopLocalDip, bool currentlySnapped, bool canSnap)
    {
        if (!canSnap)
        {
            return false;
        }

        return currentlySnapped
            ? pillTopLocalDip < DockSnapExitDip
            : pillTopLocalDip <= DockSnapEnterDip;
    }

    public static MonitorInfo FindMonitorAtPoint(
        IReadOnlyList<MonitorInfo> monitors,
        int cursorX,
        int cursorY,
        MonitorInfo fallback)
    {
        if (monitors.Count == 0)
        {
            return fallback;
        }

        MonitorInfo? nearest = null;
        var bestDistSq = double.MaxValue;

        foreach (var m in monitors)
        {
            var r = m.BoundsPx;
            var right = r.X + r.Width;
            var bottom = r.Y + r.Height;

            if (cursorX >= r.X && cursorX < right && cursorY >= r.Y && cursorY < bottom)
            {
                return m;
            }

            var clampedX = Math.Clamp(cursorX, r.X, Math.Max(r.X, right - 1));
            var clampedY = Math.Clamp(cursorY, r.Y, Math.Max(r.Y, bottom - 1));
            var dx = (double)(cursorX - clampedX);
            var dy = (double)(cursorY - clampedY);
            var distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                nearest = m;
            }
        }

        return nearest ?? fallback;
    }

    /// <summary>Returns the physical Win32 virtual-key code for the user's primary mouse button.</summary>
    public static int PrimaryMouseButtonVirtualKey(bool buttonsSwapped) =>
        buttonsSwapped ? 0x02 : 0x01;

    /// <summary>
    /// Decides what <c>MonitorDeviceName</c> to save after a drag finishes.
    /// Keeps <c>null</c> ("Primary monitor") only when the user stayed on the same primary monitor;
    /// dragging onto any other monitor saves that monitor's device name explicitly.
    /// </summary>
    public static string? ResolveCommittedMonitorDeviceName(
        string? savedDeviceName,
        string? previousMonitorDeviceName,
        MonitorInfo committedMonitor)
    {
        var stayedOnSameMonitor = previousMonitorDeviceName is null
            || string.Equals(previousMonitorDeviceName, committedMonitor.DeviceName, StringComparison.OrdinalIgnoreCase);
        return committedMonitor.IsPrimary && savedDeviceName is null && stayedOnSameMonitor
            ? null
            : committedMonitor.DeviceName;
    }
}

/// <summary>When to tuck the island away again after it was brought back or became idle.</summary>
public static class HoverPolicy
{
    /// <summary>True when the idle auto-hide countdown should be armed (only while docked as Notch).</summary>
    public static bool ShouldArmAutoHide(IslandState state, int seconds, IslandShape shape = IslandShape.Notch) =>
        seconds > 0 && state == IslandState.Collapsed && shape == IslandShape.Notch;

    /// <param name="seconds">The "auto-hide after" setting; 0 = off.</param>
    public static bool ShouldHideAgain(
        IslandState state,
        bool mouseOver,
        TimeSpan sinceRestore,
        int seconds,
        IslandShape shape = IslandShape.Notch) =>
        seconds > 0
        && shape == IslandShape.Notch
        && state == IslandState.Collapsed // not while you have it open, peeking, or floating
        && !mouseOver
        && sinceRestore >= TimeSpan.FromSeconds(seconds);

    /// <summary>How long a peek shows on its own (spec: a brief grow, then back).</summary>
    public static readonly TimeSpan PeekDuration = TimeSpan.FromSeconds(3);

    /// <summary>After you hover a peek and move away, it waits this long before shrinking.</summary>
    public static readonly TimeSpan PeekLingerAfterHover = TimeSpan.FromSeconds(1);

    /// <summary>
    /// True when a peek may shrink back now. Not while an actionable prompt needs
    /// to stay open, not while you're reading it with the mouse on it, and not
    /// mid-drag (you're moving it).
    /// </summary>
    public static bool ShouldEndPeek(bool mouseOver, bool dragging, bool keepOpen = false) =>
        !keepOpen && !mouseOver && !dragging;

    /// <summary>
    /// True when switching shape to Floating while tucked away should immediately
    /// show the floating pill instead of leaving the hidden bump at the top edge.
    /// </summary>
    public static bool ShouldRevealOnShapeChange(IslandShape previousShape, IslandShape newShape, IslandState state) =>
        previousShape != newShape && newShape == IslandShape.Floating && state == IslandState.Hidden;
}

public enum PageKeyAction
{
    None,
    PreviousPage,
    NextPage,
}

/// <summary>Pure keyboard rules for switching expanded pages with Left/Right arrow keys.</summary>
public static class IslandKeyboardRules
{
    public static PageKeyAction ClassifyPageKey(
        IslandState state,
        Key key,
        ModifierKeys modifiers,
        bool isInputControlFocused,
        bool isDragging = false)
    {
        if (state != IslandState.Expanded || isDragging || isInputControlFocused || modifiers != ModifierKeys.None)
        {
            return PageKeyAction.None;
        }

        return key switch
        {
            Key.Left => PageKeyAction.PreviousPage,
            Key.Right => PageKeyAction.NextPage,
            _ => PageKeyAction.None,
        };
    }

    /// <summary>
    /// True when <paramref name="element"/> is or lives inside a control that uses the arrow keys
    /// itself: a text box, password box, slider, or a list/dropdown (Selector moves its selection).
    /// </summary>
    public static bool IsTextOrRangeInput(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is TextBoxBase or PasswordBox or RangeBase or Selector)
            {
                return true;
            }
            // Visual parent first (the on-screen tree); fall back to the logical parent when
            // there is none, e.g. items not rendered yet or content elements inside a text block.
            var visualParent = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : null;
            element = visualParent ?? LogicalTreeHelper.GetParent(element);
        }
        return false;
    }
}
