using System.Diagnostics;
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
    private enum DragMode
    {
        Idle,
        Pressed,
        PullingNotch,
        FreeDragging,
        SettlingPullBack,
        SettlingGlide,
    }

    private readonly IslandViewModel vm;
    private readonly LiquidDragPhysics physics = new();
    private readonly PathFigure bridgeFigure;
    private readonly BezierSegment bridgeLeftCurve;
    private readonly LineSegment bridgeBottomLine;
    private readonly BezierSegment bridgeRightCurve;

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

        // A peek's "Review" (e.g. on a Claude approval) opens the island just like clicking the peek.
        AddHandler(IslandEvents.OpenFromPeekEvent, new RoutedEventHandler((_, e) =>
        {
            e.Handled = true;
            if (vm.State == IslandState.Peek)
            {
                OnPillClick();
            }
        }));

        // Pre-allocate the cubic-Bézier metaball bridge geometry once so drag frames allocate nothing.
        bridgeLeftCurve = new BezierSegment();
        bridgeBottomLine = new LineSegment();
        bridgeRightCurve = new BezierSegment();
        bridgeFigure = new PathFigure { IsClosed = true, IsFilled = true };
        bridgeFigure.Segments.Add(bridgeLeftCurve);
        bridgeFigure.Segments.Add(bridgeBottomLine);
        bridgeFigure.Segments.Add(bridgeRightCurve);
        LiquidBridge.Data = new PathGeometry([bridgeFigure]);

        vm.StateChanged += (_, state) => ApplyState(state, animate: SystemParameters.ClientAreaAnimation);

        SourceInitialized += OnSourceInitialized;
        Deactivated += (_, _) =>
        {
            if (holdOpenCount == 0 && !IsActiveDrag)
            {
                vm.CollapseCommand.Execute(null);
            }
        };
        PreviewKeyDown += OnPreviewKeyDown;
        KeyDown += OnKeyDown;
        Closed += (_, _) => StopDragLoop();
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

        foreach (UIElement dropSurface in new UIElement[] { Pill, HiddenHitArea })
        {
            dropSurface.DragEnter += OnPillDragOver;
            dropSurface.DragOver += OnPillDragOver;
            dropSurface.DragLeave += (_, _) => dragLeaveTimer.Start();
            dropSurface.Drop += OnPillDrop;
        }
        dragLeaveTimer.Tick += (_, _) => EndDrag();
        dropCloseTimer.Tick += (_, _) => EndDrag();
        peekTimer.Tick += (_, _) =>
        {
            var keepOpen = vm.PeekWidget is Isla.Widgets.IPeekSource { KeepPeekOpen: true };
            if (!HoverPolicy.ShouldEndPeek(Pill.IsMouseOver, dragging: dragMode != DragMode.Idle, keepOpen: keepOpen))
            {
                // Keep actionable prompts open until answered, and keep reading peeks open while hovered.
                peekTimer.Interval = HoverPolicy.PeekLingerAfterHover;
                return;
            }
            peekTimer.Stop();
            vm.EndPeek();
        };

        ApplyState(vm.State, animate: false);
    }

    // ---- Drag and drop (spec 5.6) ----

    // DragLeave also fires when the mouse moves between elements INSIDE the pill
    // (or when HiddenHitArea swaps to the expanded Pill), so we wait a moment:
    // if DragOver arrives again, it was only an inner transition.
    private readonly System.Windows.Threading.DispatcherTimer dragLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    // After a drop, stay open briefly so you can see the new tile, then close.
    private readonly System.Windows.Threading.DispatcherTimer dropCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    private bool openedByDrag;

    // How long a peek stays open (spec: a brief grow, then back). Held open while hovered.
    private readonly System.Windows.Threading.DispatcherTimer peekTimer = new() { Interval = HoverPolicy.PeekDuration };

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
            if (vm.State is IslandState.Collapsed or IslandState.Peek or IslandState.Hidden
                && vm.BeginDrag(paths, allowWakeFromHidden: true))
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
    /// Keeps the island expanded while a dialog or OLE drag-out has focus. Use with "using":
    /// <c>using (window.HoldOpen()) { dialog.ShowDialog(); }</c>. Dispose ends the hold.
    /// </summary>
    public IDisposable HoldOpen(bool reactivateOnDispose = true)
    {
        holdOpenCount++;
        return new HoldOpenToken(this, reactivateOnDispose);
    }

    private sealed class HoldOpenToken(IslandWindow owner, bool reactivateOnDispose) : IDisposable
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
            if (reactivateOnDispose)
            {
                owner.Activate(); // take focus back from the closed dialog
            }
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

    private bool IsActiveDrag => dragMode is DragMode.PullingNotch or DragMode.FreeDragging;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (dragMode != DragMode.Idle)
        {
            return; // wait until drag/settle finishes rather than yanking the window back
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
        var previousShape = shape;
        shape = newShape;
        if (HoverPolicy.ShouldRevealOnShapeChange(previousShape, newShape, vm.State))
        {
            vm.RestoreCommand.Execute(null);
            return;
        }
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
        MoveWindowRawPx(x, y);
    }

    private void MoveWindowRawPx(int x, int y) =>
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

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
        if (dragMode is DragMode.SettlingPullBack or DragMode.SettlingGlide)
        {
            FinishSettleImmediately();
        }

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

        if (monitor is not null && hwnd != IntPtr.Zero && dragMode == DragMode.Idle)
        {
            MoveWindowTo(monitor, shape, state, floatingAnchor);
        }

        // A peek lasts a few seconds, then the view model shrinks it back.
        // Every new peek (e.g. skipping songs quickly) restarts the countdown.
        peekTimer.Stop();
        if (state == IslandState.Peek)
        {
            peekTimer.Interval = HoverPolicy.PeekDuration; // a new peek gets the full time again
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

    // ---- Liquid drag, rubber-band Notch pull-off, and magnetic top-edge dock ----
    // Driven on CompositionTarget.Rendering + GetCursorPos + GetAsyncKeyState so
    // WS_EX_NOACTIVATE background windows never drop moves, and springs settle to
    // zero idle CPU as soon as motion finishes.

    private DragMode dragMode = DragMode.Idle;
    private NativeMethods.POINT? dragStartCursorPx;
    private bool renderLoopActive;
    private long lastFrameTicks;
    private int primaryButtonVk = NativeMethods.VK_LBUTTON;
    private bool isSnappedToNotch;
    private bool canSnapToNotch;
    private bool dockMergeTriggered;
    private double grabOffsetFromPillCenterXDip;
    private double grabOffsetFromPillTopDip;
    private double lastPullDxDip;
    private double lastPullDyDip;
    private IReadOnlyList<MonitorInfo> dragMonitors = [];
    private IslandShape preDragShape;
    private MonitorInfo? preDragMonitor;
    private Point? preDragAnchor;

    private double settleTargetXPx;
    private double settleTargetYPx;
    private double settleDpiScale = 1.0;
    private MonitorInfo? settleMonitor;
    private bool settleIsDocking;

    private void OnPressed(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(sender, Pill) && vm.State == IslandState.Expanded)
        {
            return; // let the buttons, sliders and text inside work normally
        }
        if (ReferenceEquals(sender, Pill)
            && vm.State == IslandState.Peek
            && (IsInsideButton(e.OriginalSource as DependencyObject)
                || IsInsideScrollBar(e.OriginalSource as DependencyObject)))
        {
            return; // let Approve/Deny buttons and the peek scrollbar work without starting a drag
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

        if (dragMode is DragMode.SettlingPullBack or DragMode.SettlingGlide)
        {
            FinishSettleImmediately();
        }

        dragStartCursorPx = cursorPx;
        dragMode = DragMode.Pressed;
        primaryButtonVk = IslandDragRules.PrimaryMouseButtonVirtualKey(
            NativeMethods.GetSystemMetrics(NativeMethods.SM_SWAPBUTTON) != 0);
        isSnappedToNotch = false;
        canSnapToNotch = shape == IslandShape.Floating;
        dockMergeTriggered = false;
        lastPullDxDip = 0;
        lastPullDyDip = 0;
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

        StartRenderLoop();
        e.Handled = true;
    }

    private void OnDragRenderFrame(object? sender, EventArgs e)
    {
        var nowTicks = Stopwatch.GetTimestamp();
        var dt = lastFrameTicks > 0
            ? Stopwatch.GetElapsedTime(lastFrameTicks, nowTicks).TotalSeconds
            : 1.0 / 60.0;
        lastFrameTicks = nowTicks;

        switch (dragMode)
        {
            case DragMode.SettlingPullBack:
                StepPullBackSettle(dt);
                return;
            case DragMode.SettlingGlide:
                StepGlideSettle(dt);
                return;
            case DragMode.Idle:
                StopDragLoop();
                return;
        }

        if (dragStartCursorPx is not { } startPx || monitor is null)
        {
            StopDragLoop();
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

        var scale = monitor.DpiScale > 0 ? monitor.DpiScale : 1.0;
        var dxDip = (cursorPx.X - startPx.X) / scale;
        var dyDip = (cursorPx.Y - startPx.Y) / scale;

        if (dragMode == DragMode.Pressed)
        {
            if (vm.State == IslandState.Hidden)
            {
                if (dyDip >= IslandGestures.RevealDistance)
                {
                    StopDragLoop();
                    RestoreFromHidden();
                }
                return;
            }

            if (shape == IslandShape.Notch)
            {
                if (vm.State is IslandState.Collapsed or IslandState.Peek
                    && dyDip <= -IslandGestures.HideDistance
                    && Math.Abs(dxDip) < IslandDragRules.DetachSideDistance)
                {
                    StopDragLoop();
                    vm.HideForNowCommand.Execute(null);
                    return;
                }

                if (SystemParameters.ClientAreaAnimation && vm.State is IslandState.Collapsed or IslandState.Peek)
                {
                    var pull = LiquidDragPhysics.ComputeNotchPull(dxDip, dyDip);
                    if (pull.Tension > 0)
                    {
                        dragMode = DragMode.PullingNotch;
                        HandleNotchPull(cursorPx, dxDip, dyDip, dt);
                    }
                    return;
                }
            }

            if (IslandDragRules.ClassifyDragStart(vm.State, shape, dxDip, dyDip, released: false) == DragStartAction.BeginFreeDrag)
            {
                EnterFreeDrag(cursorPx, seededStartPx: null, applyBreakawayImpulse: false);
                StepFreeDrag(cursorPx, dt);
            }
            return;
        }

        if (dragMode == DragMode.PullingNotch)
        {
            HandleNotchPull(cursorPx, dxDip, dyDip, dt);
            return;
        }

        if (dragMode == DragMode.FreeDragging)
        {
            StepFreeDrag(cursorPx, dt);
        }
    }

    private void HandleNotchPull(NativeMethods.POINT cursorPx, double dxDip, double dyDip, double dt)
    {
        if (monitor is null || hwnd == IntPtr.Zero)
        {
            return;
        }

        if (dyDip <= -IslandGestures.HideDistance && Math.Abs(dxDip) < IslandDragRules.DetachSideDistance)
        {
            ResetLiquidVisuals();
            StopDragLoop();
            vm.HideForNowCommand.Execute(null);
            return;
        }

        lastPullDxDip = dxDip;
        lastPullDyDip = dyDip;
        var pull = LiquidDragPhysics.ComputeNotchPull(dxDip, dyDip);

        if (pull.ShouldBreakAway)
        {
            // Seed free drag at the pill's exact current stretched screen spot so breakaway never jumps.
            var scale = monitor.DpiScale > 0 ? monitor.DpiScale : 1.0;
            (double X, double Y)? seeded = null;
            if (NativeMethods.GetWindowRect(hwnd, out var winRect))
            {
                seeded = (
                    winRect.Left + pull.OffsetX * scale,
                    winRect.Top + (pull.OffsetY - IslandLayout.FloatingGap) * scale);
            }

            ResetLiquidVisuals();
            EnterFreeDrag(cursorPx, seeded, applyBreakawayImpulse: true);
            StepFreeDrag(cursorPx, dt);
            return;
        }

        ApplyNotchPullVisual(pull);
    }

    private void EnterFreeDrag(NativeMethods.POINT cursorPx, (double X, double Y)? seededStartPx, bool applyBreakawayImpulse)
    {
        dragMode = DragMode.FreeDragging;
        dragMonitors = MonitorService.GetMonitors();
        isSnappedToNotch = false;
        canSnapToNotch = preDragShape == IslandShape.Floating;
        dockMergeTriggered = false;

        if (seededStartPx is { } seed)
        {
            physics.SnapTo(seed.X, seed.Y);
        }
        else if (hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(hwnd, out var winRect))
        {
            var scale = monitor is { DpiScale: > 0 } m ? m.DpiScale : 1.0;
            var yShift = preDragShape == IslandShape.Notch ? -IslandLayout.FloatingGap * scale : 0.0;
            physics.SnapTo(winRect.Left, winRect.Top + yShift);
        }

        ApplyShapeVisual(IslandShape.Floating);
        if (applyBreakawayImpulse && SystemParameters.ClientAreaAnimation)
        {
            physics.TriggerBreakawayBounce();
        }
    }

    private void StepFreeDrag(NativeMethods.POINT cursorPx, double dt)
    {
        if (monitor is null || hwnd == IntPtr.Zero)
        {
            return;
        }

        var (targetMonitor, targetScale, targetXPx, targetYPx) = UpdateFreeDragTarget(cursorPx, applyFloatingVisual: true);

        if (!SystemParameters.ClientAreaAnimation)
        {
            ApplyShapeVisual(isSnappedToNotch ? IslandShape.Notch : IslandShape.Floating);
            physics.SnapTo(targetXPx, targetYPx);
            ResetLiquidVisuals();
            MoveWindowRawPx(targetXPx, targetYPx);
            return;
        }

        physics.Step(targetXPx, targetYPx, targetScale, dt);
        MoveWindowRawPx((int)Math.Round(physics.PosX), (int)Math.Round(physics.PosY));
        ApplySpringTransforms(targetMonitor, targetScale, isSnappedToNotch);
    }

    private (MonitorInfo TargetMonitor, double TargetScale, int TargetXPx, int TargetYPx) UpdateFreeDragTarget(
        NativeMethods.POINT cursorPx,
        bool applyFloatingVisual)
    {
        var targetMonitor = IslandDragRules.FindMonitorAtPoint(dragMonitors, cursorPx.X, cursorPx.Y, monitor!);
        var targetScale = targetMonitor.DpiScale > 0 ? targetMonitor.DpiScale : 1.0;

        var pillCenterXDip = (cursorPx.X - targetMonitor.BoundsPx.X) / targetScale - grabOffsetFromPillCenterXDip;
        var pillTopDip = (cursorPx.Y - targetMonitor.BoundsPx.Y) / targetScale - grabOffsetFromPillTopDip;

        if (!canSnapToNotch
            && (pillTopDip >= IslandDragRules.DockSnapExitDip
                || (preDragMonitor is not null && !string.Equals(targetMonitor.DeviceName, preDragMonitor.DeviceName, StringComparison.OrdinalIgnoreCase))))
        {
            canSnapToNotch = true;
        }

        var wasSnapped = isSnappedToNotch;
        var nextSnapped = IslandDragRules.ShouldSnapToNotch(pillTopDip, isSnappedToNotch, canSnapToNotch);
        int targetXPx;
        int targetYPx;

        if (nextSnapped)
        {
            isSnappedToNotch = true;
            if (!wasSnapped)
            {
                dockMergeTriggered = false;
            }
            monitor = targetMonitor;
            floatingAnchor = null;
            (targetXPx, targetYPx) = IslandLayout.WindowPositionPx(targetMonitor, IslandShape.Notch, vm.State, null);
        }
        else
        {
            isSnappedToNotch = false;
            dockMergeTriggered = false;
            if (applyFloatingVisual)
            {
                ApplyShapeVisual(IslandShape.Floating);
            }
            var clamped = IslandLayout.ClampFloatingAnchor(
                targetMonitor.BoundsDip,
                new Point(pillCenterXDip, pillTopDip),
                vm.State);
            monitor = targetMonitor;
            floatingAnchor = clamped;
            (targetXPx, targetYPx) = IslandLayout.WindowPositionPx(targetMonitor, IslandShape.Floating, vm.State, clamped);
        }

        return (targetMonitor, targetScale, targetXPx, targetYPx);
    }

    private void ApplySpringTransforms(MonitorInfo targetMonitor, double targetScale, bool dockingToNotch)
    {
        PillTranslate.X = 0;
        PillTranslate.Y = 0;
        PillScale.ScaleX = physics.ScaleX;
        PillScale.ScaleY = physics.ScaleY;
        PillSkew.AngleX = physics.SkewX;

        if (dockingToNotch)
        {
            var distTopDip = (physics.PosY - targetMonitor.BoundsPx.Y) / targetScale;
            if (distTopDip <= 4.0)
            {
                HideLiquidBridge();
                ApplyShapeVisual(IslandShape.Notch);
                if (!dockMergeTriggered)
                {
                    dockMergeTriggered = true;
                    physics.TriggerDockMergeSquish();
                }
            }
            else if (distTopDip <= LiquidDragPhysics.DockBridgeRangeDip && vm.State != IslandState.Expanded)
            {
                var pill = IslandLayout.Compute(IslandShape.Floating, vm.State);
                var bridgeTension = Math.Clamp(distTopDip / LiquidDragPhysics.DockBridgeRangeDip, 0.0, 1.0);
                var bridge = LiquidDragPhysics.ComputeBridge(
                    IslandLayout.WindowWidth / 2.0,
                    pillOffsetX: 0,
                    pillOffsetY: Math.Max(2.0, pill.Top),
                    pill.Width,
                    pill.Height,
                    bridgeTension * 0.75);
                RenderLiquidBridge(bridge);
            }
            else
            {
                HideLiquidBridge();
            }
        }
        else
        {
            HideLiquidBridge();
        }
    }

    private void ApplyNotchPullVisual(LiquidPullState pull)
    {
        var pill = IslandLayout.Compute(IslandShape.Notch, vm.State);
        var bottomRadius = pill.Radius.BottomLeft;
        var topRadius = bottomRadius * pull.TopCornerRatio;

        Pill.CornerRadius = new CornerRadius(topRadius, topRadius, bottomRadius, bottomRadius);
        PillTranslate.X = pull.OffsetX;
        PillTranslate.Y = pull.OffsetY;
        PillScale.ScaleX = pull.ScaleX;
        PillScale.ScaleY = pull.ScaleY;
        PillSkew.AngleX = Math.Clamp(-pull.OffsetX * 0.12, -3.5, 3.5);

        var bridge = LiquidDragPhysics.ComputeBridge(
            IslandLayout.WindowWidth / 2.0,
            pull.OffsetX,
            pull.OffsetY,
            pill.Width,
            pill.Height,
            pull.Tension);
        RenderLiquidBridge(bridge);
    }

    private void RenderLiquidBridge(LiquidBridgeShape b)
    {
        if (!b.IsVisible)
        {
            HideLiquidBridge();
            return;
        }

        var topLeft = new Point(b.TopCenterX - b.TopHalfWidth, 0);
        var topRight = new Point(b.TopCenterX + b.TopHalfWidth, 0);
        var botLeft = new Point(b.BottomCenterX - b.BottomHalfWidth, b.AttachY);
        var botRight = new Point(b.BottomCenterX + b.BottomHalfWidth, b.AttachY);
        var waistLeftX = b.WaistCenterX - b.WaistHalfWidth;
        var waistRightX = b.WaistCenterX + b.WaistHalfWidth;

        bridgeFigure.StartPoint = topLeft;
        bridgeLeftCurve.Point1 = new Point(waistLeftX, b.AttachY * 0.35);
        bridgeLeftCurve.Point2 = new Point(waistLeftX, b.AttachY * 0.65);
        bridgeLeftCurve.Point3 = botLeft;

        bridgeBottomLine.Point = botRight;

        bridgeRightCurve.Point1 = new Point(waistRightX, b.AttachY * 0.65);
        bridgeRightCurve.Point2 = new Point(waistRightX, b.AttachY * 0.35);
        bridgeRightCurve.Point3 = topRight;

        LiquidBridge.Visibility = Visibility.Visible;
    }

    private void HideLiquidBridge() => LiquidBridge.Visibility = Visibility.Collapsed;

    private void ResetLiquidVisuals()
    {
        HideLiquidBridge();
        PillTranslate.X = 0;
        PillTranslate.Y = 0;
        PillScale.ScaleX = 1;
        PillScale.ScaleY = 1;
        PillSkew.AngleX = 0;
        Pill.CornerRadius = IslandLayout.Compute(shape, vm.State).Radius;
    }

    private void OnReleased(object sender, MouseButtonEventArgs e)
    {
        if (dragMode is DragMode.Idle or DragMode.SettlingPullBack or DragMode.SettlingGlide
            || dragStartCursorPx is not { } startPx)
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
            StopDragLoop();
            return;
        }

        if (dragMode == DragMode.PullingNotch)
        {
            // Released before breakaway: boing smoothly back into the top Notch.
            dragStartCursorPx = null;
            if (SystemParameters.ClientAreaAnimation)
            {
                physics.BeginPullBack(lastPullDxDip, lastPullDyDip);
                dragMode = DragMode.SettlingPullBack;
            }
            else
            {
                ResetLiquidVisuals();
                StopDragLoop();
            }
            return;
        }

        if (dragMode == DragMode.FreeDragging)
        {
            if (monitor is not null && dragMonitors.Count > 0)
            {
                // Resolve the release cursor position so a quick flick across monitors before the next render frame still commits the monitor under the cursor.
                UpdateFreeDragTarget(cursorPx, applyFloatingVisual: false);
            }

            var committedShape = isSnappedToNotch ? IslandShape.Notch : IslandShape.Floating;
            var committedMonitor = monitor;
            var committedAnchor = committedShape == IslandShape.Floating ? floatingAnchor : null;
            dragStartCursorPx = null;
            dragMonitors = [];

            if (committedMonitor is not null)
            {
                var (finalX, finalY) = IslandLayout.WindowPositionPx(committedMonitor, committedShape, vm.State, committedAnchor);
                PlacementCommitted?.Invoke(this, new IslandPlacementCommitEventArgs(committedShape, committedMonitor, committedAnchor));

                if (SystemParameters.ClientAreaAnimation && !physics.IsSettled(finalX, finalY))
                {
                    settleTargetXPx = finalX;
                    settleTargetYPx = finalY;
                    settleDpiScale = committedMonitor.DpiScale > 0 ? committedMonitor.DpiScale : 1.0;
                    settleMonitor = committedMonitor;
                    settleIsDocking = committedShape == IslandShape.Notch;
                    dragMode = DragMode.SettlingGlide;
                    SyncAutoHideTimer();
                    return;
                }

                ApplyShapeVisual(committedShape);
                ResetLiquidVisuals();
                MoveWindowRawPx(finalX, finalY);
            }

            StopDragLoop();
            SyncAutoHideTimer();
            return;
        }

        var scale = monitor is { DpiScale: > 0 } m ? m.DpiScale : 1.0;
        var dxDip = (cursorPx.X - startPx.X) / scale;
        var dyDip = (cursorPx.Y - startPx.Y) / scale;

        StopDragLoop();
        if (IslandDragRules.ClassifyDragStart(vm.State, shape, dxDip, dyDip, released: true) == DragStartAction.Click)
        {
            OnPillClick();
        }
    }

    private void StepPullBackSettle(double dt)
    {
        if (physics.StepPullBack(dt))
        {
            ResetLiquidVisuals();
            StopDragLoop();
            return;
        }

        ApplyNotchPullVisual(LiquidDragPhysics.ComputeNotchPull(physics.PullDx, physics.PullDy));
    }

    private void StepGlideSettle(double dt)
    {
        if (hwnd == IntPtr.Zero || settleMonitor is null)
        {
            FinishSettleImmediately();
            return;
        }

        physics.Step(settleTargetXPx, settleTargetYPx, settleDpiScale, dt);
        MoveWindowRawPx((int)Math.Round(physics.PosX), (int)Math.Round(physics.PosY));
        ApplySpringTransforms(settleMonitor, settleDpiScale, settleIsDocking);

        if (physics.IsSettled(settleTargetXPx, settleTargetYPx))
        {
            FinishSettleImmediately();
        }
    }

    private void FinishSettleImmediately()
    {
        if (dragMode == DragMode.SettlingGlide && hwnd != IntPtr.Zero)
        {
            ApplyShapeVisual(settleIsDocking ? IslandShape.Notch : IslandShape.Floating);
            MoveWindowRawPx((int)Math.Round(settleTargetXPx), (int)Math.Round(settleTargetYPx));
        }

        ResetLiquidVisuals();
        StopDragLoop();
        SyncAutoHideTimer();
    }

    private void CancelDrag()
    {
        var hadVisualChanges = dragMode is DragMode.PullingNotch or DragMode.FreeDragging;
        StopDragLoop();
        if (!hadVisualChanges)
        {
            return;
        }

        ApplyShapeVisual(preDragShape);
        monitor = preDragMonitor;
        floatingAnchor = preDragAnchor;
        ResetLiquidVisuals();
        if (monitor is not null && hwnd != IntPtr.Zero)
        {
            MoveWindowTo(monitor, shape, vm.State, floatingAnchor);
        }
    }

    private void StartRenderLoop()
    {
        lastFrameTicks = Stopwatch.GetTimestamp();
        if (!renderLoopActive)
        {
            renderLoopActive = true;
            CompositionTarget.Rendering += OnDragRenderFrame;
        }
    }

    private void StopDragLoop()
    {
        if (renderLoopActive)
        {
            CompositionTarget.Rendering -= OnDragRenderFrame;
            renderLoopActive = false;
        }

        dragMode = DragMode.Idle;
        dragStartCursorPx = null;
        isSnappedToNotch = false;
        dockMergeTriggered = false;
        dragMonitors = [];
        settleMonitor = null;
    }

    private static bool IsInsideButton(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ButtonBase)
            {
                return true;
            }
            element = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    private static bool IsInsideScrollBar(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ScrollBar)
            {
                return true;
            }
            element = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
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
        if (HoverPolicy.ShouldArmAutoHide(vm.State, hideAgainSeconds, shape))
        {
            restoredAt = DateTime.Now;
            hideAgainTimer.Start(); // only runs while collapsed as Notch with a positive auto-hide delay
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
        if (dragMode != DragMode.Idle)
        {
            return;
        }
        if (vm.State == IslandState.Hidden || hideAgainSeconds == 0 || shape != IslandShape.Notch)
        {
            hideAgainTimer.Stop();
            return;
        }
        if (Pill.IsMouseOver || vm.State != IslandState.Collapsed)
        {
            restoredAt = DateTime.Now; // still in use: count from when you leave
            return;
        }
        if (HoverPolicy.ShouldHideAgain(vm.State, Pill.IsMouseOver, DateTime.Now - restoredAt, hideAgainSeconds, shape))
        {
            hideAgainTimer.Stop();
            vm.AutoHideCommand.Execute(null); // idle tuck, not "Hide for now": peeks still show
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
            element = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var inputFocused = IslandKeyboardRules.IsTextOrRangeInput(e.OriginalSource as DependencyObject)
            || IslandKeyboardRules.IsTextOrRangeInput(Keyboard.FocusedElement as DependencyObject);
        var action = IslandKeyboardRules.ClassifyPageKey(
            vm.State,
            e.Key,
            Keyboard.Modifiers,
            inputFocused,
            IsActiveDrag);

        if (action == PageKeyAction.PreviousPage)
        {
            vm.PreviousWidgetCommand.Execute(null);
            e.Handled = true;
        }
        else if (action == PageKeyAction.NextPage)
        {
            vm.NextWidgetCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (IsActiveDrag)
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
