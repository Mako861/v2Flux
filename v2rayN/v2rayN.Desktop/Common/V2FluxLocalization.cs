using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace v2rayN.Desktop.Common;

/// <summary>
/// Live-switching localization manager for v2Flux XAML views.
/// Swaps Assets/Localization/Strings.{ru|en}.axaml in Application.Resources.MergedDictionaries
/// so every {DynamicResource V2F_...} updates immediately without restarting the app.
/// </summary>
public static class V2FluxLocalization
{
    public const string DefaultLanguage = "ru";

    private static IResourceProvider? _activeDictionary;
    private static event Action? LanguageChanged;

    public static string CurrentLanguage { get; private set; } = DefaultLanguage;

    public static string ResolveLanguageCode(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return DefaultLanguage;
        }
        return language.Trim().StartsWith("ru", StringComparison.OrdinalIgnoreCase)
            ? "ru"
            : "en";
    }

    public static void Apply(string? language)
    {
        var code = ResolveLanguageCode(language);

        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var uri = new Uri($"avares://v2Flux/Assets/Localization/Strings.{code}.axaml");
        if (AvaloniaXamlLoader.Load(uri) is not IResourceProvider dict)
        {
            return;
        }

        var merged = app.Resources.MergedDictionaries;
        if (_activeDictionary is not null)
        {
            merged.Remove(_activeDictionary);
        }
        else
        {
            // Remove any statically merged default Strings.*.axaml from App.axaml on first swap.
            for (var i = merged.Count - 1; i >= 0; i--)
            {
                if (merged[i] is Avalonia.Markup.Xaml.Styling.ResourceInclude ri
                    && ri.Source?.OriginalString.Contains("Assets/Localization/Strings.", StringComparison.OrdinalIgnoreCase) == true)
                {
                    merged.RemoveAt(i);
                }
            }
        }

        merged.Add(dict);
        _activeDictionary = dict;
        CurrentLanguage = code;
        // Preserve the upstream culture for languages using English as a fallback.
        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != code &&
            (code == "ru" || language?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true))
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(code);
        }
        LanguageChanged?.Invoke();
    }

    // Code-generated labels need the same lifetime as DynamicResource bindings.
    public static void Watch(Control owner, Action refresh)
    {
        // A top-level window is already its own visual root during construction.
        if (owner is Window window)
        {
            window.Opened += (_, _) =>
            {
                LanguageChanged -= refresh;
                LanguageChanged += refresh;
                refresh();
            };
            window.Closed += (_, _) => LanguageChanged -= refresh;
            return;
        }

        owner.AttachedToVisualTree += (_, _) =>
        {
            LanguageChanged -= refresh;
            LanguageChanged += refresh;
            refresh();
        };
        owner.DetachedFromVisualTree += (_, _) => LanguageChanged -= refresh;
    }

    public static string Format(string key, params object?[] values)
    {
        return string.Format(CultureInfo.GetCultureInfo(CurrentLanguage), Get(key), values);
    }

    public static string Get(string key, string fallback = "")
    {
        if (Application.Current is { } app
            && app.TryFindResource(key, app.ActualThemeVariant, out var value)
            && value is string text)
        {
            return text;
        }
        return fallback;
    }
}
