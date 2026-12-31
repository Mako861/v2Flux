#nullable enable
using System.Text.Json.Nodes;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Manager;
using ServiceLib.Models.Dto;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux.Security;

namespace ServiceLib.V2Flux;

/// <summary>
/// Generates batched Xray speedtest/ping configurations for v2Flux managed profiles
/// (stored as EConfigType.Custom JSON files) and extracts server endpoints for TCPing.
/// </summary>
public static class V2FluxManagedSpeedtest
{
    private static readonly HashSet<string> NonProxyProtocols = new(StringComparer.OrdinalIgnoreCase)
    {
        "freedom", "blackhole", "dns", "loopback"
    };

    public static bool TryExtractEndpoint(ProfileItem? profile, out string address, out int port)
    {
        address = string.Empty;
        port = 0;

        var doc = LoadProfileJson(profile);
        if (doc?["outbounds"] is not JsonArray outbounds)
        {
            return false;
        }

        foreach (var node in outbounds)
        {
            if (node is not JsonObject ob)
            {
                continue;
            }
            var protocol = TryReadString(ob["protocol"]) ?? string.Empty;
            if (NonProxyProtocols.Contains(protocol))
            {
                continue;
            }

            if (ob["settings"] is not JsonObject settings)
            {
                continue;
            }

            // Flat settings (Xray 26.12+)
            if (TryReadString(settings["address"]) is { } flatAddrRaw)
            {
                var addr = flatAddrRaw.Trim();
                var p = TryReadInt(settings["port"]);
                if (!string.IsNullOrEmpty(addr) && p > 0)
                {
                    address = addr;
                    port = p;
                    return true;
                }
            }

            // VLESS / VMess
            if (settings["vnext"] is JsonArray vnext && vnext.Count > 0 && vnext[0] is JsonObject v0)
            {
                var addr = TryReadString(v0["address"])?.Trim();
                var p = TryReadInt(v0["port"]);
                if (!string.IsNullOrEmpty(addr) && p > 0)
                {
                    address = addr;
                    port = p;
                    return true;
                }
            }

            // Trojan / Shadowsocks / SOCKS / HTTP
            if (settings["servers"] is JsonArray servers && servers.Count > 0 && servers[0] is JsonObject s0)
            {
                var addr = TryReadString(s0["address"])?.Trim();
                var p = TryReadInt(s0["port"]);
                if (!string.IsNullOrEmpty(addr) && p > 0)
                {
                    address = addr;
                    port = p;
                    return true;
                }
            }

            // Direct address/port (e.g. WireGuard peers[0].endpoint)
            if (settings["peers"] is JsonArray peers && peers.Count > 0 && peers[0] is JsonObject p0)
            {
                var ep = TryReadString(p0["endpoint"])?.Trim();
                if (!string.IsNullOrEmpty(ep))
                {
                    var lastColon = ep.LastIndexOf(':');
                    if (lastColon > 0 && int.TryParse(ep[(lastColon + 1)..], out var epPort) && epPort > 0)
                    {
                        address = ep[..lastColon].Trim('[', ']');
                        port = epPort;
                        return !string.IsNullOrEmpty(address);
                    }
                }
            }
        }

        return false;
    }

    public static Task AppendManagedItemsAsync(
        ESpeedActionType actionType,
        List<ProfileItem> selecteds,
        List<ServerTestItem> lstSelected)
        => AppendManagedItemsAsync(actionType, selecteds, lstSelected,
            ServiceLib.Handler.Data.ConfigDbQuery.GetProfileItemsByIndexIdsAsMap);

