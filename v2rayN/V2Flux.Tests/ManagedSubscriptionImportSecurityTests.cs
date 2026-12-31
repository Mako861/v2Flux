using System.Text.Json.Nodes;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Security;

namespace V2Flux.Tests;

[NotInParallel]
public class ManagedSubscriptionImportSecurityTests
{
    [Test]
    public async Task ManagedSubscriptionImportUsesEncryptedSecretFileWriter()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../"));
        var importPath = Path.Combine(root, "ServiceLib", "V2Flux", "ManagedSubscriptionImport.cs");
        var source = await File.ReadAllTextAsync(importPath);

        await Assert.That(source).Contains("V2FluxSecretFiles.WriteEncryptedText(");
        await Assert.That(source).DoesNotContain("new FileStream(");
    }

    [Test]
    public async Task EncryptedProfileFileMatchesOnRenameInManagedProfileMatcher()
    {
        var fileName = $"{Guid.NewGuid():D}.json";
        var fullPath = Path.GetFullPath(Utils.GetConfigPath(fileName));
        var payload = new JsonObject
        {
            ["remarks"] = "Old Node Name",
            ["outbounds"] = new JsonArray(
                new JsonObject
                {
                    ["protocol"] = "vless",
                    ["settings"] = new JsonObject { ["address"] = "node.example" }
                })
        };
        try
        {
            V2FluxSecretFiles.WriteEncryptedText(fullPath, payload.ToJsonString());
            await Assert.That(V2FluxSecretFiles.IsEncryptedFile(fullPath)).IsTrue();
            var raw = await File.ReadAllTextAsync(fullPath);
            await Assert.That(raw).StartsWith("V2FXENC2");
            await Assert.That(raw).DoesNotContain("node.example");
            await Assert.That(V2FluxSecretFiles.ReadAllText(fullPath)).Contains("node.example");

            var oldProfile = new ProfileItem
            {
                IndexId = "old-id",
                Remarks = "Old Node Name",
                ConfigType = EConfigType.Custom,
                Address = fileName
            };
            var renamedProfile = new ProfileItem
            {
                IndexId = "new-id",
                Remarks = "New Node Name",
                ConfigType = EConfigType.Custom,
                Address = $"{Guid.NewGuid():D}.json"
            };
            var renamedPayload = payload.DeepClone().AsObject();
            renamedPayload["remarks"] = "New Node Name";

            var matches = await ManagedProfileMatcher.MatchAsync(
                [oldProfile],
                new Dictionary<ProfileItem, JsonObject> { [renamedProfile] = renamedPayload });

            await Assert.That(matches.ContainsKey(renamedProfile)).IsTrue();
            await Assert.That(matches[renamedProfile].IndexId).IsEqualTo("old-id");
        }
        finally
        {
            try { File.Delete(fullPath); } catch { }
        }
    }

    [Test]
    public async Task MigrateLegacyProfileFilesEncryptsOrphanGuidJsonWithoutTouchingSettingsJson()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"v2fl-orphan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var key = new byte[32];
        Random.Shared.NextBytes(key);
        var orphanPath = Path.Combine(dir, $"{Guid.NewGuid():D}.json");
        var settingsPath = Path.Combine(dir, "guiNConfig.json");
        try
        {
            await File.WriteAllTextAsync(orphanPath, "{\"outbounds\":[{\"protocol\":\"vless\",\"settings\":{\"address\":\"secret.example\"}}]}");
            await File.WriteAllTextAsync(settingsPath, "{\"uiItem\":{}}");

            var migrated = V2FluxSecretFiles.MigrateLegacyProfileFiles([], dir, key);

            await Assert.That(migrated).IsEqualTo(1);
            await Assert.That(V2FluxSecretFiles.IsEncryptedFile(orphanPath)).IsTrue();
            await Assert.That(await File.ReadAllTextAsync(orphanPath)).DoesNotContain("secret.example");
            await Assert.That(V2FluxSecretFiles.ReadAllText(orphanPath, key)).Contains("secret.example");
            await Assert.That(V2FluxSecretFiles.IsEncryptedFile(settingsPath)).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
