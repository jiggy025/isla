using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Isla.Island;

namespace Isla.Widgets.Shelf;

/// <summary>
/// Supports click-to-open and native Windows OLE drag-out (<see cref="DataFormats.FileDrop"/>)
/// for individual tiles or the "Drag all" pill.
/// </summary>
public partial class ShelfExpandedView : UserControl
{
    private Point? tilePressPoint;
    private ShelfItemViewModel? pressedItem;
    private bool tileDragged;

    private Point? dragAllPressPoint;
    private bool dragAllStarted;

    public ShelfExpandedView() => InitializeComponent();

    private void OnTileMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject))
        {
            tilePressPoint = null;
            pressedItem = null;
            return;
        }

        if (sender is FrameworkElement { DataContext: ShelfItemViewModel item })
        {
            tilePressPoint = e.GetPosition(this);
            pressedItem = item;
            tileDragged = false;
        }
    }

    private void OnTileMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || tilePressPoint is not { } start || pressedItem is null || tileDragged)
        {
            return;
        }

        var delta = e.GetPosition(this) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        tileDragged = true;
        var item = pressedItem;
        tilePressPoint = null;
        pressedItem = null;
        StartNativeFileDrag(sender as DependencyObject ?? this, item);
    }

    private void OnTileMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!tileDragged && pressedItem is { } item && DataContext is FileDropShelfWidgetViewModel vm)
        {
            vm.OpenCommand.Execute(item);
        }
        tilePressPoint = null;
        pressedItem = null;
        tileDragged = false;
    }

    private void OnDragAllMouseDown(object sender, MouseButtonEventArgs e)
    {
        dragAllPressPoint = e.GetPosition(this);
        dragAllStarted = false;
    }

    private void OnDragAllMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || dragAllPressPoint is not { } start || dragAllStarted)
        {
            return;
        }

        var delta = e.GetPosition(this) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        dragAllStarted = true;
        dragAllPressPoint = null;
        StartNativeFileDrag(sender as DependencyObject ?? this, singleItem: null);
    }

    private void StartNativeFileDrag(DependencyObject dragSource, ShelfItemViewModel? singleItem)
    {
        if (DataContext is not FileDropShelfWidgetViewModel vm)
        {
            return;
        }

        var paths = vm.DragOutPaths(singleItem);
        if (paths.Length == 0)
        {
            return;
        }

        var data = new DataObject(DataFormats.FileDrop, paths);
        var islandWindow = Window.GetWindow(this) as IslandWindow;
        using (islandWindow?.HoldOpen(reactivateOnDispose: false))
        {
            DragDrop.DoDragDrop(dragSource, data, DragDropEffects.Copy | DragDropEffects.Move);
        }
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is Button)
            {
                return true;
            }
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }
}
