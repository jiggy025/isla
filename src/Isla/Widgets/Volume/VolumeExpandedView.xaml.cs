using System.Windows.Controls;

namespace Isla.Widgets.Volume;

public partial class VolumeExpandedView : UserControl
{
    public VolumeExpandedView()
    {
        InitializeComponent();

        // Re-read which apps are playing each time the page is opened.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && DataContext is VolumeMixerViewModel vm)
            {
                vm.RefreshApps();
            }
        };
    }
}
