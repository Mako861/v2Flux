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
            Bg: "#130F1E",
            Panel: "#1D172B",
            Panel2: "#241D35",
            Panel3: "#2D2442",
            InputBg: "#161122",
            SurfaceSubtle: "#09FFFFFF",
            SurfaceHover: "#13FFFFFF",
            Border: "#322A44",
            BorderStrong: "#4A3C5D",
            Text: "#DCD5E8",
            TextStrong: "#ECE6F4",
            Muted: "#BEB5CD",
            Dim: "#A197B3",
            Accent: "#CDB5F5",
            AccentStrong: "#A782EE",
            AccentSoft: "#2D2542",
            AccentBorder: "#554873",
            Amber: "#ECC47C",
            Success: "#82D4AE",
            Warning: "#E8C074",
            Danger: "#EB96A0",
            DangerBg: "#3A2532",
            Info: "#8FA3D6",
            HeroStart: "#221B34",
            HeroEnd: "#161122",
            OrbInner: "#2C2342",
            OrbOuter: "#1C162B",
            OrbOnInner: "#342654",
            OrbOnOuter: "#201834",
            SuccessSoft: "#1F82D4AE",
            WarningSoft: "#21E8C074",
            NavBg: "#E01C162A"),

        [nameof(ETheme.V2FluxLight)] = new(
            Name: nameof(ETheme.V2FluxLight),
            IsLight: true,
            Bg: "#F3EFF8",
            Panel: "#FFFFFF",
            Panel2: "#F7F4FC",
            Panel3: "#EEE8F7",
            InputBg: "#FFFFFF",
            SurfaceSubtle: "#092E1A54",
            SurfaceHover: "#132E1A54",
            Border: "#DFD8EA",
            BorderStrong: "#C5BAD6",
            Text: "#1C152B",
            TextStrong: "#120B20",
            Muted: "#4B3F63",
            Dim: "#6E6185",
            Accent: "#6D3FD1",
            AccentStrong: "#5B2FC2",
            AccentSoft: "#EFEAF9",
            AccentBorder: "#C9B9EA",
            Amber: "#B4690E",
            Success: "#0D8A5A",
            Warning: "#B45309",
            Danger: "#C81E3F",
            DangerBg: "#FAE8EC",
            Info: "#3B5CCC",
            HeroStart: "#FFFFFF",
            HeroEnd: "#F7F3FC",
            OrbInner: "#FFFFFF",
            OrbOuter: "#ECE6F4",
            OrbOnInner: "#FFFFFF",
            OrbOnOuter: "#EFE7FB",
            SuccessSoft: "#1C0D8A5A",
            WarningSoft: "#1CB45309",
            NavBg: "#E0FFFFFF"),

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
            Bg: "#F2F2F7",
            Panel: "#FFFFFF",
            Panel2: "#F7F7FA",
            Panel3: "#EDEDF2",
            InputBg: "#FFFFFF",
            SurfaceSubtle: "#09000000",
            SurfaceHover: "#11000000",
            Border: "#DCDCE0",
            BorderStrong: "#C7C7CC",
            Text: "#1C1C1E",
            TextStrong: "#111113",
            Muted: "#48484A",
            Dim: "#6E6E73",
            Accent: "#007AFF",
            AccentStrong: "#0062CC",
            AccentSoft: "#E3F0FF",
            AccentBorder: "#ADD2FF",
            Amber: "#D97706",
            Success: "#28A745",
            Warning: "#D97706",
            Danger: "#DC2626",
            DangerBg: "#FCE9E9",
            Info: "#0284C7",
            HeroStart: "#FFFFFF",
            HeroEnd: "#FAFAFC",
            OrbInner: "#F7F7FA",
            OrbOuter: "#ECECF0",
            OrbOnInner: "#F2FBF5",
            OrbOnOuter: "#E3F5E8",
            SuccessSoft: "#1C28A745",
            WarningSoft: "#1CD97706",
            NavBg: "#EBFFFFFF"),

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

        var accentColor = Color.Parse(p.Accent);
        var successColor = Color.Parse(p.Success);
        var orbHighlight = Color.FromArgb(p.IsLight ? (byte)0x55 : (byte)0x38, accentColor.R, accentColor.G, accentColor.B);
        var orbOnHighlight = Color.FromArgb(p.IsLight ? (byte)0x5C : (byte)0x48, successColor.R, successColor.G, successColor.B);

        d["V2FluxOrbBgBrush"] = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.24, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.24, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.76, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.76, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(orbHighlight, 0.0),
                new GradientStop(Color.Parse(p.OrbInner), 0.45),
                new GradientStop(Color.Parse(p.OrbOuter), 1.0),
            ]
        };

        d["V2FluxOrbOnBgBrush"] = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.24, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.24, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.76, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.76, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(orbOnHighlight, 0.0),
                new GradientStop(Color.Parse(p.OrbOnInner), 0.48),
                new GradientStop(Color.Parse(p.OrbOnOuter), 1.0),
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
                new GradientStop(Color.FromArgb(p.IsLight ? (byte)0x38 : (byte)0x48, accentColor.R, accentColor.G, accentColor.B), 0.0),
                new GradientStop(Color.FromArgb(p.IsLight ? (byte)0x14 : (byte)0x1C, accentColor.R, accentColor.G, accentColor.B), 0.55),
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
                new GradientStop(Color.FromArgb(p.IsLight ? (byte)0x48 : (byte)0x64, successColor.R, successColor.G, successColor.B), 0.0),
                new GradientStop(Color.FromArgb(p.IsLight ? (byte)0x1C : (byte)0x28, successColor.R, successColor.G, successColor.B), 0.55),
                new GradientStop(Colors.Transparent, 1.0),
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
        return d;
    }
}
