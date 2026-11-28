using System.Globalization;
using System.Windows.Data;

namespace Isla.Island;

/// <summary>
/// For the page dots: values[0] = this dot's widget, values[1] = the selected widget.
/// Returns full opacity for the selected dot, faded for the rest.
/// (An IMultiValueConverter turns several bound values into one.)
/// </summary>
public sealed class SelectedDotConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length == 2 && ReferenceEquals(values[0], values[1]) ? 1.0 : 0.35;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
