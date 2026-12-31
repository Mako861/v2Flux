using Avalonia.Controls;
using Avalonia.Interactivity;
using ServiceLib.Handler.Data;
using ServiceLib.Models.Configs;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

[NotInParallel]
public class SettingsSaveTests
{
    [Test]
    public async Task OlderReloadTimerCannotCompleteNewSave()
    {
        var model = new V2FluxSettingsState(new SettingsSaveService(_ => Task.FromResult(0), () => { }));
        var first = model.BeginReload(true);
        var second = model.BeginReload(false);
        await Assert.That(model.CanComplete(first)).IsFalse();
        await Assert.That(model.CanComplete(second)).IsTrue();
        await Assert.That(model.ObserveBusy(false)).IsFalse();
        await Assert.That(model.ObserveBusy(true)).IsFalse();
        await Assert.That(model.ObserveBusy(false)).IsTrue();
        model.EndReload();
        await Assert.That(model.CanComplete(second)).IsFalse();
    }

    [Test]
    public async Task RapidToggleBackIsSavedAfterPendingWrite()
    {
        await HeadlessUiSession.RunAsync(async () =>
        {
            var first = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var second = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = 0;
            var saved = new Config { UiItem = new() };
            var view = new V2FluxSettingsView(new SettingsSaveService(async edit =>
            {
                var sequence = ++writes;
                await first.Task;
                edit(saved);
                if (sequence == 2)
                {
                    second.SetResult(saved.UiItem.DoubleClick2Activate);
                }
                return 0;
            }, () => throw new InvalidOperationException()));
            var toggle = view.FindControl<ToggleSwitch>("togDoubleClick")!;
            var original = toggle.IsChecked;
            toggle.IsChecked = !original;
            toggle.IsChecked = original;
            var queued = writes == 1;
            first.SetResult(0);
            if (await second.Task.WaitAsync(TimeSpan.FromSeconds(5)) != original || !queued || writes != 2)
            {
                throw new InvalidOperationException("The last toggle must win and writes must be serialized.");
            }
        });
    }

    [Test]
    public async Task LeaveRequiresConfirmationAndSuccessfulWrite()
    {
        await HeadlessUiSession.RunAsync(async () =>
        {
            var writes = 0;
            var reloads = 0;
            var saved = new Config();
            var view = new V2FluxSettingsView(new SettingsSaveService(edit =>
            {
                if (++writes == 1)
                {
                    return Task.FromResult(-1);
                }
                edit(saved);
                return Task.FromResult(0);
            }, () => reloads++));
            var toggle = view.FindControl<ToggleSwitch>("togGlobalIncludeReject")!;
            var save = view.FindControl<Button>("btnSaveSettings")!;
            toggle.IsChecked = !toggle.IsChecked;

            if (await view.TryLeaveAsync(() => Task.FromResult(false)) || writes != 0)
            {
                throw new InvalidOperationException("Declining must keep the draft without writing.");
            }
            if (await view.TryLeaveAsync(() => Task.FromResult(true)) ||
                !view.HasPendingCoreChanges || !save.IsEnabled || reloads != 0)
            {
                throw new InvalidOperationException("A failed write must leave the draft available for retry.");
            }
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (view.HasPendingCoreChanges || saved.V2FluxItem.GlobalIncludeSubscriptionReject != toggle.IsChecked ||
                !await view.TryLeaveAsync(() => throw new InvalidOperationException()) || writes != 2 || reloads != 1)
            {
                throw new InvalidOperationException("Retry must save once and enable navigation.");
            }
        });
    }

