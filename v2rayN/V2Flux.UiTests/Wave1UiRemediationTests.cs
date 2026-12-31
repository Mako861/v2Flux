using Avalonia.Controls;
using Avalonia.Media;
using ReactiveUI;
using V2Flux.Core;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;
using v2rayN.Desktop.Views.V2Flux;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;

namespace V2Flux.UiTests;

[NotInParallel]
public class Wave1UiRemediationTests
{
    [Test]
    public async Task RuleRowPlacementIndexIgnoresNegativeSelectionAndPreservesBottomOnLanguageSwitch()
    {
        var entry = new UserRuleEntry
        {
            Kind = UserRuleEntryKind.Rule,
            Rule = new UserRule("DOMAIN", "example.com", "DIRECT", Placement: UserRulePlacement.Bottom),
            Raw = "DOMAIN,example.com,DIRECT",
        };
        var row = new RuleRow(entry);
        await Assert.That(row.Placement).IsEqualTo(UserRulePlacement.Bottom);
        await Assert.That(row.PlacementIndex).IsEqualTo(1);

        row.PlacementIndex = -1;
        await Assert.That(row.Placement).IsEqualTo(UserRulePlacement.Bottom);
        await Assert.That(row.PlacementIndex).IsEqualTo(1);

        await HeadlessUiSession.RunAsync(() =>
        {
            var settings = ServiceLib.Handler.Data.ConfigTextHandler.Config.V2FluxItem;
            var original = settings.UserRulesText;
            var originalLang = Loc.CurrentLanguage;
            settings.UserRulesText = "# USER_DOWN_RULES\nDOMAIN,bottom.example,DIRECT\n";
            var view = new V2FluxRulesView();
            var host = new Window { Content = view };
            try
            {
                host.Show();
                var grid = view.FindControl<DataGrid>("gridRules")!;
                var rows = grid.ItemsSource!.Cast<RuleRow>().ToList();
                if (rows.Count != 1 || rows[0].Placement != UserRulePlacement.Bottom)
                {
                    throw new InvalidOperationException("Expected initial Bottom rule.");
                }

                var nextLang = string.Equals(originalLang, "ru", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
                Loc.Apply(nextLang);
                if (rows[0].Placement != UserRulePlacement.Bottom || rows[0].PlacementIndex != 1)
                {
                    throw new InvalidOperationException($"Language switch reset placement to {rows[0].Placement}.");
                }
            }
            finally
            {
                Loc.Apply(originalLang);
                settings.UserRulesText = original;
                host.Close();
            }
        });
    }

    [Test]
    public async Task EditingRuleRowUpdatesCountAndErrorIndicatorsInRulesView()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var settings = ServiceLib.Handler.Data.ConfigTextHandler.Config.V2FluxItem;
            var original = settings.UserRulesText;
            settings.UserRulesText = "DOMAIN,valid.example,DIRECT\n";
            var view = new V2FluxRulesView();
            var host = new Window { Content = view };
            try
            {
                host.Show();
                var grid = view.FindControl<DataGrid>("gridRules")!;
                var txtErrors = view.FindControl<TextBlock>("txtErrors")!;
                var txtCount = view.FindControl<TextBlock>("txtCount")!;
                var row = grid.ItemsSource!.Cast<RuleRow>().Single();

                var errorsBefore = txtErrors.Text;
                row.Value = string.Empty;
                if (txtErrors.Text == errorsBefore)
                {
                    throw new InvalidOperationException("Expected txtErrors to update when rule value became invalid.");
                }

                var countBefore = txtCount.Text;
                row.Enabled = false;
                if (txtCount.Text == countBefore)
                {
                    throw new InvalidOperationException("Expected txtCount to update when rule was disabled.");
                }
            }
            finally
            {
                settings.UserRulesText = original;
                host.Close();
            }
        });
    }

    [Test]
    public async Task ExecuteSafeHandlesSynchronousCompletionAndIsolatesOnNextExceptions()
    {
        var calls = 0;
        var syncCmd = ReactiveCommand.Create(() =>
        {
            calls++;
            return 42;
        });

        var received = 0;
        syncCmd.ExecuteSafe("UiTests.SyncThrow", value =>
        {
            received = value;
            throw new InvalidOperationException("callback boom");
        });

        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(received).IsEqualTo(42);
    }

    [Test]
    public async Task ConfirmWindowUsesGridHeaderAndDynamicTitle()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            const string customTitle = "Custom Confirmation Title";
            var window = new V2FluxConfirmWindow(customTitle, "Body text", "Cancel", "OK");
            try
            {
                if (window.Title != customTitle)
                {
                    throw new InvalidOperationException($"Expected dynamic Title '{customTitle}', got '{window.Title}'.");
                }
                var txtTitle = window.FindControl<TextBlock>("txtTitle")!;
                if (txtTitle.Parent is not Grid)
                {
                    throw new InvalidOperationException($"Expected Grid parent for txtTitle, got {txtTitle.Parent?.GetType().Name}.");
                }
                if (txtTitle.TextWrapping != TextWrapping.Wrap)
                {
                    throw new InvalidOperationException("Expected TextWrapping.Wrap on txtTitle.");
                }
            }
            finally
            {
                window.Close();
            }
        });
    }
}
