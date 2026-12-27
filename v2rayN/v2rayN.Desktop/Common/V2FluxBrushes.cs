using Avalonia.Media;

namespace v2rayN.Desktop.Common;

internal static class V2FluxBrushes
{
    internal static IBrush? Resolve(Control owner, string key)
        => owner.TryFindResource(key, owner.ActualThemeVariant, out var value) && value is IBrush brush
            ? brush
            : Application.Current?.TryFindResource(key, owner.ActualThemeVariant, out var appValue) == true
                ? appValue as IBrush : null;
}
