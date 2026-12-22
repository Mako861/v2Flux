using ServiceLib.V2Flux;
using ServiceLib.Models.Configs;

namespace ServiceLib.Tests.Handler;

public class V2FluxSetupDefaultsTests
{
    [Test]
    public async Task InitialHardRequiresCompletedIntroAndSavedChoice()
    {
        await V2FluxSetupDefaults.InitialHardKillSwitch(false, false).Should().BeFalse();
        await V2FluxSetupDefaults.InitialHardKillSwitch(false, true).Should().BeFalse();
        await V2FluxSetupDefaults.InitialHardKillSwitch(true, true).Should().BeTrue();
        await V2FluxSetupDefaults.InitialHardKillSwitch(true, false).Should().BeFalse();
    }

    [Test]
    public async Task NewConfigDisablesKillSwitchByDefault()
    {
        var item = new V2FluxItem();
        await item.KillSwitchEnabled.Should().BeFalse();
        await item.KillSwitchHard.Should().BeNull();
    }

    [Test]
    [Arguments(true, false, false)]
    [Arguments(true, true, true)]
    [Arguments(false, true, false)]
    [Arguments(false, false, false)]
    public async Task NormalizeKillSwitchMigratesLegacySoftAndHardFlags(bool enabled, bool hard, bool expected)
    {
        var item = new V2FluxItem { KillSwitchEnabled = enabled, KillSwitchHard = hard };
        await item.NormalizeKillSwitch().Should().BeTrue();
        await item.KillSwitchEnabled.Should().BeEqualTo(expected);
        await item.KillSwitchHard.Should().BeNull();
        await item.NormalizeKillSwitch().Should().BeFalse();
    }
}
