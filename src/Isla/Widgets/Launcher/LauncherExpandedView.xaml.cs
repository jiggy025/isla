using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Isla.Island;
using Microsoft.Win32;

namespace Isla.Widgets.Launcher;

/// <summary>
/// The Launcher's expanded view. Code-behind handles only view concerns:
/// building the tile list and showing Windows' file/folder pickers (dialogs
/// are UI, so they stay out of the ViewModel; the VM just receives paths).
/// </summary>
public partial class LauncherExpandedView : UserControl
{
    public LauncherExpandedView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => BuildTiles();
    }

    private LauncherWidgetViewModel? Vm => DataContext as LauncherWidgetViewModel;

    /// <summary>
    /// A CompositeCollection joins several sources into one list: the live
    /// Entries (so adds/removes show up instantly) followed by the "+" tile.
    /// </summary>
    private void BuildTiles()
    {
        if (Vm is null)
        {
            Tiles.ItemsSource = null;
            return;
        }

        Tiles.ItemsSource = new CompositeCollection
        {
            new CollectionContainer { Collection = Vm.Entries },
            AddTile.Instance,
        };
    }

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        // Left-click the "+" tile: show its two choices right under it.
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        }
    }

    private void OnAddFileClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add to Isla launcher",
            Multiselect = true,
            DereferenceLinks = false, // keep shortcuts as .lnk (their own name and icon)
            Filter = "Apps and shortcuts|*.exe;*.lnk;*.url;*.bat;*.cmd|All files|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        };
        if (ShowHeldOpen(() => dialog.ShowDialog()))
        {
            Vm?.AddPaths(dialog.FileNames);
        }
    }

    private void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Add folder to Isla launcher", Multiselect = true };
        if (ShowHeldOpen(() => dialog.ShowDialog()))
        {
            Vm?.AddPaths(dialog.FolderNames);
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
