using System.Globalization;
using System.Windows.Data;

namespace SnapFind.App.Views;

/// <summary>Leaves space for the heading and two actions even in a short drawer.</summary>
public sealed class PreviewHeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is double limit ? Math.Clamp(limit - 140, 40, 96) : 96d;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
