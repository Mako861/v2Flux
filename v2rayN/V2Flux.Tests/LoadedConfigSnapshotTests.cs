using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using ServiceLib.Enums;
using ServiceLib.Handler;
using ServiceLib.Handler.Data;
using ServiceLib.Helper;
using ServiceLib.Common;
using ServiceLib.Services;
using ServiceLib.Manager;
using ServiceLib.Models.Configs;
using ServiceLib.Models.CoreConfigs;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Runtime;
using ServiceLib.V2Flux.Application;
using V2Flux.Core;
using V2Flux.Integration;

namespace V2Flux.Tests;

/// <summary>
/// "Loaded config" buttons must show the configuration actually handed to the
/// running cores (including converted subscription rules and the latest
/// hot-reload), with credentials masked and nothing shown when VPN is off.
/// </summary>
[NotInParallel]
public class LoadedConfigSnapshotTests
{
    private const string SourcePayload = """
    {"remarks":"test","inbounds":[{"protocol":"tun","tag":"tun"}],
     "outbounds":[
       {"tag":"proxy","protocol":"vless","settings":{"address":"server.example","servers":[{"address":"203.0.113.7"}]},"streamSettings":{"network":"ws","wsSettings":{"headers":{"Authorization":["Bearer header-secret"],"Cookie":["session=header-cookie"]}},"tlsSettings":{"certificates":[{"certificate":["public-cert"],"key":["pem-key-secret"]}]}}},
       {"tag":"direct","protocol":"freedom"}
     ],
     "routing":{"domainStrategy":"IPIfNonMatch","rules":[
       {"type":"field","ruleTag":"DNS-DOH","inboundTag":["dnsapp"],"outboundTag":"proxy"},
       {"type":"field","ruleTag":"torrent-port","port":"6881-6999","outboundTag":"direct"},
       {"type":"field","ruleTag":"torrent-process","process":["regexp:(?i)^qbittorrent(?:\\.exe)?$"],"outboundTag":"direct"},
       {"type":"field","ruleTag":"final","network":"tcp,udp","outboundTag":"direct"}
     ]}}
""";

