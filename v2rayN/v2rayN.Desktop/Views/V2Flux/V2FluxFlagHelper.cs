#nullable enable
using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Media;

namespace v2rayN.Desktop.Views.V2Flux;

/// <summary>
/// Generates and caches crisp 24x16 vector DrawingImage flags for common VPN country ISO codes.
/// Avoids monochrome Windows Segoe UI Emoji fallback ("SE") and keeps zero hex colors in AXAML.
/// </summary>
public static class V2FluxFlagHelper
{
    private const double W = 24;
    private const double H = 16;

    private static readonly ConcurrentDictionary<string, IImage?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static IImage? GetFlag(string? isoCode)
    {
        if (string.IsNullOrWhiteSpace(isoCode) || isoCode.Length != 2)
        {
            return null;
        }
        return Cache.GetOrAdd(isoCode.ToUpperInvariant(), BuildFlag);
    }

    private static IImage? BuildFlag(string code)
    {
        var group = new DrawingGroup();
        var built = code switch
        {
            // Nordic crosses
            "SE" => NordicCross(group, "#006AA7", "#FECC00"),
            "FI" => NordicCross(group, "#FFFFFF", "#003580"),
            "DK" => NordicCross(group, "#C8102E", "#FFFFFF"),
            "NO" => NordicCrossOutlined(group, "#BA0C2F", "#FFFFFF", "#00205B"),
            "IS" => NordicCrossOutlined(group, "#02529C", "#FFFFFF", "#DC1E35"),

            // Horizontal tricolors
            "DE" => HStripes(group, "#1A1A1A", "#DD0000", "#FFCE00"),
            "NL" => HStripes(group, "#AE1C28", "#FFFFFF", "#21468B"),
            "RU" => HStripes(group, "#FFFFFF", "#0039A6", "#D52B1E"),
            "AT" => HStripes(group, "#ED2939", "#FFFFFF", "#ED2939"),
            "EE" => HStripes(group, "#0072CE", "#111111", "#FFFFFF"),
            "LT" => HStripes(group, "#FDB913", "#006A44", "#C1272D"),
            "BG" => HStripes(group, "#FFFFFF", "#00966E", "#D62612"),
            "HU" => HStripes(group, "#CD2A3E", "#FFFFFF", "#436F4D"),
            "LU" => HStripes(group, "#EA141D", "#FFFFFF", "#51ADDA"),
            "AM" => HStripes(group, "#D90012", "#0033A0", "#F2A800"),
            "AZ" => HStripes(group, "#00B5E2", "#EF3340", "#509E2F"),
            "IN" => HStripes(group, "#FF9933", "#FFFFFF", "#138808"),
            "UZ" => HStripes(group, "#0099B5", "#FFFFFF", "#1EB53A"),

            // Horizontal bicolors
            "PL" => HStripes(group, "#FFFFFF", "#DC143C"),
            "UA" => HStripes(group, "#005BBB", "#FFD500"),
            "ID" => HStripes(group, "#CE1126", "#FFFFFF"),
            "SG" => SingaFlag(group),
            "BY" => HStripes(group, "#C8313E", "#C8313E", "#4AA657"),
            "LV" => LVFlag(group),
            "TH" => HStripes(group, "#A51931", "#F4F5F8", "#2D2A4A", "#2D2A4A", "#F4F5F8", "#A51931"),

            // Vertical tricolors
            "FR" => VStripes(group, "#002654", "#FFFFFF", "#CE1126"),
            "IT" => VStripes(group, "#009246", "#FFFFFF", "#CE2B37"),
            "BE" => VStripes(group, "#111111", "#FAE042", "#ED2939"),
            "IE" => VStripes(group, "#169B62", "#FFFFFF", "#FF883E"),
            "RO" => VStripes(group, "#002B7F", "#FCD116", "#CE1126"),
            "MD" => VStripes(group, "#003DA5", "#FFD100", "#CC092F"),

            // Distinct flags
            "US" => UsFlag(group),
            "GB" => UkFlag(group),
            "CH" => ChFlag(group),
            "CA" => CaFlag(group),
            "JP" => CircleOnField(group, "#FFFFFF", "#BC002D", 4.6),
            "KR" => KrFlag(group),
            "TR" => TrFlag(group),
            "KZ" => KzFlag(group),
            "HK" => CircleOnField(group, "#DE2910", "#FFFFFF", 3.6),
            "TW" => CornerCanton(group, "#FE0000", "#000095", "#FFFFFF"),
            "CZ" => CzFlag(group),
            "ES" => EsFlag(group),
            "PT" => PtFlag(group),
            "GR" => GrFlag(group),
            "CY" => CircleOnField(group, "#FFFFFF", "#D57800", 3.4),
            "AU" => CornerCanton(group, "#00008B", "#C8102E", "#FFFFFF"),
            "BR" => BrFlag(group),
            "IL" => IlFlag(group),
            "AE" => AeFlag(group),
            "GE" => GeFlag(group),
            "VN" => StarOnField(group, "#DA251D", "#FFFF00"),
            "MY" => UsLikeFlag(group, "#010066", "#CC0001", "#FFFFFF", "#FFCC00"),
            "CN" => CornerCanton(group, "#DE2910", "#DE2910", "#FFDE00"),
            _ => false
        };

        return built ? new DrawingImage { Drawing = group } : null;
    }

