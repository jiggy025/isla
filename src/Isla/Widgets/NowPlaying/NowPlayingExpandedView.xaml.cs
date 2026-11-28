using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Isla.Widgets.NowPlaying;

/// <summary>
/// Expanded Now Playing view. Code-behind does two view-only jobs:
/// <list type="number">
/// <item>Ticks the seek position once a second, but only while this view is
/// visible, so a collapsed island costs no CPU.</item>
/// <item>Sends a seek when you click or finish dragging the bar.</item>
/// </list>
/// </summary>
public partial class NowPlayingExpandedView : UserControl
{
    private readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool seeking; // while the mouse is down on the bar, don't let ticks move it

    public NowPlayingExpandedView()
    {
        InitializeComponent();

        tick.Tick += (_, _) =>
        {
            if (!seeking)
            {
                Vm?.Tick();
            }
        };
        IsVisibleChanged += (_, _) => UpdateTimer();
        Unloaded += (_, _) => tick.Stop();

        Seek.PreviewMouseLeftButtonDown += (_, _) => seeking = true;
        Seek.PreviewMouseLeftButtonUp += OnSeekReleased;
        Seek.LostMouseCapture += (_, _) => seeking = false;
    }

    private NowPlayingWidgetViewModel? Vm => DataContext as NowPlayingWidgetViewModel;

    private void UpdateTimer()
    {
        if (IsVisible)
        {
            Vm?.Tick(); // catch up immediately on open
            tick.Start();
        }
        else
        {
            tick.Stop();
        }
    }

    private void OnSeekReleased(object sender, MouseButtonEventArgs e)
    {
        seeking = false;
        // Let the slider finish moving the value to the click/drag point first.
        Dispatcher.BeginInvoke(() =>
        {
            if (Vm is { } vm && vm.SeekCommand.CanExecute(Seek.Value))
            {
                vm.SeekCommand.Execute(Seek.Value);
            }
        });
    }
}