    internal static async Task AppendManagedItemsAsync(
        ESpeedActionType actionType,
        List<ProfileItem> selecteds,
        List<ServerTestItem> lstSelected,
        Func<IEnumerable<string>, Task<Dictionary<string, ProfileItem>>> loadProfiles)
    {
        var existingIds = lstSelected.Select(x => x.IndexId).ToHashSet(StringComparer.Ordinal);
        var ids = selecteds
            .Where(it => !it.IndexId.IsNullOrEmpty() && !existingIds.Contains(it.IndexId))
            .Select(it => it.IndexId)
            .Distinct()
            .ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var profileMap = await loadProfiles(ids);
        for (var i = 0; i < selecteds.Count; i++)
        {
            var it = selecteds[i];
            if (it.IndexId.IsNullOrEmpty() || existingIds.Contains(it.IndexId))
            {
                continue;
            }
            if (!profileMap.TryGetValue(it.IndexId, out var profile) || !ManagedProfilePolicy.IsManagedProfile(profile))
            {
                continue;
            }

            var address = profile.Address;
            var port = profile.Port;
            if (actionType == ESpeedActionType.Tcping)
            {
                if (!TryExtractEndpoint(profile, out var extractedAddr, out var extractedPort))
                {
                    continue;
                }
                address = extractedAddr;
                port = extractedPort;
            }

            lstSelected.Add(new ServerTestItem
            {
                IndexId = profile.IndexId,
                Address = address,
                Port = port,
                ConfigType = profile.ConfigType,
                QueueNum = i,
                Profile = profile,
                CoreType = ECoreType.Xray,
            });
            existingIds.Add(profile.IndexId);
        }
    }

    public static IEnumerable<List<ServerTestItem>> PartitionByManaged(List<ServerTestItem> items)
    {
        var managed = items.Where(x => ManagedProfilePolicy.IsManagedProfile(x.Profile)).ToList();
        var ordinary = items.Where(x => !ManagedProfilePolicy.IsManagedProfile(x.Profile)).ToList();
        if (managed.Count > 0) yield return managed;
        if (ordinary.Count > 0) yield return ordinary;
    }

    public static bool TryPrepareBatch(List<ServerTestItem> selecteds, string? configPath, out RetResult result)
    {
        if (selecteds.Count > 0 && selecteds.All(x => ManagedProfilePolicy.IsManagedProfile(x.Profile)))
        {
            result = GenerateBatchedXrayConfig(selecteds, configPath);
            return true;
        }
        result = new RetResult(false);
        return false;
    }

    public static bool TryPrepareSingle(ProfileItem node, ServerTestItem testItem, string? configPath)
        => TryPrepareSingle(node, testItem, configPath, out _);

    public static bool TryPrepareSingle(ProfileItem node, ServerTestItem testItem, string? configPath, out string? configJson)
    {
        configJson = null;
        if (!ManagedProfilePolicy.IsManagedProfile(node))
        {
            return false;
        }
        testItem.Profile = node;
        var res = GenerateBatchedXrayConfig([testItem], configPath);
        if (res.Success == true)
        {
            configJson = res.Data?.ToString();
            return true;
        }
        return false;
    }

