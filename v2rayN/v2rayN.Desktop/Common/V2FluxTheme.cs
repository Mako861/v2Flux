using Avalonia.Media;
using ServiceLib.Enums;
using ServiceLib.V2Flux;

namespace v2rayN.Desktop.Common;

/// <summary>
/// Semantic color palettes for all 6 v2Flux themes (matching the approved HTML/CSS prototype).
/// Each custom variant inherits Semi Dark or Semi Light base resources for tokens not overridden here,
/// and exports V2Flux* DynamicResource brushes for reusable styles in Assets/V2FluxStyles.axaml.
/// </summary>
public static class V2FluxTheme
{
    public sealed record V2FluxPalette(
        string Name,
        bool IsLight,
        string Bg,
        string Panel,
        string Panel2,
        string Panel3,
        string InputBg,
        string SurfaceSubtle,
        string SurfaceHover,
        string Border,
        string BorderStrong,
        string Text,
        string TextStrong,
        string Muted,
        string Dim,
        string Accent,
        string AccentStrong,
        string AccentSoft,
        string AccentBorder,
        string Amber,
        string Success,
        string Warning,
        string Danger,
        string DangerBg,
        string Info,
        string HeroStart,
        string HeroEnd,
        string OrbInner,
        string OrbOuter,
        string OrbOnInner,
        string OrbOnOuter,
        string SuccessSoft,
        string WarningSoft,
        string NavBg);

