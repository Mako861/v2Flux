using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ServiceLib.Models.Configs;
using ServiceLib.Models.CoreConfigs;
using ServiceLib.Models.Dto;
using ServiceLib.Models.Entities;
using ServiceLib.Services;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Application;
using V2Flux.Core;
using V2Flux.Guard;
using V2Flux.Integration;

namespace V2Flux.Tests;

[NotInParallel]
public class Wave1RuntimeRemediationTests
{
    [Test]
    public async Task ProcessServiceStartAsyncUnblocksFullStdinPipeOnTimeout()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.When(true, "Uses /bin/sleep to ignore stdin on Linux.");
            return;
        }

        var service = new ProcessService(
            fileName: "/bin/sleep",
            arguments: "30",
            workingDirectory: Path.GetTempPath(),
            displayLog: false,
            redirectInput: true,
            environmentVars: null,
            updateFunc: null);
        // Larger than the default 64 KB Linux pipe buffer so WriteAsync blocks inside the OS pipe.
        var payload = new string('x', 256 * 1024);
        var sw = Stopwatch.StartNew();
        try
        {
            await Assert.That(() => service.StartAsync(
                pwd: payload,
                closeStdinAfterWrite: true,
                stdinTimeout: TimeSpan.FromMilliseconds(250)))
                .Throws<TimeoutException>();
            await Assert.That(sw.Elapsed).IsLessThan(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await service.StopAsync();
        }
    }

    [Test]
    public async Task VerifyReloadRetriesWhenAttempt0ReturnsOldRulesAndRestoresHashOnConfirmedOld()
    {
        var oldConfig = ServiceLib.Handler.Data.ConfigState.Instance.Current;
        try
        {
            var plan = new BridgePlan(10001, "u", "p", 10002, Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)), "m", "vless", "h", "eth0");
            var tun = ManagedConfigInputs.BuildTunSettings(new TunModeItem { EnableTun = true }, new V2FluxItem());
            var inputA = new MihomoGenerationInput(plan, new ConvertedRules([], new ConversionReport()), [], MihomoMode.Rule, tun, [], 9090, string.Empty, "sec", Guard: GuardRegistry.Default.GetSnapshot());
            MihomoConfigGenerator.Generate(inputA, out _, out var expectedA);
            var checkA = MihomoRuleCheck.Create(inputA, expectedA);

            var configB = new Config
            {
                TunModeItem = new TunModeItem { EnableTun = true },
                V2FluxItem = new V2FluxItem { UserRulesText = "DOMAIN-SUFFIX,example.com,DIRECT" },
            };
            var userRulesB = UserRuleTextParser.Parse(configB.V2FluxItem.UserRulesText, MihomoConfigGenerator.ProxyName);
            var inputB = new MihomoGenerationInput(plan, new ConvertedRules([], new ConversionReport()), userRulesB, MihomoMode.Rule, tun, [], 9090, string.Empty, "sec", Guard: GuardRegistry.Default.GetSnapshot());
            MihomoConfigGenerator.Generate(inputB, out _, out var expectedB);
            var checkB = MihomoRuleCheck.Create(inputB, expectedB);

            static JsonDocument BuildRulesJson(MihomoRuleCheck check)
            {
                var items = check.ExpectedRules.Select(r => new
                {
                    type = r.Type.Replace("-", ""),
                    payload = r.Payload,
                    proxy = r.Policy
                });
                return JsonDocument.Parse(JsonSerializer.Serialize(new { rules = items }));
            }

            var store = new PlanStore();
            var state = new PlanState
            {
                Plan = plan,
                IsAdapted = true,
                ControllerPort = 9090,
                ControllerSecret = "sec",
                TunFingerprint = ManagedConfigInputs.TunFingerprint(tun),
                Mode = MihomoMode.Rule.ToString(),
                ConfigSemanticHash = "old-hash",
                RuleCheck = checkA,
            };
            store.Set("p1", "pre1", state);
            store.MarkPrepared(state);
            store.TryPromote("pre1", 10001, out _);

            ServiceLib.Handler.Data.ConfigState.Instance.SetCurrent(configB);
            var calls = 0;
            var controller = new ManagedControllerService(
                store,
                (_, _, _) => Task.FromResult(new RetResult(true, "ok", null)),
                (_, _, _) =>
                {
                    calls++;
                    return Task.FromResult(BuildRulesJson(calls == 1 ? checkA : checkB));
                },
                verifyRetryDelay: TimeSpan.Zero);

            var ok = await controller.ApplyHotReloadAsync();
            await Assert.That(ok.Success).IsTrue();
            await Assert.That(calls).IsEqualTo(2);

            // Now verify ConfirmedOld restores the previous ConfigSemanticHash.
            var staleState = new PlanState
            {
                Plan = plan,
                IsAdapted = true,
                ControllerPort = 9090,
                ControllerSecret = "sec",
                TunFingerprint = state.TunFingerprint,
                Mode = MihomoMode.Rule.ToString(),
                ConfigSemanticHash = "prev-hash",
                RuleCheck = checkA,
            };
            store.Set("p2", "pre2", staleState);
            store.MarkPrepared(staleState);
            store.TryPromote("pre2", 10001, out _);

            // A stale first sample followed by a failed read leaves the outcome unknown.
            var reads = 0;
            var uncertain = new ManagedControllerService(
                store,
                (_, _, _) => Task.FromResult(new RetResult(true, "ok", null)),
                (_, _, _) => ++reads % 2 == 1
                    ? Task.FromResult(BuildRulesJson(checkA))
                    : Task.FromException<JsonDocument>(new IOException("Read-back interrupted")),
                verifyRetryDelay: TimeSpan.Zero);
            for (var reload = 0; reload < 2; reload++)
            {
                await uncertain.ApplyHotReloadAsync();
                await Assert.That(staleState.RulesConfirmationPending).IsTrue();
                await Assert.That(staleState.ConfigSemanticHash).IsNull();
                await Assert.That(staleState.PendingPreviousSemanticHash).IsEqualTo("prev-hash");
            }

            var alwaysOldCalls = 0;
            var failingController = new ManagedControllerService(
                store,
                (_, _, _) => Task.FromResult(new RetResult(true, "ok", null)),
                (_, _, _) =>
                {
                    alwaysOldCalls++;
                    return Task.FromResult(BuildRulesJson(checkA));
                },
                verifyRetryDelay: TimeSpan.Zero);

            var fail = await failingController.ApplyHotReloadAsync();
            await Assert.That(fail.Success).IsFalse();
            await Assert.That(alwaysOldCalls).IsEqualTo(2);
            await Assert.That(staleState.ConfigSemanticHash).IsEqualTo("prev-hash");
        }
        finally
        {
            ServiceLib.Handler.Data.ConfigState.Instance.SetCurrent(oldConfig);
        }
    }

    [Test]
    public async Task NetworkInterfaceWatcherSkipsTransitioningOrMismatchedSelectionAndUsesPublishedGeneration()
    {
        var store = new PlanStore();
        var plan = new BridgePlan(10001, "u", "p", 10002, Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)), "m", "vless", "h", "eth0");
        var state = new PlanState
        {
            Plan = plan,
            IsAdapted = true,
            ControllerPort = 9090,
            ProfileId = "profile-a",
            PublishedGeneration = 7,
        };
        store.Set("profile-a", "pre-a", state);
        store.MarkPrepared(state);
        store.TryPromote("pre-a", 10001, out _);

        var loadCalls = 0;
        long? loadedGeneration = null;
        var transitioning = true;
        var selectedId = "profile-a";
        var currentGen = 7L;

        using var watcher = new NetworkInterfaceWatcher(
            store,
            () => "wlan0",
            () => currentGen,
            id => Task.FromResult<ProfileItem?>(new ProfileItem { IndexId = id }),
            (_, gen) =>
            {
                loadCalls++;
                loadedGeneration = gen;
                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(10),
            isTransitioning: () => transitioning,
            getSelectedProfileId: () => selectedId);

        // Transitioning skips switch.
        await watcher.CheckAndSwitchAsync();
        await Assert.That(loadCalls).IsEqualTo(0);

        // Different selected profile skips switch.
        transitioning = false;
        selectedId = "profile-b";
        await watcher.CheckAndSwitchAsync();
        await Assert.That(loadCalls).IsEqualTo(0);

        // Bumped generation skips switch (does not cancel newer load).
        selectedId = "profile-a";
        currentGen = 8L;
        await watcher.CheckAndSwitchAsync();
        await Assert.That(loadCalls).IsEqualTo(0);

        // Matching state triggers switch with PublishedGeneration.
        var oldConfig = ServiceLib.Handler.Data.ConfigState.Instance.Current;
        try
        {
            ServiceLib.Handler.Data.ConfigState.Instance.SetCurrent(new Config
            {
                TunModeItem = new TunModeItem { EnableTun = true },
                V2FluxItem = new V2FluxItem { DirectXrayEgress = true },
            });
            currentGen = 7L;
            await watcher.CheckAndSwitchAsync();
            await Assert.That(loadCalls).IsEqualTo(1);
            await Assert.That(loadedGeneration).IsEqualTo(7L);
        }
        finally
        {
            ServiceLib.Handler.Data.ConfigState.Instance.SetCurrent(oldConfig);
        }
    }

    [Test]
    public async Task XrayConfigAdapterTreatsEmptyDialerProxyAsAbsentSkipsLoopbackAndClearsFallbackFields()
    {
        var source = JsonNode.Parse("""
        {
          "outbounds": [
            {
              "tag": "main",
              "protocol": "vless",
              "settings": {},
              "streamSettings": {
                "sockopt": {
                  "dialerProxy": "",
                  "interface": "eth0",
                  "mark": 123
                }
              }
            },
            {
              "tag": "secondary",
              "protocol": "trojan",
              "settings": {},
              "streamSettings": {
                "sockopt": {
                  "dialerProxy": "   ",
                  "interface": "eth1"
                }
              }
            },
            {
              "tag": "loop",
              "protocol": "loopback",
              "settings": { "inboundTag": "in" }
            }
          ]
        }
        """)!.AsObject();

        var adapted = XrayConfigAdapter.Adapt(source, new AdapterOptions(
            BridgePort: 10001,
            BridgeUser: "u",
            BridgePass: "p",
            ProtectPort: 10002,
            ProtectKey: RandomNumberGenerator.GetBytes(16),
            DirectInterface: null));

        var outbounds = adapted.Config["outbounds"]!.AsArray().Cast<JsonObject>().ToList();
        var mainSockopt = outbounds.First(o => o["tag"]?.ToString() == "main")["streamSettings"]!["sockopt"]!.AsObject();
        var secSockopt = outbounds.First(o => o["tag"]?.ToString() == "secondary")["streamSettings"]!["sockopt"]!.AsObject();
        var loop = outbounds.First(o => o["tag"]?.ToString() == "loop");

        await Assert.That(mainSockopt["dialerProxy"]?.ToString()).IsEqualTo("v2fl-protect");
        await Assert.That(mainSockopt.ContainsKey("interface")).IsFalse();
        await Assert.That(mainSockopt.ContainsKey("mark")).IsFalse();

        await Assert.That(secSockopt["dialerProxy"]?.ToString()).IsEqualTo("v2fl-protect");
        await Assert.That(secSockopt.ContainsKey("interface")).IsFalse();

        await Assert.That(loop["streamSettings"]).IsNull();
    }

    [Test]
    public async Task MihomoRuleCheckNormalizesCompositeClausesAndRejectsNegativeCidr()
    {
        var plan = new BridgePlan(10001, "u", "p", 10002, Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)), "m", "vless", "h", "eth0");
        var check = MihomoRuleCheck.Create(
            new MihomoGenerationInput(plan, new ConvertedRules([], new ConversionReport()), [], MihomoMode.Rule, new TunSettings(), [], 9090, string.Empty, "sec"),
            [
                new MihomoExpectedRule("AND", "((IP-CIDR6,2001:db8::/32),(DST-PORT,443-443))", "DIRECT"),
                new MihomoExpectedRule("MATCH", string.Empty, "→ Xray"),
            ]);

        using var liveDoc = JsonDocument.Parse("""
        {
          "rules": [
            { "type": "AND", "payload": "((IP-CIDR,2001:db8::/32),(DST-PORT,443))", "proxy": "DIRECT" },
            { "type": "Match", "payload": "", "proxy": "→ Xray" }
          ]
        }
        """);
        await Assert.That(check.Matches(liveDoc.RootElement.GetProperty("rules"))).IsTrue();

        var negCheck = MihomoRuleCheck.Create(
            new MihomoGenerationInput(plan, new ConvertedRules([], new ConversionReport()), [], MihomoMode.Rule, new TunSettings(), [], 9090, string.Empty, "sec"),
            [new MihomoExpectedRule("IP-CIDR", "10.0.0.0/24", "DIRECT")]);
        using var negDoc = JsonDocument.Parse("""
        {
          "rules": [
            { "type": "IPCIDR", "payload": "10.0.0.0/-1", "proxy": "DIRECT" }
          ]
        }
        """);
        await Assert.That(negCheck.Matches(negDoc.RootElement.GetProperty("rules"))).IsFalse();
    }

    [Test]
    public async Task ArchiveQueueReturnsWithoutBlockingOnSlowWriter()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var written = new List<string>();
        var queue = new ConfigArchiveService.ArchiveQueue((_, text, _) =>
        {
            started.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            written.Add(text);
        });

        var sw = Stopwatch.StartNew();
        queue.Submit("config", "one", "h1");
        queue.Submit("config", "two", "h2");
        await Assert.That(sw.Elapsed).IsLessThan(TimeSpan.FromMilliseconds(500));

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        release.Set();
        await queue.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(written.Count).IsEqualTo(1);
        await Assert.That(written[0]).IsEqualTo("two");
    }

    [Test]
    public async Task TunTransitionCoordinatorDoesNotDeadlockWhenCleanupCallbacksThrow()
    {
        var config = new Config { TunModeItem = new TunModeItem { EnableTun = false } };
        var begins = 0;
        var ends = 0;
        var coordinator = new TunTransitionCoordinator(
            config,
            initialDesired: false,
            setTunUi: _ => { },
            beginBusy: _ =>
            {
                if (++begins == 1) throw new InvalidOperationException("beginBusy boom");
            },
            updateBusy: _ => { },
            endBusy: () => ends++,
            publishReload: () => throw new InvalidOperationException("publish boom"),
            notify: _ => { },
            confirmDisable: _ => Task.FromResult(true),
            requestPrivileges: () => Task.FromResult(TunActivationResult.Ready),
            disconnect: () => Task.FromResult(new ConnectionResult(ConnectionOutcome.Disconnected)),
            isPairAlive: () => false,
            saveConfig: () => Task.FromResult(0),
            hasPrivileges: () => true,
            isWindows: () => false);

        // First call should propagate cleanly without leaving _activeLoopTask stuck.
        try { await coordinator.SetDesiredAsync(true, coordinator.Revision); } catch (InvalidOperationException) { }

        // Second call must complete promptly instead of deadlocking.
        try
        {
            await coordinator.SetDesiredAsync(true, coordinator.Revision).WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (InvalidOperationException)
        {
            // Throwing from endBusy/publishReload is expected; hanging is not.
        }
        await Assert.That(begins).IsEqualTo(2);
        await Assert.That(ends).IsEqualTo(2);
        await Assert.That(config.TunModeItem.EnableTun).IsTrue();
    }

    [Test]
    public async Task SpeedtestBatchedXrayConfigInjectsDirectInterfaceAndMarkOnProxyOutboundsOnly()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"v2fl-st-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var cfgPath = Path.Combine(dir, "profile.json");
            await File.WriteAllTextAsync(cfgPath, """
            {
              "outbounds": [
                { "tag": "main", "protocol": "vless", "settings": { "vnext": [{ "address": "198.51.100.1", "port": 443, "users": [{ "id": "00000000-0000-0000-0000-000000000001" }] }] } },
                { "tag": "block", "protocol": "blackhole" }
              ]
            }
            """);

            var profile = new ProfileItem
            {
                IndexId = "m1",
                ConfigType = ServiceLib.Enums.EConfigType.Custom,
                CoreType = ServiceLib.Enums.ECoreType.Xray,
                Address = cfgPath,
                IsV2FluxManaged = true,
            };
            var testItem = new ServerTestItem { Profile = profile };
            var res = V2FluxManagedSpeedtest.GenerateBatchedXrayConfig([testItem], Path.Combine(dir, "out.json"), directInterfaceOverride: "en0", linuxMarkOverride: 5648966);
            await Assert.That(res.Success).IsTrue();

            var doc = JsonNode.Parse(res.Data!.ToString()!)!.AsObject();
            var obs = doc["outbounds"]!.AsArray().Cast<JsonObject>().ToList();
            var main = obs.First(o => o["tag"]?.ToString() == "p0_main");
            var block = obs.First(o => o["tag"]?.ToString() == "p0_block");

            var sockopt = main["streamSettings"]!["sockopt"]!.AsObject();
            await Assert.That(sockopt["interface"]?.ToString()).IsEqualTo("en0");
            await Assert.That(sockopt["mark"]?.GetValue<int>()).IsEqualTo(5648966);
            await Assert.That(sockopt["domainStrategy"]?.ToString()).IsEqualTo("AsIs");
            await Assert.That(block["streamSettings"]).IsNull();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
