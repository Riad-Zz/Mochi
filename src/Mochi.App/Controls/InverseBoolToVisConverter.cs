using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Mochi.App.Controls;

/// <summary>
/// Converts a boolean to Visibility, collapsing when true and showing when false.
/// </summary>
public sealed class InverseBoolToVisConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && v != Visibility.Visible;
}
