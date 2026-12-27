using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

[NotInParallel]
public class UiPolishRoundTests
{
    [Test]
    public async Task ConnectedTimerPreservesStartWhileCoreStillRunningAndClearsWhenStopped()
    {
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-5);
        var now = DateTimeOffset.UtcNow;

        // Connected keeps existing start time or initializes it.
        await Assert.That(V2FluxHomeView.ResolveConnectedSince(null, isConnected: true, isCoreRunning: true, now)).IsEqualTo(now);
        await Assert.That(V2FluxHomeView.ResolveConnectedSince(t0, isConnected: true, isCoreRunning: true, now)).IsEqualTo(t0);

        // User tapped disable TUN and is viewing / cancelled the confirm dialog (core still running).
        await Assert.That(V2FluxHomeView.ResolveConnectedSince(t0, isConnected: false, isCoreRunning: true, now)).IsEqualTo(t0);

        // Core actually stopped -> reset timer.
        await Assert.That(V2FluxHomeView.ResolveConnectedSince(t0, isConnected: false, isCoreRunning: false, now)).IsNull();
    }

    [Test]
    public async Task TextBoxClearHelperAttachesClearsAndSkipsUnsupportedBoxes()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var tb = new TextBox { Text = string.Empty };
            if (!V2FluxTextBoxClearHelper.Attach(tb) || tb.InnerRightContent is not Button clearBtn)
            {
                throw new InvalidOperationException("Clear button must attach to editable single-line TextBox.");
            }
            if (clearBtn.IsVisible)
            {
                throw new InvalidOperationException("Clear button must be hidden when TextBox is empty.");
            }

            tb.Text = "hello";
            Dispatcher.UIThread.RunJobs();
            if (!clearBtn.IsVisible)
            {
                throw new InvalidOperationException("Clear button must appear when TextBox has text.");
            }

            clearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            if (!string.IsNullOrEmpty(tb.Text) || clearBtn.IsVisible)
            {
                throw new InvalidOperationException("Clicking clear button must empty the TextBox and hide itself.");
            }

            if (V2FluxTextBoxClearHelper.Attach(new TextBox { IsReadOnly = true })
                || V2FluxTextBoxClearHelper.Attach(new TextBox { AcceptsReturn = true })
                || V2FluxTextBoxClearHelper.Attach(new TextBox { PasswordChar = '*' }))
            {
                throw new InvalidOperationException("Clear button must skip read-only, multiline, and password TextBoxes.");
            }
        });
    }

    [Test]
    public async Task NewAutofitHelpAndResetNameButtonsExistAcrossViews()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var settings = new V2FluxSettingsView();
            if (settings.FindControl<Button>("btnTunStackHelp") is null)
            {
                throw new InvalidOperationException("V2FluxSettingsView must contain btnTunStackHelp.");
            }

            var rules = new V2FluxRulesView();
            if (rules.FindControl<Button>("btnAutofitRules") is null)
            {
                throw new InvalidOperationException("V2FluxRulesView must contain btnAutofitRules.");
            }

            (Window Window, string ButtonName)[] dialogs =
            [
                (new V2FluxProfileRulesWindow(), "btnAutofitProfileRules"),
                (new V2FluxSubSettingWindow(), "btnAutofitColumnWidth"),
                (new V2FluxRoutingSettingWindow(), "btnAutofitColumnWidth"),
                (new V2FluxRoutingRuleSettingWindow(), "btnAutofitColumnWidth"),
                (new V2FluxAddGroupServerWindow(), "btnAutofitColumnWidth"),
                (new V2FluxUserRulesWindow(), "btnAutofitColumnWidth"),
                (new V2FluxSubEditWindow(), "btnResetSubName"),
            ];

            foreach (var (window, buttonName) in dialogs)
            {
                try
                {
                    if (window.FindControl<Button>(buttonName) is null)
                    {
                        throw new InvalidOperationException($"{window.GetType().Name} must contain {buttonName}.");
                    }
                }
                finally
                {
                    window.Close();
                }
            }
        });
    }

    [Test]
    public async Task StatsPollingStopsWhenTrafficCardOrMinimalModeHidesRealTimeSpeed()
    {
        var cfg = new ServiceLib.Models.Configs.Config
        {
            GuiItem = new() { DisplayRealTimeSpeed = true, EnableStatistics = false },
            V2FluxItem = new() { HideHomeTraffic = false, MinimalHomeMode = false },
        };
        await Assert.That(ServiceLib.Manager.StatisticsManager.ShouldPollCoreStats(cfg)).IsTrue();

        cfg.V2FluxItem.HideHomeTraffic = true;
        await Assert.That(ServiceLib.Manager.StatisticsManager.ShouldPollCoreStats(cfg)).IsFalse();

        cfg.V2FluxItem.HideHomeTraffic = false;
        cfg.V2FluxItem.MinimalHomeMode = true;
        await Assert.That(ServiceLib.Manager.StatisticsManager.ShouldPollCoreStats(cfg)).IsFalse();

        // When persistent statistics are enabled, polling continues regardless of card visibility.
        cfg.GuiItem.EnableStatistics = true;
        await Assert.That(ServiceLib.Manager.StatisticsManager.ShouldPollCoreStats(cfg)).IsTrue();

        cfg.GuiItem.EnableStatistics = false;
        cfg.GuiItem.DisplayRealTimeSpeed = false;
        cfg.V2FluxItem.MinimalHomeMode = false;
        await Assert.That(ServiceLib.Manager.StatisticsManager.ShouldPollCoreStats(cfg)).IsFalse();
    }

    [Test]
    public async Task HelpPingCardSettingsSearchAndTransparentSecondaryGlowWorkAcrossThemes()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var app = Avalonia.Application.Current!;
            foreach (var theme in new[]
            {
                nameof(ServiceLib.Enums.ETheme.V2Flux),
                nameof(ServiceLib.Enums.ETheme.V2FluxLight),
                nameof(ServiceLib.Enums.ETheme.SimpleGrayDark),
                nameof(ServiceLib.Enums.ETheme.SimpleGrayLight),
                nameof(ServiceLib.Enums.ETheme.Midnight),
                nameof(ServiceLib.Enums.ETheme.Graphite),
            })
            {
                V2FluxTheme.Apply(theme);
                if (!app.TryFindResource("V2FluxHeroGlowSecondaryBrush", app.ActualThemeVariant, out var brushObj)
                    || brushObj is not Avalonia.Media.ISolidColorBrush solid
                    || solid.Color.A != 0)
                {
                    throw new InvalidOperationException($"Theme {theme} must keep V2FluxHeroGlowSecondaryBrush transparent.");
                }
            }
            V2FluxTheme.Apply(nameof(ServiceLib.Enums.ETheme.V2Flux));

            var help = new V2FluxHelpView();
            if (help.FindControl<TextBlock>("txtHelpPingTitle") is null
                || help.FindControl<TextBlock>("txtHelpPingBody") is null)
            {
                throw new InvalidOperationException("V2FluxHelpView must include the How Ping Works card.");
            }

            var settings = new V2FluxSettingsView();
            if (settings.FindControl<TextBox>("txtSettingsSearch") is null)
            {
                throw new InvalidOperationException("V2FluxSettingsView must include txtSettingsSearch.");
            }
        });
    }
}
