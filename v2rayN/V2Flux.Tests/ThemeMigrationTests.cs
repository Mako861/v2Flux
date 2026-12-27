using ServiceLib;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.V2Flux;

namespace V2Flux.Tests;

[NotInParallel]
public class ThemeMigrationTests
{
    [Test]
    public async Task NormalizeMapsUnknownNonEmptyThemesToV2Flux()
    {
        await Assert.That(ThemeMigration.Normalize("LegacyCustomTheme")).IsEqualTo(nameof(ETheme.V2Flux));
        await Assert.That(ThemeMigration.Normalize("Unknown")).IsEqualTo(nameof(ETheme.V2Flux));
        await Assert.That(ThemeMigration.Normalize(" ")).IsEqualTo(nameof(ETheme.V2Flux));
    }

    [Test]
    public async Task NormalizeCanonicalizesKnownThemesCaseInsensitively()
    {
        foreach (var name in Enum.GetNames<ETheme>())
        {
            await Assert.That(ThemeMigration.Normalize(name)).IsEqualTo(name);
            await Assert.That(ThemeMigration.Normalize(name.ToLowerInvariant())).IsEqualTo(name);
            await Assert.That(ThemeMigration.Normalize(name.ToUpperInvariant())).IsEqualTo(name);
        }
    }

    [Test]
    public async Task NormalizePreservesAllSixV2FluxThemes()
    {
        string[] custom =
        [
            nameof(ETheme.V2Flux),
            nameof(ETheme.V2FluxLight),
            nameof(ETheme.SimpleGrayDark),
            nameof(ETheme.SimpleGrayLight),
            nameof(ETheme.Midnight),
            nameof(ETheme.Graphite)
        ];
        foreach (var name in custom)
        {
            await Assert.That(ThemeMigration.Normalize(name)).IsEqualTo(name);
            await Assert.That(ThemeMigration.Normalize(name.ToLowerInvariant())).IsEqualTo(name);
        }
    }

