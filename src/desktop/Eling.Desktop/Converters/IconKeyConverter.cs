using System;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace Eling.Desktop.Converters;

/// <summary>The line icon stored in the styles under a name.</summary>
public sealed class IconKeyConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key && Application.Current?.TryGetResource(key, null, out var icon) == true ? icon : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
