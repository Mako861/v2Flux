using System.Text.Json.Nodes;
using ServiceLib.V2Flux;
using V2Flux.Integration;

namespace V2Flux.Tests;

public class WaveC1AuditTests
{
    [Test]
    public async Task XrayOutboundJsonHelperFlattensVnextAndServersWithCallbacks()
    {
        var converted = new List<string>();
        var warnings = new List<string>();

        var vless = JsonNode.Parse("""
        {
          "protocol": "vless",
          "settings": {
            "vnext": [
              {
                "address": "example.invalid",
                "port": 443,
                "users": [
                  { "id": "u1", "encryption": "none" },
                  { "id": "u2", "encryption": "none" }
                ]
              },
              { "address": "backup.invalid", "port": 443 }
            ]
          }
        }
        """)!.AsObject();

        var changed = XrayOutboundJsonHelper.FlattenLegacyOutbound(vless, converted.Add, warnings.Add);
        await Assert.That(changed).IsTrue();
        await Assert.That(vless["settings"]?["address"]?.GetValue<string>()).IsEqualTo("example.invalid");
        await Assert.That(vless["settings"]?["id"]?.GetValue<string>()).IsEqualTo("u1");
        await Assert.That(vless["settings"]?["vnext"]).IsNull();
        await Assert.That(converted.Count).IsEqualTo(1);
        await Assert.That(warnings.Count).IsEqualTo(2);

        var ss = JsonNode.Parse("""
        {
          "protocol": "shadowsocks",
          "settings": {
            "servers": [
              { "address": "ss.invalid", "port": 8388, "method": "aes-256-gcm", "password": "pw" }
            ]
          }
        }
        """)!.AsObject();
        await Assert.That(XrayOutboundJsonHelper.FlattenLegacyOutbound(ss)).IsTrue();
        await Assert.That(ss["settings"]?["address"]?.GetValue<string>()).IsEqualTo("ss.invalid");
        await Assert.That(ss["settings"]?["servers"]).IsNull();
    }

    [Test]
    public async Task XrayOutboundJsonHelperCollectsHostsAndSkipsSpecialOutbounds()
    {
        var config = JsonNode.Parse("""
        {
          "outbounds": [
            { "tag": "main", "protocol": "vless", "settings": { "address": "  flat.example.invalid  " } },
            { "tag": "v2fl-protect", "protocol": "socks", "settings": { "address": "skip-protect.invalid" } },
            { "tag": "direct", "protocol": "freedom", "settings": { "address": "skip-freedom.invalid" } },
            { "tag": "block", "protocol": "blackhole", "settings": { "address": "skip-block.invalid" } },
            { "tag": "wg", "protocol": "wireguard", "settings": { "peers": [ { "endpoint": "wg.example.invalid:51820" } ] } },
            { "tag": "legacy", "protocol": "vmess", "settings": { "vnext": [ { "address": "legacy.example.invalid" } ] } },
            { "tag": "tr", "protocol": "trojan", "settings": { "servers": [ { "address": "trojan.example.invalid" } ] } }
          ]
        }
        """)!.AsObject();

        var hosts = XrayOutboundJsonHelper.CollectOutboundHosts(config);
        await Assert.That(hosts).Contains("flat.example.invalid");
        await Assert.That(hosts).Contains("wg.example.invalid");
        await Assert.That(hosts).Contains("legacy.example.invalid");
        await Assert.That(hosts).Contains("trojan.example.invalid");
        await Assert.That(hosts).DoesNotContain("skip-protect.invalid");
        await Assert.That(hosts).DoesNotContain("skip-freedom.invalid");
        await Assert.That(hosts).DoesNotContain("skip-block.invalid");
    }

    [Test]
    public async Task ConfigSecretMaskerMasksYamlBlockScalarsAndInlineFlowMappings()
    {
        var yaml = """
            # v2Flux generated config
            # mode: Rule
            proxies:
              - { name: p1, server: 198.51.100.9, password: inline-secret-val, port: 443 }
              - name: p2
                server: 127.0.0.1
                password: |
                  secret-block-val
                  second-secret-line
                headers:
                  X-Custom: header-secret-val
            """;

        var masked = ConfigSecretMasker.MaskYaml(yaml, maskNetworkIdentifiers: true);
        await Assert.That(masked).StartsWith("# v2Flux generated config");
        await Assert.That(masked).Contains("# mode: Rule");
        await Assert.That(masked).DoesNotContain("inline-secret-val");
        await Assert.That(masked).DoesNotContain("secret-block-val");
        await Assert.That(masked).DoesNotContain("second-secret-line");
        await Assert.That(masked).DoesNotContain("header-secret-val");
        await Assert.That(masked).DoesNotContain("198.51.100.9");
        await Assert.That(masked).Contains("127.0.0.1");
    }
}
