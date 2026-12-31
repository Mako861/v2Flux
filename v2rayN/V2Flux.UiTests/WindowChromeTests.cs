using Avalonia.Controls;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

[NotInParallel]
public class WindowChromeTests
{
    [Test]
    public async Task FirstRunCreatesManagedXraySubscriptionAndSelectsSavedId()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var config = ServiceLib.Handler.Data.ConfigTextHandler.Config;
            var old = config.SubIndexId;
            var dialog = new FirstRunLanguageWindow();
            try
            {
                var item = FirstRunLanguageWindow.CreateSubscription("https://example.invalid/list", "Sample");
                if (!item.IsV2FluxManaged || !item.Enabled || item.CustomCoreType != ServiceLib.Enums.ECoreType.Xray
                    || string.IsNullOrEmpty(item.Id)) throw new InvalidOperationException("Incorrect subscription defaults.");
                dialog.SelectSubscription(item);
                if (config.SubIndexId != item.Id || dialog.AddedSubscriptionId != item.Id)
                    throw new InvalidOperationException("Saved subscription was not selected.");
            }
            finally
            {
                config.SubIndexId = old;
                dialog.Close();
            }
        });
    }

    [Test]
    public async Task OperationalDialogsUseUnifiedFramelessChrome()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            Window[] windows =
            [
                new V2FluxServerActionsWindow(),
                new V2FluxServerListActionsWindow(),
                new V2FluxExpiryReminderWindow(),
                new V2FluxPickPathRuleWindow(),
                new SubscriptionModeWindow(),
                new V2FluxConfigEditorChoiceWindow(),
                new V2FluxConfigPreviewWindow(),
                new V2FluxDocWindow(),
                new V2FluxUserRulesWindow(),
                new V2FluxConfirmWindow(),
                new FirstRunLanguageWindow()
            ];

            var expectedDecorations = OperatingSystem.IsMacOS() ? WindowDecorations.Full : WindowDecorations.BorderOnly;
            foreach (var window in windows)
            {
                try
                {
                    if (!window.ExtendClientAreaToDecorationsHint
                        || window.WindowDecorations != expectedDecorations
                        || window.Content is not Border { Name: V2FluxWindowChrome.RootName })
                    {
                        throw new InvalidOperationException($"Window {window.GetType().Name} is missing unified frameless chrome.");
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
    public async Task ChildSettingsAndEditorDialogsUseUnifiedFramelessChrome()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            Window[] windows =
            [
                new V2FluxAddGroupServerWindow(),
                new V2FluxAddServer2Window(),
                new V2FluxAddServerWindow(),
                new V2FluxDNSSettingWindow(),
                new V2FluxFullConfigTemplateWindow(),
                new V2FluxGlobalHotkeySettingWindow(),
                new V2FluxProfilesSelectWindow(),
                new V2FluxRoutingRuleDetailsWindow(),
                new V2FluxRoutingRuleSettingWindow(),
                new V2FluxRoutingSettingWindow(),
                new V2FluxSubEditWindow(),
                new V2FluxSubSettingWindow()
            ];

            var expectedDecorations = OperatingSystem.IsMacOS() ? WindowDecorations.Full : WindowDecorations.BorderOnly;
            foreach (var window in windows)
            {
                try
                {
                    if (!window.ExtendClientAreaToDecorationsHint
                        || window.WindowDecorations != expectedDecorations
                        || window.Content is not Border { Name: V2FluxWindowChrome.RootName })
                    {
                        throw new InvalidOperationException($"Window {window.GetType().Name} is missing unified frameless chrome.");
                    }
                }
                finally
                {
                    window.Close();
                }
            }
        });
    }
}
