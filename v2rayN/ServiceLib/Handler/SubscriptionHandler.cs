using ServiceLib.V2Flux;

namespace ServiceLib.Handler;

public class SubscriptionHandler
{
    private readonly Config _config;
    private readonly bool _blProxy;
    private readonly Func<bool, string, Task>? _updateFunc;
    private readonly Func<Func<Task>, CancellationToken, Task>? _runMutation;

    public SubscriptionHandler(
        Config config,
        bool blProxy,
        Func<bool, string, Task> updateFunc)
        : this(config, blProxy, updateFunc, null)
    {
    }

    public SubscriptionHandler(
        Config config,
        bool blProxy,
        Func<bool, string, Task> updateFunc,
        Func<Func<Task>, CancellationToken, Task>? runMutation)
    {
        _config = config;
        _blProxy = blProxy;
        _updateFunc = updateFunc;
        _runMutation = runMutation;
    }

    public async Task<bool> UpdateProcess(string subId)
    {
        return await UpdateProcess(subId.IsNullOrEmpty() ? [] : [subId]);
    }

    public async Task<bool> UpdateProcess(List<string> subIds)
    {
        return await UpdateProcessCore(subIds, CancellationToken.None);
    }

    public async Task<bool> UpdateProcess(List<string> subIds, CancellationToken cancellationToken)
    {
        return !cancellationToken.IsCancellationRequested && await UpdateProcessCore(subIds, cancellationToken);
    }

