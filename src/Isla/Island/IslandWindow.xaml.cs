using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Isla.Interop;

namespace Isla.Island;

/// <summary>
/// The island window. "Code-behind" here is only about the window itself:
/// input, Win32 styles, placement and animation. Decisions live in IslandViewModel.
/// </summary>
public partial class IslandWindow : Window
{
    private readonly IslandViewModel vm;
    private IslandShape shape;
    private MonitorInfo? monitor;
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
        Deactivated += (_, _) => vm.CollapseCommand.Execute(null);
        KeyDown += OnKeyDown;
        Pill.MouseLeftButtonUp += OnPillClick;
        Pill.PreviewMouseWheel += OnPillWheel;

        ApplyState(vm.State, animate: false);
    }

    /// <summary>The native window handle, once it exists.</summary>
    public IntPtr Handle => hwnd;

    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? QuitRequested;

    /// <summary>Raised when the window's position may be stale (e.g. display scaling changed).</summary>
    public event EventHandler? PlacementInvalidated;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        // WPF resizes the window for the new DPI around Windows' suggested rect,
        // which isn't centered. Let App re-measure monitors and re-center after that.
        Dispatcher.BeginInvoke(() => PlacementInvalidated?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>Centers the window on the top edge of <paramref name="target"/>.</summary>
    public void PlaceOn(MonitorInfo target)
    {
        monitor = target;
        if (hwnd == IntPtr.Zero)
        {
            return; // applied in OnSourceInitialized
        }

        // Position in real pixels via Win32: this stays correct even when the
        // two monitors use different scaling (WPF's Left/Top would be ambiguous).
        var dip = IslandLayout.WindowPosition(target.BoundsDip);
        var x = (int)Math.Round(dip.X * target.DpiScale);
        var y = (int)Math.Round(dip.Y * target.DpiScale);
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    public void ApplyShape(IslandShape newShape)
    {
        shape = newShape;
        ApplyState(vm.State, animate: false);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        hwnd = new WindowInteropHelper(this).Handle;
        WindowStyles.MakeToolWindow(hwnd);       // no taskbar button, no Alt+Tab
        WindowStyles.SetNoActivate(hwnd, true);  // clicking doesn't steal focus
        if (monitor is not null)
        {
            PlaceOn(monitor);
        }
    }

    private void ApplyState(IslandState state, bool animate)
    {
        CollapsedContent.Visibility = state == IslandState.Collapsed ? Visibility.Visible : Visibility.Collapsed;
        ExpandedContent.Visibility = state == IslandState.Expanded ? Visibility.Visible : Visibility.Collapsed;

        UIElement content = state == IslandState.Expanded ? ExpandedContent : CollapsedContent;
        IslandAnimator.AnimateTo(Pill, content, IslandLayout.Compute(shape, state), animate);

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

    private void OnPillClick(object sender, MouseButtonEventArgs e)
    {
        switch (vm.State)
        {
            case IslandState.Collapsed:
                // Allow focus only while expanded, so Esc and click-outside work.
                previousForeground = NativeMethods.GetForegroundWindow();
                WindowStyles.SetNoActivate(hwnd, false);
                vm.ExpandCommand.Execute(null);
                Activate();
                e.Handled = true;
                break;
            case IslandState.Hidden:
                vm.RestoreCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void OnPillWheel(object sender, MouseWheelEventArgs e)
    {
        if (vm.State != IslandState.Expanded)
        {
            return;
        }
        (e.Delta > 0 ? vm.PreviousWidgetCommand : vm.NextWidgetCommand).Execute(null);
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            vm.CollapseCommand.Execute(null);
        }
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty);

    private void OnQuitClick(object sender, RoutedEventArgs e) => QuitRequested?.Invoke(this, EventArgs.Empty);
}
