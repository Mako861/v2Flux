using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using System.Globalization;
using Avalonia.Input;
using ServiceLib.V2Flux;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views;

/// <summary>
/// Streamlined 2-step first-run wizard:
/// Step 1: Language only.
/// Step 2: Optional first subscription URL + compact Kill Switch opt-in.
/// </summary>
public partial class FirstRunLanguageWindow : Window
{
    private int _step;
    private bool _saving;
    public bool Completed { get; private set; }
    public string? AddedSubscriptionId { get; private set; }

    public FirstRunLanguageWindow()
    {
        InitializeComponent();
        V2FluxWindowChrome.Apply(this);

        var config = ConfigTextHandler.Config;
        config.V2FluxItem ??= new();
        config.V2FluxItem.NormalizeKillSwitch();

        _step = config.UiItem.CurrentLanguage.IsNullOrEmpty() ? 0 : 1;

        cmbLanguages.ItemsSource = Global.LanguageOptions;
        cmbLanguages.SelectedItem = Global.LanguageOptions.FirstOrDefault(x => x.Value == config.UiItem.CurrentLanguage)
            ?? Global.LanguageOptions[2];

        chkEnableHard.IsChecked = V2FluxSetupDefaults.InitialHardKillSwitch(
            config.V2FluxItem.HardKillSwitchIntroShown, config.V2FluxItem.KillSwitchEnabled);

        ShowStep();

        Closing += (_, e) => { if (_saving) e.Cancel = true; };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        btnBack.Click += (_, _) => { if (!_saving && _step > 0) { _step--; ShowStep(); } };
        btnPasteSubUrl.Click += async (_, _) =>
        {
            var clip = await AvaUtils.GetClipboardData(this);
            if (!string.IsNullOrWhiteSpace(clip))
            {
                txtFirstSubUrl.Text = clip.Trim();
            }
        };
        btnContinue.Click += ContinueClick;
    }

    private void ShowStep()
    {
        languagePage.IsVisible = _step == 0;
        setupPage.IsVisible = _step == 1;
        txtStep.Text = Loc.Format("V2F_SetupStep", _step + 1);
        txtTitle.Text = _step == 0 ? "Язык / Language" : Loc.Get("V2F_SetupSecond");
        btnBack.IsVisible = _step > 0;
        btnContinue.Content = _step == 1 ? Loc.Get("V2F_Start") : Loc.Get("V2F_Continue");
        txtError.Text = string.Empty;
    }

    internal static SubItem CreateSubscription(string url, string? remark)
    {
        return new SubItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Remarks = string.IsNullOrEmpty(remark) ? Loc.Get("V2F_MySubscription") : remark,
            RemarksUserSet = !string.IsNullOrEmpty(remark),
            SubItemType = ESubItemType.Subscription,
            Url = url,
            Enabled = true,
            IsV2FluxManaged = true,
            CustomCoreType = ECoreType.Xray,
            UserAgent = V2FluxConstants.UserAgentV2Flux,
        };
    }

    internal void SelectSubscription(SubItem subscription)
    {
        ConfigTextHandler.Config.SubIndexId = subscription.Id;
        AddedSubscriptionId = subscription.Id;
    }

    private void ContinueClick(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if (_saving)
        {
            return;
        }
        _saving = true;
        btnContinue.IsEnabled = btnBack.IsEnabled = false;
        txtError.Text = string.Empty;

        var config = ConfigTextHandler.Config;
        var oldLanguage = config.UiItem.CurrentLanguage;
        var oldEnabled = config.V2FluxItem.KillSwitchEnabled;
        var oldIntro = config.V2FluxItem.HardKillSwitchIntroShown;
        var oldOnboarding = config.V2FluxItem.OnboardingShown;
        var saved = false;

        try
        {
            if (_step == 0)
            {
                if (cmbLanguages.SelectedItem is not LanguageOption option)
                {
                    txtError.Text = "Выберите язык / Choose a language.";
                    return;
                }
                config.UiItem.CurrentLanguage = option.Value;
            }
            else
            {
                var url = txtFirstSubUrl.Text?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(url))
                {
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                        || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    {
                        txtError.Text = Loc.Get("V2F_SetupInvalid");
                        return;
                    }

                    var remark = txtFirstSubName.Text?.Trim();
                    var subItem = CreateSubscription(url, remark);
                    var addResult = await ConfigDbHandler.AddSubItem(subItem);
                    if (addResult == 0)
                    {
                        SelectSubscription(subItem);
                    }
                    else if (addResult == ConfigDbHandler.DuplicateSubscriptionUrl)
                    {
                        var existing = (await ConfigDbQuery.SubItems())
                            ?.FirstOrDefault(s => s.SubItemType == ESubItemType.Subscription
                                && string.Equals(s.Url, url, StringComparison.Ordinal));
                        if (existing is not null)
                        {
                            SelectSubscription(existing);
                        }
                    }
                    else
                    {
                        txtError.Text = Loc.Get("V2F_SetupAddFailed");
                        return;
                    }
                }

                config.V2FluxItem.KillSwitchHard = null;
                config.V2FluxItem.KillSwitchEnabled = chkEnableHard.IsChecked == true;
                config.V2FluxItem.HardKillSwitchIntroShown = true;
                config.V2FluxItem.OnboardingShown = true;
                config.V2FluxItem.DefaultSubscriptionMode = "v2flux";
            }

            if (await ConfigTextHandler.SaveConfig() != 0)
            {
                txtError.Text = "Не удалось сохранить настройки. Попробуйте ещё раз. / Could not save settings. Please retry.";
                return;
            }

            saved = true;
            if (_step == 0)
            {
                Thread.CurrentThread.CurrentUICulture = new CultureInfo(config.UiItem.CurrentLanguage);
                Loc.Apply(config.UiItem.CurrentLanguage);
                (Application.Current as App)?.RefreshTrayMenu();
                _step = 1;
                ShowStep();
                return;
            }

            if (chkEnableHard.IsChecked != true && V2FluxHost.Guard.IsHardKillSwitchArmed)
            {
                await V2FluxHost.Guard.DisarmHardKillSwitchAsync();
            }

            Completed = true;
            _saving = false;
            Close();
        }
        catch (Exception ex)
        {
            txtError.Text = Loc.Format("V2F_SetupFailed", ex.GetType().Name);
        }
        finally
        {
            if (!saved)
            {
                config.UiItem.CurrentLanguage = oldLanguage;
                config.V2FluxItem.KillSwitchEnabled = oldEnabled;
                config.V2FluxItem.HardKillSwitchIntroShown = oldIntro;
                config.V2FluxItem.OnboardingShown = oldOnboarding;
            }
            _saving = false;
            btnContinue.IsEnabled = btnBack.IsEnabled = true;
        }
    });
}
