using Avalonia.Controls;
using Avalonia.Interactivity;
using AvaloniaEdit;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

[NotInParallel]
public class LocalizationTests
{
    [Test]
    public async Task DetachedControlsStopReceivingLanguageChanges()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var original = V2FluxLocalization.CurrentLanguage;
            var control = new Button();
            var host = new Window { Content = control };
            int calls = 0;
            V2FluxLocalization.Watch(control, () => calls++);
            try
            {
                host.Show();
                host.Content = null;
                var detached = calls;
                V2FluxLocalization.Apply(original == "ru" ? "en" : "ru");
                if (calls != detached) throw new InvalidOperationException("Detached localization listener.");
                host.Content = control;
                var attached = calls;
                V2FluxLocalization.Apply(original);
                if (calls != attached + 1) throw new InvalidOperationException("Expected one listener after reattachment.");
            }
            finally
            {
                host.Close();
                V2FluxLocalization.Apply(original);
            }
        });
    }

    [Test]
    public async Task LanguageSwitchKeepsDraftAndUpdatesOpenEditors()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            V2FluxLocalization.Apply("ru");
            var writes = 0;
            var settings = new V2FluxSettingsView(new SettingsSaveService(_ =>
            {
                writes++;
                return Task.FromResult(-1);
            }, () => throw new InvalidOperationException()));
            var rules = new V2FluxRulesView();
            var dialog = new V2FluxUserRulesWindow();
            var folder = new V2FluxPickPathRuleWindow(true);
            var settingsHost = new Window { Width = 1280, Height = 800, Content = settings };
            var rulesHost = new Window { Width = 1280, Height = 800, Content = rules };
            Window[] windows = [settingsHost, rulesHost, dialog, folder];
            try
            {
                foreach (var window in windows)
                {
                    window.Show();
                    window.UpdateLayout();
                }
                var toggle = settings.FindControl<ToggleSwitch>("togGlobalIncludeReject")!;
                toggle.IsChecked = !toggle.IsChecked;
                var draft = toggle.IsChecked;
                var raw = rules.FindControl<TextEditor>("txtRawEditor")!;
                rules.FindControl<Button>("btnToggleRaw")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                raw.Text = "broken";
                foreach (var code in new[] { "ru", "en", "ru" })
                {
                    V2FluxLocalization.Apply(code);
                    foreach (var window in windows)
                    {
                        window.UpdateLayout();
                    }
                    var ru = code == "ru";
                    var apply = settings.FindControl<Button>("btnSaveSettings")!;
                    if (writes != 0 || !settings.HasPendingCoreChanges || toggle.IsChecked != draft ||
                        apply.Content?.ToString() != (ru ? "Применить и перезапустить ядра" : "Apply and restart cores"))
                    {
                        throw new InvalidOperationException($"Settings in {code}: writes={writes}, dirty={settings.HasPendingCoreChanges}, toggle={toggle.IsChecked}, expected={draft}, button={apply.Content}.");
                    }
                    if (dialog.Editor.FindControl<Button>("btnSave")!.Content?.ToString() != (ru ? "Сохранить и применить" : "Save & apply") ||
                        folder.Title != (ru ? "Добавить правило для папки" : "Add folder rule") ||
                        rules.FindControl<Button>("btnToggleRaw")!.Content?.ToString() != (ru ? "Таблица" : "Table"))
                    {
                        throw new InvalidOperationException($"Editor labels in {code}: save={dialog.Editor.FindControl<Button>("btnSave")!.Content}, folder={folder.Title}, raw={rules.FindControl<Button>("btnToggleRaw")!.Content}.");
                    }
                    rules.FindControl<Button>("btnSave")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var error = rules.FindControl<TextBlock>("txtError")!.Text ?? "";
                    if (raw.Text != "broken" || !error.Contains(ru ? "минимум 3 поля" : "at least three fields") ||
                        !error.Contains(ru ? "Исправьте ошибки" : "Fix these errors"))
                    {
                        throw new InvalidOperationException($"Editor error in {code}: {error}");
                    }
                    if (!V2FluxDocs.SubscriptionBody.Contains(ru ? "\n## Импорт подписки" : "\n## Import a subscription"))
                    {
                        throw new InvalidOperationException($"Help headings failed in {code}.");
                    }
                }
            }
            finally
            {
                foreach (var window in windows)
                {
                    window.Close();
                }
                V2FluxLocalization.Apply("ru");
            }
        });
    }
}
