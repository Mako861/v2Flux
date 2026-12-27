using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace v2rayN.Desktop.Common;

/// <summary>
/// Automatically adds a compact clear ("×") button inside editable single-line
/// TextBox controls across the desktop app when they contain text.
/// </summary>
public static class V2FluxTextBoxClearHelper
{
    private const string AttachedClass = "v2f-clear-attached";
    private const string ClearButtonClass = "v2f-tb-clear";
    private static bool _installed;

    public static void Install()
    {
        if (_installed)
        {
            return;
        }
        Control.LoadedEvent.AddClassHandler<TextBox>(OnTextBoxLoaded);
        _installed = true;
    }

    private static void OnTextBoxLoaded(TextBox textBox, RoutedEventArgs e)
        => Attach(textBox);

    internal static bool Attach(TextBox textBox)
    {
        if (textBox.Classes.Contains(AttachedClass)
            || textBox.IsReadOnly
            || textBox.AcceptsReturn
            || textBox.PasswordChar != '\0'
            || textBox.InnerRightContent is not null
            || textBox.FindAncestorOfType<ComboBox>() is not null
            || textBox.FindAncestorOfType<NumericUpDown>() is not null)
        {
            return false;
        }

        var clearButton = new Button
        {
            Content = "×",
            Width = 22,
            Height = 22,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 4, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
            IsTabStop = false,
        };
        clearButton.Classes.Add(ClearButtonClass);
        clearButton[!ToolTip.TipProperty] = new DynamicResourceExtension("V2F_ClearField");

        void UpdateVisibility()
            => clearButton.IsVisible = !string.IsNullOrEmpty(textBox.Text) && !textBox.IsReadOnly && textBox.IsEnabled;

        clearButton.Click += (_, _) =>
        {
            textBox.Clear();
            textBox.Focus();
        };

        textBox.TextChanged += (_, _) => UpdateVisibility();
        textBox.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.IsReadOnlyProperty || args.Property == InputElement.IsEnabledProperty)
            {
                UpdateVisibility();
            }
        };

        UpdateVisibility();
        textBox.InnerRightContent = clearButton;
        textBox.Classes.Add(AttachedClass);
        return true;
    }
}
