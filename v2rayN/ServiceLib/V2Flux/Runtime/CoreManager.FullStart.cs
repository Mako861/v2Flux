#nullable enable
using ServiceLib.V2Flux.Runtime;

namespace ServiceLib.Manager;

public partial class CoreManager
{
    private async Task<bool> StartFullPairAsync(Launch launch)
    {
        var mainContext = launch.Main;
        var preContext = launch.Pre;
        var token = launch.Token;
        var managed = launch.Managed;
        var usesTun = launch.UsesTun;
        var transitionTun = IsManagedCoreRunning && _runningPairUsesTun && usesTun;
        Logging.SaveLog($"{_tag}: full reload (managed={managed}, usesTun={usesTun}, transitionTun={transitionTun})");
        if (transitionTun)
        {
            var guard = await V2FluxHost.Guard.ArmTransitionGuardAsync();
            if (!guard.Success)
            {
                Logging.SaveLog($"{_tag}: transition aborted: {guard.Msg}");
                await ReportLaunchErrorAsync($"Не удалось взвести Kill Switch на время переключения TUN: {guard.Msg ?? "неизвестная ошибка"}. Прежний профиль оставлен работать, переключение отменено.");
                return false;
            }
            _transitionGuardPending = true;
        }

        launch.ReplacingPair = true;
        var hadRunningPair = _processService is not null || _processPreService is not null;
        if (!await StopPairAsync())
        {
            await ReportLaunchErrorAsync("Предыдущее ядро не завершилось. Повторите запуск после остановки.");
            return false;
        }
        launch.Check();
        await CleanupOrphanedCoresAsync(includeMihomo: true);
        if (!await CoreReadiness.EnsureStartPortsFreeAsync(preContext, managed, token))
        {
            await ReportLaunchErrorAsync("Порты для запуска ядер заняты другим процессом. VPN не запущен; освободите порты (или завершите остаточный процесс) и повторите.");
            return false;
        }
        await InstallCandidateAsync(launch);
        if (hadRunningPair)
        {
            await Task.Delay(50, token);
        }
        if (Utils.IsWindows() && usesTun)
        {
            var removedStale = await V2FluxTunCleanup.RemoveTunDevicesAsync(token);
            if (removedStale)
            {
                var cleanupWait = System.Diagnostics.Stopwatch.StartNew();
                while (cleanupWait.Elapsed < TimeSpan.FromSeconds(2)
                    && TunInterfaceProbe.GetPresentAdaptersInManagedApi([V2FluxConstants.TunDeviceName]).Length > 0)
                {
                    await Task.Delay(50, token);
                }
            }
        }

        launch.Check();
        // On Windows both cores start in parallel: Mihomo creates TUN right
        // away instead of waiting for Xray's bridge port, and the bridge
        // check runs after both launches. On Unix TUN cores may need sudo,
        // so keep the sequential order there.
        var parallelStart = Utils.IsWindows() && preContext is not null;
        if (parallelStart)
        {
            var parallelWatch = System.Diagnostics.Stopwatch.StartNew();
            var starts = await Task.WhenAll(
                CoreStart(mainContext, token, launch.Files.MainConfigContent),
                CoreStartPreService(preContext, token));
            launch.Check();
            Logging.SaveLog($"{_tag}: parallel core start {parallelWatch.ElapsedMilliseconds} ms (main={starts[0]}, pre={starts[1]})");
            if (!starts[0] || !starts[1])
            {
                return false;
            }
        }
        else
        {
            if (!await CoreStart(mainContext, token, launch.Files.MainConfigContent))
            {
                return false;
            }
        }
        launch.Check();
        var bridgeReady = await CoreReadiness.WaitForProxyPort(preContext, managed, token);
        launch.Check();
        if (managed && !bridgeReady)
        {
            await UpdateFunc(true, ResUI.FailedToRunCore);
            return false;
        }
        HashSet<string>? preExistingUtuns = null;
        if (OperatingSystem.IsMacOS() && managed)
        {
            TunInterfaceProbe.ResetActiveTunDeviceName();
            preExistingUtuns = TunInterfaceProbe.SnapshotUtunInterfaces();
        }
        if (!parallelStart && !await CoreStartPreService(preContext, token))
        {
            return false;
        }
        launch.Check();
        Logging.SaveLog($"{_tag}: cores started and bridge ready at {launch.Watch.ElapsedMilliseconds} ms");

        if (_processService is not { HasExited: false } || (preContext is not null && _processPreService is not { HasExited: false }))
        {
            await UpdateFunc(true, ResUI.FailedToRunCore);
            return false;
        }

        if (!managed)
        {
            return true;
        }
        var error = await CheckManagedPairAsync(launch, preExistingUtuns: preExistingUtuns);
        if (error is null)
        {
            return true;
        }
        // Stop partial cores before showing a blocking error dialog; otherwise
        // Mihomo can finish creating TUN while the dialog is open and vanish
        // only after the user clicks OK.
        await StopPairAsync();
        launch.ReplacingPair = false;
        await ReportLaunchErrorAsync(error);
        return false;
    }

    private async Task<string?> CheckManagedPairAsync(Launch launch, bool restoring = false, IReadOnlySet<string>? preExistingUtuns = null)
    {
        var token = launch.Token;
        var tunWatch = System.Diagnostics.Stopwatch.StartNew();
        var tunReady = await CoreReadiness.WaitForManagedTunAsync(token,
            () => _processService is { HasExited: false } && _processPreService is { HasExited: false },
            preExistingUtuns);
        launch.Check();
        if (!tunReady)
        {
            var preExited = _processPreService is { HasExited: true };
            var mainExited = _processService is { HasExited: true };
            Logging.SaveLog($"{_tag}: managed TUN not confirmed (preExited={preExited}, mainExited={mainExited}, elapsed={tunWatch.ElapsedMilliseconds} ms); {TunInterfaceProbe.GetDiagnostics(TunInterfaceProbe.GetActiveTunDeviceName())}");
            var exitedCore = preExited ? _processPreService : mainExited ? _processService : null;
            if (exitedCore is not null)
                Logging.SaveLog($"{_tag}: core exited while waiting for TUN (pid={exitedCore.Id}, exitCode={exitedCore.ExitCode?.ToString() ?? "unknown"}); recent output:\n{exitedCore.GetRecentOutput()}");
            if (preExited)
            {
                return "Mihomo завершился при создании TUN. Проверьте права, Wintun и порты.";
            }
            if (mainExited)
            {
                return "Xray завершился во время запуска TUN. Проверьте профиль и лог приложения.";
            }
            return "TUN-интерфейс не появился за отведённое время. Проверьте права администратора/root, Wintun и порты.";
        }

        var controllerPort = V2FluxHost.Plan.ClashControllerPort ?? AppManager.Instance.StatePort2;
        if (!await CoreReadiness.WaitForProxyPort(null, managed: true, token, portOverride: controllerPort))
        {
            return "Mihomo не открыл локальный controller.";
        }
        launch.Check();
        if (_processService is not { HasExited: false } || _processPreService is not { HasExited: false })
        {
            return ResUI.FailedToRunCore;
        }
        if (!await V2FluxHost.Plan.VerifyRulesAsync(restoring ? null : launch.Pre!.Node, token))
        {
            return "Mihomo не подтвердил таблицу правил выбранного профиля.";
        }
        launch.Check();
        Logging.SaveLog($"{_tag}: managed TUN adapter ready at {launch.Watch.ElapsedMilliseconds} ms (probe {tunWatch.ElapsedMilliseconds} ms)");
        return null;
    }
}
