using System.Reflection;
using ServiceLib.Enums;
using ServiceLib.Models.Configs;
using ServiceLib.Models.CoreConfigs;
using ServiceLib.Services;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Application;
using ServiceLib.V2Flux.Runtime;
using V2Flux.Integration;

namespace V2Flux.Tests;

public class Round5RuntimeTests
{
    [Test]
    public async Task ProcessServiceStartAsyncTimesOutAndKillsHungStdinWrite()
    {
        if (OperatingSystem.IsWindows()) return;

        using var proc = new ProcessService(
            fileName: "/bin/sh",
            arguments: "-c \"sleep 30\"",
            workingDirectory: Path.GetTempPath(),
            displayLog: false,
            redirectInput: true,
            environmentVars: null,
            updateFunc: null);
        try
        {
            var largePayload = new string('x', 512 * 1024);
            await Assert.That(async () =>
                    await proc.StartAsync(largePayload, closeStdinAfterWrite: true, stdinTimeout: TimeSpan.FromMilliseconds(200)))
                .Throws<TimeoutException>();

            // Wait briefly for the killed child to report exit.
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (!proc.HasExited && DateTime.UtcNow < deadline)
            {
                await Task.Delay(25);
            }
            await Assert.That(proc.HasExited).IsTrue();
        }
        finally
        {
            await proc.StopAsync();
        }
    }

    [Test]
    public async Task CoreConfigValidatorHandlesBrokenPipeAndReportsRealStderr()
    {
        if (OperatingSystem.IsWindows()) return;

        var scriptPath = Path.Combine(Path.GetTempPath(), $"v2fl-val-{Guid.NewGuid():N}.sh");
        try
        {
            await File.WriteAllTextAsync(scriptPath, "#!/bin/sh\necho 'bad config line 42' >&2\nexit 1\n");
            File.SetUnixFileMode(
                scriptPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var info = new CoreInfo
            {
                CoreType = ECoreType.Xray,
                CoreExes = [scriptPath],
                Environment = new Dictionary<string, string?>()
            };
            var largeConfig = new string('a', 512 * 1024);
            var (success, message) = await CoreConfigValidator.ValidateConfigContentAsync(
                ECoreType.Xray, largeConfig, info, CancellationToken.None);

            await Assert.That(success).IsFalse();
            await Assert.That(message).Contains("bad config line 42");
            await Assert.That(message!).DoesNotContain("Broken pipe");
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { }
        }
    }

    [Test]
    public async Task ReloadCoordinatorCallsSetBusyOutsideLockAndRecoversFromSetBusyThrow()
    {
        var coordinator = new ReloadCoordinator();
        var reentered = false;
        var runs = 0;

        // First call throws from setBusy(true); _running must not stay stuck true.
        await Assert.That(async () =>
            await coordinator.RunAsync(true, _ => { runs++; return Task.CompletedTask; }, busy =>
            {
                if (busy) throw new InvalidOperationException("ui busy error");
            })).Throws<InvalidOperationException>();
        await Assert.That(runs).IsEqualTo(0);

        // Second call re-enters RunAsync inside setBusy(true); must not deadlock.
        await coordinator.RunAsync(false, _ => { runs++; return Task.CompletedTask; }, busy =>
        {
            if (busy && !reentered)
            {
                reentered = true;
                coordinator.RunAsync(false, _ => { runs++; return Task.CompletedTask; }, _ => { }).GetAwaiter().GetResult();
            }
        });

        await Assert.That(reentered).IsTrue();
        await Assert.That(runs).IsEqualTo(2);
    }

    [Test]
    public async Task ReloadCoordinatorDoesNotInvertBusyWhenQueuedDuringSetBusyFalse()
    {
        var coordinator = new ReloadCoordinator();
        var busyStates = new List<bool>();
        var runs = 0;
        var requeued = false;

        await coordinator.RunAsync(true, _ => { Interlocked.Increment(ref runs); return Task.CompletedTask; }, busy =>
        {
            busyStates.Add(busy);
            if (!busy && !requeued)
            {
                requeued = true;
                coordinator.RunAsync(false, _ => { Interlocked.Increment(ref runs); return Task.CompletedTask; }, busyStates.Add)
                    .GetAwaiter().GetResult();
            }
        });

        await Assert.That(requeued).IsTrue();
        await Assert.That(runs).IsEqualTo(2);
        await Assert.That(busyStates.SequenceEqual([true, false, true, false])).IsTrue();
    }

    [Test]
    public async Task TunTransitionCoordinatorSetDesiredAwaitsActiveLoop()
    {
        var config = new Config
        {
            TunModeItem = new TunModeItem { EnableTun = false },
            V2FluxItem = new V2FluxItem { ConfirmTunDisable = false }
        };
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var coordinator = new TunTransitionCoordinator(
            config,
            initialDesired: false,
            setTunUi: _ => { },
            beginBusy: _ => { },
            updateBusy: _ => { },
            endBusy: () => { },
            publishReload: () => { },
            notify: _ => { },
            confirmDisable: _ => Task.FromResult(true),
            requestPrivileges: async () =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstEntered.SetResult();
                    await releaseFirst.Task;
                }
                return TunActivationResult.Ready;
            },
            disconnect: () =>
            {
                config.TunModeItem.EnableTun = false;
                return Task.FromResult(new ConnectionResult(ConnectionOutcome.Disconnected));
            },
            isPairAlive: () => false,
            saveConfig: () => Task.FromResult(0),
            hasPrivileges: () => true,
            isWindows: () => true);

        var firstRev = coordinator.Revision;
        var firstTask = coordinator.SetDesiredAsync(true, firstRev);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Second request targets OFF while ON is still executing; it must wait for the loop to settle.
        var secondTask = coordinator.SetDesiredAsync(false, coordinator.Revision);
        await Assert.That(secondTask.IsCompleted).IsFalse();

        releaseFirst.SetResult();
        await Task.WhenAll(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(3));
        await Assert.That(await secondTask).IsTrue();
        await Assert.That(config.TunModeItem.EnableTun).IsFalse();
    }

    [Test]
    public async Task MihomoRuleCheckUsesStaticSharedHttpClient()
    {
        var ruleCheckField = typeof(MihomoRuleCheck).GetField("SharedRulesClient", BindingFlags.Static | BindingFlags.NonPublic);
        await Assert.That(ruleCheckField?.GetValue(null)).IsTypeOf<HttpClient>();
    }
}
