using System.Text.Json;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Models.Configs;
using ServiceLib.Models.CoreConfigs;
using ServiceLib.Models.Dto;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux;
using V2Flux.Core;
using V2Flux.Guard;
using V2Flux.Integration;

namespace V2Flux.Tests;

[NotInParallel]
public class ManagedControllerStateTests
{
    [Test]
    public async Task ArchiveKeepsOnlyLatestPendingSnapshotOfEachKind()
    {
        List<string> writes = [];
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFirst = new ManualResetEventSlim();
        ConfigArchiveService.ArchiveQueue queue = null!;
        queue = new((kind, text, hash) =>
        {
            writes.Add(text);
            if (text != "first") return;
            firstEntered.SetResult();
            if (!releaseFirst.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            queue.Submit("configPre", "yaml", "");
            for (int i = 0; i < 100; i++) queue.Submit("config", i.ToString(), "");
            throw new IOException("simulated failure");
        });
        queue.Submit("config", "first", "");
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        releaseFirst.Set();
        await queue.WaitForIdleAsync();
        queue.Submit("config", "last", "");
        await queue.WaitForIdleAsync();
        await Assert.That(string.Join(",", writes)).IsEqualTo("first,yaml,99,last");
    }

    [Test]
    public async Task BlockedArchiveDoesNotBlockReadersOrPublishDiscardedPlans()
    {
        var config = BuildConfig("");
        var (store, running, _, _) = SetupRunningA(config);
        var candidate = new PlanState { Plan = running.Plan, IsAdapted = true, ControllerSecret = running.ControllerSecret };
        store.Set("new", "pre", candidate);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var plans = new ManagedPlanService(store, (_, _, _) =>
        {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        });
        var context = new CoreConfigContext
        {
            Node = new ProfileItem { IndexId = "pre", Port = candidate.Plan.BridgePort },
            AppConfig = config, RunCoreType = ECoreType.mihomo
        };
        var task = Task.Run(() => plans.GenerateMihomoConfig(context, ""));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var snapshot = await Task.Run(store.RunningSnapshot).WaitAsync(TimeSpan.FromSeconds(2));
            Console.WriteLine($"Reader during blocked archive: {watch.Elapsed.TotalMilliseconds:F3} ms");
            await Assert.That(snapshot!.GeneratedMihomoYaml).IsEqualTo(running.GeneratedMihomoYaml);
            store.DiscardCandidate("pre", context.Node.Port);
        }
        finally
        {
            release.Set();
        }
        await Assert.That((await task).Success).IsFalse();
        await Assert.That(store.Prepared(context.Node)).IsNull();
    }

    private static Config BuildConfig(string userRulesText)
        => new()
        {
            TunModeItem = new TunModeItem { EnableTun = true },
            V2FluxItem = new V2FluxItem
            {
                RoutingMode = "rule",
                UserRulesText = userRulesText,
                GlobalRulesText = string.Empty,
                GlobalIncludeSubscriptionReject = true,
                DirectXrayEgress = false
            }
        };

