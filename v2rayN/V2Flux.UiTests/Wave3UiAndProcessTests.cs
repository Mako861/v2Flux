using Avalonia.Controls;
using V2Flux.Core;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

[NotInParallel]
public class Wave3UiAndProcessTests
{
    [Test]
    public async Task RulesStateCountsFiltersAndIsolatesRulesFromGlobalDraft()
    {
        var state = new V2FluxRulesState();
        state.Draft.Entries.Add(new UserRuleEntry
        {
            Kind = UserRuleEntryKind.Rule,
            Rule = new UserRule("DOMAIN", "alpha.example", "DIRECT"),
            Raw = "DOMAIN,alpha.example,DIRECT",
        });
        state.Draft.Entries.Add(new UserRuleEntry
        {
            Kind = UserRuleEntryKind.DisabledRule,
            Rule = new UserRule("DOMAIN", "beta.example", "PROXY"),
            Raw = "# DOMAIN,beta.example,PROXY",
        });
        state.Draft.Entries.Add(new UserRuleEntry
        {
            Kind = UserRuleEntryKind.Invalid,
            Raw = "INVALID",
            Error = "bad",
        });

        var (enabled, total, errors) = state.CountRules();
        await Assert.That(enabled).IsEqualTo(1);
        await Assert.That(total).IsEqualTo(2);
        await Assert.That(errors).IsEqualTo(1);

        state.Search = "beta";
        state.RebuildRows();
        await Assert.That(state.Rows.Count).IsEqualTo(1);
        await Assert.That(state.Rows[0].Value).IsEqualTo("beta.example");

        state.Global = true;
        state.Search = string.Empty;
        state.RebuildRows();
        await Assert.That(state.Rows.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ActiveRulesSubPageRendersEmptyStateCleanlyWithoutBlocking()
    {
        await HeadlessUiSession.RunAsync(async () =>
        {
            var view = new V2FluxRulesView();
            var host = new Window { Content = view };
            try
            {
                host.Show();
                view.FindControl<Button>("btnSetActiveRules")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Assert.That(view.FindControl<Grid>("panelActiveRules")!.IsVisible).IsTrue();
                await Assert.That(view.FindControl<TextBlock>("txtActiveRulesEmpty")!.IsVisible).IsTrue();
                await Assert.That(view.ActiveRulesClipboardText()).IsEmpty();
                view.DisplayActiveRules(new("test", false, false,
                    [new(1, "", "DOMAIN", "example.org", "PROXY", "", false),
                     new(2, "", "DOMAIN", "example.net", "DIRECT", "", false),
                     new(3, "", "DOMAIN", "other.net", "PROXY", "", false)], [], []));
                view.FindControl<TextBox>("txtActiveRulesSearch")!.Text = "example";
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                view.FindControl<ComboBox>("cmbActiveRulesPolicy")!.SelectedIndex = 1;
                await Assert.That(view.ActiveRulesClipboardText()).IsEqualTo("1. DOMAIN,example.org,PROXY");
            }
            finally
            {
                host.Close();
            }
        });
    }
}
