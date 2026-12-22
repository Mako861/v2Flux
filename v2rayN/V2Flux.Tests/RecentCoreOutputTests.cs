using ServiceLib.V2Flux.Runtime;

namespace V2Flux.Tests;

public class RecentCoreOutputTests
{
    [Test]
    public async Task EmptyOutputHasPlaceholder()
    {
        var output = new RecentCoreOutput();

        await Assert.That(output.GetOutput()).IsEqualTo("(no output captured)");
    }

    [Test]
    public async Task KeepsLastEightyLinesInOrder()
    {
        var output = new RecentCoreOutput();
        for (var i = 0; i < 82; i++)
        {
            output.Add($"line {i}");
        }

        var expected = string.Join(Environment.NewLine, Enumerable.Range(2, 80).Select(i => $"line {i}"));
        await Assert.That(output.GetOutput()).IsEqualTo(expected);
    }
}