    private static (PlanStore Store, PlanState State, MihomoRuleCheck CheckA, ManagedPlanService Plans) SetupRunningA(Config configA)
    {
        var store = new PlanStore();
        var plan = new BridgePlan(
            BridgePort: 10890,
            BridgeUser: "u",
            BridgePass: "p",
            ProtectPort: 10891,
            ProtectKeyBase64: Convert.ToBase64String(new byte[16]),
            MainTag: "proxy",
            MainProtocol: "vless",
            SourceHash: "hash-abcd1234",
            DirectInterface: "eth0");
        var tun = ManagedConfigInputs.BuildTunSettings(configA.TunModeItem, configA.V2FluxItem);
        var xrayPath = ManagedConfigInputs.ResolveXrayProcessPath();
        var userRulesA = UserRuleTextParser.Parse(configA.V2FluxItem.UserRulesText, MihomoConfigGenerator.ProxyName);
        var converted = new ConvertedRules(["DOMAIN,sub.example,→ Xray"], new ConversionReport());
        var inputA = new MihomoGenerationInput(plan, converted, userRulesA, MihomoMode.Rule, tun, ["198.51.100.1"], 19090, xrayPath, "secret-a");
        var yamlA = MihomoConfigGenerator.Generate(inputA, out _, out var expectedA);
        var checkA = MihomoRuleCheck.Create(inputA, expectedA);
        var state = new PlanState
        {
            Plan = plan,
            Converted = converted,
            ControllerPort = 19090,
            ControllerSecret = "secret-a",
            TunFingerprint = ManagedConfigInputs.TunFingerprint(tun),
            Mode = MihomoMode.Rule.ToString(),
            GeneratedMihomoYaml = yamlA,
            RuleCheck = checkA,
            ServerDomainsOrIps = ["198.51.100.1"],
            IsAdapted = true,
            ProfileId = "p-a",
            ProfileName = "Profile A",
            ConfigSemanticHash = "hash-a",
            LoadedAtUtc = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero)
        };
        store.Set("m-a", "p-a", state);
        store.MarkPrepared(state);
        store.TryPromote("p-a", 10890, out _);
        state.LoadedAtUtc = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        return (store, state, checkA, new ManagedPlanService(store));
    }

    private static JsonDocument BuildRulesJson(MihomoRuleCheck check)
    {
        var items = check.ExpectedRules.Select(r => new
        {
            type = r.Type.Replace("-", ""),
            payload = r.Payload,
            proxy = r.Policy
        });
        return JsonDocument.Parse(JsonSerializer.Serialize(new { rules = items }));
    }

    [Test]
    public async Task PutSucceedsFirstReadFailsSecondReadConfirmsBWithoutRepeatingPut()
    {
        var oldConfig = ConfigState.Instance.Current;
        try
        {
            var configA = BuildConfig("DOMAIN,a.example,DIRECT");
            var (store, state, _, plans) = SetupRunningA(configA);

            var configB = BuildConfig("DOMAIN,b.example,DIRECT");
            ConfigState.Instance.SetCurrent(configB);

            var putCalls = 0;
            var getCalls = 0;
            MihomoRuleCheck? expectedB = null;
            var controller = new ManagedControllerService(
                store,
                reloadConfig: (_, _, yaml) =>
                {
                    putCalls++;
                    var tun = ManagedConfigInputs.BuildTunSettings(configB.TunModeItem, configB.V2FluxItem);
                    var inputB = new MihomoGenerationInput(
                        state.Plan,
                        state.Converted,
                        UserRuleTextParser.Parse(configB.V2FluxItem.UserRulesText, MihomoConfigGenerator.ProxyName),
                        MihomoMode.Rule,
                        tun,
                        state.ServerDomainsOrIps,
                        state.ControllerPort,
                        ManagedConfigInputs.ResolveXrayProcessPath(),
                        state.ControllerSecret,
                        Guard: GuardRegistry.Default.GetSnapshot());
                    MihomoConfigGenerator.Generate(inputB, out _, out var expB);
                    expectedB = MihomoRuleCheck.Create(inputB, expB);
                    return Task.FromResult(new RetResult(true, "ok", null));
                },
                fetchRules: (_, _, _) =>
                {
                    getCalls++;
                    if (getCalls == 1)
                    {
                        throw new TimeoutException("read timeout");
                    }
                    return Task.FromResult(BuildRulesJson(expectedB!));
                },
                verifyRetryDelay: TimeSpan.Zero);

            var res = await controller.ApplyHotReloadAsync();

            await Assert.That(res.Success).IsTrue();
            await Assert.That(putCalls).IsEqualTo(1);
            await Assert.That(getCalls).IsEqualTo(2);
            await Assert.That(state.RulesConfirmationPending).IsFalse();
            await Assert.That(state.MihomoHotReloaded).IsTrue();
            await Assert.That(state.MihomoReloadedAtUtc).IsNotNull();
            await Assert.That(plans.GetRunningMihomoYaml()).Contains("b.example");
        }
        finally
        {
            ConfigState.Instance.SetCurrent(oldConfig);
        }
    }

    [Test]
    public async Task PutSucceedsAllReadsFailMarksUnconfirmedHidesRollbackAndReconcilesLater()
    {
        var oldConfig = ConfigState.Instance.Current;
        try
        {
            var configA = BuildConfig("DOMAIN,a.example,DIRECT");
            var (store, state, _, plans) = SetupRunningA(configA);
            var confirmedTimestamp = state.LoadedAtUtc;

            var configB = BuildConfig("DOMAIN,b.example,DIRECT");
            ConfigState.Instance.SetCurrent(configB);

            var putCalls = 0;
            var failReads = true;
            var controller = new ManagedControllerService(
                store,
                reloadConfig: (_, _, _) =>
                {
                    putCalls++;
                    return Task.FromResult(new RetResult(true, "ok", null));
                },
                fetchRules: (_, _, _) =>
                {
                    if (failReads)
                    {
                        throw new HttpRequestException("controller unreachable");
                    }
                    return Task.FromResult(BuildRulesJson(state.PendingRuleCheck!));
                },
                verifyRetryDelay: TimeSpan.Zero);

            var res = await controller.ApplyHotReloadAsync();

            await Assert.That(res.Success).IsFalse();
            await Assert.That(res.Msg).IsEqualTo(V2FluxText.HotReloadRulesNotConfirmed);
            await Assert.That(putCalls).IsEqualTo(1);
            await Assert.That(state.RulesConfirmationPending).IsTrue();
            await Assert.That(state.ConfigSemanticHash).IsNull();
            await Assert.That(state.GeneratedMihomoYaml).Contains("a.example");
            await Assert.That(state.LoadedAtUtc).IsEqualTo(confirmedTimestamp);
            await Assert.That(state.MihomoReloadedAtUtc).IsNull();
            await Assert.That(plans.GetRunningMihomoYaml()).IsNull();
            await Assert.That(controller.IsRunningTunCompatible(new CoreConfigContext { Node = new ProfileItem(), RunCoreType = ECoreType.mihomo, AppConfig = configB })).IsFalse();

            var view = new ConfigViewService(store).GetLoadedMihomoConfig()!;
            await Assert.That(view.Source).Contains("не подтверждены");
            await Assert.That(view.Notes?.Any(n => n.Contains("не подтверждены")) == true).IsTrue();
            await Assert.That(view.CapturedAtUtc).IsEqualTo(confirmedTimestamp);

            // Later read-only reconciliation confirms B without repeating PUT.
            failReads = false;
            var reconciled = await controller.VerifyRulesAsync(null, CancellationToken.None);
            await Assert.That(reconciled).IsTrue();
            await Assert.That(putCalls).IsEqualTo(1);
            await Assert.That(state.RulesConfirmationPending).IsFalse();
            await Assert.That(state.MihomoHotReloaded).IsTrue();
            await Assert.That(plans.GetRunningMihomoYaml()).Contains("b.example");
        }
        finally
        {
            ConfigState.Instance.SetCurrent(oldConfig);
        }
    }

    [Test]
    public async Task ReconcileWhenControllerStillHasAClearsPendingAndKeepsA()
    {
        var oldConfig = ConfigState.Instance.Current;
        try
        {
            var configA = BuildConfig("DOMAIN,a.example,DIRECT");
            var (store, state, checkA, plans) = SetupRunningA(configA);

            var configB = BuildConfig("DOMAIN,b.example,DIRECT");
            ConfigState.Instance.SetCurrent(configB);

            var failReads = true;
            var controller = new ManagedControllerService(
                store,
                reloadConfig: (_, _, _) => Task.FromResult(new RetResult(true, "ok", null)),
                fetchRules: (_, _, _) => failReads
                    ? throw new TimeoutException("timeout")
                    : Task.FromResult(BuildRulesJson(checkA)),
                verifyRetryDelay: TimeSpan.Zero);

            await Assert.That((await controller.ApplyHotReloadAsync()).Success).IsFalse();
            await Assert.That(state.RulesConfirmationPending).IsTrue();

            failReads = false;
            var reconciled = await controller.VerifyRulesAsync(null, CancellationToken.None);
            await Assert.That(reconciled).IsTrue();
            await Assert.That(state.RulesConfirmationPending).IsFalse();
            await Assert.That(state.GeneratedMihomoYaml).Contains("a.example");
            await Assert.That(plans.GetRunningMihomoYaml()).Contains("a.example");
        }
        finally
        {
            ConfigState.Instance.SetCurrent(oldConfig);
        }
    }
}
