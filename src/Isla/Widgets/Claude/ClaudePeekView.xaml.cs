using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Isla.Island;

namespace Isla.Widgets.Claude;

public partial class ClaudePeekView : UserControl
{
    public ClaudePeekView() => InitializeComponent();

    // The ▾ half of the split Approve button: open its menu under it on a normal left click
    // (a ContextMenu would otherwise only open on right-click).
    private void OnApproveMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.DataContext = button.DataContext; // the request row, for Approve's command
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    // "Review": open the island on General's list, where the row shows the full command.
    // Raised as a bubbling routed event so this view never needs to know the window class.
    private void OnReviewClick(object sender, RoutedEventArgs e) =>
        RaiseEvent(new RoutedEventArgs(IslandEvents.OpenFromPeekEvent, this));
}