    private static readonly Dictionary<string, V2FluxPalette> Palettes = new(StringComparer.Ordinal)
    {
        [nameof(ETheme.V2Flux)] = new(
            Name: nameof(ETheme.V2Flux),
            IsLight: false,
            Bg: "#0A0814",
            Panel: "#120F21",
            Panel2: "#19152E",
            Panel3: "#221C3D",
            InputBg: "#0D0A1A",
            SurfaceSubtle: "#0AFFFFFF",
            SurfaceHover: "#14FFFFFF",
            Border: "#282145",
            BorderStrong: "#3B3163",
            Text: "#E4DFF2",
            TextStrong: "#F4F1FC",
            Muted: "#B8B0CF",
            Dim: "#8E85A8",
            Accent: "#B794FF",
            AccentStrong: "#8B5CF6",
            AccentSoft: "#221942",
            AccentBorder: "#5B3FA8",
            Amber: "#F5C26B",
            Success: "#6EE7B7",
            Warning: "#F5C26B",
            Danger: "#F48B98",
            DangerBg: "#361D2B",
            Info: "#93C5FD",
            HeroStart: "#17122D",
            HeroEnd: "#0B0917",
            OrbInner: "#231B42",
            OrbOuter: "#120E22",
            OrbOnInner: "#261B4A",
            OrbOnOuter: "#140E28",
            SuccessSoft: "#1F6EE7B7",
            WarningSoft: "#21F5C26B",
            NavBg: "#E60F0C1C"),

        [nameof(ETheme.V2FluxLight)] = new(
            Name: nameof(ETheme.V2FluxLight),
            IsLight: true,
            Bg: "#DBD4C8",
            Panel: "#E7E0D5",
            Panel2: "#DED6C9",
            Panel3: "#D3C9BA",
            InputBg: "#ECE6DC",
            SurfaceSubtle: "#092E1A54",
            SurfaceHover: "#132E1A54",
            Border: "#C4B9A9",
            BorderStrong: "#ACA08F",
            Text: "#2B2430",
            TextStrong: "#1D1722",
            Muted: "#574D5E",
            Dim: "#73687B",
            Accent: "#6746A8",
            AccentStrong: "#563794",
            AccentSoft: "#D8CFE3",
            AccentBorder: "#B3A2CC",
            Amber: "#965812",
            Success: "#246E4E",
            Warning: "#965812",
            Danger: "#A83248",
            DangerBg: "#E6CFD4",
            Info: "#3B5CCC",
            HeroStart: "#E6DFD4",
            HeroEnd: "#D9D1C4",
            OrbInner: "#E8E1D6",
            OrbOuter: "#D2C8B9",
            OrbOnInner: "#DCD3E3",
            OrbOnOuter: "#C6B9D3",
            SuccessSoft: "#1C246E4E",
            WarningSoft: "#1C965812",
            NavBg: "#EBE3DCD1"),

        [nameof(ETheme.SimpleGrayDark)] = new(
            Name: nameof(ETheme.SimpleGrayDark),
            IsLight: false,
            Bg: "#18181B",
            Panel: "#222226",
            Panel2: "#2A2A2F",
            Panel3: "#333339",
            InputBg: "#1A1A1E",
            SurfaceSubtle: "#0CFFFFFF",
            SurfaceHover: "#16FFFFFF",
            Border: "#38383E",
            BorderStrong: "#4B4B52",
            Text: "#D8D8DE",
            TextStrong: "#E8E8EC",
            Muted: "#B0B0B8",
            Dim: "#8F8F99",
            Accent: "#0A84FF",
            AccentStrong: "#0070E0",
            AccentSoft: "#1F3147",
            AccentBorder: "#25578D",
            Amber: "#FF9F0A",
            Success: "#30D158",
            Warning: "#FF9F0A",
            Danger: "#FF453A",
            DangerBg: "#402627",
            Info: "#64D2FF",
            HeroStart: "#222226",
            HeroEnd: "#222226",
            OrbInner: "#2A2A2F",
            OrbOuter: "#222226",
            OrbOnInner: "#242D27",
            OrbOnOuter: "#1D241F",
            SuccessSoft: "#2230D158",
            WarningSoft: "#22FF9F0A",
            NavBg: "#EB222226"),

        [nameof(ETheme.SimpleGrayLight)] = new(
            Name: nameof(ETheme.SimpleGrayLight),
            IsLight: true,
            Bg: "#D8D5CE",
            Panel: "#E4E1DA",
            Panel2: "#DBD8D0",
            Panel3: "#D0CCC3",
            InputBg: "#EAE7E1",
            SurfaceSubtle: "#09000000",
            SurfaceHover: "#11000000",
            Border: "#C1BDB4",
            BorderStrong: "#A9A49A",
            Text: "#252422",
            TextStrong: "#181715",
            Muted: "#52504B",
            Dim: "#6E6B64",
            Accent: "#2F5FA8",
            AccentStrong: "#244E8F",
            AccentSoft: "#CFD9E8",
            AccentBorder: "#9DB4D6",
            Amber: "#965A12",
            Success: "#256B45",
            Warning: "#965A12",
            Danger: "#AD3434",
            DangerBg: "#E6D1D1",
            Info: "#0284C7",
            HeroStart: "#E3E0D9",
            HeroEnd: "#D7D3CB",
            OrbInner: "#E6E3DC",
            OrbOuter: "#CFCBC2",
            OrbOnInner: "#D3DFD6",
            OrbOnOuter: "#BFCEBF",
            SuccessSoft: "#1C256B45",
            WarningSoft: "#1C965A12",
            NavBg: "#EBE0DDD6"),

        [nameof(ETheme.Midnight)] = new(
            Name: nameof(ETheme.Midnight),
            IsLight: false,
            Bg: "#070D19",
            Panel: "#10192B",
            Panel2: "#16223A",
            Panel3: "#1D2D4B",
            InputBg: "#091120",
            SurfaceSubtle: "#09FFFFFF",
            SurfaceHover: "#13FFFFFF",
            Border: "#22324F",
            BorderStrong: "#2E4265",
            Text: "#DCD5E8",
            TextStrong: "#ECE6F4",
            Muted: "#BEB5CD",
            Dim: "#A197B3",
            Accent: "#7DD3FC",
            AccentStrong: "#38BDF8",
            AccentSoft: "#18324C",
            AccentBorder: "#346282",
            Amber: "#FBBF24",
            Success: "#82D4AE",
            Warning: "#FBBF24",
            Danger: "#EB96A0",
            DangerBg: "#322434",
            Info: "#7DD3FC",
            HeroStart: "#132138",
            HeroEnd: "#09101D",
            OrbInner: "#1D2D49",
            OrbOuter: "#0E1829",
            OrbOnInner: "#1B3656",
            OrbOnOuter: "#0F1C32",
            SuccessSoft: "#1F82D4AE",
            WarningSoft: "#21FBBF24",
            NavBg: "#DB10192B"),

        [nameof(ETheme.Graphite)] = new(
            Name: nameof(ETheme.Graphite),
            IsLight: false,
            Bg: "#101114",
            Panel: "#191B20",
            Panel2: "#21242B",
            Panel3: "#2A2E36",
            InputBg: "#121418",
            SurfaceSubtle: "#09FFFFFF",
            SurfaceHover: "#13FFFFFF",
            Border: "#2C3039",
            BorderStrong: "#393F4B",
            Text: "#EEF1F5",
            TextStrong: "#F5F7FA",
            Muted: "#C2C8D3",
            Dim: "#949CAB",
            Accent: "#6EE7B7",
            AccentStrong: "#34D399",
            AccentSoft: "#243834",
            AccentBorder: "#366458",
            Amber: "#F3C879",
            Success: "#82D4AE",
            Warning: "#F3C879",
            Danger: "#EB96A0",
            DangerBg: "#382529",
            Info: "#93C5FD",
            HeroStart: "#1F2228",
            HeroEnd: "#17191E",
            OrbInner: "#2A2E36",
            OrbOuter: "#181A1F",
            OrbOnInner: "#1F332C",
            OrbOnOuter: "#181C1F",
            SuccessSoft: "#1F82D4AE",
            WarningSoft: "#21F3C879",
            NavBg: "#E0191B20")
    };

