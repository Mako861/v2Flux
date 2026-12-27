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

    [Test]
    public async Task AddRuleDialogAndHelpButtonExistAndPlacementUpdatesRule()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var editor = new V2FluxRulesView();
            var host = new Window { Content = editor, Width = 1280, Height = 800 };
            try
            {
                host.Show();
                host.UpdateLayout();
                var grid = editor.FindControl<DataGrid>("gridRules")!;
                var btnAddRule = editor.FindControl<Button>("btnAddRule");
                var btnRulesHelp = editor.FindControl<Button>("btnRulesHelp");
                if (btnAddRule is null || btnRulesHelp is null)
                {
                    throw new InvalidOperationException("btnAddRule and btnRulesHelp must exist in V2FluxRulesView.");
                }

                var dialog = new V2FluxAddRuleWindow();
                var confirm = dialog.FindControl<Button>("btnConfirm")!;
                if (confirm.IsEnabled)
                {
                    throw new InvalidOperationException("V2FluxAddRuleWindow must disable confirm while value is empty.");
                }
                dialog.Close();

                editor.AddNewRule(V2Flux.Core.UserRulePlacement.Top);
                if (grid.SelectedItem is not RuleRow topRow || topRow.Placement != V2Flux.Core.UserRulePlacement.Top)
                {
                    throw new InvalidOperationException("Adding a Top rule must select it with Top placement.");
                }

                editor.AddNewRule(V2Flux.Core.UserRulePlacement.Bottom);
                if (grid.SelectedItem is not RuleRow bottomRow || bottomRow.Placement != V2Flux.Core.UserRulePlacement.Bottom)
                {
                    throw new InvalidOperationException("Adding a Bottom rule must select it with Bottom placement.");
                }

                bottomRow.PlacementIndex = 0;
                if (bottomRow.Placement != V2Flux.Core.UserRulePlacement.Top || bottomRow.Entry.Rule!.Placement != V2Flux.Core.UserRulePlacement.Top)
                {
                    throw new InvalidOperationException("Changing PlacementIndex must update the underlying rule placement.");
                }
            }
            finally
            {
                host.Close();
            }
        });
    }
}
