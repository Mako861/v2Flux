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
}
