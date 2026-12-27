using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Eling.Desktop.Converters;

/// <summary>Turns the path data of an icon into the geometry a LineIcon draws.</summary>
public sealed class PathDataConverter : IValueConverter
{
    public static readonly PathDataConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 } data ? StreamGeometry.Parse(data) : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
