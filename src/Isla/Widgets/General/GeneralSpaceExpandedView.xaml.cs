using System.Windows;
using System.Windows.Controls;
using Isla.Island;
using Microsoft.Win32;

namespace Isla.Widgets.General;

public partial class GeneralSpaceExpandedView : UserControl
{
    public GeneralSpaceExpandedView() => InitializeComponent();

    private GeneralSpaceViewModel? Vm => DataContext as GeneralSpaceViewModel;

    private void OnBrowseExeClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add app to General Space",
            Multiselect = false,
            DereferenceLinks = false,
            Filter = "Applications|*.exe;*.lnk|All files|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        };

        if (ShowHeldOpen(() => dialog.ShowDialog()))
        {
            Vm?.AddCustomExecutable(dialog.FileName);
        }
    }

    /// <summary>Shows a dialog without the island collapsing behind it.</summary>
    private bool ShowHeldOpen(Func<bool?> show)
    {
        if (Window.GetWindow(this) is not IslandWindow island)
        {
            return show() == true;
        }

        using (island.HoldOpen())
        {
            return show() == true;
        }
    }
}
