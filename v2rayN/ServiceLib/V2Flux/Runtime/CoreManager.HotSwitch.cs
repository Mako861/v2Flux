#nullable enable
using ServiceLib.V2Flux.Runtime;

namespace ServiceLib.Manager;

public partial class CoreManager
{
    private async Task<bool> SwitchProfileAsync(Launch launch, bool showError, bool allowPortRetry)
    {
        var preContext = launch.Pre!;
        if (!CoreReadiness.IsPortFree(preContext.Node.Port))
        {
            _lastLoadCandidatePortBusy = true;
            Logging.SaveLog($"{_tag}: hot-switch candidate bridge port {preContext.Node.Port} cannot be bound");
            if (!allowPortRetry)
                await ReportLaunchErrorAsync($"Порт локального SOCKS-моста {preContext.Node.Port} недоступен. Прежний профиль оставлен работать; повторите переключение.");
            return false;
        }

        // A rules-only reload can leave a stale YAML on disk. Roll back to
        // the actual running snapshot, including its original bridge port.
        var oldBridgePort = V2FluxHost.Plan.RunningBridgePort;
        var oldYaml = V2FluxHost.Plan.GetRunningMihomoYaml();
        var oldMainConfig = _runningMainConfigContent;
        if (oldBridgePort is not > 0 || string.IsNullOrWhiteSpace(oldYaml))
        {
            _lastLoadHotSwitchFailed = true;
            Logging.SaveLog($"{_tag}: hot-switch skipped: no running configuration for rollback");
            if (showError)
                await ReportLaunchErrorAsync("Не удалось получить текущую конфигурацию для отката. Прежний профиль оставлен работать.");
            return false;
        }

        launch.Check();
        launch.ReplacingPair = true;
        StopTunWatchdog();
        Logging.SaveLog($"{_tag}: profile hot-switch: restarting Xray only, keeping Mihomo/TUN");
        UnsubscribeExits();
        var oldMain = _processService!;
        _processService = null;
        if (!await _stopper.StopAsync(oldMain))
        {
            _lastLoadHotSwitchFailed = true;
            if (showError) await ReportLaunchErrorAsync("Не удалось подтвердить остановку предыдущего Xray.");
            return false;
        }

        var rules = new MihomoConfigSwitch(oldYaml, yaml => ClashApiManager.Instance.ReloadConfig(yaml));
        var error = await TryApplyHotSwitchAsync(launch, rules);
        launch.Check();
        if (error is null)
        {
            return true;
        }

        _lastLoadHotSwitchFailed = true;
        Logging.SaveLog($"{_tag}: hot-switch failed: {error}; restoring previous pair");
        var restored = await RestorePreviousPairAsync(launch, oldBridgePort.Value, rules, oldMainConfig);
        launch.ReplacingPair = !restored;
        Logging.SaveLog($"{_tag}: {(restored ? "previous pair restored" : "previous pair restore failed")}");
        if (showError)
        {
            var message = restored
                ? $"Не удалось применить новый профиль: {error}. Возвращён прежний рабочий профиль."
                : $"Не удалось применить новый профиль: {error}. Прежний профиль восстановить не удалось. Проверьте состояние ядер.";
            await ReportLaunchErrorAsync(message);
        }
        return false;
    }

    private async Task<string?> TryApplyHotSwitchAsync(Launch launch, MihomoConfigSwitch rules)
    {
        var token = launch.Token;
        try
        {
            await InstallCandidateAsync(launch, skipPreFile: !string.IsNullOrWhiteSpace(launch.Files.PreConfigContent));
            if (!await CoreStart(launch.Main, token, launch.Files.MainConfigContent))
            {
                return "новое ядро Xray не запустилось";
            }
            launch.Check();
            if (!await CoreReadiness.WaitForProxyPort(launch.Pre, managed: true, token))
            {
                return "Xray не открыл локальный SOCKS-мост";
            }
            if (_processPreService is not { HasExited: false })
            {
                return "Mihomo остановился во время переключения";
            }

            var yaml = !string.IsNullOrWhiteSpace(launch.Files.PreConfigContent)
                ? launch.Files.PreConfigContent
                : await File.ReadAllTextAsync(launch.Files.PreFile, token);
            launch.Check();
            var reload = await rules.ApplyAsync(yaml);
            launch.Check();
            if (!reload.Success)
            {
                return reload.Msg ?? "Mihomo отклонил новую конфигурацию";
            }
            return await CheckManagedPairAsync(launch);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logging.SaveLog($"{_tag}: hot-switch exception: {ex.GetType().Name}");
            return "ошибка при переключении профиля";
        }
    }

    private async Task<bool> RestorePreviousPairAsync(Launch launch, int bridgePort, MihomoConfigSwitch rules, string? oldMainConfig)
    {
        try
        {
            var candidate = _processService;
            if (candidate is not null)
            {
                _processService = null;
                if (!await _stopper.StopAsync(candidate))
                {
                    return false;
                }
            }
            if (_stopper.HasPending || !launch.Files.Restore() || _processPreService is not { HasExited: false })
            {
                return false;
            }

            launch.Check();
            if (!await rules.RestoreAsync())
            {
                return false;
            }
            launch.Check();
            if (!await CoreStart(_runningMainContext ?? launch.Main, launch.Token, oldMainConfig))
            {
                return false;
            }
            if (!await CoreReadiness.WaitForProxyPort(launch.Pre, true, launch.Token, bridgePort))
            {
                return false;
            }
            if (await CheckManagedPairAsync(launch, restoring: true) is { } error)
            {
                Logging.SaveLog($"{_tag}: hot-switch rollback: {error}");
                return false;
            }
            launch.Check();
            SubscribeExits();
            StartTunWatchdog();
            V2FluxHost.Plan.OnHotSwitchRolledBack();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logging.SaveLog($"{_tag}: hot-switch rollback failed: {ex.GetType().Name}");
            return false;
        }
    }
}