    private static IBrush B(string hex) => new SolidColorBrush(Color.Parse(hex));

    private static void Rect(DrawingGroup g, string hex, double x, double y, double w, double h)
    {
        g.Children.Add(new GeometryDrawing
        {
            Brush = B(hex),
            Geometry = new RectangleGeometry(new Rect(x, y, w, h))
        });
    }

    private static void Ellipse(DrawingGroup g, string hex, double cx, double cy, double rx, double ry)
    {
        g.Children.Add(new GeometryDrawing
        {
            Brush = B(hex),
            Geometry = new EllipseGeometry { Center = new Point(cx, cy), RadiusX = rx, RadiusY = ry }
        });
    }

    private static bool HStripes(DrawingGroup g, params string[] colors)
    {
        var sh = H / colors.Length;
        for (var i = 0; i < colors.Length; i++)
            Rect(g, colors[i], 0, i * sh, W, sh + 0.2);
        return true;
    }

    private static bool VStripes(DrawingGroup g, params string[] colors)
    {
        var sw = W / colors.Length;
        for (var i = 0; i < colors.Length; i++)
            Rect(g, colors[i], i * sw, 0, sw + 0.2, H);
        return true;
    }

    private static bool NordicCross(DrawingGroup g, string bg, string cross)
    {
        Rect(g, bg, 0, 0, W, H);
        Rect(g, cross, 7, 0, 3.2, H);
        Rect(g, cross, 0, 6.4, W, 3.2);
        return true;
    }

    private static bool NordicCrossOutlined(DrawingGroup g, string bg, string outer, string inner)
    {
        Rect(g, bg, 0, 0, W, H);
        Rect(g, outer, 6.4, 0, 4.4, H);
        Rect(g, outer, 0, 5.8, W, 4.4);
        Rect(g, inner, 7.5, 0, 2.2, H);
        Rect(g, inner, 0, 6.9, W, 2.2);
        return true;
    }

    private static bool LVFlag(DrawingGroup g)
    {
        Rect(g, "#9E3039", 0, 0, W, H);
        Rect(g, "#FFFFFF", 0, 6.4, W, 3.2);
        return true;
    }

    private static bool CircleOnField(DrawingGroup g, string bg, string dot, double r)
    {
        Rect(g, bg, 0, 0, W, H);
        Ellipse(g, dot, W / 2, H / 2, r, r);
        return true;
    }

    private static bool ChFlag(DrawingGroup g)
    {
        Rect(g, "#DA291C", 0, 0, W, H);
        Rect(g, "#FFFFFF", 10.4, 3.2, 3.2, 9.6);
        Rect(g, "#FFFFFF", 7.2, 6.4, 9.6, 3.2);
        return true;
    }