    public static RetResult GenerateBatchedXrayConfig(
        List<ServerTestItem> managedItems,
        string? outputPath,
        string? directInterfaceOverride = null,
        int? linuxMarkOverride = null)
    {
        var ret = new RetResult(false);
        if (managedItems.Count == 0)
        {
            ret.Msg = "No managed profiles selected.";
            return ret;
        }

        var directInterface = ResolveDirectInterface(directInterfaceOverride);
        var linuxMark = ResolveLinuxMark(linuxMarkOverride, directInterface);

        var (lstIpEndPoints, lstTcpConns) = Utils.GetActiveNetworkInfo();
        var usedPorts = new HashSet<int>();
        if (lstIpEndPoints is not null)
        {
            foreach (var ep in lstIpEndPoints) usedPorts.Add(ep.Port);
        }
        if (lstTcpConns is not null)
        {
            foreach (var conn in lstTcpConns) usedPorts.Add(conn.LocalEndPoint.Port);
        }

        var nextPort = TryGetBaseSpeedtestPort();

        var inbounds = new JsonArray();
        var outbounds = new JsonArray();
        var rules = new JsonArray();
        var validCount = 0;

        for (var i = 0; i < managedItems.Count; i++)
        {
            var item = managedItems[i];
            item.AllowTest = false;

            var doc = LoadProfileJson(item.Profile);
            if (doc?["outbounds"] is not JsonArray rawOutbounds || rawOutbounds.Count == 0)
            {
                continue;
            }

            var prefix = $"p{i}_";
            var localTags = new HashSet<string>(StringComparer.Ordinal);
            string? primaryTag = null;

            foreach (var node in rawOutbounds)
            {
                if (node is not JsonObject ob)
                {
                    continue;
                }
                var tag = TryReadString(ob["tag"]);
                if (!string.IsNullOrEmpty(tag))
                {
                    localTags.Add(tag);
                }

                var protocol = TryReadString(ob["protocol"]) ?? string.Empty;
                if (primaryTag is null && !NonProxyProtocols.Contains(protocol))
                {
                    primaryTag = !string.IsNullOrEmpty(tag) ? tag : $"ob_{i}";
                }
            }

            if (primaryTag is null)
            {
                continue;
            }

            var port = AllocateFreePort(ref nextPort, usedPorts);
            if (port <= 0)
            {
                continue;
            }

            var assignedPrimary = false;
            var obIndex = 0;
            foreach (var node in rawOutbounds)
            {
                if (node is not JsonObject ob)
                {
                    continue;
                }
                var clone = (JsonObject)ob.DeepClone();
                var protocol = TryReadString(clone["protocol"]) ?? string.Empty;
                var origTag = TryReadString(clone["tag"]);
                if (string.IsNullOrEmpty(origTag))
                {
                    origTag = !assignedPrimary && !NonProxyProtocols.Contains(protocol)
                        ? primaryTag
                        : $"auto_{obIndex}";
                }
                if (!NonProxyProtocols.Contains(protocol))
                {
                    assignedPrimary = true;
                }
                clone["tag"] = prefix + origTag;

                if (clone["proxySettings"] is JsonObject proxySettings
                    && TryReadString(proxySettings["tag"]) is { Length: > 0 } psTag
                    && localTags.Contains(psTag))
                {
                    proxySettings["tag"] = prefix + psTag;
                }

                var hasChainedDialer = false;
                if (clone["streamSettings"] is JsonObject streamSettings
                    && streamSettings["sockopt"] is JsonObject sockopt
                    && TryReadString(sockopt["dialerProxy"]) is { Length: > 0 } dpTag
                    && localTags.Contains(dpTag))
                {
                    sockopt["dialerProxy"] = prefix + dpTag;
                    hasChainedDialer = true;
                }

                if (directInterface is not null && !hasChainedDialer && !NonProxyProtocols.Contains(protocol))
                {
                    ApplyDirectEgressSockopt(clone, directInterface, linuxMark);
                }

                FlattenLegacyOutbound(clone);
                outbounds.Add(clone);
                obIndex++;
            }

            var inboundTag = $"in_{i}";
            inbounds.Add(new JsonObject
            {
                ["tag"] = inboundTag,
                ["listen"] = Global.Loopback,
                ["port"] = port,
                ["protocol"] = nameof(EInboundProtocol.mixed),
                ["settings"] = new JsonObject
                {
                    ["auth"] = "noauth",
                    ["udp"] = true
                }
            });

            rules.Add(new JsonObject
            {
                ["type"] = "field",
                ["inboundTag"] = new JsonArray(inboundTag),
                ["outboundTag"] = prefix + primaryTag
            });

            item.Port = port;
            item.AllowTest = true;
            validCount++;
        }

        if (validCount == 0)
        {
            ret.Msg = "No valid managed Xray profiles found for speedtest.";
            return ret;
        }

        // Ensure a fallback freedom outbound exists.
        outbounds.Add(new JsonObject
        {
            ["tag"] = "direct_fallback",
            ["protocol"] = "freedom"
        });

        var root = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning" },
            ["inbounds"] = inbounds,
            ["outbounds"] = outbounds,
            ["routing"] = new JsonObject
            {
                ["domainStrategy"] = Global.AsIs,
                ["rules"] = rules
            }
        };

