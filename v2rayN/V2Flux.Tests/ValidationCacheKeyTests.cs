using System.Security.Cryptography;
using ServiceLib.Enums;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux.Runtime;
using V2Flux.Core;
using V2Flux.Integration;

namespace V2Flux.Tests;

public class ValidationCacheKeyTests
{
    [Test]
    public async Task PreparedValidationKeyIgnoresPerStartRandomCredentials()
    {
        var store = new PlanStore();
        var service = new ManagedPlanService(store);

        static PlanState BuildState(string user, string pass, string secret, int bridgePort)
        {
            var plan = new BridgePlan(
                bridgePort,
                user,
                pass,
                bridgePort + 1,
                Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)),
                "main",
                "vless",
                "source-hash-123",
                "Ethernet");
            return new PlanState
            {
                Plan = plan,
                ControllerSecret = secret,
                ControllerPort = 10814,
                ProfileId = "profile-1",
                IsAdapted = true,
                ConfigSemanticHash = "semantic-hash-abc"
            };
        }

        var preNode1 = new ProfileItem { IndexId = "v2fl-pre-1", CoreType = ECoreType.mihomo, Port = 2080 };
        var mainNode = new ProfileItem { IndexId = "profile-1", CoreType = ECoreType.Xray };
        var state1 = BuildState("u1", "p1", "s1", 2080);
        store.Set(mainNode.IndexId, preNode1.IndexId, state1);
        store.MarkPrepared(state1);

        var mihomoKey1 = service.GetPreparedValidationKey(preNode1);
        var xrayKey1 = service.GetPreparedValidationKey(mainNode);

        var preNode2 = new ProfileItem { IndexId = "v2fl-pre-2", CoreType = ECoreType.mihomo, Port = 2090 };
        var state2 = BuildState("u2", "p2", "s2", 2090);
        store.Set(mainNode.IndexId, preNode2.IndexId, state2);
        store.MarkPrepared(state2);

        var mihomoKey2 = service.GetPreparedValidationKey(preNode2);
        var xrayKey2 = service.GetPreparedValidationKey(mainNode);

        await Assert.That(mihomoKey1).IsEqualTo("semantic-hash-abc");
        await Assert.That(mihomoKey2).IsEqualTo(mihomoKey1);
        await Assert.That(xrayKey1).IsEqualTo("source-hash-123|Ethernet");
        await Assert.That(xrayKey2).IsEqualTo(xrayKey1);
    }

    [Test]
    public async Task BuildValidationKeyCoreChangesOnlyWhenSemanticKeyChanges()
    {
        var tempExe = Path.Combine(Path.GetTempPath(), "v2flux-val-key-" + Guid.NewGuid().ToString("N") + ".bin");
        await File.WriteAllBytesAsync(tempExe, [1, 2, 3, 4]);
        try
        {
            var keyA1 = CoreConfigValidator.BuildValidationKeyCore(ECoreType.mihomo, "semantic:abc", tempExe);
            var keyA2 = CoreConfigValidator.BuildValidationKeyCore(ECoreType.mihomo, "semantic:abc", tempExe);
            var keyB = CoreConfigValidator.BuildValidationKeyCore(ECoreType.mihomo, "semantic:def", tempExe);
            var keyXray = CoreConfigValidator.BuildValidationKeyCore(ECoreType.Xray, "semantic:abc", tempExe);

            await Assert.That(keyA1).IsEqualTo(keyA2);
            await Assert.That(keyA1).IsNotEqualTo(keyB);
            await Assert.That(keyA1).IsNotEqualTo(keyXray);
        }
        finally
        {
            File.Delete(tempExe);
        }
    }
}