    private static readonly Dictionary<string, ThemeVariant> Variants = new(StringComparer.Ordinal);

    public static IReadOnlyList<string> CustomThemeNames { get; } =
    [
        nameof(ETheme.V2Flux),
        nameof(ETheme.V2FluxLight),
        nameof(ETheme.SimpleGrayDark),
        nameof(ETheme.SimpleGrayLight),
        nameof(ETheme.Midnight),
        nameof(ETheme.Graphite)
    ];

    public static bool IsCustomTheme(string? theme)
    {
        var normalized = ThemeMigration.Normalize(theme);
        return normalized is not null && Palettes.ContainsKey(normalized);
    }

    public static bool IsSelected(string? theme)
        => string.Equals(ThemeMigration.Normalize(theme), nameof(ETheme.V2Flux), StringComparison.Ordinal);

    public static void Apply(string? theme)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        // Config load already normalizes stored themes; this keeps an unknown or
        // stale runtime value on the default custom variant instead of system default.
        var normalized = ThemeMigration.Normalize(theme);
        if (normalized is not null && Palettes.TryGetValue(normalized, out var palette))
        {
            if (!Variants.TryGetValue(normalized, out var variant))
            {
                variant = new ThemeVariant(normalized, palette.IsLight ? ThemeVariant.Light : ThemeVariant.Dark);
                Variants[normalized] = variant;
            }
            if (!app.Resources.ThemeDictionaries.ContainsKey(variant))
            {
                app.Resources.ThemeDictionaries[variant] = BuildPalette(palette);
            }
            app.RequestedThemeVariant = variant;
            return;
        }