    private static bool CaFlag(DrawingGroup g)
    {
        Rect(g, "#FFFFFF", 0, 0, W, H);
        Rect(g, "#D80621", 0, 0, 6, H);
        Rect(g, "#D80621", 18, 0, 6, H);
        g.Children.Add(new GeometryDrawing
        {
            Brush = B("#D80621"),
            Geometry = StreamGeometry.Parse("M12 3.5L13.3 6.5L15.8 5.6L14.5 8.5L16.5 9.2L15.2 10.5L12.6 10.2L12.6 13L11.4 13L11.4 10.2L8.8 10.5L7.5 9.2L9.5 8.5L8.2 5.6L10.7 6.5Z")
        });
        return true;
    }

    private static bool UsFlag(DrawingGroup g)
    {
        Rect(g, "#FFFFFF", 0, 0, W, H);
        var sh = H / 7;
        for (var i = 0; i < 7; i += 2) Rect(g, "#B22234", 0, i * sh, W, sh + 0.2);
        Rect(g, "#3C3B6E", 0, 0, 10.5, sh * 4);
        for (var r = 0; r < 3; r++)
            for (var c = 0; c < 4; c++)
                Ellipse(g, "#FFFFFF", 1.5 + c * 2.4, 1.5 + r * 2.8, 0.55, 0.55);
        return true;
    }

    private static bool UsLikeFlag(DrawingGroup g, string canton, string stripeA, string stripeB, string emblem)
    {
        Rect(g, stripeB, 0, 0, W, H);
        var sh = H / 7;
        for (var i = 0; i < 7; i += 2) Rect(g, stripeA, 0, i * sh, W, sh + 0.2);
        Rect(g, canton, 0, 0, 11, sh * 4);
        Ellipse(g, emblem, 5.2, 4.4, 2.2, 2.2);
        Ellipse(g, canton, 6.0, 4.4, 1.8, 1.8);
        return true;
    }

    private static bool UkFlag(DrawingGroup g)
    {
        Rect(g, "#012169", 0, 0, W, H);
        var whitePen = new Pen(B("#FFFFFF"), 3.2);
        var redPen = new Pen(B("#C8102E"), 1.6);
        var d1 = StreamGeometry.Parse("M0 0L24 16M24 0L0 16");
        g.Children.Add(new GeometryDrawing { Pen = whitePen, Geometry = d1 });
        g.Children.Add(new GeometryDrawing { Pen = redPen, Geometry = d1 });
        Rect(g, "#FFFFFF", 9.6, 0, 4.8, H);
        Rect(g, "#FFFFFF", 0, 5.6, W, 4.8);
        Rect(g, "#C8102E", 10.6, 0, 2.8, H);
        Rect(g, "#C8102E", 0, 6.6, W, 2.8);
        return true;
    }

    private static bool TrFlag(DrawingGroup g)
    {
        Rect(g, "#E30A17", 0, 0, W, H);
        Ellipse(g, "#FFFFFF", 9.5, H / 2, 4.0, 4.0);
        Ellipse(g, "#E30A17", 10.6, H / 2, 3.2, 3.2);
        Ellipse(g, "#FFFFFF", 14.5, H / 2, 1.5, 1.5);
        return true;
    }

    private static bool KzFlag(DrawingGroup g)
    {
        Rect(g, "#00AFCA", 0, 0, W, H);
        Rect(g, "#FEC50C", 1.2, 1.5, 1.6, H - 3);
        Ellipse(g, "#FEC50C", 13.0, H / 2, 3.2, 3.2);
        return true;
    }

    private static bool SingaFlag(DrawingGroup g)
    {
        HStripes(g, "#EF3340", "#FFFFFF");
        Ellipse(g, "#FFFFFF", 5.8, 4.0, 2.4, 2.4);
        Ellipse(g, "#EF3340", 6.8, 4.0, 2.0, 2.0);
        return true;
    }