    [Test]
    public async Task ImmediateSaveAndDiscardAreIndependentOfDraft()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var saved = new Config { UiItem = new() };
            var writes = 0;
            var view = new V2FluxSettingsView(new SettingsSaveService(edit =>
            {
                writes++;
                edit(saved);
                return Task.FromResult(0);
            }, () => throw new InvalidOperationException()));
            var core = view.FindControl<ToggleSwitch>("togGlobalIncludeReject")!;
            var immediate = view.FindControl<ToggleSwitch>("togDoubleClick")!;
            var original = core.IsChecked;
            saved.V2FluxItem.GlobalIncludeSubscriptionReject = original == true;
            core.IsChecked = !original;
            immediate.IsChecked = !immediate.IsChecked;
            if (!view.HasPendingCoreChanges || saved.V2FluxItem.GlobalIncludeSubscriptionReject != original)
            {
                throw new InvalidOperationException("Immediate write included the draft.");
            }
            view.FindControl<Button>("btnDiscardCoreChanges")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (view.HasPendingCoreChanges || core.IsChecked != original || writes != 1 ||
                immediate.IsChecked != saved.UiItem.DoubleClick2Activate)
            {
                throw new InvalidOperationException("Discard must only restore core controls.");
            }
        });
    }

    [Test]
    public async Task FailedImmediateSaveRestoresControlAndSkipsSideEffects()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var writes = 0;
            var notifications = 0;
            var view = new V2FluxSettingsView(new SettingsSaveService(_ =>
            {
                writes++;
                return Task.FromResult(-1);
            }, () => throw new InvalidOperationException()));
            view.TrafficVisibilityChanged += () => notifications++;
            var toggle = view.FindControl<ToggleSwitch>("togShowTrafficCard")!;
            var original = toggle.IsChecked;
            toggle.IsChecked = !original;
            if (toggle.IsChecked != original || writes != 1 || notifications != 0 ||
                ConfigTextHandler.Config.V2FluxItem.HideHomeTraffic == original)
            {
                throw new InvalidOperationException("Failed immediate save leaked changes.");
            }
        });
    }

    [Test]
    public async Task NewerEditsSurviveInFlightSaveAndPreventNavigation()
    {
        await HeadlessUiSession.RunAsync(async () =>
        {
            var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var saved = new Config { Inbound = [new InItem()] };
            var reloads = 0;
            var writes = 0;
            var view = new V2FluxSettingsView(new SettingsSaveService(async edit =>
            {
                writes++;
                await pending.Task;
                edit(saved);
                return 0;
            }, () => reloads++));
            var port = view.FindControl<TextBox>("txtLocalPort")!;
            port.Text = "12001";
            var leaving = view.TryLeaveAsync(() => Task.FromResult(true));
            port.Text = "12002";
            var duplicate = await view.SaveCoreSettingsAsync();
            pending.SetResult(0);
            if (await leaving || duplicate || !view.HasPendingCoreChanges ||
                saved.Inbound[0].LocalPort != 12001 || writes != 1 || reloads != 1)
            {
                throw new InvalidOperationException("Pending edits were overwritten or applied twice.");
            }
            if (!await view.TryLeaveAsync(() => Task.FromResult(true)) ||
                saved.Inbound[0].LocalPort != 12002 || writes != 2 || reloads != 2)
            {
                throw new InvalidOperationException("The newer draft must remain independently applicable.");
            }
        });
    }

    [Test]
    public async Task TunStackMtuIcmpAndCoreSettingsPersistRoundTrip()
    {
        await HeadlessUiSession.RunAsync(async () =>
        {
            var original = ConfigTextHandler.Config;
            try
            {
                HeadlessUiSession.SeedInMemoryConfig();
                var working = ConfigTextHandler.Config;
                working.TunModeItem = new TunModeItem { Stack = "system", Mtu = 1500, IcmpRouting = null! };
                working.CoreBasicItem.DefFingerprint = null!;

                var jsonStore = string.Empty;
                var view = new V2FluxSettingsView(new SettingsSaveService(edit =>
                {
                    edit(working);
                    jsonStore = ServiceLib.Common.JsonUtils.Serialize(working, false, true);
                    return Task.FromResult(0);
                }, () => { }));

                var cmbStack = view.FindControl<ComboBox>("cmbTunStack")!;
                var cmbMtu = view.FindControl<ComboBox>("cmbTunMtu")!;
                var cmbIcmp = view.FindControl<ComboBox>("cmbTunIcmp")!;
                var cmbFp = view.FindControl<ComboBox>("cmbDefFingerprint")!;

                // Fresh defaults: null IcmpRouting -> "rule", null DefFingerprint -> "".
                if (!Equals(cmbIcmp.SelectedItem, "rule"))
                {
                    throw new InvalidOperationException($"Expected default IcmpRouting 'rule', got '{cmbIcmp.SelectedItem}'.");
                }
                if (!Equals(cmbFp.SelectedItem, string.Empty))
                {
                    throw new InvalidOperationException($"Expected default DefFingerprint '', got '{cmbFp.SelectedItem}'.");
                }

                cmbStack.SelectedItem = "gvisor";
                cmbMtu.SelectedItem = 1280;
                cmbIcmp.SelectedItem = "unreachable";
                cmbFp.SelectedItem = "chrome";

                if (!await view.SaveCoreSettingsAsync())
                {
                    throw new InvalidOperationException("SaveCoreSettingsAsync failed.");
                }

                var reloaded = ServiceLib.Common.JsonUtils.Deserialize<Config>(jsonStore)
                    ?? throw new InvalidOperationException("Failed to deserialize persisted config JSON.");
                ConfigState.Instance.SetCurrent(reloaded);

                var view2 = new V2FluxSettingsView(new SettingsSaveService(_ => Task.FromResult(0), () => { }));
                if (!Equals(view2.FindControl<ComboBox>("cmbTunStack")!.SelectedItem, "gvisor"))
                {
                    throw new InvalidOperationException($"Stack did not round-trip: '{view2.FindControl<ComboBox>("cmbTunStack")!.SelectedItem}'.");
                }
                if (!Equals(view2.FindControl<ComboBox>("cmbTunMtu")!.SelectedItem, 1280))
                {
                    throw new InvalidOperationException($"MTU 1280 did not round-trip: '{view2.FindControl<ComboBox>("cmbTunMtu")!.SelectedItem}'.");
                }
                if (!Equals(view2.FindControl<ComboBox>("cmbTunIcmp")!.SelectedItem, "unreachable"))
                {
                    throw new InvalidOperationException($"IcmpRouting 'unreachable' did not round-trip: '{view2.FindControl<ComboBox>("cmbTunIcmp")!.SelectedItem}'.");
                }
                if (!Equals(view2.FindControl<ComboBox>("cmbDefFingerprint")!.SelectedItem, "chrome"))
                {
                    throw new InvalidOperationException($"DefFingerprint 'chrome' did not round-trip: '{view2.FindControl<ComboBox>("cmbDefFingerprint")!.SelectedItem}'.");
                }
            }
            finally
            {
                ConfigState.Instance.SetCurrent(original);
            }
        });
    }
}
