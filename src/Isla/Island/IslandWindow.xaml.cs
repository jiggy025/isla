using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Isla.Interop;

namespace Isla.Island;

/// <summary>Final placement emitted when the user finishes dragging the island.</summary>
public sealed record IslandPlacementCommitEventArgs(IslandShape Shape, MonitorInfo Monitor, Point? FloatingAnchorDip);

/// <summary>
/// The island window. "Code-behind" here is only about the window itself:
/// input, Win32 styles, placement and animation. Decisions live in IslandViewModel.
/// </summary>
public partial class IslandWindow : Window
{
    private readonly IslandViewModel vm;
    private IslandShape shape;
    private MonitorInfo? monitor;
    private Point? floatingAnchor;
    private IntPtr hwnd;

    // The app you were using before clicking the island. Given focus back on
    // Esc, so your next keystrokes don't vanish into the (now small) island.
    private IntPtr previousForeground;

    public IslandWindow(IslandViewModel vm, IslandShape shape)
    {
        InitializeComponent();
        this.vm = vm;
        this.shape = shape;
        DataContext = vm; // every {Binding} in the XAML reads from the view model

        vm.StateChanged += (_, state) => ApplyState(state, animate: SystemParameters.ClientAreaAnimation);

        SourceInitialized += OnSourceInitialized;
        Deactivated += (_, _) =>
        {
            if (holdOpenCount == 0 && !isFreeDragging)
            {
                vm.CollapseCommand.Execute(null);
            }
        };
        KeyDown += OnKeyDown;
        Closed += (_, _) => StopDragTracking();
        // The pill, hidden bump, and expanded header share the drag/gesture handlers.
        foreach (UIElement target in new UIElement[] { Pill, HiddenHitArea, ExpandedHeader })
        {
            target.MouseLeftButtonDown += OnPressed;
            target.MouseLeftButtonUp += OnReleased;
        }
        HiddenHitArea.MouseEnter += OnHiddenAreaEnter;
        HiddenHitArea.MouseLeave += (_, _) => hoverArmed = true;
        hoverArmTimer.Tick += (_, _) =>
        {
            hoverArmTimer.Stop();
            if (!HiddenHitArea.IsMouseOver)
            {
                hoverArmed = true; // the mouse isn't on the bump: hovering may now bring it back
            }
        };
        hideAgainTimer.Tick += OnHideAgainTick;

        // The bump covers the pill while hidden, so it opens the pill's menu itself
        // (otherwise Settings and Quit would be unreachable until you restore).
        HiddenHitArea.ContextMenuOpening += (_, e) =>
        {
            Pill.ContextMenu.PlacementTarget = HiddenHitArea;
            Pill.ContextMenu.IsOpen = true;
            e.Handled = true;
        };
        HiddenHitArea.ContextMenu = new System.Windows.Controls.ContextMenu(); // needed for ContextMenuOpening to fire
        Pill.PreviewMouseWheel += OnPillWheel;

        Pill.DragEnter += OnPillDragOver;
        Pill.DragOver += OnPillDragOver;
        Pill.DragLeave += (_, _) => dragLeaveTimer.Start();
        Pill.Drop += OnPillDrop;
        dragLeaveTimer.Tick += (_, _) => EndDrag();
        dropCloseTimer.Tick += (_, _) => EndDrag();
        peekTimer.Tick += (_, _) =>
        {
            peekTimer.Stop();
            vm.EndPeek();
        };

        ApplyState(vm.State, animate: false);
    }

    // ---- Drag and drop (spec 5.6) ----

    // DragLeave also fires when the mouse moves between elements INSIDE the pill,
    // so we wait a moment: if DragOver arrives again, it was only an inner move.
    private readonly System.Windows.Threading.DispatcherTimer dragLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    // After a drop, stay open briefly so you can see the new tile, then close.
    private readonly System.Windows.Threading.DispatcherTimer dropCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    private bool openedByDrag;

