using System.Globalization;
using ServiceLib.V2Flux;

namespace V2Flux.Tests;

public class ProcessMemoryMonitorTests
{
    [Test]
    public async Task CurrentProcessWorkingSetIsPositive()
    {
        var bytes = ProcessMemoryMonitor.TryReadWorkingSetBytes(Environment.ProcessId);
        await Assert.That(bytes).IsNotNull();
        await Assert.That(bytes!.Value).IsGreaterThan(0L);
    }

    [Test]
    public async Task ParseLinuxStatmRssBytesHandlesValidAndInvalidInput()
    {
        await Assert.That(ProcessMemoryMonitor.ParseLinuxStatmRssBytes("10240 2048 512 10 0 100 0\n", 4096))
            .IsEqualTo((2048L - 512L) * 4096L);
        await Assert.That(ProcessMemoryMonitor.ParseLinuxStatmRssBytes("10240 2048", 4096))
            .IsEqualTo(2048L * 4096L);
        await Assert.That(ProcessMemoryMonitor.ParseLinuxStatmRssBytes("10240", 4096)).IsNull();
        await Assert.That(ProcessMemoryMonitor.ParseLinuxStatmRssBytes("", 4096)).IsNull();
        await Assert.That(ProcessMemoryMonitor.ParseLinuxStatmRssBytes("10240 -5 0", 4096)).IsNull();
        await Assert.That(ProcessMemoryMonitor.ParseLinuxStatmRssBytes("10240 abc 0", 4096)).IsNull();
        await Assert.That(ProcessMemoryMonitor.ParseLinuxStatmRssBytes("10240 10 0", 0)).IsNull();
    }

    [Test]
    public async Task FormatMemoryFormatsNullMbAndGb()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            await Assert.That(ProcessMemoryMonitor.FormatMemory(null, "MB", "GB")).IsEqualTo("–");
            await Assert.That(ProcessMemoryMonitor.FormatMemory(0, "MB", "GB")).IsEqualTo("–");
            await Assert.That(ProcessMemoryMonitor.FormatMemory(64L * 1024L * 1024L, "MB", "GB")).IsEqualTo("64.0 MB");
            await Assert.That(ProcessMemoryMonitor.FormatMemory((long)(1.5 * 1024 * 1024 * 1024), "MB", "GB")).IsEqualTo("1.50 GB");
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Test]
    public async Task InvalidPidReturnsNull()
    {
        await Assert.That(ProcessMemoryMonitor.TryReadWorkingSetBytes(0)).IsNull();
        await Assert.That(ProcessMemoryMonitor.TryReadWorkingSetBytes(-42)).IsNull();
        await Assert.That(ProcessMemoryMonitor.TryReadWorkingSetBytes(int.MaxValue)).IsNull();
    }
}
