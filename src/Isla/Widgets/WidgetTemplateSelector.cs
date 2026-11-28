using System.Windows;
using System.Windows.Controls;

namespace Isla.Widgets;

/// <summary>
/// Picks the view for a widget by naming convention: a resource keyed
/// "{ViewModelTypeName}.{Mode}", e.g. "ClockBatteryWidgetViewModel.Collapsed".
/// Adding a widget later = add its two DataTemplates; no code change here.
/// </summary>
public sealed class WidgetTemplateSelector : DataTemplateSelector
{
    /// <summary>"Collapsed" or "Expanded".</summary>
    public string Mode { get; set; } = "Expanded";

    public override DataTemplate? SelectTemplate(object? item, DependencyObject container)
    {
        if (item is null || container is not FrameworkElement element)
        {
            return null;
        }

        return element.TryFindResource($"{item.GetType().Name}.{Mode}") as DataTemplate
            ?? element.TryFindResource("Widget.Fallback") as DataTemplate;
    }
}