    private static bool KrFlag(DrawingGroup g)
    {
        Rect(g, "#FFFFFF", 0, 0, W, H);
        Ellipse(g, "#CD2E3A", W / 2, H / 2, 4.2, 4.2);
        g.Children.Add(new GeometryDrawing
        {
            Brush = B("#0047A0"),
            Geometry = StreamGeometry.Parse("M7.8 8A4.2 4.2 0 0 0 16.2 8Z")
        });
        return true;
    }

    private static bool CzFlag(DrawingGroup g)
    {
        HStripes(g, "#FFFFFF", "#D7141A");
        g.Children.Add(new GeometryDrawing
        {
            Brush = B("#11457E"),
            Geometry = StreamGeometry.Parse("M0 0L11 8L0 16Z")
        });
        return true;
    }

    private static bool EsFlag(DrawingGroup g)
    {
        Rect(g, "#AA151B", 0, 0, W, H);
        Rect(g, "#F1BF00", 0, 4, W, 8);
        return true;
    }

    private static bool PtFlag(DrawingGroup g)
    {
        Rect(g, "#FF0000", 0, 0, W, H);
        Rect(g, "#006600", 0, 0, 9.6, H);
        Ellipse(g, "#FFCC00", 9.6, H / 2, 2.8, 2.8);
        return true;
    }

    private static bool GrFlag(DrawingGroup g)
    {
        var sh = H / 9;
        for (var i = 0; i < 9; i++)
            Rect(g, i % 2 == 0 ? "#0D5EAF" : "#FFFFFF", 0, i * sh, W, sh + 0.2);
        Rect(g, "#0D5EAF", 0, 0, 9.0, sh * 5);
        Rect(g, "#FFFFFF", 3.6, 0, 1.8, sh * 5);
        Rect(g, "#FFFFFF", 0, sh * 2, 9.0, sh);
        return true;
    }

    private static bool BrFlag(DrawingGroup g)
    {
        Rect(g, "#009C3B", 0, 0, W, H);
        g.Children.Add(new GeometryDrawing
        {
            Brush = B("#FFDF00"),
            Geometry = StreamGeometry.Parse("M12 2L21 8L12 14L3 8Z")
        });
        Ellipse(g, "#002776", 12, 8, 3.2, 3.2);
        return true;
    }

    private static bool IlFlag(DrawingGroup g)
    {
        Rect(g, "#FFFFFF", 0, 0, W, H);
        Rect(g, "#0038B8", 0, 2, W, 2.2);
        Rect(g, "#0038B8", 0, H - 4.2, W, 2.2);
        Ellipse(g, "#0038B8", 12, 8, 2.4, 2.4);
        Ellipse(g, "#FFFFFF", 12, 8, 1.4, 1.4);
        return true;
    }

    private static bool AeFlag(DrawingGroup g)
    {
        HStripes(g, "#00732F", "#FFFFFF", "#111111");
        Rect(g, "#FF0000", 0, 0, 6.2, H);
        return true;
    }

    private static bool GeFlag(DrawingGroup g)
    {
        Rect(g, "#FFFFFF", 0, 0, W, H);
        Rect(g, "#FF0000", 10.2, 0, 3.6, H);
        Rect(g, "#FF0000", 0, 6.2, W, 3.6);
        return true;
    }

    private static bool CornerCanton(DrawingGroup g, string bg, string canton, string mark)
    {
        Rect(g, bg, 0, 0, W, H);
        Rect(g, canton, 0, 0, 11, 8);
        Ellipse(g, mark, 5.2, 4.0, 2.2, 2.2);
        return true;
    }

    private static bool StarOnField(DrawingGroup g, string bg, string star)
    {
        Rect(g, bg, 0, 0, W, H);
        g.Children.Add(new GeometryDrawing
        {
            Brush = B(star),
            Geometry = StreamGeometry.Parse("M12 3.6L13.3 7.2H17.1L14 9.5L15.1 13.1L12 10.9L8.9 13.1L10 9.5L6.9 7.2H10.7Z")
        });
        return true;
    }
}
