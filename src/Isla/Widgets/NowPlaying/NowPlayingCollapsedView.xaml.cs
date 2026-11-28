using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Isla.Audio;

namespace Isla.Widgets.NowPlaying;

public partial class NowPlayingCollapsedView : UserControl
{
    private const double MinBarHeight = 3.0;
    private const double MaxBarHeight = 14.0;

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Border[] bars;
    private NowPlayingWidgetViewModel? subscribedVm;

    public NowPlayingCollapsedView()
    {
        InitializeComponent();
        bars = [Bar0, Bar1, Bar2, Bar3];

        timer.Tick += OnTimerTick;
        Loaded += (_, _) =>
        {
            Attach(DataContext as NowPlayingWidgetViewModel);
            SyncTimer();
        };
        Unloaded += (_, _) =>
        {
            Detach();
            StopAndReset();
        };
        IsVisibleChanged += (_, _) => SyncTimer();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsLoaded)
        {
            Attach(e.NewValue as NowPlayingWidgetViewModel);
        }

        SyncTimer();
    }

    private void Attach(NowPlayingWidgetViewModel? next)
    {
        if (ReferenceEquals(subscribedVm, next))
        {
            return;
        }

        Detach();
        if (next is not null)
        {
            subscribedVm = next;
            subscribedVm.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void Detach()
    {
        if (subscribedVm is not null)
        {
            subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            subscribedVm = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NowPlayingWidgetViewModel.IsVisualizerActive))
        {
            SyncTimer();
        }
    }

    private void SyncTimer()
    {
        if (IsLoaded && IsVisible && subscribedVm is { IsVisualizerActive: true })
        {
            if (!timer.IsEnabled)
            {
                timer.Start();
            }
            return;
        }

        StopAndReset();
    }

    private void StopAndReset()
    {
        timer.Stop();
        for (var i = 0; i < bars.Length; i++)
        {
            bars[i].Height = MinBarHeight;
        }
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (subscribedVm is not { IsVisualizerActive: true })
        {
            StopAndReset();
            return;
        }

        Span<float> bands = stackalloc float[IAudioSpectrumSource.BandCount];
        subscribedVm.ReadSpectrumBands(bands);

        var span = MaxBarHeight - MinBarHeight;
        for (var i = 0; i < bars.Length; i++)
        {
            bars[i].Height = MinBarHeight + Math.Clamp(bands[i], 0f, 1f) * span;
        }
    }
}
