using System.Windows;
using System.Windows.Controls;

namespace Isla.Widgets.Timer;

public partial class TimerExpandedView : UserControl
{
    public TimerExpandedView() => InitializeComponent();

    // A preset chip's DataContext is just the number of minutes (an int).
    private void OnPresetChecked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: int minutes } && DataContext is FocusTimerViewModel vm)
        {
            vm.CountdownMinutes = minutes;
        }
    }
}
