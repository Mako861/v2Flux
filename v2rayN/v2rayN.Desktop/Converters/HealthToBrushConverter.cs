using System.Globalization;
using Avalonia.Data.Converters;
using ServiceLib.V2Flux;

namespace v2rayN.Desktop.Converters;

/// <summary>Matches a semantic client health state to the indicator being displayed.</summary>
public sealed class HealthToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is ClientHealthState state
            && Enum.TryParse<ClientHealthState>(parameter as string, ignoreCase: true, out var expected)
            && state == expected;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