    private async Task<bool> UpdateProcessCore(List<string>? subIds, CancellationToken cancellationToken)
    {
        await _updateFunc?.Invoke(false, ResUI.MsgUpdateSubscriptionStart);
        var subItem = await ConfigDbQuery.SubscriptionSubItems();
        subIds = subIds?.Where(id => id.IsNotEmpty()).Distinct().ToList() ?? [];
        if (subIds is { Count: > 0 })
        {
            subItem = subItem?.Where(t => subIds.Contains(t.Id)).ToList();
        }

        if (subItem is not { Count: > 0 })
        {
            await _updateFunc?.Invoke(false, ResUI.MsgNoValidSubscription);
            return false;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        try
        {
            await RunMutationAsync(
                async () => { await ConfigTextHandler.ResetDefaultServer(); },
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var successCount = 0;
        foreach (var item in subItem)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                if (!IsValidSubscription(item))
                {
                    continue;
                }

                var hashCode = $"{item.Remarks}->";
                using var refresh = item.Enabled ? SubscriptionRefresh.TryBegin(item.Id) : null;
                if (refresh is null)
                {
                    await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgSkipSubscriptionUpdate}");
                    continue;
                }

                using var processor = new SubscriptionHandlerProcessor(this, item);
                await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgStartGettingSubscriptions}");

                // Get all subscription content (main subscription + additional subscriptions)
                var result = await processor.DownloadAllSubscriptions(cancellationToken);

                // Process download result
                if (await ProcessDownloadResult(item, result, hashCode, cancellationToken))
                {
                    successCount++;
                    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    await SubscriptionSnapshot.RecordAttemptAsync(item, now);
                    item.UpdateTime = now;
                    if (processor.ParsedMetadata is { } meta)
                    {
                        _config.V2FluxItem ??= new();
                        _config.V2FluxItem.SubMetadata ??= [];
                        _config.V2FluxItem.SubMetadata[item.Id] = meta;
                        if (SubscriptionHeaderParser.ResolveAutoUpdateIntervalMinutes(meta) is int headerMinutes
                            && SubscriptionHeaderParser.ShouldApplyHeaderAutoUpdateInterval(item, headerMinutes))
                        {
                            await SubscriptionSnapshot.RecordAutoUpdateIntervalIfUnsetAsync(item, headerMinutes);
                            item.AutoUpdateInterval = headerMinutes;
                        }
                        if (SubscriptionHeaderParser.ShouldApplyHeaderProfileTitle(item, meta.ProfileTitle))
                        {
                            var title = meta.ProfileTitle!.Trim();
                            await SubscriptionSnapshot.RecordProfileTitleIfUnsetAsync(item, title);
                            item.Remarks = title;
                        }
                        await ConfigTextHandler.SaveConfig();
                    }
                    ManagedSubscriptionDownload.NotifyAdaptation(processor.RequiresAdaptation, true,
                        NoticeManager.Instance.SendMessageAndEnqueue);
                }

                await _updateFunc?.Invoke(false, "-------------------------------------------------------");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                var hashCode = $"{item.Remarks}->";
                Logging.SaveLog($"UpdateSubscriptionFailed: {ex.GetType().Name}");
                await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgFailedImportSubscription}");
                await _updateFunc?.Invoke(false, "-------------------------------------------------------");
            }
        }

        var success = successCount > 0;
        await _updateFunc?.Invoke(success, $"{ResUI.MsgUpdateSubscriptionEnd}");
        return success;
    }

    private Task RunMutationAsync(Func<Task> mutation, CancellationToken cancellationToken)
    {
        return _runMutation is null
            ? mutation()
            : _runMutation(mutation, cancellationToken);
    }

    private async Task<int> RunMutationForResultAsync(Func<Task<int>> mutation, CancellationToken cancellationToken)
    {
        if (_runMutation is null)
        {
            return await mutation();
        }

        var result = 0;
        await _runMutation(async () => { result = await mutation(); }, cancellationToken);
        return result;
    }

    private bool IsValidSubscription(SubItem item)
    {
        var id = item.Id.TrimEx();
        var url = item.Url.TrimEx();

        if (!item.IsSubscription() || id.IsNullOrEmpty())
        {
            return false;
        }

        if (!url.StartsWith(Global.HttpsProtocol) && !url.StartsWith(Global.HttpProtocol))
        {
            return false;
        }

        return true;
    }

    private async Task<bool> ProcessDownloadResult(SubItem item, string result, string hashCode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (result.IsNullOrEmpty())
        {
            await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgSubscriptionDecodingFailed}");
            return false;
        }

        await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgGetSubscriptionSuccessfully}");

        await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgStartParsingSubscription}");

        var ret = await RunMutationForResultAsync(
            () => SubscriptionRefresh.ImportAsync(item, result, cancellationToken), cancellationToken);
        if (ret <= 0)
        {
            Logging.SaveLog($"FailedImportSubscription: length={result.Length}, code={ret}");
        }

        // Update completion message
        await _updateFunc?.Invoke(false, ret > 0
            ? $"{hashCode}{ResUI.MsgUpdateSubscriptionEnd}"
            : $"{hashCode}{ResUI.MsgFailedImportSubscription}");

        return ret > 0;
    }

    private static bool IsSameSubscriptionForDownload(SubItem expected, SubItem? current)
    {
        return current is not null
            && string.Equals(current.Id, expected.Id, StringComparison.Ordinal)
            && current.SubItemType == expected.SubItemType
            && current.Enabled == expected.Enabled
            && string.Equals(current.Url, expected.Url, StringComparison.Ordinal)
            && string.Equals(current.MoreUrl, expected.MoreUrl, StringComparison.Ordinal)
            && string.Equals(current.UserAgent, expected.UserAgent, StringComparison.Ordinal)
            && string.Equals(current.RequestHeaders, expected.RequestHeaders, StringComparison.Ordinal)
            && string.Equals(current.Filter, expected.Filter, StringComparison.Ordinal)
            && string.Equals(current.ConvertTarget, expected.ConvertTarget, StringComparison.Ordinal)
            && string.Equals(current.PreResolver, expected.PreResolver, StringComparison.Ordinal)
            && current.PreSocksPort == expected.PreSocksPort
            && current.IsV2FluxManaged == expected.IsV2FluxManaged
            && current.CustomCoreType == expected.CustomCoreType
            && string.Equals(current.PrevProfile, expected.PrevProfile, StringComparison.Ordinal)
            && string.Equals(current.NextProfile, expected.NextProfile, StringComparison.Ordinal);
    }

    private class SubscriptionHandlerProcessor : IDisposable
    {
        private readonly DownloadService _download;
        public bool RequiresAdaptation { get; private set; }
        public SubHeaderMetadata? ParsedMetadata { get; private set; }
        private readonly SubscriptionHandler _handler;
        private readonly SubItem _item;

        public SubscriptionHandlerProcessor(SubscriptionHandler handler, SubItem item)
        {
            _handler = handler;
            _item = item;
            _download = ManagedSubscriptionDownload.CreateClient(item, handler._blProxy);
        }

        private async Task<string> DownloadSubscriptionContent(string url, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var content = await _download.TryDownloadString(url, token) ?? string.Empty;
            if (_download.LastResponseHeaders is { Count: > 0 } headers)
            {
                var meta = SubscriptionHeaderParser.Parse(headers);
                if (SubscriptionHeaderParser.HasAnyData(meta))
                {
                    ParsedMetadata = meta;
                }
            }
            return content;
        }

        public async Task<string> DownloadAllSubscriptions(CancellationToken cancellationToken)
        {
            if (ManagedProfilePolicy.IsManagedSubscription(_item))
            {
                var response = await ManagedSubscriptionDownload.DownloadAllAsync(_item, DownloadSubscriptionContent, cancellationToken);
                RequiresAdaptation = response.RequiresAdaptation;
                return response.Content;
            }

            // Download main subscription content
            var result = await DownloadMainSubscription(cancellationToken);

            // Process additional subscription links (if any)
            if (_item.ConvertTarget.IsNullOrEmpty() && _item.MoreUrl.TrimEx().IsNotEmpty())
            {
                result = await DownloadAdditionalSubscriptions(result, cancellationToken);
            }

            return result;
        }

        private async Task<string> DownloadMainSubscription(CancellationToken cancellationToken)
        {
            // Prepare subscription URL and download directly
            var url = Utils.GetPunycode(_item.Url.TrimEx());

            // If conversion is needed
            if (_item.ConvertTarget.IsNotEmpty())
            {
                var subConvertUrl = _handler._config.GuiItem.SubConvertUrl.IsNullOrEmpty()
                    ? Global.SubConvertUrls.FirstOrDefault()
                    : _handler._config.GuiItem.SubConvertUrl;

                url = string.Format(subConvertUrl!, Utils.UrlEncode(url));

                if (!url.Contains("target="))
                {
                    url += $"&target={_item.ConvertTarget}";
                }

                if (!url.Contains("config="))
                {
                    url += $"&config={Global.SubConvertConfig.FirstOrDefault()}";
                }
            }

            // Download and return result directly
            return await DownloadSubscriptionContent(url, cancellationToken);
        }

        private async Task<string> DownloadAdditionalSubscriptions(string mainResult, CancellationToken cancellationToken)
        {
            var result = mainResult;

            // If main subscription result is Base64 encoded, decode it first
            if (result.IsNotEmpty() && Utils.IsBase64String(result))
            {
                result = Utils.Base64Decode(result);
            }

            // Process additional URL list
            var lstUrl = _item.MoreUrl.TrimEx().Split(",") ?? [];
            foreach (var it in lstUrl)
            {
                var url2 = Utils.GetPunycode(it);
                if (url2.IsNullOrEmpty())
                {
                    continue;
                }

                var additionalResult = await DownloadSubscriptionContent(url2, cancellationToken);

                if (additionalResult.IsNotEmpty())
                {
                    // Process additional subscription results, add to main result
                    if (Utils.IsBase64String(additionalResult))
                    {
                        result += Environment.NewLine + Utils.Base64Decode(additionalResult);
                    }
                    else
                    {
                        result += Environment.NewLine + additionalResult;
                    }
                }
            }

            return result;
        }

        public void Dispose() => _download.Dispose();
    }
}