    [Test]
    public async Task NormalizeLeavesEmptyAndNullUnchanged()
    {
        await Assert.That(ThemeMigration.Normalize(null)).IsNull();
        await Assert.That(ThemeMigration.Normalize(string.Empty)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task NormalizeIsIdempotent()
    {
        string?[] inputs = [null, string.Empty, " ", "Dark", "dark", nameof(ETheme.V2Flux), "LegacyCustomTheme"];
        foreach (var input in inputs)
        {
            var once = ThemeMigration.Normalize(input);
            await Assert.That(ThemeMigration.Normalize(once)).IsEqualTo(once);
        }
    }

    [Test]
    public async Task ConfigLoadMapsUnknownThemeToV2Flux()
    {
        await WithConfigAsync(
            """
            {
              "V2FluxItem": { "ThemeDefaultApplied": true },
              "UiItem": { "CurrentTheme": "LegacyCustomTheme" }
            }
            """,
            async () =>
            {
                await Assert.That(ConfigTextHandler.Init()).IsTrue();

                var config = ConfigTextHandler.Config;
                await Assert.That(config.UiItem.CurrentTheme).IsEqualTo(nameof(ETheme.V2Flux));
                await Assert.That(config.V2FluxItem).IsNotNull();
            });
    }

    [Test]
    public async Task ConfigLoadCanonicalizesKnownTheme()
    {
        await WithConfigAsync(
            """
            {
              "V2FluxItem": { "ThemeDefaultApplied": true },
              "UiItem": { "CurrentTheme": "dark" }
            }
            """,
            async () =>
            {
                await Assert.That(ConfigTextHandler.Init()).IsTrue();

                await Assert.That(ConfigTextHandler.Config.UiItem.CurrentTheme).IsEqualTo(nameof(ETheme.Dark));
            });
    }

    [Test]
    public async Task ConfigLoadLeavesEmptyThemeUnchanged()
    {
        // ThemeDefaultApplied=true models an existing profile, so the first-run
        // default seeding does not touch the empty value.
        await WithConfigAsync(
            """
            {
              "V2FluxItem": { "ThemeDefaultApplied": true },
              "UiItem": { "CurrentTheme": "" }
            }
            """,
            async () =>
            {
                await Assert.That(ConfigTextHandler.Init()).IsTrue();

                await Assert.That(ConfigTextHandler.Config.UiItem.CurrentTheme).IsEqualTo(string.Empty);
            });
    }

    [Test]
    public async Task ConfigLoadLeavesNullThemeUnchanged()
    {
        await WithConfigAsync(
            """
            {
              "V2FluxItem": { "ThemeDefaultApplied": true },
              "UiItem": { }
            }
            """,
            async () =>
            {
                await Assert.That(ConfigTextHandler.Init()).IsTrue();

                await Assert.That(ConfigTextHandler.Config.UiItem.CurrentTheme).IsNull();
            });
    }

    [Test]
    public async Task ConfigLoadMigratesLegacyDefaultTunMtuTo1500Once()
    {
        await WithConfigAsync(
            """
            {
              "TunModeItem": { "Mtu": 9000 }
            }
            """,
            async () =>
            {
                await Assert.That(ConfigTextHandler.Init()).IsTrue();
                await Assert.That(ConfigTextHandler.Config.TunModeItem.Mtu).IsEqualTo(1500);
                await Assert.That(ConfigTextHandler.Config.V2FluxItem.TunMtuDefaultApplied).IsTrue();
            });
    }

    [Test]
    public async Task ConfigLoadPreservesCustomTunMtuDuringMigration()
    {
        await WithConfigAsync(
            """
            {
              "TunModeItem": { "Mtu": 1420 }
            }
            """,
            async () =>
            {
                await Assert.That(ConfigTextHandler.Init()).IsTrue();
                await Assert.That(ConfigTextHandler.Config.TunModeItem.Mtu).IsEqualTo(1420);
                await Assert.That(ConfigTextHandler.Config.V2FluxItem.TunMtuDefaultApplied).IsTrue();
            });
    }

    [Test]
    public async Task ConfigLoadPreservesExplicit9000TunMtuAfterMigration()
    {
        await WithConfigAsync(
            """
            {
              "V2FluxItem": { "TunMtuDefaultApplied": true },
              "TunModeItem": { "Mtu": 9000 }
            }
            """,
            async () =>
            {
                await Assert.That(ConfigTextHandler.Init()).IsTrue();
                await Assert.That(ConfigTextHandler.Config.TunModeItem.Mtu).IsEqualTo(9000);
                await Assert.That(ConfigTextHandler.Config.V2FluxItem.TunMtuDefaultApplied).IsTrue();
            });
    }

    [Test]
    public async Task ConfigLoadInitializesFreshTunMtuTo1500()
    {
        await WithConfigAsync(
            "{}",
            async () =>
            {
                await Assert.That(ConfigTextHandler.Init()).IsTrue();
                await Assert.That(ConfigTextHandler.Config.TunModeItem.Mtu).IsEqualTo(1500);
                await Assert.That(ConfigTextHandler.Config.V2FluxItem.TunMtuDefaultApplied).IsTrue();
            });
    }

    private static async Task WithConfigAsync(string json, Func<Task> test)
    {
        var configPath = Utils.GetConfigPath(Global.ConfigFileName);
        var hadConfig = File.Exists(configPath);
        var previousContent = hadConfig ? await File.ReadAllBytesAsync(configPath) : null;
        var previousConfig = ConfigState.Instance.Current;
        try
        {
            await File.WriteAllTextAsync(configPath, json);
            await test();
        }
        finally
        {
            ConfigState.Instance.SetCurrent(previousConfig);
            if (previousContent is not null)
            {
                await File.WriteAllBytesAsync(configPath, previousContent);
            }
            else
            {
                File.Delete(configPath);
            }
        }
    }
}