        var json = root.ToJsonString();
        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            FileAclHelper.WriteAllBytesOwnerOnly(outputPath, Encoding.UTF8.GetBytes(json));
        }

        ret.Success = true;
        ret.Data = json;
        ret.Msg = $"Generated managed speedtest config for {validCount} profile(s).";
        return ret;
    }

    private static JsonObject? LoadProfileJson(ProfileItem? profile)
    {
        if (profile is null || string.IsNullOrWhiteSpace(profile.Address))
        {
            return null;
        }

        var path = Path.IsPathRooted(profile.Address)
            ? profile.Address
            : Utils.GetConfigPath(profile.Address);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var text = ServiceLib.V2Flux.Security.V2FluxSecretFiles.ReadAllText(path);
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux speed test profile read failed: {ex.GetType().Name}");
            return null;
        }
    }

    private static int TryGetBaseSpeedtestPort()
    {
        try
        {
            var port = AppManager.Instance.GetLocalPort(EInboundProtocol.speedtest);
            return port > 0 ? port : 10820;
        }
        catch
        {
            return 10820;
        }
    }

    private static string? TryReadString(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static int AllocateFreePort(ref int nextPort, HashSet<int> usedPorts)
    {
        for (var p = nextPort; p < Global.MaxPort; p++)
        {
            if (usedPorts.Contains(p) || !PortUtils.CanBindLoopbackPort(p))
            {
                continue;
            }
            usedPorts.Add(p);
            nextPort = p + 1;
            return p;
        }
        return -1;
    }

    private static void FlattenLegacyOutbound(JsonObject outbound)
    {
        var protocol = TryReadString(outbound["protocol"])?.ToLowerInvariant();
        if (outbound["settings"] is not JsonObject settings)
        {
            return;
        }

        string? arrayKey = null;
        JsonObject? entry = null;
        if (protocol is "vless" or "vmess"
            && settings["vnext"] is JsonArray vnext
            && vnext.Count > 0
            && vnext[0] is JsonObject v0)
        {
            arrayKey = "vnext";
            entry = v0;
        }
        else if (protocol is "trojan" or "shadowsocks" or "socks" or "http"
            && settings["servers"] is JsonArray servers
            && servers.Count > 0
            && servers[0] is JsonObject s0)
        {
            arrayKey = "servers";
            entry = s0;
        }

        if (arrayKey is null || entry is null)
        {
            return;
        }

        var flat = new JsonObject();
        foreach (var (k, v) in settings)
        {
            if (!k.Equals(arrayKey, StringComparison.OrdinalIgnoreCase))
            {
                flat[k] = v?.DeepClone();
            }
        }
        foreach (var (k, v) in entry)
        {
            if (!k.Equals("users", StringComparison.OrdinalIgnoreCase))
            {
                flat[k] = v?.DeepClone();
            }
        }
        if (entry["users"] is JsonArray users && users.Count > 0 && users[0] is JsonObject u0)
        {
            foreach (var (k, v) in u0)
            {
                flat[k] = v?.DeepClone();
            }
        }
        outbound["settings"] = flat;
    }

    private static int TryReadInt(JsonNode? node)
    {
        if (node is null)
        {
            return 0;
        }
        if (node is JsonValue val)
        {
            if (val.TryGetValue<int>(out var intVal))
            {
                return intVal;
            }
            if (val.TryGetValue<string>(out var strVal) && int.TryParse(strVal, out var parsed))
            {
                return parsed;
            }
        }
        return 0;
    }

    private static string? ResolveDirectInterface(string? directInterfaceOverride)
    {
        if (directInterfaceOverride is not null)
        {
            return string.IsNullOrWhiteSpace(directInterfaceOverride) ? null : directInterfaceOverride.Trim();
        }
        var config = ConfigTextHandler.Config;
        if (config?.TunModeItem?.EnableTun != true || !(config.V2FluxItem?.DirectXrayEgress ?? true))
        {
            return null;
        }
        var running = V2FluxHost.Plan.RunningDirectInterface;
        return string.IsNullOrWhiteSpace(running) ? null : running.Trim();
    }

    private static int? ResolveLinuxMark(int? linuxMarkOverride, string? directInterface)
    {
        if (directInterface is null)
        {
            return null;
        }
        if (linuxMarkOverride is > 0)
        {
            return linuxMarkOverride;
        }
        return V2FluxHost.Plan.LinuxEgressSocketMark is > 0 and var mark ? mark : null;
    }

    private static void ApplyDirectEgressSockopt(JsonObject outbound, string directInterface, int? linuxMark)
    {
        var stream = outbound["streamSettings"] as JsonObject ?? new JsonObject();
        outbound["streamSettings"] = stream;
        var sockopt = stream["sockopt"] as JsonObject ?? new JsonObject();
        stream["sockopt"] = sockopt;
        if (TryReadString(sockopt["dialerProxy"]) is { } dp && string.IsNullOrWhiteSpace(dp))
        {
            sockopt.Remove("dialerProxy");
        }
        sockopt["interface"] = directInterface;
        sockopt["domainStrategy"] = "AsIs";
        if (linuxMark is > 0)
        {
            sockopt["mark"] = linuxMark.Value;
        }
    }
}
