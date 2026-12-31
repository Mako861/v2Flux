using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace v2rayN.Desktop.Common;

/// <summary>
/// Applies the unified frameless Flux Orbit window chrome (matching MainWindow)
/// to secondary v2Flux dialog windows.
/// </summary>
public static class V2FluxWindowChrome
{
    public const string RootName = "v2fChromeRoot";
    public const string TitleBarName = "v2fChromeTitleBar";

    private static readonly Dictionary<int, Bitmap?> CachedIcons = new();
    private static readonly object IconLock = new();

    internal static Bitmap? GetBrandIcon(int width = 36)
    {
        lock (IconLock)
        {
            if (CachedIcons.TryGetValue(width, out var cached))
            {
                return cached;
            }
            Bitmap? bitmap = null;
            try
            {
                using var stream = AssetLoader.Open(new Uri("avares://v2Flux/Assets/v2Flux-1024.png"));
                bitmap = Bitmap.DecodeToWidth(stream, width);
            }
            catch
            {
                bitmap = null;
            }
            CachedIcons[width] = bitmap;
            return bitmap;
        }
    }

    public static void Apply(Window window)
    {
        if (window.Content is Border { Name: RootName })
        {
            return;
        }

        var isMacOs = OperatingSystem.IsMacOS();
        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaTitleBarHeightHint = 48;
        window.WindowDecorations = isMacOs ? WindowDecorations.Full : WindowDecorations.BorderOnly;
        window[!TemplatedControl.BackgroundProperty] = new DynamicResourceExtension("V2FluxBgBrush");

        var titleText = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        titleText[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("V2FluxTextStrongBrush");
        titleText.Bind(TextBlock.TextProperty, new Binding(nameof(Window.Title)) { Source = window });

        var leftStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = isMacOs ? new Thickness(72, 0, 0, 0) : new Thickness(0)
        };
        if (GetBrandIcon() is { } icon)
        {
            leftStack.Children.Add(new Image
            {
                Width = 18,
                Height = 18,
                VerticalAlignment = VerticalAlignment.Center,
                Source = icon
            });
        }
        leftStack.Children.Add(titleText);

        var rightStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (!isMacOs)
        {
            if (window.CanResize)
            {
                var btnMaximize = new Button
                {
                    Content = "□",
                    Classes = { "v2f-win-btn" }
                };
                btnMaximize.Click += (_, _) =>
                {
                    window.WindowState = window.WindowState == WindowState.Maximized
                        ? WindowState.Normal
                        : WindowState.Maximized;
                };
                rightStack.Children.Add(btnMaximize);
            }

            var btnClose = new Button
            {
                Content = "✕",
                Classes = { "v2f-win-close" }
            };
            btnClose.Click += (_, _) => window.Close();
            rightStack.Children.Add(btnClose);
        }

        var headerGrid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
            ColumnSpacing = 8
        };
        Grid.SetColumn(leftStack, 0);
        Grid.SetColumn(rightStack, 1);
        headerGrid.Children.Add(leftStack);
        headerGrid.Children.Add(rightStack);

        var titleBar = new Border
        {
            Name = TitleBarName,
            Padding = new Thickness(12, 10, 6, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerGrid
        };
        titleBar[!Border.BackgroundProperty] = new DynamicResourceExtension("V2FluxNavBgBrush");
        titleBar[!Border.BorderBrushProperty] = new DynamicResourceExtension("V2FluxBorderBrush");
        DockPanel.SetDock(titleBar, Dock.Top);

        titleBar.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
            {
                return;
            }
            if (e.Source is Control src)
            {
                var cur = src as Visual;
                while (cur is not null && !ReferenceEquals(cur, titleBar))
                {
                    if (cur is Button or TextBox or ComboBox or MenuItem)
                    {
                        return;
                    }
                    cur = cur.GetVisualParent();
                }
            }
            if (e.ClickCount == 2 && window.CanResize)
            {
                window.WindowState = window.WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;
            }
            else if (e.ClickCount == 1)
            {
                window.BeginMoveDrag(e);
            }
        };

        var existingContent = window.Content;
        window.Content = null;

        var layout = new DockPanel { LastChildFill = true };
        layout.Children.Add(titleBar);
        if (existingContent is Control control)
        {
            layout.Children.Add(control);
        }

        var root = new Border
        {
            Name = RootName,
            BorderThickness = new Thickness(1),
            Child = layout
        };
        root[!Border.BorderBrushProperty] = new DynamicResourceExtension("V2FluxBorderBrush");
        root[!Border.BackgroundProperty] = new DynamicResourceExtension("V2FluxBgBrush");

        window.Content = root;
    }
}
