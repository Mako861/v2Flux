using Avalonia.Controls;
using Avalonia.Interactivity;
using AvaloniaEdit;
using v2rayN.Desktop.Views;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

[NotInParallel]
public class RuleEditorTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task InvalidRawTextStaysEditableInBothEditors(bool dialog)
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            Control editor = dialog ? new V2FluxUserRulesWindow() : new V2FluxRulesView();
            var host = editor as Window ?? new Window { Content = editor, Width = 1280, Height = 800 };
            try
            {
                host.Show();
                host.UpdateLayout();
                var toggle = editor.FindControl<Button>(dialog ? "btnRaw" : "btnToggleRaw")!;
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var raw = editor.FindControl<TextEditor>("txtRawEditor")!;
                var save = editor.FindControl<Button>("btnSave")!;
                var error = editor.FindControl<TextBlock>("txtError")!;
                const string invalid = "not a rule";
                raw.Text = invalid;
                error.Text = string.Empty;
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!host.IsVisible || !save.IsEnabled || raw.Text != invalid || string.IsNullOrWhiteSpace(error.Text))
                {
                    throw new InvalidOperationException("The editor must retain invalid text and allow another save.");
                }
            }
            finally
            {
                host.Close();
            }
        });
    }
}