        app.RequestedThemeVariant = normalized switch
        {
            nameof(ETheme.Dark) => ThemeVariant.Dark,
            nameof(ETheme.Aquatic) => Semi.Avalonia.SemiTheme.Aquatic,
            nameof(ETheme.Desert) => Semi.Avalonia.SemiTheme.Desert,
            nameof(ETheme.Dusk) => Semi.Avalonia.SemiTheme.Dusk,
            nameof(ETheme.NightSky) => Semi.Avalonia.SemiTheme.NightSky,
            nameof(ETheme.Light) => ThemeVariant.Light,
            _ => ThemeVariant.Default
        };
    }

    public static ResourceDictionary BuildPalette(V2FluxPalette p)
    {
        var d = new ResourceDictionary();
        void Brush(string key, string hex) => d[key] = new SolidColorBrush(Color.Parse(hex));

        // Semantic v2Flux DynamicResource tokens (used by Assets/V2FluxStyles.axaml & views).
        Brush("V2FluxBgBrush", p.Bg);
        Brush("V2FluxPanelBrush", p.Panel);
        Brush("V2FluxPanel2Brush", p.Panel2);
        Brush("V2FluxPanel3Brush", p.Panel3);
        Brush("V2FluxInputBgBrush", p.InputBg);
        Brush("V2FluxSurfaceSubtleBrush", p.SurfaceSubtle);
        Brush("V2FluxSurfaceHoverBrush", p.SurfaceHover);
        Brush("V2FluxBorderBrush", p.Border);
        Brush("V2FluxBorderStrongBrush", p.BorderStrong);
        Brush("V2FluxTextBrush", p.Text);
        Brush("V2FluxTextStrongBrush", p.TextStrong);
        Brush("V2FluxMutedBrush", p.Muted);
        Brush("V2FluxDimBrush", p.Dim);
        Brush("V2FluxAccentBrush", p.Accent);
        Brush("V2FluxAccentStrongBrush", p.AccentStrong);
        Brush("V2FluxAccentSoftBrush", p.AccentSoft);
        Brush("V2FluxAccentBorderBrush", p.AccentBorder);
        Brush("V2FluxAmberBrush", p.Amber);
        Brush("V2FluxSuccessBrush", p.Success);
        Brush("V2FluxWarningBrush", p.Warning);
        Brush("V2FluxDangerBrush", p.Danger);
        Brush("V2FluxDangerBgBrush", p.DangerBg);
        Brush("V2FluxSuccessSoftBrush", p.SuccessSoft);
        Brush("V2FluxWarningSoftBrush", p.WarningSoft);
        Brush("V2FluxNavBgBrush", p.NavBg);

        d["V2FluxHeroBgBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse(p.HeroStart), 0.0),
                new GradientStop(Color.Parse(p.HeroEnd), 1.0),
            ]
        };

        static Color BlendOpaque(Color baseColor, Color tint, double amount)
        {
            var clamped = Math.Clamp(amount, 0.0, 1.0);
            var r = (byte)Math.Round(baseColor.R + ((tint.R - baseColor.R) * clamped));
            var g = (byte)Math.Round(baseColor.G + ((tint.G - baseColor.G) * clamped));
            var b = (byte)Math.Round(baseColor.B + ((tint.B - baseColor.B) * clamped));
            return Color.FromArgb(255, r, g, b);
        }

        var accentColor = Color.Parse(p.Accent);
        var successColor = Color.Parse(p.Success);
        var orbInnerColor = Color.Parse(p.OrbInner);
        var orbOuterColor = Color.Parse(p.OrbOuter);
        var orbOnInnerColor = Color.Parse(p.OrbOnInner);
        var orbOnOuterColor = Color.Parse(p.OrbOnOuter);

        var isOrbitDark = p.Name == nameof(ETheme.V2Flux);
        var isMidnight = p.Name == nameof(ETheme.Midnight);
        var accentStrongColor = Color.Parse(p.AccentStrong);
        var orbOnTintColor = isOrbitDark ? accentStrongColor : successColor;
        var softPaperHighlight = Color.Parse("#EFECE6");

        Brush("V2FluxOrbOnBorderBrush", isOrbitDark ? "#7C5CC8" : (isMidnight ? p.Accent : p.Success));

        var orbTopStop = p.IsLight
            ? BlendOpaque(orbInnerColor, softPaperHighlight, 0.25)
            : BlendOpaque(orbInnerColor, Colors.White, 0.08);
        var orbOnTopStop = p.IsLight
            ? BlendOpaque(orbOnInnerColor, softPaperHighlight, 0.25)
            : BlendOpaque(orbOnInnerColor, isOrbitDark ? accentColor : orbOnTintColor, isOrbitDark ? 0.12 : 0.22);
        var orbOnMidStop = p.IsLight
            ? BlendOpaque(orbOnInnerColor, p.Name == nameof(ETheme.V2FluxLight) ? accentColor : successColor, 0.10)
            : orbOnInnerColor;

        d["V2FluxOrbBgBrush"] = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.25, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.25, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.85, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.85, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(orbTopStop, 0.0),
                new GradientStop(orbInnerColor, 0.52),
                new GradientStop(orbOuterColor, 1.0),
            ]
        };

        d["V2FluxOrbOnBgBrush"] = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.25, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.25, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.85, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.85, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(orbOnTopStop, 0.0),
                new GradientStop(orbOnMidStop, 0.50),
                new GradientStop(orbOnOuterColor, 1.0),
            ]
        };

        d["V2FluxOrbGlowBrush"] = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(p.IsLight ? (byte)0x1E : (byte)0x24, accentColor.R, accentColor.G, accentColor.B), 0.0),
                new GradientStop(Color.FromArgb(p.IsLight ? (byte)0x08 : (byte)0x0A, accentColor.R, accentColor.G, accentColor.B), 0.55),
                new GradientStop(Colors.Transparent, 1.0),
            ]
        };

        d["V2FluxOrbOnGlowBrush"] = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(isOrbitDark ? (byte)0x1E : (p.IsLight ? (byte)0x28 : (byte)0x38), orbOnTintColor.R, orbOnTintColor.G, orbOnTintColor.B), 0.0),
                new GradientStop(Color.FromArgb(isOrbitDark ? (byte)0x08 : (p.IsLight ? (byte)0x0C : (byte)0x12), orbOnTintColor.R, orbOnTintColor.G, orbOnTintColor.B), 0.55),
                new GradientStop(Colors.Transparent, 1.0),
            ]
        };

        var isSimpleGray = p.Name is nameof(ETheme.SimpleGrayDark) or nameof(ETheme.SimpleGrayLight);
        var amberColor = Color.Parse(p.Amber);
        var borderStrongColor = Color.Parse(p.BorderStrong);

        if (isSimpleGray)
        {
            d["V2FluxHeroGlowPrimaryBrush"] = Brushes.Transparent;
            d["V2FluxHeroGlowSecondaryBrush"] = Brushes.Transparent;
        }
        else
        {
            d["V2FluxHeroGlowPrimaryBrush"] = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.48, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.48, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.62, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.56, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(p.IsLight ? (byte)0x24 : (byte)0x32, accentStrongColor.R, accentStrongColor.G, accentStrongColor.B), 0.0),
                    new GradientStop(Color.FromArgb(p.IsLight ? (byte)0x0E : (byte)0x12, accentStrongColor.R, accentStrongColor.G, accentStrongColor.B), 0.48),
                    new GradientStop(Colors.Transparent, 1.0),
                ]
            };

            d["V2FluxHeroGlowSecondaryBrush"] = new RadialGradientBrush
            {
                Center = new RelativePoint(0.82, 0.82, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.82, 0.82, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.48, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.42, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(p.IsLight ? (byte)0x1C : (byte)0x20, amberColor.R, amberColor.G, amberColor.B), 0.0),
                    new GradientStop(Colors.Transparent, 1.0),
                ]
            };
        }

        byte patternAlpha = isSimpleGray ? (byte)0x14 : (p.IsLight ? (byte)0x26 : (byte)0x24);
        var patternColor = isSimpleGray ? Color.Parse(p.Dim) : accentColor;
        d["V2FluxHeroPatternBrush"] = BuildHeroPatternBrush(Color.FromArgb(patternAlpha, patternColor.R, patternColor.G, patternColor.B));
        d["V2FluxHeroPatternMaskBrush"] = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.78, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.76, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Colors.Black, 0.0),
                new GradientStop(Colors.Black, 0.32),
                new GradientStop(Colors.Transparent, 0.98),
            ]
        };

        d["V2FluxOrbRingBrush"] = new SolidColorBrush(Color.FromArgb(p.IsLight ? (byte)0x40 : (byte)0x55, borderStrongColor.R, borderStrongColor.G, borderStrongColor.B));
        var orbPinkStop = p.Name == nameof(ETheme.V2Flux)
            ? Color.Parse("#EB84C0")
            : (p.Name == nameof(ETheme.V2FluxLight) ? Color.Parse("#BE185D") : accentStrongColor);
        d["V2FluxOrbOnRingBrush"] = isOrbitDark
            ? new ConicGradientBrush
            {
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.Parse("#8E6CE0"), 0.0),
                    new GradientStop(Color.Parse("#A8649A"), 0.33),
                    new GradientStop(Color.Parse("#6366B8"), 0.66),
                    new GradientStop(Color.Parse("#8E6CE0"), 1.0),
                ]
            }
            : new ConicGradientBrush
            {
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(accentColor, 0.0),
                    new GradientStop(orbPinkStop, 0.25),
                    new GradientStop(amberColor, 0.50),
                    new GradientStop(successColor, 0.75),
                    new GradientStop(accentColor, 1.0),
                ]
            };

        // Semi.Avalonia primary / secondary / tertiary tokens.
        Brush("SemiColorPrimary", p.AccentStrong);
        Brush("SemiColorPrimaryPointerover", p.Accent);
        Brush("SemiColorPrimaryActive", p.AccentStrong);
        Brush("SemiColorPrimaryDisabled", p.Border);
        Brush("SemiColorPrimaryLight", p.AccentSoft);
        Brush("SemiColorPrimaryLightPointerover", p.Panel3);
        Brush("SemiColorPrimaryLightActive", p.AccentBorder);

        Brush("SemiColorSecondary", p.Amber);
        Brush("SemiColorSecondaryPointerover", p.Amber);
        Brush("SemiColorSecondaryActive", p.Warning);
        Brush("SemiColorSecondaryDisabled", p.Border);
        Brush("SemiColorSecondaryLight", p.Panel2);
        Brush("SemiColorSecondaryLightPointerover", p.Panel3);
        Brush("SemiColorSecondaryLightActive", p.BorderStrong);

        Brush("SemiColorTertiary", p.Accent);
        Brush("SemiColorTertiaryPointerover", p.AccentStrong);
        Brush("SemiColorTertiaryActive", p.Accent);
        Brush("SemiColorTertiaryLight", p.Panel2);
        Brush("SemiColorTertiaryLightPointerover", p.Panel3);
        Brush("SemiColorTertiaryLightActive", p.BorderStrong);

        // Surfaces.
        Brush("SemiColorBackground0", p.Bg);
        Brush("SemiColorBackground1", p.Panel);
        Brush("SemiColorBackground2", p.Panel2);
        Brush("SemiColorBackground3", p.Panel3);
        Brush("SemiColorBackground4", p.BorderStrong);
        Brush("SemiColorFill0", p.Panel);
        Brush("SemiColorFill1", p.Panel2);
        Brush("SemiColorFill2", p.Panel3);
        Brush("SemiColorWindow", p.Bg);
        Brush("SemiColorWindowText", p.TextStrong);
        Brush("SemiColorButtonFace", p.Panel2);
        Brush("SemiColorButtonText", p.TextStrong);
        Brush("SemiColorNavBackground", p.Panel);
        Brush("SemiColorOverlayBackground", p.Bg);

        // Text & borders.
        Brush("SemiColorText0", p.TextStrong);
        Brush("SemiColorText1", p.Text);
        Brush("SemiColorText2", p.Muted);
        Brush("SemiColorText3", p.Dim);
        Brush("SemiColorGrayText", p.Dim);
        Brush("SemiColorBorder", p.Border);
        Brush("SemiColorFocusBorder", p.Accent);
        Brush("SemiColorDisabledBackground", p.Panel2);
        Brush("SemiColorDisabledBorder", p.Border);
        Brush("SemiColorDisabledFill", p.Panel2);
        Brush("SemiColorDisabledText", p.Dim);
        Brush("SemiColorBlack", p.IsLight ? "#111113" : "#0F0D14");
        Brush("SemiColorWhite", p.IsLight ? "#FFFFFF" : p.TextStrong);

        // Semantic status colors.
        Brush("SemiColorDanger", p.Danger);
        Brush("SemiColorDangerPointerover", p.Danger);
        Brush("SemiColorDangerActive", p.Danger);
        Brush("SemiColorDangerLight", p.DangerBg);
        Brush("SemiColorDangerLightPointerover", p.DangerBg);
        Brush("SemiColorDangerLightActive", p.DangerBg);

        Brush("SemiColorSuccess", p.Success);
        Brush("SemiColorSuccessPointerover", p.Success);
        Brush("SemiColorSuccessActive", p.Success);
        Brush("SemiColorSuccessLight", p.Panel2);
        Brush("SemiColorSuccessLightPointerover", p.Panel3);
        Brush("SemiColorSuccessLightActive", p.BorderStrong);

        Brush("SemiColorWarning", p.Warning);
        Brush("SemiColorWarningPointerover", p.Amber);
        Brush("SemiColorWarningLight", p.Panel2);
        Brush("SemiColorWarningLightPointerover", p.Panel3);
        Brush("SemiColorWarningLightActive", p.BorderStrong);

        Brush("SemiColorInformation", p.Info);
        Brush("SemiColorInformationPointerover", p.Info);
        Brush("SemiColorInformationActive", p.Info);
        Brush("SemiColorInformationLight", p.Panel2);
        Brush("SemiColorInformationLightPointerover", p.Panel3);
        Brush("SemiColorInformationLightActive", p.BorderStrong);

        Brush("SemiColorLink", p.Accent);
        Brush("SemiColorLinkPointerover", p.AccentStrong);
        Brush("SemiColorLinkActive", p.Accent);
        Brush("SemiColorLinkVisited", p.AccentStrong);
        Brush("SemiColorHighlight", p.AccentStrong);
        Brush("SemiColorHighlightBackground", p.AccentSoft);
        Brush("SemiColorHighlightText", p.TextStrong);
        Brush("SemiColorHotlight", p.Accent);

        // Semi DataGrid resolves its SemiColor aliases with StaticResource before this
        // variant's palette is applied. Override the actual DataGrid keys so its
        // DynamicResource lookups follow the active v2Flux theme.
        d["DataGridLineBrush"] = d["SemiColorBorder"];
        d["DataGridBackground"] = d["SemiColorBackground1"];
        d["DataGridCellFocusBorderBrush"] = d["SemiColorFocusBorder"];
        d["DataGridCellCurrentBorderBrush"] = d["SemiColorBorder"];
        d["DataGridCellErrorBrush"] = d["SemiColorDangerLight"];
        d["DataGridColumnHeaderForeground"] = d["SemiColorSecondary"];
        d["DataGridColumnHeaderBackground"] = d["SemiColorBackground2"];
        d["DataGridColumnHeaderPointeroverBackground"] = d["SemiColorBackground3"];
        d["DataGridColumnHeaderPressedBackground"] = d["SemiColorBackground4"];
        d["DataGridRowErrorBackground"] = d["SemiColorDangerLight"];
        d["DataGridRowPointeroverBackground"] = d["SemiColorFill2"];
        d["DataGridRowSelectedBackground"] = d["SemiColorPrimaryLightPointerover"];
        d["DataGridRowSelectedPointeroverBackground"] = d["SemiColorPrimaryLightActive"];
        d["DataGridRowGroupHeaderExpandIconForeground"] = d["SemiColorText2"];
        d["DataGridRowGroupHeaderBackground"] = d["SemiColorFill0"];
        d["DataGridRowGroupHeaderCurrentBorderBrush"] = d["SemiColorBorder"];
        d["DataGridDisabledBackground"] = d["SemiColorDisabledFill"];
        d["DataGridScrollBarsSeparatorBackground"] = d["SemiColorFill0"];
        d["DataGridDropLocationIndicatorBackground"] = d["SemiColorPrimary"];

        // Semi ComboBox / ComboBoxItem also resolve SemiColor aliases early; override
        // their actual keys so dropdown popups (including in the tray popup) always follow
        // the active v2Flux theme.
        d["ComboBoxBackground"] = d["V2FluxInputBgBrush"];
        d["ComboBoxPointeroverBackground"] = d["V2FluxPanel2Brush"];
        d["ComboBoxPressedBackground"] = d["V2FluxPanel3Brush"];
        d["ComboBoxBorderBrush"] = d["V2FluxBorderBrush"];
        d["ComboBoxPointeroverBorderBrush"] = d["V2FluxBorderStrongBrush"];
        d["ComboBoxFocusBorderBrush"] = d["V2FluxAccentBorderBrush"];
        d["ComboBoxForeground"] = d["V2FluxTextStrongBrush"];
        d["ComboBoxPopupBackground"] = d["V2FluxPanelBrush"];
        d["ComboBoxPopupBorderBrush"] = d["V2FluxBorderStrongBrush"];
        d["ComboBoxItemForeground"] = d["V2FluxTextBrush"];
        d["ComboBoxItemPointeroverBackground"] = d["V2FluxSurfaceHoverBrush"];
        d["ComboBoxItemPointeroverForeground"] = d["V2FluxTextStrongBrush"];
        d["ComboBoxItemSelectedBackground"] = d["V2FluxAccentSoftBrush"];
        d["ComboBoxItemSelectedForeground"] = d["V2FluxTextStrongBrush"];
        d["ComboBoxItemSelectedPointeroverBackground"] = d["V2FluxAccentSoftBrush"];
        return d;
    }

    private static DrawingBrush BuildHeroPatternBrush(Color strokeColor)
    {
        var pen = new Pen(new SolidColorBrush(strokeColor), 1.25)
        {
            LineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };

        var group = new DrawingGroup();

        // Invisible 180x180 bounds rectangle keeps the DrawingBrush tile strictly 180x180.
        group.Children.Add(new GeometryDrawing
        {
            Brush = Brushes.Transparent,
            Geometry = new RectangleGeometry(new Rect(0, 0, 180, 180))
        });

        void StrokePath(string pathData)
        {
            group.Children.Add(new GeometryDrawing
            {
                Pen = pen,
                Geometry = Geometry.Parse(pathData)
            });
        }

        void StrokeEllipse(double cx, double cy, double rx, double ry)
        {
            group.Children.Add(new GeometryDrawing
            {
                Pen = pen,
                Geometry = new EllipseGeometry(new Rect(cx - rx, cy - ry, rx * 2, ry * 2))
            });
        }

        // Exact 9 minimalist icons from v2Flux-ui-design/styles.css (.hero-pattern).
        // 1. Shield
        StrokePath("M28 24l12 4v9c0 8-5 14-12 17-7-3-12-9-12-17v-9l12-4z");
        // 2. Globe
        StrokeEllipse(92, 34, 12, 12);
        StrokePath("M80 34h24M92 22c4 4 6 8 6 12s-2 8-6 12c-4-4-6-8-6-12s2-8 6-12z");
        // 3. Padlock
        group.Children.Add(new GeometryDrawing
        {
            Pen = pen,
            Geometry = new RectangleGeometry(new Rect(140, 26, 18, 14), 3, 3)
        });
        StrokePath("M144 26v-5a5 5 0 0 1 10 0v5");
        // 4. Wi-Fi waves
        StrokePath("M22 92c4-5 12-5 16 0M25 97c2-3 8-3 10 0M30 102h0.01");
        // 5. Network nodes triangle
        StrokeEllipse(86, 96, 3, 3);
        StrokeEllipse(106, 84, 3, 3);
        StrokeEllipse(108, 108, 3, 3);
        StrokePath("M89 94l14-8M89 98l16 8M106 87l2 18");
        // 6. Paper plane
        StrokePath("M144 92l20-8-7 20-3-9-10-3z");
        // 7. Key
        StrokeEllipse(34, 148, 6, 6);
        StrokePath("M40 148h16M50 148v5M54 148v4");
        // 8. Radar arc
        StrokePath("M84 150c6-12 20-12 26 0");
        StrokeEllipse(97, 149, 2.5, 2.5);
        // 9. Tilted orbit planet
        group.Children.Add(new GeometryDrawing
        {
            Pen = pen,
            Geometry = new EllipseGeometry(new Rect(148 - 16, 148 - 7, 32, 14))
            {
                Transform = new RotateTransform(-22, 148, 148)
            }
        });
        StrokeEllipse(148, 148, 2.2, 2.2);

        return new DrawingBrush
        {
            Drawing = group,
            TileMode = TileMode.Tile,
            Stretch = Stretch.None,
            SourceRect = new RelativeRect(0, 0, 180, 180, RelativeUnit.Absolute),
            DestinationRect = new RelativeRect(0, 0, 180, 180, RelativeUnit.Absolute)
        };
    }
}
