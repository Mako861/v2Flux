namespace ServiceLib.ViewModels;

public partial class SubEditViewModel : MyReactiveObject, ICloseable
{
    public event EventHandler? RequestClose;

    [Reactive]
    public partial SubItem SelectedSource { get; set; }

    [Reactive]
    public partial ESubItemType SubItemType { get; set; }

    [Reactive]
    public partial bool IsShowSubscription { get; set; }

    [Reactive]
    public partial string CustomCoreType { get; set; }

    [Reactive]
    public partial string PrevProfile { get; set; }

    [Reactive]
    public partial string NextProfile { get; set; }

    /// <summary>Subscription type shown in the edit dialog: v2RayN, v2Flux or "Свой".</summary>
    [Reactive]
    public partial string SubscriptionMode { get; set; }

    [Reactive]
    public partial bool IsCustomSubscription { get; set; }

    public IReadOnlyList<string> SubscriptionModes { get; } = ["v2RayN", "v2Flux", "Свой"];

    private readonly string _initialSubscriptionMode;
    private readonly int _initialAutoUpdateInterval;
    private readonly string _initialRemarks;
    private readonly bool _isNewSub;
    private bool _remarksResetRequested;

    public ReactiveCommand<RxVoid, RxVoid> SelectPrevProfileCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SelectNextProfileCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ResetRemarksCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SaveCmd { get; }

