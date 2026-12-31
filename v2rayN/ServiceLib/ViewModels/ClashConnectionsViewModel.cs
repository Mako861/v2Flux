namespace ServiceLib.ViewModels;

public partial class ClashConnectionsViewModel : MyReactiveObject
{
    public ClashConnectionsViewModel()
    {
        _config = ConfigTextHandler.Config;
        AutoRefresh = _config.ClashUIItem.ConnectionsAutoRefresh;
        StableOrder = _config.ClashUIItem.ConnectionsStableOrder;

        var canEditRemove = this.WhenAnyValue(
            x => x.SelectedSource,
            selectedSource => selectedSource?.Id?.IsNotEmpty() == true);

        this.WhenAnyValue(
                x => x.AutoRefresh)
            .Subscribe(_ => { _config.ClashUIItem.ConnectionsAutoRefresh = AutoRefresh; });
        this.WhenAnyValue(
                x => x.StableOrder)
            .Skip(1)
            .Subscribe(stable =>
            {
                _config.ClashUIItem.ConnectionsStableOrder = stable;
                if (!stable)
                {
                    if (ShowClosed)
                    {
                        RefreshClosedViewOnly();
                    }
                    else
                    {
                        _ = RefreshConnectionsCore(_lastConnections, null, updateHistory: false);
                    }
                }
            });
        this.WhenAnyValue(
                x => x.ShowClosed)
            .Skip(1)
            .Subscribe(_showClosed =>
            {
                SelectedSource = null;
                ConnectionItems.ReplaceRange([]);
                if (ShowClosed)
                {
                    RefreshClosedViewOnly();
                }
                else
                {
                    _ = RefreshConnectionsCore(_lastConnections, null, updateHistory: false);
                }
            });
        ClearClosedCmd = ReactiveCommand.Create(() =>
        {
            _closedHistory.Clear();
            ClosedCount = 0;
            if (ShowClosed)
            {
                ConnectionItems.ReplaceRange([]);
                SelectedSource = null;
            }
        });
        ConnectionCloseCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ClashConnectionClose(false);
        }, canEditRemove);

        ConnectionCloseAllCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ClashConnectionClose(true);
        });

        // v2Flux: close every connection of the selected process (Monitoring → Connections).
        var canCloseProcess = this.WhenAnyValue(
            x => x.SelectedSource,
            selected => selected is not null
                && (selected.ProcessPath.IsNotEmpty() || selected.Process.IsNotEmpty()));
        ConnectionCloseProcessCmd = ReactiveCommand.CreateFromTask(ClashConnectionCloseProcess, canCloseProcess);

        this.WhenAnyValue(x => x.HostFilter)
            .Throttle(TimeSpan.FromMilliseconds(250))
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(filter =>
            {
                if (ShowClosed)
                {
                    RefreshClosedViewOnly();
                }
                else if (!string.IsNullOrEmpty(filter) || _lastConnections is not null)
                {
                    _ = RefreshConnectionsCore(_lastConnections, null, updateHistory: false);
                }
            });

        this.WhenActivated(disposables =>
        {
            var cancelDisposable = new CancellationDisposable();
            cancelDisposable.DisposeWith(disposables);
            var token = cancelDisposable.Token;

            Task.Run(() => GetClashConnectionsTask(token));
        });
    }

    public BulkObservableCollection<ClashConnectionModel> ConnectionItems { get; } = [];

    [Reactive] public partial ClashConnectionModel SelectedSource { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> ConnectionCloseCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ConnectionCloseAllCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ConnectionCloseProcessCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ClearClosedCmd { get; }

    /// <summary>Global filter: matches host, rule/chain and process path.</summary>
    [Reactive] public partial string HostFilter { get; set; }

    /// <summary>User-facing controller error; empty when the last refresh succeeded.</summary>
    [Reactive] public partial string ControllerError { get; set; } = string.Empty;

    [Reactive] public partial bool ShowClosed { get; set; }
    [Reactive] public partial int ActiveCount { get; set; }
    [Reactive] public partial int ClosedCount { get; set; }

    public const int MaxRingBufferRows = 5000;
    internal static readonly TimeSpan ClosedRowRetention = TimeSpan.FromSeconds(30);
    private const int MaxClosedStableRows = 80;
    private const int MaxStableOrderRows = MaxRingBufferRows;
    private readonly List<ClashConnectionModel> _closedHistory = [];
    private Dictionary<string, ClashConnectionModel> _previousActiveById = new(StringComparer.Ordinal);
    private List<ConnectionItem>? _lastConnections;
    private readonly Dictionary<string, (ulong Upload, ulong Download, DateTime At)> _speedSamples = [];

    [Reactive] public partial bool AutoRefresh { get; set; }
    [Reactive] public partial bool StableOrder { get; set; }

    private async Task GetClashConnections()
    {
        var ret = await ClashApiManager.Instance.GetConnectionsResult();
        if (!ret.Success)
        {
            _lastConnections = null;
            var error = ret.Msg ?? "Mihomo controller недоступен";
            RxSchedulers.MainThreadScheduler.Schedule(() =>
            {
                _speedSamples.Clear();
                ControllerError = error;
                ConnectionItems.ReplaceRange([]);
                SelectedSource = null;
            });
            return;
        }

        var connections = (ret.Data as ClashConnections)?.connections;
        _lastConnections = connections;
        RxSchedulers.MainThreadScheduler.Schedule(() =>
        {
            ControllerError = string.Empty;
            _ = RefreshConnections(connections);
        });
    }

    public Task RefreshConnections(List<ConnectionItem>? connections, DateTimeOffset? nowUtc = null)
        => RefreshConnectionsCore(connections, nowUtc, updateHistory: true);

    private void RefreshClosedViewOnly()
    {
        var selectedId = SelectedSource?.Id;
        var closedFiltered = HostFilter.IsNotEmpty()
            ? _closedHistory.Where(MatchesCurrentFilter).ToList()
            : _closedHistory.ToList();
        if (StableOrder)
        {
            ApplyStableClosedDiff(closedFiltered, selectedId);
        }
        else
        {
            ApplyLiveOrder(closedFiltered, selectedId);
        }
    }

    private async Task RefreshConnectionsCore(List<ConnectionItem>? connections, DateTimeOffset? nowUtc, bool updateHistory)
    {
        var effectiveNowUtc = nowUtc ?? DateTimeOffset.UtcNow;
        var dtNow = DateTime.Now;
        var lstModel = new List<ClashConnectionModel>();
        var seen = new HashSet<string>();
        // ReplaceRange resets the collection; keep the selected connection by Id
        // so the detail panel and close-one action survive the 2s refresh.
        var selectedId = SelectedSource?.Id;
        var rawConnections = connections ?? [];
        var liveByIdAll = new Dictionary<string, ClashConnectionModel>(rawConnections.Count, StringComparer.Ordinal);
        // Sort newest-first so ring-buffer eviction drops the oldest connections from the bottom.
        var orderedConnections = StableOrder
            ? (IEnumerable<ConnectionItem>)rawConnections
            : rawConnections.OrderByDescending(c => c.start);
        foreach (var item in orderedConnections)
        {
            if (item.metadata == null)
            {
                continue;
            }
            var meta = item.metadata;
            var dest = meta.host.IsNullOrEmpty() ? meta.destinationIP : meta.host;
            var hostSb = new StringBuilder();
            hostSb.Append(dest);
            hostSb.Append($":{meta.destinationPort}");
            if (!string.IsNullOrEmpty(meta.sniffHost) &&
                dest?.Equals(meta.sniffHost, StringComparison.OrdinalIgnoreCase) == false)
            {
                hostSb.Append($" ({meta.sniffHost})");
            }
            var host = hostSb.ToString();

            // Mihomo returns only the rule type in `rule` and the payload in
            // `rulePayload`; Format joins them and drops the redundant outer
            // parentheses of AND/OR/NOT/SubRules so the full matched rule is shown.
            var rule = ClashRuleFormatter.Format(item.rule, item.rulePayload);
            var ruleHint = ClashRuleFormatter.Hint(item.rule) ?? string.Empty;
            // Mihomo returns chains leaf-to-root; show them root-to-leaf like Clash Verge.
            var chainList = (item.chains ?? []).ToList();
            chainList.Reverse();
            var chains = string.Join(" / ", chainList);
            var process = string.IsNullOrWhiteSpace(meta.process)
                ? Path.GetFileName(meta.processPath ?? string.Empty)
                : meta.process;
            var processPath = meta.processPath ?? string.Empty;
            var sourcePort = meta.sourcePort.IsNullOrEmpty() ? "0" : meta.sourcePort;
            var source = $"{meta.sourceIP}:{sourcePort}";
            var destination = meta.destinationIP ?? string.Empty;
            var elapsed = dtNow - item.start;
            if (elapsed.TotalMilliseconds < 0)
            {
                elapsed = TimeSpan.FromMilliseconds(1);
            }
            var (uploadSpeed, downloadSpeed) = ComputeSpeeds(item.id, item.upload, item.download, dtNow);
            var model = new ClashConnectionModel
            {
                Id = item.id,
                Network = meta.network,
                Type = BuildConnectionType(meta.type, meta.network),
                Host = host,
                Upload = item.upload,
                Download = item.download,
                UploadTraffic = FormatBytes(item.upload),
                DownloadTraffic = FormatBytes(item.download),
                UploadSpeed = uploadSpeed,
                DownloadSpeed = downloadSpeed,
                Time = elapsed.TotalSeconds,
                Elapsed = elapsed.ToString(@"hh\:mm\:ss"),
                ElapsedText = FormatElapsed(elapsed),
                Rule = rule,
                RuleHint = ruleHint,
                Chains = chains,
                Process = process,
                ProcessPath = processPath,
                ProcessDetail = string.IsNullOrWhiteSpace(processPath) ? process : processPath,
                Source = source,
                Destination = destination,
                DestinationPort = meta.destinationPort,
            };
            if (!string.IsNullOrEmpty(model.Id))
            {
                liveByIdAll[model.Id] = model;
            }
            seen.Add(item.id ?? string.Empty);

            if (MatchesCurrentFilter(model))
            {
                lstModel.Add(model);
            }
        }

        if (lstModel.Count > MaxRingBufferRows)
        {
            lstModel.RemoveRange(MaxRingBufferRows, lstModel.Count - MaxRingBufferRows);
        }
        if (updateHistory)
        {
            // Archive disappeared connections into the 5000-entry ring buffer (newest at index 0).
            foreach (var (prevId, prevModel) in _previousActiveById)
            {
                if (liveByIdAll.ContainsKey(prevId))
                {
                    continue;
                }
                prevModel.IsClosed = true;
                prevModel.ClosedAtUtc = effectiveNowUtc;
                prevModel.UploadSpeed = "0 B/s";
                prevModel.DownloadSpeed = "0 B/s";
                prevModel.ElapsedText = "закрыто";
                _closedHistory.Insert(0, prevModel);
            }
            if (_closedHistory.Count > MaxRingBufferRows)
            {
                _closedHistory.RemoveRange(MaxRingBufferRows, _closedHistory.Count - MaxRingBufferRows);
            }
            _previousActiveById = liveByIdAll;
            ActiveCount = Math.Min(liveByIdAll.Count, MaxRingBufferRows);
            ClosedCount = _closedHistory.Count;

            // Drop speed samples for closed connections.
            foreach (var stale in _speedSamples.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                _speedSamples.Remove(stale);
            }
        }

        if (ShowClosed)
        {
            var closedFiltered = HostFilter.IsNotEmpty()
                ? _closedHistory.Where(MatchesCurrentFilter).ToList()
                : _closedHistory.ToList();
            if (StableOrder)
            {
                ApplyStableClosedDiff(closedFiltered, selectedId);
            }
            else
            {
                ApplyLiveOrder(closedFiltered, selectedId);
            }
        }
        else if (StableOrder)
        {
            ApplyStableDiff(lstModel, selectedId, effectiveNowUtc);
        }
        else
        {
            ApplyLiveOrder(lstModel, selectedId);
        }
        await Task.CompletedTask;
    }

    private void ApplyStableDiff(List<ClashConnectionModel> liveModels, string? selectedId, DateTimeOffset nowUtc)
    {
        var liveById = new Dictionary<string, ClashConnectionModel>(liveModels.Count, StringComparer.Ordinal);
        foreach (var model in liveModels)
        {
            if (!string.IsNullOrEmpty(model.Id))
            {
                liveById[model.Id] = model;
            }
        }

        var handled = new HashSet<string>(StringComparer.Ordinal);
        var hasFilter = HostFilter.IsNotEmpty();
        for (var i = ConnectionItems.Count - 1; i >= 0; i--)
        {
            var existing = ConnectionItems[i];
            if (!string.IsNullOrEmpty(existing.Id) && liveById.TryGetValue(existing.Id, out var updated))
            {
                existing.UpdateFrom(updated);
                handled.Add(existing.Id);
            }
            else if (hasFilter && !MatchesCurrentFilter(existing))
            {
                ConnectionItems.RemoveAt(i);
            }
            else
            {
                if (!existing.IsClosed)
                {
                    existing.IsClosed = true;
                    existing.ClosedAtUtc = nowUtc;
                }
                existing.UploadSpeed = "0 B/s";
                existing.DownloadSpeed = "0 B/s";
                existing.ElapsedText = "закрыто";

                if (existing.Id != selectedId
                    && existing.ClosedAtUtc is { } closedAt
                    && (nowUtc - closedAt) >= ClosedRowRetention)
                {
                    ConnectionItems.RemoveAt(i);
                }
            }
        }

        // Append brand-new connections at the bottom so existing rows never jump.
        foreach (var model in liveModels)
        {
            if (!string.IsNullOrEmpty(model.Id) && handled.Contains(model.Id))
            {
                continue;
            }
            ConnectionItems.Add(model);
        }

        // Keep closed rows strictly capped even during bursts of short-lived requests.
        var closedCandidates = ConnectionItems
            .Where(x => x.IsClosed && x.Id != selectedId)
            .OrderBy(x => x.ClosedAtUtc ?? DateTimeOffset.MinValue)
            .ToList();
        if (closedCandidates.Count > MaxClosedStableRows)
        {
            var toRemove = closedCandidates.Count - MaxClosedStableRows;
            for (var i = 0; i < toRemove; i++)
            {
                ConnectionItems.Remove(closedCandidates[i]);
            }
        }

        // Keep overall memory bounded by pruning oldest closed rows when above the cap.
        for (var i = 0; i < ConnectionItems.Count && ConnectionItems.Count > MaxStableOrderRows;)
        {
            if (ConnectionItems[i].IsClosed && ConnectionItems[i].Id != selectedId)
            {
                ConnectionItems.RemoveAt(i);
            }
            else
            {
                i++;
            }
        }

        if (selectedId is not null && SelectedSource?.Id != selectedId)
        {
            SelectedSource = ConnectionItems.FirstOrDefault(x => x.Id == selectedId);
        }
    }

    private void ApplyStableClosedDiff(List<ClashConnectionModel> closedModels, string? selectedId)
    {
        if (ConnectionItems.Count == 0)
        {
            if (closedModels.Count > 0)
            {
                ApplyLiveOrder(closedModels, selectedId);
            }
            return;
        }

        var closedById = new Dictionary<string, ClashConnectionModel>(closedModels.Count, StringComparer.Ordinal);
        foreach (var model in closedModels)
        {
            if (!string.IsNullOrEmpty(model.Id))
            {
                closedById[model.Id] = model;
            }
        }

        var existingIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = ConnectionItems.Count - 1; i >= 0; i--)
        {
            var existing = ConnectionItems[i];
            if (!existing.IsClosed || string.IsNullOrEmpty(existing.Id) || !closedById.ContainsKey(existing.Id))
            {
                ConnectionItems.RemoveAt(i);
            }
            else
            {
                existingIds.Add(existing.Id);
            }
        }

        // Append newly closed rows at the bottom so existing rows never jump or reset.
        foreach (var model in closedModels)
        {
            if (!string.IsNullOrEmpty(model.Id) && existingIds.Contains(model.Id))
            {
                continue;
            }
            ConnectionItems.Add(model);
        }

        // Cap the list at MaxRingBufferRows by pruning oldest displayed rows from the top.
        for (var i = 0; i < ConnectionItems.Count && ConnectionItems.Count > MaxRingBufferRows;)
        {
            if (ConnectionItems[i].Id != selectedId)
            {
                ConnectionItems.RemoveAt(i);
            }
            else
            {
                i++;
            }
        }

        if (selectedId is not null && SelectedSource?.Id != selectedId)
        {
            SelectedSource = ConnectionItems.FirstOrDefault(x => x.Id == selectedId);
        }
    }

    private void ApplyLiveOrder(List<ClashConnectionModel> liveModels, string? selectedId)
    {
        ConnectionItems.ReplaceRange(liveModels);
        if (selectedId is not null)
        {
            SelectedSource = liveModels.FirstOrDefault(x => x.Id == selectedId);
        }
    }

    private bool MatchesCurrentFilter(ClashConnectionModel model)
    {
        if (!HostFilter.IsNotEmpty())
        {
            return true;
        }
        var search = string.Join(' ', model.Host, model.Rule, model.Chains, model.Process, model.ProcessPath, model.Source, model.Destination, model.Type, model.Network);
        return search.Contains(HostFilter, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildConnectionType(string? type, string? network)
    {
        if (type.IsNullOrEmpty())
        {
            return network ?? string.Empty;
        }
        if (network.IsNullOrEmpty())
        {
            return type;
        }
        return $"{type}({network})";
    }

    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalSeconds < 5)
        {
            return "только что";
        }
        if (elapsed.TotalMinutes < 1)
        {
            return $"{(int)elapsed.TotalSeconds} с назад";
        }
        if (elapsed.TotalHours < 1)
        {
            return $"{(int)elapsed.TotalMinutes} мин назад";
        }
        if (elapsed.TotalDays < 1)
        {
            return $"{(int)elapsed.TotalHours} ч назад";
        }
        return $"{(int)elapsed.TotalDays} дн назад";
    }

    /// <summary>Mihomo does not expose per-connection speed; derive it from the delta between refreshes.</summary>
    private (string Upload, string Download) ComputeSpeeds(string? id, ulong upload, ulong download, DateTime now)
    {
        var key = id ?? string.Empty;
        var hasPrevious = _speedSamples.TryGetValue(key, out var previous);
        _speedSamples[key] = (upload, download, now);
        if (!hasPrevious)
        {
            return ("0 B/s", "0 B/s");
        }
        var seconds = (now - previous.At).TotalSeconds;
        if (seconds < 0.1)
        {
            return ("0 B/s", "0 B/s");
        }
        var upBytes = upload >= previous.Upload ? upload - previous.Upload : 0;
        var downBytes = download >= previous.Download ? download - previous.Download : 0;
        return ($"{FormatBytes((ulong)(upBytes / seconds))}/s", $"{FormatBytes((ulong)(downBytes / seconds))}/s");
    }

    private static string FormatBytes(ulong bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.##} {units[unit]}";
    }

    public async Task ClashConnectionClose(bool all)
    {
        var id = string.Empty;
        if (!all)
        {
            var item = SelectedSource;
            if (string.IsNullOrEmpty(item?.Id))
            {
                return;
            }
            id = item.Id;
        }
        var ret = await ClashApiManager.Instance.CloseConnection(id);
        if (!ret.Success)
        {
            var message = ret.Msg ?? ResUI.OperationFailed;
            // Refresh what the controller still reports, then keep the failed
            // action visible even if the refresh itself succeeded.
            await GetClashConnections();
            RxSchedulers.MainThreadScheduler.Schedule(() => ControllerError = message);
            NoticeManager.Instance.Enqueue(message);
            return;
        }

        NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
        await GetClashConnections();
    }

    public async Task ClashConnectionCloseProcess()
    {
        var selected = SelectedSource;
        if (selected is null)
        {
            return;
        }
        var label = selected.Process.IsNotEmpty() ? selected.Process : selected.ProcessPath;
        var ids = ConnectionProcessMatcher.SelectIds(_lastConnections, selected.Process, selected.ProcessPath);
        if (ids.Count == 0)
        {
            NoticeManager.Instance.Enqueue($"У процесса {label} нет активных соединений.");
            return;
        }

        var failed = 0;
        foreach (var id in ids)
        {
            var ret = await ClashApiManager.Instance.CloseConnection(id);
            if (!ret.Success)
            {
                failed++;
            }
        }

        NoticeManager.Instance.Enqueue(failed == 0
            ? $"Закрыто соединений процесса {label}: {ids.Count}."
            : $"Процесс {label}: закрыто {ids.Count - failed} из {ids.Count}, остальные Mihomo не закрыл.");
        await GetClashConnections();
    }

    public async Task GetClashConnectionsTask(CancellationToken token = default)
    {
        try
        {
            var numOfExecuted = 1;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                numOfExecuted++;
                if (!(AutoRefresh && AppManager.Instance.ShowInTaskbar &&
                      AppManager.Instance.IsRunningCore(ECoreType.sing_box)))
                {
                    continue;
                }

                if (_config.ClashUIItem.ConnectionsRefreshInterval <= 0)
                {
                    continue;
                }

                if (numOfExecuted % _config.ClashUIItem.ConnectionsRefreshInterval != 0)
                {
                    continue;
                }
                await GetClashConnections();
            }
        }
        catch (OperationCanceledException)
        {
            // Ignored
        }
        catch (Exception ex)
        {
            Logging.SaveLog("GetClashConnectionsTask", ex);
        }
    }
}
