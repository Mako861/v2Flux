using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ReactiveUI;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

public class WaveC2UiTests
{
    [Test]
    public async Task HomeStateRaisesReactivePropertyChanges()
    {
        var state = new V2FluxHomeState(_ => Task.FromResult(0));
        var changed = new List<string?>();
        ((INotifyPropertyChanged)state).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await Assert.That(state).IsAssignableTo<ReactiveObject>();
        state.MihomoTrafficActive = true;
        state.UpdateConnection(connected: true, running: true, DateTimeOffset.UtcNow);

        await Assert.That(changed).Contains(nameof(V2FluxHomeState.MihomoTrafficActive));
        await Assert.That(changed).Contains(nameof(V2FluxHomeState.ConnectedSince));
    }

    [Test]
    public async Task RulesStateRaisesReactivePropertyChangesIncludingDraft()
    {
        var state = new V2FluxRulesState();
        var changed = new List<string?>();
        ((INotifyPropertyChanged)state).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await Assert.That(state).IsAssignableTo<ReactiveObject>();
        state.Global = true;
        state.Search = "yandex";

        await Assert.That(changed).Contains(nameof(V2FluxRulesState.Global));
        await Assert.That(changed).Contains(nameof(V2FluxRulesState.Draft));
        await Assert.That(changed).Contains(nameof(V2FluxRulesState.Search));
    }

    [Test]
    public async Task SettingsStateRaisesReactivePropertyChangesForWaiting()
    {
        var saveService = new SettingsSaveService(_ => Task.FromResult(0), () => { });
        var state = new V2FluxSettingsState(saveService);
        var changed = new List<string?>();
        ((INotifyPropertyChanged)state).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await Assert.That(state).IsAssignableTo<ReactiveObject>();
        state.BeginReload(busy: false);
        state.EndReload();

        await Assert.That(changed.Count(x => x == nameof(V2FluxSettingsState.Waiting))).IsEqualTo(2);
    }

    [Test]
    public async Task MonitoringMemoryEyeToggleDimsStatsAndResetsValues()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var view = new V2FluxMonitoringView();
            var panel = view.FindControl<StackPanel>("panelMemoryStats")!;
            var btn = view.FindControl<Button>("btnToggleMemory")!;
            var txtUi = view.FindControl<TextBlock>("txtMemUiValue")!;
            var txtXray = view.FindControl<TextBlock>("txtMemXrayValue")!;
            var txtMihomo = view.FindControl<TextBlock>("txtMemMihomoValue")!;
            var txtTotal = view.FindControl<TextBlock>("txtMemTotal")!;

            if (panel.Opacity != 1.0)
            {
                throw new InvalidOperationException($"Expected initial Opacity 1.0, got {panel.Opacity}");
            }

            txtUi.Text = "120.0 МБ";
            txtXray.Text = "11.0 МБ";
            txtMihomo.Text = "88.0 МБ";

            btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            if (panel.Opacity >= 1.0
                || txtUi.Text != "–"
                || txtXray.Text != "–"
                || txtMihomo.Text != "–"
                || !txtTotal.Text!.Contains('–'))
            {
                throw new InvalidOperationException("Expected hiding memory stats to dim the panel and reset values to '–'.");
            }

            btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            if (panel.Opacity != 1.0)
            {
                throw new InvalidOperationException($"Expected restored Opacity 1.0, got {panel.Opacity}");
            }
        });
    }

    [Test]
    public async Task RuleDraftTracksIsDirtyAcrossResetEditAndRevert()
    {
        var draft = new RuleDraft();
        await Assert.That(draft.IsDirty).IsFalse();

        draft.Reset("DOMAIN-SUFFIX,example.com,DIRECT");
        await Assert.That(draft.IsDirty).IsFalse();

        draft.Raw = true;
        draft.Document.Text = "DOMAIN-SUFFIX,changed.example,DIRECT";
        await Assert.That(draft.IsDirty).IsTrue();

        draft.Document.Text = draft.CleanText;
        await Assert.That(draft.IsDirty).IsFalse();
    }
}