    [Test]
    public async Task LiveRuleCheckRejectsStaleDisabledAndMisplacedRules()
    {
        var check = new MihomoRuleCheck(3, 1, [new("DOMAIN", "new.test", "DIRECT")])
        {
            ExpectedRules =
            [
                new("GEOSITE", "private", "DIRECT"),
                new("DOMAIN", "new.test", "DIRECT", IsUserRule: true),
                new("MATCH", string.Empty, MihomoConfigGenerator.ProxyName)
            ]
        };
        bool Matches(string json)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return check.Matches(doc.RootElement);
        }
        const string first = """{"type":"GeoSite","payload":"private","proxy":"DIRECT"}""";
        const string rule = """{"type":"Domain","payload":"new.test","proxy":"DIRECT","extra":{"disabled":false}}""";
        var last = $"{{\"type\":\"Match\",\"payload\":\"\",\"proxy\":\"{MihomoConfigGenerator.ProxyName}\"}}";
        var current = $"[{first},{rule},{last}]";
        await Assert.That(Matches(current)).IsTrue();
        await Assert.That(Matches(current.Replace("new.test", "old.test"))).IsFalse();
        await Assert.That(Matches(current.Replace("false", "true"))).IsFalse();
        await Assert.That(Matches(current.Replace("new.test\",\"proxy\":\"DIRECT", "new.test\",\"proxy\":\"REJECT"))).IsFalse();
        await Assert.That(Matches($"[{rule},{last}]")).IsFalse();
        await Assert.That(Matches($"[{{}},{rule},{{}}]")).IsFalse();
    }

    [Test]
    public async Task LoadedSnapshotsShowConvertedRulesAndMaskSecrets()
    {
        var oldConfig = ConfigState.Instance.Current;
        var source = Path.Combine(Path.GetTempPath(), $"v2flux-loaded-{Guid.NewGuid():N}.json");
        var store = new PlanStore();
        var host = new V2FluxHostImpl(store);
        try
        {
            await File.WriteAllTextAsync(source, SourcePayload);
            ConfigState.Instance.SetCurrent(new Config { V2FluxItem = new V2FluxItem { TunOnly = false } });
            var config = TestConfig();
            config.V2FluxItem = new V2FluxItem { DirectXrayEgress = false };
            var node = new ProfileItem
            {
                IndexId = "main-loaded",
                PreSocksPort = V2FluxConstants.PreSocksSentinel,
                ConfigType = EConfigType.Custom,
                Address = source
            };
            var pre = host.CreateTunPreCore(node, config)!;
            await Assert.That(store.TryGet(pre.IndexId, out var state)).IsTrue();
            await Assert.That(host.GenerateAdaptedXrayConfig(node, string.Empty).Success).IsTrue();
            var context = new CoreConfigContext { Node = pre, RunCoreType = ECoreType.mihomo, AppConfig = config };
            await Assert.That(host.GenerateMihomoConfig(context, string.Empty).Success).IsTrue();

            // Nothing is loaded before the managed pair is promoted.
            await Assert.That(host.GetLoadedMihomoConfig()).IsNull();
            await Assert.That(host.GetLoadedXrayConfig()).IsNull();

            await host.OnCoreStartedAsync(context);

            var mihomo = host.GetLoadedMihomoConfig();
            await Assert.That(mihomo).IsNotNull();
            await Assert.That(mihomo!.Core).IsEqualTo("Mihomo");
            await Assert.That(mihomo.Content).Contains("DST-PORT,6881-6999,DIRECT");
            await Assert.That(mihomo.Content).Contains("PROCESS-NAME-REGEX,(?-i)(?i)^qbittorrent");
            await Assert.That(mihomo.Content).Contains("incomplete: false");
            await Assert.That(mihomo.Content.TrimEnd().EndsWith("'MATCH,DIRECT'")).IsTrue();
            await Assert.That(mihomo.Content).DoesNotContain(state.Plan.BridgeUser);
            await Assert.That(mihomo.Content).DoesNotContain(state.Plan.BridgePass);
            await Assert.That(mihomo.Content).DoesNotContain(state.Plan.ProtectKeyBase64);
            await Assert.That(mihomo.Content).DoesNotContain(state.ControllerSecret!);
            await Assert.That(mihomo.Content).Contains("'***'");
            await Assert.That(mihomo.Notes!.Any(note => note.Contains("Правила из Xray routing"))).IsTrue();
            await Assert.That(mihomo.Notes!.Any(note => note.Contains("informational skip only"))).IsTrue();
            await Assert.That(mihomo.CapturedAtUtc).IsGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-1));

            var xray = host.GetLoadedXrayConfig();
            await Assert.That(xray).IsNotNull();
            await Assert.That(xray!.Core).IsEqualTo("Xray");
            await Assert.That(JsonNode.Parse(xray.Content)).IsNotNull();
            await Assert.That(xray.Content).Contains("v2fl-bridge");
            await Assert.That(xray.Content).Contains("dialerProxy");
            await Assert.That(xray.Content).DoesNotContain("header-secret");
            await Assert.That(xray.Content).DoesNotContain("header-cookie");
            await Assert.That(xray.Content).DoesNotContain("pem-key-secret");
            await Assert.That(xray.Content).Contains("public-cert");
            await Assert.That(xray.Content).DoesNotContain(state.Plan.BridgeUser);
            await Assert.That(xray.Content).DoesNotContain(state.Plan.BridgePass);
            await Assert.That(xray.Content).DoesNotContain(state.Plan.ProtectKeyBase64);
            await Assert.That(xray.Content).Contains("***");
            await Assert.That(xray.Notes!.Any(note => note.Contains("routing сведён"))).IsTrue();

            await host.OnCoreStoppedAsync();
            await Assert.That(host.GetLoadedMihomoConfig()).IsNull();
            await Assert.That(host.GetLoadedXrayConfig()).IsNull();
            await Assert.That(host.GetRunningMihomoYaml()).IsNull();
        }
        finally
        {
            await host.OnCoreStoppedAsync();
            ConfigState.Instance.SetCurrent(oldConfig);
            File.Delete(source);
        }
    }

    [Test]
    public async Task HotReloadReplacesLoadedMihomoSnapshot()
    {
        var oldConfig = ConfigState.Instance.Current;
        var oldHost = V2FluxHost.Current;
        var source = Path.Combine(Path.GetTempPath(), $"v2flux-reload-snapshot-{Guid.NewGuid():N}.json");
        var store = new PlanStore();
        var host = new V2FluxHostImpl(store);
        HttpListener? listener = null;
        try
        {
            await File.WriteAllTextAsync(source, SourcePayload);
            var controllerPort = FreePort();
            listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{controllerPort}/");
            listener.Start();
            var put = Task.Run(async () =>
            {
                var http = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
                using var reader = new StreamReader(http.Request.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync();
                http.Response.StatusCode = 204;
                http.Response.Close();

                var readback = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
                var yaml = JsonNode.Parse(body)!["payload"]!.GetValue<string>();
                var rules = yaml.ReplaceLineEndings("\n").Split("\nrules:\n")[1].Split('\n')
                    .Where(line => line.StartsWith("  - "))
                    .Select(line =>
                    {
                        var text = line.Trim()[3..^1];
                        if (text.EndsWith(",no-resolve", StringComparison.Ordinal)) text = text[..^11];
                        var first = text.IndexOf(',');
                        var last = text.LastIndexOf(',');
                        if (first == last)
                        {
                            return new { type = text[..first].Replace("-", ""), payload = string.Empty, proxy = text[(first + 1)..] };
                        }
                        return new { type = text[..first].Replace("-", ""), payload = text[(first + 1)..last], proxy = text[(last + 1)..] };
                    });
                var response = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { rules });
                readback.Response.ContentLength64 = response.Length;
                await readback.Response.OutputStream.WriteAsync(response);
                readback.Response.Close();
                await Assert.That(readback.Request.HttpMethod).IsEqualTo("GET");
                await Assert.That(readback.Request.RawUrl).IsEqualTo("/rules");
                return body;
            });
            var v2fl = new V2FluxItem { TunOnly = false, UserRulesText = "DOMAIN,before-reload.test,DIRECT" };
            var config = TestConfig();
            config.V2FluxItem = v2fl;
            ConfigState.Instance.SetCurrent(new Config { V2FluxItem = v2fl, TunModeItem = config.TunModeItem });
            V2FluxHost.Current = host;
            config.Inbound = [new InItem { Protocol = nameof(EInboundProtocol.socks), LocalPort = controllerPort - (int)EInboundProtocol.api2 }];
            var node = new ProfileItem
            {
                IndexId = "main-hot-reload",
                Remarks = "test profile",
                PreSocksPort = V2FluxConstants.PreSocksSentinel,
                ConfigType = EConfigType.Custom,
                Address = source
            };
            var pre = host.CreateTunPreCore(node, config)!;
            await Assert.That(store.TryGet(pre.IndexId, out var state)).IsTrue();
            await Assert.That(host.GenerateAdaptedXrayConfig(node, string.Empty).Success).IsTrue();
            var context = new CoreConfigContext { Node = pre, RunCoreType = ECoreType.mihomo, AppConfig = config };
            await Assert.That(host.GenerateMihomoConfig(context, string.Empty).Success).IsTrue();
            await host.OnCoreStartedAsync(context);

            var before = host.GetLoadedMihomoConfig()!;
            await Assert.That(before.Content).Contains("DOMAIN,before-reload.test,DIRECT");
            await Assert.That(before.Content).DoesNotContain("DOMAIN,after-reload.test,DIRECT");
            await Assert.That(before.Notes![0]).Contains("запущен");
            var xrayBefore = host.GetLoadedXrayConfig();

            var current = ConfigState.Instance.Current;
            current.V2FluxItem!.UserRulesText = "DOMAIN,after-reload.test,DIRECT";
            var reload = await host.TryHotReloadConfigAsync();
            await Assert.That(reload.Success).IsTrue().Because(reload.Msg ?? "no error");
            var sent = JsonNode.Parse(await put.WaitAsync(TimeSpan.FromSeconds(10)))!["payload"]!.GetValue<string>();
            await Assert.That(sent).Contains("DOMAIN,after-reload.test,DIRECT");
            await Assert.That(sent).DoesNotContain("DOMAIN,before-reload.test,DIRECT");

            var after = host.GetLoadedMihomoConfig()!;
            await Assert.That(after.Content).Contains("DOMAIN,after-reload.test,DIRECT");
            await Assert.That(after.Content).DoesNotContain("DOMAIN,before-reload.test,DIRECT");
            await Assert.That(after.Notes![0]).Contains("hot-reload");
            await Assert.That(after.CapturedAtUtc).IsGreaterThanOrEqualTo(before.CapturedAtUtc);
            // Xray was not restarted by a rules hot-reload, so neither its snapshot
            // nor its load timestamp may change when only Mihomo is reloaded.
            var xrayAfter = host.GetLoadedXrayConfig()!;
            await Assert.That(xrayAfter.Content).IsEqualTo(xrayBefore!.Content);
            await Assert.That(xrayAfter.CapturedAtUtc).IsEqualTo(xrayBefore.CapturedAtUtc);
            await Assert.That(after.HotReloaded).IsTrue();
            await Assert.That(xrayAfter.HotReloaded).IsFalse();
            // Metadata for the "loaded now" header: profile, plan hash and real runtime file.
            await Assert.That(after.ProfileName).IsEqualTo("test profile");
            await Assert.That(after.PlanHash).IsNotNull();
            await Assert.That(after.FilePath!).EndsWith("configPre.json");
            await Assert.That(xrayAfter.FilePath!).EndsWith("config.json");
            // Rollback uses the raw in-memory YAML (secrets included); it must track
            // the last applied Mihomo config and clear when the pair stops.
            await Assert.That(host.GetRunningMihomoYaml()).Contains("DOMAIN,after-reload.test,DIRECT");
            await Assert.That(host.GetRunningMihomoYaml()).Contains(state.ControllerSecret!);
            // A failed hot-switch rollback reloads the old pair: metadata must no
            // longer claim the config came from a hot-reload.
            var beforeRollback = host.GetLoadedMihomoConfig()!;
            host.OnHotSwitchRolledBack();
            var afterRollback = host.GetLoadedMihomoConfig()!;
            await Assert.That(afterRollback.HotReloaded).IsFalse();
            await Assert.That(afterRollback.CapturedAtUtc).IsGreaterThanOrEqualTo(beforeRollback.CapturedAtUtc);
            await Assert.That(afterRollback.Notes![0]).DoesNotContain("hot-reload");
        }
        finally
        {
            await host.OnCoreStoppedAsync();
            V2FluxHost.Current = oldHost;
            ConfigState.Instance.SetCurrent(oldConfig);
            try { listener?.Stop(); listener?.Close(); } catch { }
            File.Delete(source);
        }
    }

    [Test]
    public async Task AliasedXrayKeysKeepInboundAndDomainStrategySemantics()
    {
        var oldConfig = ConfigState.Instance.Current;
        var source = Path.Combine(Path.GetTempPath(), $"v2flux-alias-{Guid.NewGuid():N}.json");
        var store = new PlanStore();
        var host = new V2FluxHostImpl(store);
        try
        {
            // Xray's JSON decoder accepts case-insensitive aliases. Inbounds/Tag
            // must be recognised so inboundTag=["tun"] stays fail-safe; Routing/
            // Rules/DomainStrategy must be read so IPIfNonMatch is not lost.
            await File.WriteAllTextAsync(source, """
            {"remarks":"alias","Inbounds":[{"Tag":"tun","protocol":"tun"}],
             "outbounds":[{"tag":"proxy","protocol":"vless","settings":{}},{"tag":"direct","protocol":"freedom"}],
             "Routing":{"DomainStrategy":"IPIfNonMatch","Rules":[
               {"type":"field","ip":["203.0.113.0/24"],"outboundTag":"direct"},
               {"type":"field","inboundTag":["tun"],"outboundTag":"block"},
               {"type":"field","network":"tcp,udp","outboundTag":"direct"}
             ]}}
            """);
            ConfigState.Instance.SetCurrent(new Config { V2FluxItem = new V2FluxItem { TunOnly = false } });
            var node = new ProfileItem
            {
                IndexId = "alias-plan",
                PreSocksPort = V2FluxConstants.PreSocksSentinel,
                ConfigType = EConfigType.Custom,
                Address = source
            };
            _ = host.CreateTunPreCore(node, TestConfig());
            await Assert.That(host.GenerateAdaptedXrayConfig(node, string.Empty).Success).IsTrue();
            await Assert.That(store.TryGet(node.IndexId, out var state)).IsTrue();

            await Assert.That(state.Converted.Report.Incomplete).IsTrue();
            await Assert.That(state.Converted.Lines).Contains("IP-CIDR,203.0.113.0/24,DIRECT,no-resolve");
            await Assert.That(state.Converted.CatchAllPolicy).IsNull();
            await Assert.That(state.Converted.Report.Skipped.Any(reason => reason.Contains("original inbound", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            ConfigState.Instance.SetCurrent(oldConfig);
            File.Delete(source);
        }
    }

    [Test]
    public async Task AliasedDomainStrategyAndRulesEnableIpIfNonMatchSecondPass()
    {
        var oldConfig = ConfigState.Instance.Current;
        var source = Path.Combine(Path.GetTempPath(), $"v2flux-alias-ds-{Guid.NewGuid():N}.json");
        var store = new PlanStore();
        var host = new V2FluxHostImpl(store);
        try
        {
            await File.WriteAllTextAsync(source, """
            {"remarks":"alias-ds","Inbounds":[{"Tag":"tun","protocol":"tun"}],
             "outbounds":[{"tag":"proxy","protocol":"vless","settings":{}},{"tag":"direct","protocol":"freedom"}],
             "Routing":{"DomainStrategy":"IPIfNonMatch","Rules":[
               {"type":"field","ip":["203.0.113.0/24"],"outboundTag":"direct"},
               {"type":"field","domain":["full:must-proxy.test"],"outboundTag":"proxy"}
             ]}}
            """);
            ConfigState.Instance.SetCurrent(new Config { V2FluxItem = new V2FluxItem { TunOnly = false } });
            var node = new ProfileItem
            {
                IndexId = "alias-ds-plan",
                PreSocksPort = V2FluxConstants.PreSocksSentinel,
                ConfigType = EConfigType.Custom,
                Address = source
            };
            _ = host.CreateTunPreCore(node, TestConfig());
            await Assert.That(host.GenerateAdaptedXrayConfig(node, string.Empty).Success).IsTrue();
            await Assert.That(store.TryGet(node.IndexId, out var state)).IsTrue();

            await Assert.That(state.Converted.Report.Incomplete).IsFalse();
            await Assert.That(state.Converted.CatchAllPolicy).IsNull();
            await Assert.That(state.Converted.Lines).Contains("IP-CIDR,203.0.113.0/24,DIRECT,no-resolve");
            await Assert.That(state.Converted.Lines).Contains("IP-CIDR,203.0.113.0/24,DIRECT");
            await Assert.That(state.Converted.Report.Warnings.Any(warning => warning.Contains("second pass", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            ConfigState.Instance.SetCurrent(oldConfig);
            File.Delete(source);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SwitchingProfilesPublishesOnlyIfStillCurrentAfterControllerPut(bool cancelAfterPut)
    {
        var oldConfig = ConfigState.Instance.Current;
        var oldHost = V2FluxHost.Current;
        var directory = Path.Combine(Path.GetTempPath(), $"v2flux-profile-switch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var store = new PlanStore();
        var host = new V2FluxHostImpl(store);
        using var listener = new HttpListener();
        try
        {
            var controllerPort = FreePort();
            listener.Prefixes.Add($"http://127.0.0.1:{controllerPort}/");
            listener.Start();
            var settings = new V2FluxItem { TunOnly = false, RoutingMode = "rule" };
            ConfigState.Instance.SetCurrent(new Config { V2FluxItem = settings });
            V2FluxHost.Current = host;
            var config = TestConfig();
            config.V2FluxItem = settings;
            config.Inbound = [new InItem { Protocol = nameof(EInboundProtocol.socks), LocalPort = controllerPort - (int)EInboundProtocol.api2 }];

            async Task<(CoreConfigContext Context, PlanState State)> PrepareAsync(string id, string server, string domain)
            {
                var source = Path.Combine(directory, id + ".json");
                await File.WriteAllTextAsync(source, $$$"""
                {"outbounds":[{"tag":"proxy","protocol":"socks","settings":{"servers":[{"address":"{{{server}}}","port":1080}]}},{"tag":"direct","protocol":"freedom"}],"routing":{"rules":[{"type":"field","domain":["full:{{{domain}}}"],"outboundTag":"direct"}]}}
                """);
                var node = new ProfileItem { IndexId = id, Remarks = id, PreSocksPort = V2FluxConstants.PreSocksSentinel, ConfigType = EConfigType.Custom, Address = source };
                var pre = host.CreateTunPreCore(node, config)!;
                await Assert.That(host.GenerateAdaptedXrayConfig(node, string.Empty).Success).IsTrue();
                var context = new CoreConfigContext { Node = pre, RunCoreType = ECoreType.mihomo, AppConfig = config };
                await Assert.That(host.GenerateMihomoConfig(context, string.Empty).Success).IsTrue();
                await Assert.That(store.TryGet(pre.IndexId, out var state)).IsTrue();
                return (context, state);
            }

            var first = await PrepareAsync("first-profile", "first-server.test", "first-rule.test");
            await host.OnCoreStartedAsync(first.Context);
            var second = await PrepareAsync("second-profile", "second-server.test", "second-rule.test");
            await Assert.That(host.IsRunningTunCompatible(second.Context)).IsTrue();
            await Assert.That(host.IsCandidateRedundant(second.Context.Node)).IsFalse();
            await Assert.That(second.State.ControllerPort).IsEqualTo(first.State.ControllerPort);
            await Assert.That(second.State.ControllerSecret).IsEqualTo(first.State.ControllerSecret);
            await Assert.That(second.State.TunFingerprint).IsEqualTo(first.State.TunFingerprint);
            await Assert.That(second.State.AdaptedXrayJson!).Contains("second-server.test").And.DoesNotContain("first-server.test");
            await Assert.That(host.GetLoadedMihomoConfig()!.Content).Contains("DOMAIN,first-rule.test,DIRECT");
            await Assert.That(host.GetLoadedXrayConfig()!.ProfileName).IsEqualTo("first-profile");

            var receive = Task.Run(async () =>
            {
                var request = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
                using var reader = new StreamReader(request.Request.InputStream, Encoding.UTF8);
                var payload = JsonNode.Parse(await reader.ReadToEndAsync())!["payload"]!.GetValue<string>();
                var authorization = request.Request.Headers["Authorization"];
                var path = request.Request.Url!.AbsolutePath;
                request.Response.StatusCode = 204;
                request.Response.Close();
                return (payload, authorization, path);
            });

            // The same controller endpoint and candidate YAML used by CoreManager's hot-switch.
            var lifecycle = new CoreLifecycle();
            using var load = await lifecycle.BeginLoadAsync(0);
            var rules = new MihomoConfigSwitch(host.GetRunningMihomoYaml()!, yaml => ClashApiManager.Instance.ReloadConfig(yaml));
            var applied = await rules.ApplyAsync(second.State.GeneratedMihomoYaml!);
            await Assert.That(applied.Success).IsTrue().Because(applied.Msg ?? "controller rejected profile");
            var command = await receive;
            await Assert.That(command.path).IsEqualTo("/configs");
            await Assert.That(command.authorization).IsEqualTo("Bearer " + first.State.ControllerSecret);
            await Assert.That(command.payload).Contains("DOMAIN,second-rule.test,DIRECT").And.DoesNotContain("DOMAIN,first-rule.test,DIRECT");
            await Assert.That(command.payload).Contains($"port: {second.State.Plan.BridgePort}");
            await Assert.That(host.GetLoadedXrayConfig()!.ProfileName).IsEqualTo("first-profile");

            if (cancelAfterPut) lifecycle.CancelPendingLoad();
            try
            {
                load!.Publish(() => host.PublishStartedPlan(second.Context));
            }
            catch (OperationCanceledException) when (cancelAfterPut)
            {
                await Assert.That(host.RunningBridgePort).IsEqualTo(first.State.Plan.BridgePort);
                await Assert.That(host.GetLoadedXrayConfig()!.ProfileName).IsEqualTo("first-profile");
                await host.OnCoreStoppedAsync();
                await Assert.That(host.GetLoadedMihomoConfig()).IsNull();
                return;
            }
            await Assert.That(cancelAfterPut).IsFalse();
            await host.AfterCoreStartedAsync(second.Context);
            await Assert.That(host.RunningBridgePort).IsEqualTo(second.State.Plan.BridgePort);
            await Assert.That(host.GetLoadedXrayConfig()!.ProfileName).IsEqualTo("second-profile");
            await Assert.That(host.GetLoadedMihomoConfig()!.Content).Contains("DOMAIN,second-rule.test,DIRECT").And.DoesNotContain("DOMAIN,first-rule.test,DIRECT");
            await Assert.That(store.TryGetRunning(out var running)).IsTrue();
            await Assert.That(running.ProfileId).IsEqualTo("second-profile");
        }
        finally
        {
            await host.OnCoreStoppedAsync();
            V2FluxHost.Current = oldHost;
            ConfigState.Instance.SetCurrent(oldConfig);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task RedundantReloadIsDetectedOnlyForSemanticallyIdenticalConfig()
    {
        var oldConfig = ConfigState.Instance.Current;
        var source = Path.Combine(Path.GetTempPath(), $"v2flux-redundant-{Guid.NewGuid():N}.json");
        var store = new PlanStore();
        var host = new V2FluxHostImpl(store);
        try
        {
            await File.WriteAllTextAsync(source, """
            {"remarks":"redundant","inbounds":[{"protocol":"tun","tag":"tun"}],
             "outbounds":[{"tag":"proxy","protocol":"vless","settings":{}},{"tag":"direct","protocol":"freedom"}],
             "routing":{"rules":[
               {"type":"field","domain":["full:example.test"],"outboundTag":"proxy"},
               {"type":"field","network":"tcp,udp","outboundTag":"direct"}
             ]}}
            """);
            var config = TestConfig();
            config.V2FluxItem = new V2FluxItem { TunOnly = false, UserRulesText = "DOMAIN,user.test,DIRECT" };
            ConfigState.Instance.SetCurrent(config);

            async Task<ProfileItem> StartPlanAsync(string indexId)
            {
                var node = new ProfileItem
                {
                    IndexId = indexId,
                    PreSocksPort = V2FluxConstants.PreSocksSentinel,
                    ConfigType = EConfigType.Custom,
                    Address = source
                };
                var pre = host.CreateTunPreCore(node, config)!;
                await Assert.That(host.GenerateAdaptedXrayConfig(node, string.Empty).Success).IsTrue();
                var context = new CoreConfigContext { Node = pre, RunCoreType = ECoreType.mihomo, AppConfig = config };
                await Assert.That(host.GenerateMihomoConfig(context, string.Empty).Success).IsTrue();
                return pre;
            }

            var first = await StartPlanAsync("redundant-1");
            await host.OnCoreStartedAsync(new CoreConfigContext { Node = first, RunCoreType = ECoreType.mihomo, AppConfig = config });

            // Same profile, rules, mode, TUN and user rules: must be skipped as redundant.
            var second = await StartPlanAsync("redundant-1");
            await Assert.That(host.IsCandidateRedundant(second)).IsTrue();
            var stale = new ProfileItem { IndexId = "stale-candidate", Port = second.Port };
            await Assert.That(host.IsCandidateRedundant(stale)).IsFalse();
            host.DiscardCandidate(second);
            await Assert.That(host.IsCandidateRedundant(second)).IsFalse();

            // A different profile identity must be applied even if its payload is identical.
            var otherProfile = await StartPlanAsync("redundant-2");
            await Assert.That(host.IsCandidateRedundant(otherProfile)).IsFalse();
            host.DiscardCandidate(otherProfile);

            // A user-rule change is a real configuration change and must not be skipped.
            config.V2FluxItem.UserRulesText = "DOMAIN,changed.test,DIRECT";
            var changed = await StartPlanAsync("redundant-1");
            await Assert.That(host.IsCandidateRedundant(changed)).IsFalse();
        }
        finally
        {
            await host.OnCoreStoppedAsync();
            ConfigState.Instance.SetCurrent(oldConfig);
            File.Delete(source);
        }
    }

    [Test]
    public async Task StartupReturnsExplicitOutcomesAndIgnoresLatePrivilegeReply()
    {
        var oldConfig = ConfigState.Instance.Current;
        var db = SQLiteHelper.Instance;
        db.CreateTable<ProfileItem>();
        var profile = new ProfileItem { IndexId = Guid.NewGuid().ToString("N") };
        await db.InsertAsync(profile);
        try
        {
            var config = TestConfig();
            config.IndexId = profile.IndexId;
            config.TunModeItem = new() { EnableTun = false };
            ConfigState.Instance.SetCurrent(config);
            var service = new ConnectionService(new CoreManager());
            Task<ConnectionResult> Start(Func<Task<TunActivationResult>> prompt)
                => service.ConnectOrSwitchAsync(profile.IndexId, true, prompt, _ => throw new InvalidOperationException());

            var off = await Start(() => throw new InvalidOperationException());
            await Assert.That(off.Outcome).IsEqualTo(ConnectionOutcome.TunDisabled);
            config.TunModeItem.EnableTun = true;
            var denied = await Start(() => Task.FromResult(TunActivationResult.Denied));
            await Assert.That(denied.Outcome).IsEqualTo(ConnectionOutcome.PrivilegesDenied);
            var stale = await Start(() =>
            {
                config.IndexId = "different";
                return Task.FromResult(TunActivationResult.Ready);
            });
            await Assert.That(stale.Outcome).IsEqualTo(ConnectionOutcome.Superseded);
            await Assert.That(stale.Generation).IsNull();
        }
        finally
        {
            ConfigState.Instance.SetCurrent(oldConfig);
            await db.DeleteAsync(profile);
        }
    }

    [Test]
    [Arguments("cancel")]
    [Arguments("change")]
    [Arguments("invalid")]
    public async Task RejectedDownloadPreservesProfilesAndDoesNotLogPayload(string scenario)
    {
        var oldConfig = ConfigState.Instance.Current;
        var db = SQLiteHelper.Instance;
        db.CreateTable<ProfileItem>();
        db.CreateTable<SubItem>();
        db.CreateTable<ProfileExItem>();
        using var provider = new HttpListener();
        var url = $"http://127.0.0.1:{FreePort()}/";
        provider.Prefixes.Add(url);
        provider.Start();
        var sub = new SubItem
        {
            Id = Guid.NewGuid().ToString("N"), Url = url, Remarks = "test",
            PreSocksPort = V2FluxConstants.PreSocksSentinel, CustomCoreType = ECoreType.Xray,
            SubItemType = ESubItemType.Subscription, RequestHeaders = """{"User-Agent":"ignored"}"""
        };
        var original = new ProfileItem { IndexId = Guid.NewGuid().ToString("N"), Subid = sub.Id, IsSub = true };
        await db.InsertAsync(sub);
        await db.InsertAsync(original);
        using var cancellation = new CancellationTokenSource();
        var config = TestConfig();
        config.GuiItem = new GUIItem();
        config.Inbound = [new InItem { Protocol = nameof(EInboundProtocol.socks), LocalPort = FreePort() }];
        await CertPemManager.Instance.Init(config);
        ConfigState.Instance.SetCurrent(config);
        try
        {
            var mutations = 0;
            var messages = new List<string>();
            var handler = new SubscriptionHandler(config, false,
                (_, message) => { messages.Add(message); return Task.CompletedTask; },
                async (commit, token) =>
                {
                    if (++mutations == 2)
                    {
                        if (scenario == "cancel") cancellation.Cancel();
                        if (scenario == "change")
                        {
                            sub.Filter = "changed";
                            await db.ReplaceAsync(sub);
                        }
                    }
                    await commit();
                });
            var update = handler.UpdateProcess([sub.Id], cancellation.Token);
            var request = await provider.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(8));
            var body = scenario == "invalid" ? "sample-body-806" :
                """{"remarks":"sample-body-806","outbounds":[{"protocol":"vless","tag":"proxy"}]}""";
            var data = Encoding.UTF8.GetBytes(body);
            request.Response.ContentLength64 = data.Length;
            await request.Response.OutputStream.WriteAsync(data);
            request.Response.Close();
            await Assert.That(await update.WaitAsync(TimeSpan.FromSeconds(8))).IsFalse();
            await Assert.That(request.Request.UserAgent).IsEqualTo(V2FluxConstants.UserAgentV2Flux);
            await Assert.That(mutations).IsEqualTo(scenario == "invalid" ? 1 : 2);
            await Assert.That(messages.Any(m => m.Contains("sample-body-806"))).IsFalse();
            var remaining = await ConfigDbQuery.ProfileItems(sub.Id);
            await Assert.That(remaining!.Single().IndexId).IsEqualTo(original.IndexId);
        }
        finally
        {
            ConfigState.Instance.SetCurrent(oldConfig);
            await db.DeleteAsync(original);
            await db.DeleteAsync(sub);
        }
    }

    [Test]
    public async Task ManagedSubscriptionKeepsRulesAcrossUpdateSwitchAndRestart()
    {
        var oldHost = V2FluxHost.Current;
        var oldConfig = ConfigState.Instance.Current;
        var db = SQLiteHelper.Instance;
        db.CreateTable<ProfileItem>();
        db.CreateTable<ProfileExItem>();
        db.CreateTable<SubItem>();
        using var provider = new HttpListener();
        var url = $"http://127.0.0.1:{FreePort()}/";
        provider.Prefixes.Add(url);
        provider.Start();
        var sub = new SubItem
        {
            Id = Guid.NewGuid().ToString("N"), Url = url, Remarks = "test",
            PreSocksPort = -1, CustomCoreType = ECoreType.Xray, SubItemType = ESubItemType.Subscription
        };
        await db.InsertAsync(sub);
        var config = TestConfig();
        config.GuiItem = new GUIItem();
        await CertPemManager.Instance.Init(config);
        config.Inbound = [new InItem { Protocol = nameof(EInboundProtocol.socks), LocalPort = FreePort() }];
        config.V2FluxItem = new V2FluxItem { TunOnly = false, UserRulesText = "DOMAIN,custom.test,REJECT" };
        var store = new PlanStore();
        var host = new V2FluxHostImpl(store);
        ConfigState.Instance.SetCurrent(config);
        V2FluxHost.Current = host;
        try
        {
            async Task<List<ProfileItem>> Import(string domain)
            {
                var update = new SubscriptionHandler(config, false, (_, _) => Task.CompletedTask).UpdateProcess(sub.Id);
                var http = await provider.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(8));
                if (domain == "first.test")
                {
                    var duplicate = new SubscriptionHandler(config, false, (_, _) => Task.CompletedTask);
                    await Assert.That(await duplicate.UpdateProcess(sub.Id).WaitAsync(TimeSpan.FromSeconds(3))).IsFalse();
                }
                var json = $$$"""
                [{"remarks":"one","outbounds":[{"protocol":"vless","tag":"proxy"}],
                  "routing":{"rules":[{"type":"field","domain":["full:{{{domain}}}"],"outboundTag":"proxy"}]}},
                 {"remarks":"two","outbounds":[{"protocol":"vless","tag":"proxy"}]}]
                """;
                var bytes = Encoding.UTF8.GetBytes(json);
                http.Response.ContentLength64 = bytes.Length;
                await http.Response.OutputStream.WriteAsync(bytes);
                http.Response.Close();
                await Assert.That(http.Request.UserAgent).IsEqualTo(V2FluxConstants.UserAgentV2Flux);
                await Assert.That(await update.WaitAsync(TimeSpan.FromSeconds(8))).IsTrue();
                return (await ConfigDbQuery.ProfileItems(sub.Id))!;
            }

            async Task<string> Start(ProfileItem profile)
            {
                var pre = host.CreateTunPreCore(profile, config)!;
                var context = new CoreConfigContext { Node = pre, RunCoreType = ECoreType.mihomo, AppConfig = config };
                var xray = host.GenerateAdaptedXrayConfig(profile, "");
                await Assert.That(xray.Success).IsTrue();
                await Assert.That(host.GenerateMihomoConfig(context, "").Success).IsTrue();
                await Assert.That(store.TryGet(pre.IndexId, out var state)).IsTrue();
                await Assert.That(store.Prepared(pre) == state).IsTrue();
                await Assert.That(state.RuleCheck!.Rules.Single().Value).IsEqualTo("custom.test");
                await host.OnCoreStartedAsync(context);
                var proxy = await DownloadService.CheckProxy(true);
                await Assert.That(proxy!.Address!.Port).IsEqualTo(state.Plan.BridgePort);
                await Assert.That(proxy.Credentials!.GetCredential(proxy.Address, "SOCKS5")!.UserName == state.Plan.BridgeUser).IsTrue();
                await Assert.That(await DownloadService.CheckProxy(false)).IsNull();
                var yaml = host.GetRunningMihomoYaml()!;
                await Assert.That(yaml).Contains("DOMAIN,custom.test,REJECT");
                return yaml;
            }

            var initial = await Import("first.test");
            await Assert.That(await Start(initial.Single(p => p.Remarks == "one"))).Contains("DOMAIN,first.test,→ Xray");
            var updated = await Import("updated.test");
            var one = updated.Single(p => p.Remarks == "one");
            await Assert.That(await Start(one)).Contains("DOMAIN,updated.test,→ Xray");
            await Assert.That(await Start(updated.Single(p => p.Remarks == "two"))).DoesNotContain("DOMAIN,updated.test");
            await host.OnCoreStoppedAsync();
            await Assert.That(host.CreateRunningProxy()).IsNull();
            config.V2FluxItem = System.Text.Json.JsonSerializer.Deserialize<V2FluxItem>(
                System.Text.Json.JsonSerializer.Serialize(config.V2FluxItem))!;
            store = new PlanStore();
            V2FluxHost.Current = host = new V2FluxHostImpl(store);
            await Assert.That(await Start(one)).Contains("DOMAIN,updated.test,→ Xray");
        }
        finally
        {
            await host.OnCoreStoppedAsync();
            V2FluxHost.Current = oldHost;
            ConfigState.Instance.SetCurrent(oldConfig);
            foreach (var item in await ConfigDbQuery.ProfileItems(sub.Id) ?? [])
            {
                await db.DeleteAsync(item);
                await db.DeleteAsync(new ProfileExItem { IndexId = item.IndexId });
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(item.Address), "D", out var id)
                    && item.Address == $"{id:D}.json") File.Delete(Utils.GetConfigPath(item.Address));
            }
            await db.DeleteAsync(sub);
        }
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static Config TestConfig() => new()
    {
        TunModeItem = new TunModeItem
        {
            Stack = "mixed",
            StrictRoute = true,
            Mtu = 9000,
            DnsMode = "fake-ip",
            RouteExcludeAddress = []
        }
    };
}