    // How long a peek stays open (spec: a brief grow, then back).
    private readonly System.Windows.Threading.DispatcherTimer peekTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    private void OnPillDragOver(object sender, DragEventArgs e)
    {
        dragLeaveTimer.Stop();
        var paths = ExtractDroppedPaths(e.Data);
        if (paths.Count == 0)
        {
            e.Effects = DragDropEffects.None;
        }
        else
        {
            e.Effects = DragDropEffects.Copy | DragDropEffects.Link;
            if (vm.State is IslandState.Collapsed or IslandState.Peek && vm.BeginDrag())
            {
                openedByDrag = true;
            }
        }
        e.Handled = true;
    }

    private void OnPillDrop(object sender, DragEventArgs e)
    {
        dragLeaveTimer.Stop();
        vm.Drop(ExtractDroppedPaths(e.Data));
        if (openedByDrag)
        {
            dropCloseTimer.Start();
        }
        e.Handled = true;
    }

    private void EndDrag()
    {
        dragLeaveTimer.Stop();
        dropCloseTimer.Stop();
        if (openedByDrag)
        {
            openedByDrag = false;
            vm.CollapseCommand.Execute(null);
        }
    }

    /// <summary>Files/folders from Explorer, or a single http(s) link dragged from a browser.</summary>
    private static IReadOnlyList<string> ExtractDroppedPaths(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
        {
            return files;
        }

        if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string text)
        {
            var firstLine = text.Split('\n')[0].Trim();
            if (firstLine.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || firstLine.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return [firstLine];
            }
        }
        return [];
    }

    // ---- Holding the island open (e.g. while a file picker is showing) ----

    private int holdOpenCount;

    /// <summary>
    /// Keeps the island expanded while a dialog has focus. Use with "using":
    /// <c>using (window.HoldOpen()) { dialog.ShowDialog(); }</c>. Dispose ends the hold.
    /// </summary>
    public IDisposable HoldOpen()
    {
        holdOpenCount++;
        return new HoldOpenToken(this);
    }

    private sealed class HoldOpenToken(IslandWindow owner) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            owner.holdOpenCount--;
            owner.Activate(); // take focus back from the closed dialog
        }
    }

    /// <summary>The native window handle, once it exists.</summary>
    public IntPtr Handle => hwnd;

    /// <summary>The user chose Settings… in the right-click menu.</summary>
    public event EventHandler? SettingsRequested;
    public event EventHandler? QuitRequested;

    /// <summary>Raised when the window's position may be stale (e.g. display scaling changed).</summary>
    public event EventHandler? PlacementInvalidated;

    /// <summary>Raised when the user releases the island after a free drag or magnetic top-edge dock.</summary>
    public event EventHandler<IslandPlacementCommitEventArgs>? PlacementCommitted;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (isFreeDragging)
        {
            return; // wait until the drag finishes rather than yanking the window back
        }
        // WPF resizes the window for the new DPI around Windows' suggested rect,
        // which isn't centered. Let App re-measure monitors and re-place after that.
        Dispatcher.BeginInvoke(() => PlacementInvalidated?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>Places the window on <paramref name="target"/> using the current shape, state, and optional floating anchor.</summary>
    public void PlaceOn(MonitorInfo target, Point? floatingAnchorDip = null)
    {
        monitor = target;
        floatingAnchor = floatingAnchorDip;
        if (hwnd == IntPtr.Zero)
        {
            return; // applied in OnSourceInitialized
        }

        MoveWindowTo(target, shape, vm.State, floatingAnchor);
    }

    public void ApplyShape(IslandShape newShape)
    {
        shape = newShape;
        ApplyState(vm.State, animate: false);
    }

    /// <summary>
    /// Clears the saved prior foreground window so collapsing after General Space
    /// activates another app window does not bounce focus back to the previous window.
    /// </summary>
    public void SuppressRestoreFocus() => previousForeground = IntPtr.Zero;

    private void MoveWindowTo(MonitorInfo target, IslandShape targetShape, IslandState targetState, Point? anchorDip)
    {
        var (x, y) = IslandLayout.WindowPositionPx(target, targetShape, targetState, anchorDip);
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    private UIElement ContentElementFor(IslandState state) => state switch
    {
        IslandState.Expanded => ExpandedContent,
        IslandState.Peek => PeekContent,
        _ => CollapsedContent,
    };

    private void ApplyShapeVisual(IslandShape nextShape)
    {
        if (shape == nextShape)
        {
            return;
        }
        shape = nextShape;
        IslandAnimator.AnimateTo(Pill, ContentElementFor(vm.State), IslandLayout.Compute(nextShape, vm.State), animate: false);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        hwnd = new WindowInteropHelper(this).Handle;
        WindowStyles.MakeToolWindow(hwnd);       // no taskbar button, no Alt+Tab
        WindowStyles.SetNoActivate(hwnd, true);  // clicking doesn't steal focus
        if (monitor is not null)
        {
            PlaceOn(monitor, floatingAnchor);
        }
    }

    private void ApplyState(IslandState state, bool animate)
    {
        CollapsedContent.Visibility = state == IslandState.Collapsed ? Visibility.Visible : Visibility.Collapsed;
        PeekContent.Visibility = state == IslandState.Peek ? Visibility.Visible : Visibility.Collapsed;
        HiddenHitArea.Visibility = state == IslandState.Hidden ? Visibility.Visible : Visibility.Collapsed;
        if (state == IslandState.Hidden)
        {
            hoverArmed = false;    // disarm until the mouse has been away...
            hoverArmTimer.Stop();
            hoverArmTimer.Start(); // ...or it turns out it isn't on the bump at all
        }
        ExpandedContent.Visibility = state == IslandState.Expanded ? Visibility.Visible : Visibility.Collapsed;

        IslandAnimator.AnimateTo(Pill, ContentElementFor(state), IslandLayout.Compute(shape, state), animate);

        if (monitor is not null && hwnd != IntPtr.Zero && !isFreeDragging)
        {
            MoveWindowTo(monitor, shape, state, floatingAnchor);
        }

        // A peek lasts a few seconds, then the view model shrinks it back.
        // Every new peek (e.g. skipping songs quickly) restarts the countdown.
        peekTimer.Stop();
        if (state == IslandState.Peek)
        {
            peekTimer.Start();
        }

        SyncAutoHideTimer();

        if (state != IslandState.Expanded && hwnd != IntPtr.Zero)
        {
            // Back to "never take focus" whenever we're not open.
            WindowStyles.SetNoActivate(hwnd, true);

            // Closed by Esc / menu while we still have focus: hand focus back.
            // (Click-outside needs nothing: the clicked window already took focus.)
            if (IsActive && previousForeground != IntPtr.Zero && NativeMethods.IsWindow(previousForeground))
            {
                NativeMethods.SetForegroundWindow(previousForeground);
            }
            previousForeground = IntPtr.Zero;
        }
    }

    // ---- Click, hide/reveal, and free-floating drag gestures ----
    // Tracked via CompositionTarget.Rendering + GetCursorPos + GetAsyncKeyState
    // instead of WPF CaptureMouse(): WS_EX_NOACTIVATE windows are background windows,
    // and Win32 SetCapture drops mouse events the moment the cursor leaves their
    // visible pixels. VSync polling stays 1:1 across all monitors at any mouse speed.

    private NativeMethods.POINT? dragStartCursorPx;
    private NativeMethods.POINT lastProcessedCursorPx;
    private bool hasLastProcessedCursor;
    private bool dragTrackingActive;
    private int primaryButtonVk = NativeMethods.VK_LBUTTON;
    private bool isFreeDragging;
    private bool isSnappedToNotch;
    private bool canSnapToNotch;
    private double grabOffsetFromPillCenterXDip;
    private double grabOffsetFromPillTopDip;
    private IReadOnlyList<MonitorInfo> dragMonitors = [];
    private IslandShape preDragShape;
    private MonitorInfo? preDragMonitor;
    private Point? preDragAnchor;

    private void OnPressed(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(sender, Pill) && vm.State == IslandState.Expanded)
        {
            return; // let the buttons, sliders and text inside work normally
        }
        if (ReferenceEquals(sender, ExpandedHeader))
        {
            if (vm.State != IslandState.Expanded || IsInsideButton(e.OriginalSource as DependencyObject))
            {
                return;
            }
        }
        if (hwnd == IntPtr.Zero || monitor is null || !NativeMethods.GetCursorPos(out var cursorPx))
        {
            return;
        }

        dragStartCursorPx = cursorPx;
        hasLastProcessedCursor = false;
        primaryButtonVk = IslandDragRules.PrimaryMouseButtonVirtualKey(
            NativeMethods.GetSystemMetrics(NativeMethods.SM_SWAPBUTTON) != 0);
        isFreeDragging = false;
        isSnappedToNotch = false;
        canSnapToNotch = shape == IslandShape.Floating;
        preDragShape = shape;
        preDragMonitor = monitor;
        preDragAnchor = floatingAnchor;

        if (NativeMethods.GetWindowRect(hwnd, out var winRect))
        {
            var scale = monitor.DpiScale > 0 ? monitor.DpiScale : 1.0;
            var pill = IslandLayout.Compute(shape, vm.State);
            var pillCenterXPx = winRect.Left + (IslandLayout.WindowWidth / 2.0) * scale;
            var pillTopPx = winRect.Top + pill.Top * scale;
            grabOffsetFromPillCenterXDip = (cursorPx.X - pillCenterXPx) / scale;
            grabOffsetFromPillTopDip = (cursorPx.Y - pillTopPx) / scale;
        }
        else
        {
            grabOffsetFromPillCenterXDip = 0;
            grabOffsetFromPillTopDip = 18;
        }

        if (!dragTrackingActive)
        {
            dragTrackingActive = true;
            CompositionTarget.Rendering += OnDragRenderFrame;
        }
        e.Handled = true;
    }

    private void OnDragRenderFrame(object? sender, EventArgs e)
    {
        if (dragStartCursorPx is not { } startPx || monitor is null)
        {
            StopDragTracking();
            return;
        }
        if (!NativeMethods.GetCursorPos(out var cursorPx))
        {
            return;
        }

        var buttonDown = (NativeMethods.GetAsyncKeyState(primaryButtonVk) & 0x8000) != 0;
        if (!buttonDown)
        {
            CompleteDrag(cursorPx);
            return;
        }

        if (hasLastProcessedCursor
            && cursorPx.X == lastProcessedCursorPx.X
            && cursorPx.Y == lastProcessedCursorPx.Y)
        {
            return;
        }
        lastProcessedCursorPx = cursorPx;
        hasLastProcessedCursor = true;

        if (!isFreeDragging)
        {
            var scale = monitor.DpiScale > 0 ? monitor.DpiScale : 1.0;
            var dxDip = (cursorPx.X - startPx.X) / scale;
            var dyDip = (cursorPx.Y - startPx.Y) / scale;

            switch (IslandDragRules.ClassifyDragStart(vm.State, shape, dxDip, dyDip, released: false))
            {
                case DragStartAction.HideUp:
                    StopDragTracking();
                    vm.HideForNowCommand.Execute(null);
                    return;
                case DragStartAction.RevealDown:
                    StopDragTracking();
                    RestoreFromHidden();
                    return;
                case DragStartAction.BeginFreeDrag:
                    isFreeDragging = true;
                    dragMonitors = MonitorService.GetMonitors();
                    isSnappedToNotch = false;
                    canSnapToNotch = preDragShape == IslandShape.Floating;
                    ApplyShapeVisual(IslandShape.Floating);
                    break;
                default:
                    return;
            }
        }

        UpdateFreeDragPosition(cursorPx);
    }

    private void UpdateFreeDragPosition(NativeMethods.POINT cursorPx)
    {
        if (monitor is null || hwnd == IntPtr.Zero)
        {
            return;
        }

        var targetMonitor = IslandDragRules.FindMonitorAtPoint(dragMonitors, cursorPx.X, cursorPx.Y, monitor);
        var targetScale = targetMonitor.DpiScale > 0 ? targetMonitor.DpiScale : 1.0;

        var pillCenterXDip = (cursorPx.X - targetMonitor.BoundsPx.X) / targetScale - grabOffsetFromPillCenterXDip;
        var pillTopDip = (cursorPx.Y - targetMonitor.BoundsPx.Y) / targetScale - grabOffsetFromPillTopDip;

        if (!canSnapToNotch
            && (pillTopDip >= IslandDragRules.DockSnapExitDip
                || (preDragMonitor is not null && !string.Equals(targetMonitor.DeviceName, preDragMonitor.DeviceName, StringComparison.OrdinalIgnoreCase))))
        {
            canSnapToNotch = true;
        }

        var nextSnapped = IslandDragRules.ShouldSnapToNotch(pillTopDip, isSnappedToNotch, canSnapToNotch);
        if (nextSnapped)
        {
            isSnappedToNotch = true;
            ApplyShapeVisual(IslandShape.Notch);
            monitor = targetMonitor;
            floatingAnchor = null;
            MoveWindowTo(targetMonitor, IslandShape.Notch, vm.State, null);
        }
        else
        {
            isSnappedToNotch = false;
            ApplyShapeVisual(IslandShape.Floating);
            var clamped = IslandLayout.ClampFloatingAnchor(
                targetMonitor.BoundsDip,
                new Point(pillCenterXDip, pillTopDip),
                vm.State);
            monitor = targetMonitor;
            floatingAnchor = clamped;
            MoveWindowTo(targetMonitor, IslandShape.Floating, vm.State, clamped);
        }
    }

    private void OnReleased(object sender, MouseButtonEventArgs e)
    {
        if (dragStartCursorPx is not { } startPx)
        {
            return;
        }

        var cursorPx = NativeMethods.GetCursorPos(out var current) ? current : startPx;
        CompleteDrag(cursorPx);
        e.Handled = true;
    }

    private void CompleteDrag(NativeMethods.POINT cursorPx)
    {
        if (dragStartCursorPx is not { } startPx)
        {
            return;
        }

        if (isFreeDragging)
        {
            UpdateFreeDragPosition(cursorPx);
            var committedShape = shape;
            var committedMonitor = monitor;
            var committedAnchor = committedShape == IslandShape.Floating ? floatingAnchor : null;
            StopDragTracking();
            if (committedMonitor is not null)
            {
                MoveWindowTo(committedMonitor, committedShape, vm.State, committedAnchor);
                PlacementCommitted?.Invoke(this, new IslandPlacementCommitEventArgs(committedShape, committedMonitor, committedAnchor));
            }
            SyncAutoHideTimer();
            return;
        }

        var scale = monitor is { DpiScale: > 0 } m ? m.DpiScale : 1.0;
        var dxDip = (cursorPx.X - startPx.X) / scale;
        var dyDip = (cursorPx.Y - startPx.Y) / scale;

        StopDragTracking();
        if (IslandDragRules.ClassifyDragStart(vm.State, shape, dxDip, dyDip, released: true) == DragStartAction.Click)
        {
            OnPillClick();
        }
    }

    private void CancelDrag()
    {
        var wasFreeDragging = isFreeDragging;
        StopDragTracking();
        if (!wasFreeDragging)
        {
            return;
        }

        ApplyShapeVisual(preDragShape);
        monitor = preDragMonitor;
        floatingAnchor = preDragAnchor;
        if (monitor is not null && hwnd != IntPtr.Zero)
        {
            MoveWindowTo(monitor, shape, vm.State, floatingAnchor);
        }
    }

    private void StopDragTracking()
    {
        if (dragTrackingActive)
        {
            CompositionTarget.Rendering -= OnDragRenderFrame;
            dragTrackingActive = false;
        }

        dragStartCursorPx = null;
        hasLastProcessedCursor = false;
        isFreeDragging = false;
        isSnappedToNotch = false;
        dragMonitors = [];
    }

    private static bool IsInsideButton(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ButtonBase)
            {
                return true;
            }
            element = element is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    private void OnPillClick()
    {
        switch (vm.State)
        {
            case IslandState.Collapsed:
            case IslandState.Peek: // clicking a peek opens the island on what it showed
                // Allow focus only while expanded, so Esc and click-outside work.
                previousForeground = NativeMethods.GetForegroundWindow();
                WindowStyles.SetNoActivate(hwnd, false);
                vm.ExpandCommand.Execute(null);
                Activate();
                break;
            case IslandState.Hidden:
                RestoreFromHidden();
                break;
        }
    }

    // ---- Hover to show / hide again ----

    private bool hoverToShow;
    private int hideAgainSeconds;
    private DateTime restoredAt;
    private readonly System.Windows.Threading.DispatcherTimer hideAgainTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    /// <summary>Applies the behaviour settings (called by App on startup and whenever settings change).</summary>
    public void ApplyBehaviour(bool hoverToShowEnabled, int hideAgainAfterSeconds)
    {
        hoverToShow = hoverToShowEnabled;
        hideAgainSeconds = hideAgainAfterSeconds;
        SyncAutoHideTimer();
    }

    private void SyncAutoHideTimer()
    {
        if (HoverPolicy.ShouldArmAutoHide(vm.State, hideAgainSeconds))
        {
            restoredAt = DateTime.Now;
            hideAgainTimer.Start(); // only runs while collapsed with a positive auto-hide delay
        }
        else
        {
            hideAgainTimer.Stop();
        }
    }

    // Hover-to-show is "armed" only once the mouse has been away from the bump.
    // Without this, dragging the island up leaves the cursor right on the bump,
    // and the new bump would instantly bring the island back.
    private bool hoverArmed;
    private readonly System.Windows.Threading.DispatcherTimer hoverArmTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };

    private void OnHiddenAreaEnter(object sender, MouseEventArgs e)
    {
        if (hoverToShow && hoverArmed && vm.State == IslandState.Hidden && dragStartCursorPx is null)
        {
            RestoreFromHidden();
        }
    }

    /// <summary>Brings the island back and arms the auto-hide countdown if enabled.</summary>
    private void RestoreFromHidden()
    {
        vm.RestoreCommand.Execute(null);
        SyncAutoHideTimer();
    }

    private void OnHideAgainTick(object? sender, EventArgs e)
    {
        if (isFreeDragging)
        {
            return;
        }
        if (vm.State == IslandState.Hidden || hideAgainSeconds == 0)
        {
            hideAgainTimer.Stop(); // already hidden some other way
            return;
        }
        if (Pill.IsMouseOver || vm.State != IslandState.Collapsed)
        {
            restoredAt = DateTime.Now; // still in use: count from when you leave
            return;
        }
        if (HoverPolicy.ShouldHideAgain(vm.State, Pill.IsMouseOver, DateTime.Now - restoredAt, hideAgainSeconds))
        {
            hideAgainTimer.Stop();
            vm.HideForNowCommand.Execute(null);
        }
    }

    private void OnPillWheel(object sender, MouseWheelEventArgs e)
    {
        if (vm.State != IslandState.Expanded || IsOverScrollableContent(e.OriginalSource as DependencyObject))
        {
            return; // let lists / long notes scroll normally
        }
        (e.Delta > 0 ? vm.PreviousWidgetCommand : vm.NextWidgetCommand).Execute(null);
        e.Handled = true;
    }

    /// <summary>
    /// Walks up from the element under the mouse: is it inside a ScrollViewer
    /// that actually has something to scroll? Then the wheel belongs to it.
    /// </summary>
    private bool IsOverScrollableContent(DependencyObject? element)
    {
        while (element is not null && !ReferenceEquals(element, Pill))
        {
            if (element is System.Windows.Controls.ScrollViewer { ScrollableHeight: > 0 })
            {
                return true;
            }
            // Text runs aren't "visuals", so step through the logical tree for those.
            element = element is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (isFreeDragging)
            {
                CancelDrag();
                e.Handled = true;
                return;
            }
            vm.CollapseCommand.Execute(null);
        }
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, EventArgs.Empty);

    private void OnQuitClick(object sender, RoutedEventArgs e) => QuitRequested?.Invoke(this, EventArgs.Empty);
}