    public SubEditViewModel(SubItem subItem)
    {
        _config = ConfigTextHandler.Config;

        SelectPrevProfileCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var profileItem = await SelectProfileAsync();
            if (profileItem != null)
            {
                PrevProfile = profileItem.Remarks;
            }
        });
        SelectNextProfileCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var profileItem = await SelectProfileAsync();
            if (profileItem != null)
            {
                NextProfile = profileItem.Remarks;
            }
        });
        ResetRemarksCmd = ReactiveCommand.Create(() =>
        {
            _remarksResetRequested = true;
            SelectedSource.RemarksUserSet = false;
            var cachedTitle = TryGetCachedProfileTitle();
            SelectedSource.Remarks = cachedTitle ?? string.Empty;
            NoticeManager.Instance.Enqueue(cachedTitle is not null
                ? $"Имя сброшено на заголовок подписки: {cachedTitle}"
                : "Имя сброшено – подхватится из profile-title при следующем обновлении.");
        });
        SaveCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SaveSubAsync();
        });

        SelectedSource = subItem.Id.IsNullOrEmpty() ? subItem : JsonUtils.DeepCopy(subItem);
        _isNewSub = subItem.Id.IsNullOrEmpty();
        _initialAutoUpdateInterval = SelectedSource.AutoUpdateInterval;
        _initialRemarks = SelectedSource.Remarks?.Trim() ?? string.Empty;
        SubItemType = subItem.Id.IsNullOrEmpty() ? ESubItemType.Subscription : subItem.SubItemType;
        CustomCoreType = SelectedSource.CustomCoreType?.ToString() ?? string.Empty;
        SubscriptionMode = DetectSubscriptionMode(SelectedSource);
        _initialSubscriptionMode = SubscriptionMode;
        IsCustomSubscription = SubscriptionMode == "Свой";
        PrevProfile = SelectedSource.PrevProfile;
        NextProfile = SelectedSource.NextProfile;

        this.WhenAnyValue(x => x.SubItemType)
            .Subscribe(type => IsShowSubscription = type == ESubItemType.Subscription);
        this.WhenAnyValue(x => x.SubscriptionMode)
            .Subscribe(mode => IsCustomSubscription = mode == "Свой");
    }

    private string? TryGetCachedProfileTitle()
    {
        if (string.IsNullOrEmpty(SelectedSource.Id))
        {
            return null;
        }
        if (_config.V2FluxItem?.SubMetadata?.TryGetValue(SelectedSource.Id, out var meta) == true
            && !string.IsNullOrWhiteSpace(meta.ProfileTitle))
        {
            return meta.ProfileTitle.Trim();
        }
        return null;
    }

    private async Task SaveSubAsync()
    {
        var remarks = SelectedSource.Remarks?.Trim() ?? string.Empty;
        if (SubItemType == ESubItemType.Group && remarks.IsNullOrEmpty())
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseFillRemarks);
            return;
        }

        if (SubItemType is not (ESubItemType.Group or ESubItemType.Subscription))
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }

        if (SubItemType == ESubItemType.Subscription)
        {
            var url = SelectedSource.Url;
            if (url.IsNullOrEmpty())
            {
                NoticeManager.Instance.Enqueue(ResUI.InvalidUrlTip);
                return;
            }
            var uri = Utils.TryUri(url);
            if (uri == null)
            {
                NoticeManager.Instance.Enqueue(ResUI.InvalidUrlTip);
                return;
            }
            //Do not allow http protocol
            if (url.StartsWith(Global.HttpProtocol) && !Utils.IsPrivateNetwork(uri.IdnHost))
            {
                NoticeManager.Instance.Enqueue(ResUI.InsecureUrlProtocol);
                //return;
            }

            if (!HttpRequestHeadersHelper.TryParse(SelectedSource.RequestHeaders, out _))
            {
                NoticeManager.Instance.Enqueue(ResUI.SubRequestHeadersInvalid);
                return;
            }
        }

        SelectedSource.SubItemType = SubItemType;
        if (SubItemType == ESubItemType.Subscription)
        {
            var cachedTitle = TryGetCachedProfileTitle();
            if (remarks.Length == 0)
            {
                SelectedSource.RemarksUserSet = false;
                SelectedSource.Remarks = cachedTitle
                    ?? Utils.TryUri(SelectedSource.Url)?.IdnHost
                    ?? "import_sub";
            }
            else
            {
                SelectedSource.Remarks = remarks;
                if (_remarksResetRequested && string.Equals(remarks, cachedTitle, StringComparison.Ordinal))
                {
                    SelectedSource.RemarksUserSet = false;
                }
                else if (_isNewSub || !string.Equals(remarks, _initialRemarks, StringComparison.Ordinal))
                {
                    SelectedSource.RemarksUserSet = true;
                }
            }
        }
        else
        {
            SelectedSource.Remarks = remarks;
        }
        SelectedSource.CustomCoreType = Enum.TryParse<ECoreType>(CustomCoreType, out var coreType) ? coreType : null;
        SelectedSource.PrevProfile = PrevProfile;
        SelectedSource.NextProfile = NextProfile;
        if (SelectedSource.AutoUpdateInterval != _initialAutoUpdateInterval
            || (_isNewSub && SelectedSource.AutoUpdateInterval > 0))
        {
            SelectedSource.AutoUpdateIntervalUserSet = true;
        }
        ApplySubscriptionMode();

        var result = await ConfigDbHandler.AddSubItem(SelectedSource);
        if (result == 0)
        {
            if (!string.Equals(_initialSubscriptionMode, SubscriptionMode, StringComparison.Ordinal))
            {
                NoticeManager.Instance.Enqueue("Тип подписки изменён. Обновите подписку, чтобы применить его к профилям.");
            }
            else
            {
                NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
            }
            RequestClose?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            NoticeManager.Instance.Enqueue(result == ConfigDbHandler.DuplicateSubscriptionUrl
                ? ConfigDbHandler.DuplicateSubscriptionMessage : ResUI.OperationFailed);
        }
    }

    private static string DetectSubscriptionMode(SubItem item)
    {
        var ua = item.UserAgent ?? string.Empty;
        if (ManagedProfilePolicy.IsManagedSubscription(item) ||
            ua.StartsWith(V2FluxConstants.UserAgentPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return "v2Flux";
        }
        if (item.CustomCoreType is not null)
        {
            return "Свой";
        }
        if (!string.IsNullOrEmpty(ua) &&
            !ua.StartsWith(V2FluxConstants.LegacyUserAgentPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return "Свой";
        }
        return "v2RayN";
    }

    private void ApplySubscriptionMode()
    {
        switch (SubscriptionMode)
        {
            case "v2Flux":
                SelectedSource.UserAgent = V2FluxConstants.UserAgentV2Flux;
                SelectedSource.IsV2FluxManaged = true;
                if (SelectedSource.PreSocksPort == V2FluxConstants.PreSocksSentinel)
                {
                    SelectedSource.PreSocksPort = null;
                }
                SelectedSource.CustomCoreType = ECoreType.Xray;
                break;
            case "Свой":
                // Custom mode: keep the fields the user filled in, but do not
                // leave the managed flag or sentinel that would force v2Flux behavior.
                SelectedSource.IsV2FluxManaged = false;
                if (SelectedSource.PreSocksPort == V2FluxConstants.PreSocksSentinel)
                {
                    SelectedSource.PreSocksPort = 0;
                }
                if (SelectedSource.UserAgent?.StartsWith(V2FluxConstants.UserAgentPrefix, StringComparison.OrdinalIgnoreCase) == true)
                {
                    SelectedSource.UserAgent = string.Empty;
                }
                // A custom core marker distinguishes "Свой" from stock v2RayN.
                SelectedSource.CustomCoreType ??= ECoreType.Xray;
                break;
            default:
                SelectedSource.UserAgent = V2FluxConstants.UserAgentV2RayN;
                SelectedSource.IsV2FluxManaged = false;
                SelectedSource.PreSocksPort = 0;
                SelectedSource.CustomCoreType = null;
                break;
        }
    }

    private async Task<ProfileItem?> SelectProfileAsync()
    {
        var profileSelectViewModel = new ProfilesSelectViewModel();
        profileSelectViewModel.SetConfigTypeFilter([EConfigType.Custom], exclude: true);
        var result = await AppManager.Instance.WindowDialog.ShowDialogAsync(profileSelectViewModel);
        if (result != true)
        {
            return null;
        }
        var profileItem = await profileSelectViewModel.GetProfileItem();
        return profileItem;
    }
}
