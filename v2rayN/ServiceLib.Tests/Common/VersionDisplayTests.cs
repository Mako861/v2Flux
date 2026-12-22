using ServiceLib.V2Flux;

namespace ServiceLib.Tests.Common;

public class VersionDisplayTests
{
    [Test]
    public async Task ProductAndUpdaterShareTheAssemblyVersion()
    {
        var version = typeof(Utils).Assembly.GetName().Version!.ToString(3);
        await Utils.GetVersionInfoFull().Should().BeEqualTo(version);
        await Utils.GetDisplayVersion().Should().BeEqualTo(version);
        await Utils.GetVersion().Should().Contain($"v2Flux {version} | Core (v2RayN) {V2FluxConstants.CoreVersion}");
        await Utils.GetVersion(false).Should().BeEqualTo($"v2Flux/{version}");
        await V2FluxConstants.UserAgentV2Flux.Should().BeEqualTo($"v2Flux/{version}");
        await V2FluxConstants.UserAgentV2RayN.Should().BeEqualTo($"v2rayN/{V2FluxConstants.CoreVersion}");
    }
}
