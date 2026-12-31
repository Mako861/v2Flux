using System.Net.NetworkInformation;
using ServiceLib.Handler;
using ServiceLib.V2Flux;
using V2Flux.Core;
using V2Flux.KillSwitch;

namespace V2Flux.Tests;

public class Wave2MacOsPolishTests
{
    [Test]
    public async Task PhysicalInterfaceDetectorExcludesMacOsVirtualAdaptersAndParsesDefaultRoute()
    {
        const string routeOutput = """
               route to: default
            destination: default
                   mask: default
                gateway: 192.168.1.1
              interface: en0
                  flags: <UP,GATEWAY,DONE,STATIC,PRCLONING>
            """;
        await Assert.That(PhysicalInterfaceDetector.ParseMacOsDefaultRouteInterface(routeOutput)).IsEqualTo("en0");
        await Assert.That(PhysicalInterfaceDetector.ParseMacOsDefaultRouteInterface("no route")).IsNull();

        var candidates = new[]
        {
            new NetworkInterfaceCandidate("bridge100", "bridge100", NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, true, 1_000_000_000, 10, DefaultMetric: 1),
            new NetworkInterfaceCandidate("awdl0", "awdl0", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, true, true, 1_000_000_000, 11, DefaultMetric: 1),
            new NetworkInterfaceCandidate("vmnet1", "vmnet1", NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, true, 1_000_000_000, 12, DefaultMetric: 1),
            new NetworkInterfaceCandidate("en0", "Wi-Fi", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, true, true, 500_000_000, 13, DefaultMetric: 10),
        };
        await Assert.That(PhysicalInterfaceDetector.SelectBestInterface(candidates, tunDeviceName: "utun5")).IsEqualTo("en0");
    }

    [Test]
    public async Task PfAnchorReachabilityAllowsScopedQuickRulesAndRejectsBroadQuickPass()
    {
        const string withLo0 = """
            pass quick on lo0 all
            pass out quick on lo0 all
            pass in quick all
            anchor "com.apple/*" all
            """;
        await Assert.That(KillSwitchRuleBuilder.IsPfAnchorReachable(KillSwitchRuleBuilder.PfAnchor, withLo0)).IsTrue();

        const string withBroad = """
            pass quick all
            anchor "com.apple/*" all
            """;
        await Assert.That(KillSwitchRuleBuilder.IsPfAnchorReachable(KillSwitchRuleBuilder.PfAnchor, withBroad)).IsFalse();
    }

    [Test]
    public async Task AutoStartupHandlerMacOsPlistUsesOpenForAppBundleAndEscapesXml()
    {
        var appPlist = AutoStartupHandler.GenerateLaunchAgentPlist("/Applications/My & <App>.app/Contents/MacOS/v2Flux");
        await Assert.That(appPlist).Contains("<string>/usr/bin/open</string>");
        await Assert.That(appPlist).Contains("<string>-a</string>");
        await Assert.That(appPlist).Contains("<string>/Applications/My &amp; &lt;App&gt;.app</string>");
        await Assert.That(appPlist).DoesNotContain("/bin/sh");

        var portablePlist = AutoStartupHandler.GenerateLaunchAgentPlist("/Users/test/v2Flux");
        await Assert.That(portablePlist).Contains("<string>/Users/test/v2Flux</string>");
        await Assert.That(portablePlist).DoesNotContain("/usr/bin/open");
        await Assert.That(portablePlist).DoesNotContain("/bin/sh");
    }

    [Test]
    public async Task ProcessKillerProtectsMacOsSystemProcessesAndHandlesNameMatching()
    {
        foreach (var name in new[] { "WindowServer", "loginwindow", "Finder", "mDNSResponder", "configd", "coreaudiod", "kernel_task" })
        {
            await Assert.That(V2FluxProcessKiller.IsProtectedProcessName(name)).IsTrue();
        }
        await Assert.That(V2FluxProcessKiller.IsProtectedProcessName("curl")).IsFalse();
        await Assert.That(V2FluxProcessKiller.ProcessNameMatches("curl", "curl")).IsTrue();
    }
}
