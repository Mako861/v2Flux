using ServiceLib.Handler.Data;
using ServiceLib.Models.Configs;
using V2Flux.Integration;

namespace V2Flux.Tests;

public class RuleSaveServiceTests
{
    private const string Document = "# comment\nDOMAIN-SUFFIX,example.com,DIRECT\n# off: PROCESS-NAME,game.exe,PROXY";

    [Test]
    public async Task QueuedSaveChecksForConflictAfterPreviousWriterFinishes()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        var service = new RuleSaveService(async (_, _) =>
        {
            await ready.Task;
            writes++;
            return 0;
        }, () => "rule", () => Task.FromResult(true));
        var first = service.SaveAsync(Document, false);
        var second = service.SaveAsync("# newer", false, () => writes == 0);
        ready.SetResult();
        await first;
        await Assert.That((await second).Outcome).IsEqualTo(RuleSaveOutcome.Conflict);
        await Assert.That(writes).IsEqualTo(1);
    }

    [Test]
    public async Task InvalidInputNeverWritesOrApplies()
    {
        var service = new RuleSaveService((_, _) => throw new InvalidOperationException(),
            () => "rule", new Func<Task<bool>>(() => throw new InvalidOperationException()));
        var result = await service.SaveAsync("not a rule", false);
        await Assert.That(result.Outcome).IsEqualTo(RuleSaveOutcome.Invalid);
        await Assert.That(result.Count).IsEqualTo(1);
    }

    [Test]
    public async Task UnconfirmedHotReloadReturnsUnconfirmedOutcome()
    {
        var service = new RuleSaveService(
            (_, _) => Task.FromResult(0),
            () => "rule",
            () => Task.FromResult(new ServiceLib.Models.Dto.RetResult(false, ServiceLib.V2Flux.V2FluxText.HotReloadRulesNotConfirmed, null)));

        var result = await service.SaveAsync(Document, false);
        await Assert.That(result.Outcome).IsEqualTo(RuleSaveOutcome.Unconfirmed);
        await Assert.That(result.Count).IsEqualTo(1);
    }

    [Test]
    [Arguments(false, "rule", true, RuleSaveOutcome.Applied)]
    [Arguments(true, "GLOBAL", false, RuleSaveOutcome.RestartRequired)]
    [Arguments(false, "global", true, RuleSaveOutcome.Inactive)]
    [Arguments(true, "rule", true, RuleSaveOutcome.Inactive)]
    public async Task OnlyTheActiveSetReloads(bool global, string mode, bool success, RuleSaveOutcome expected)
    {
        var writes = new List<(string, bool)>();
        var reloads = 0;
        var service = new RuleSaveService((text, target) =>
        {
            writes.Add((text, target));
            return Task.FromResult(0);
        }, () => mode, () =>
        {
            reloads++;
            return Task.FromResult(success);
        });

        var result = await service.SaveAsync(Document, global);
        await Assert.That(result.Outcome).IsEqualTo(expected);
        await Assert.That(result.Count).IsEqualTo(1);
        await Assert.That(writes.Single() == (Document, global)).IsTrue();
        await Assert.That(reloads).IsEqualTo(expected == RuleSaveOutcome.Inactive ? 0 : 1);
    }

    [Test]
    public async Task FailedWriteDoesNotApplyAndFailedApplyDoesNotBlockRetry()
    {
        var writes = 0;
        var reloads = 0;
        var service = new RuleSaveService((_, _) => Task.FromResult(++writes == 1 ? -1 : 0),
            () => "rule", () => ++reloads == 1 ? throw new IOException() : Task.FromResult(true));

        await Assert.That((await service.SaveAsync(Document, false)).Outcome).IsEqualTo(RuleSaveOutcome.WriteFailed);
        await Assert.That(reloads).IsEqualTo(0);
        await Assert.That((await service.SaveAsync(Document, false)).Outcome).IsEqualTo(RuleSaveOutcome.ApplyFailed);
        await Assert.That((await service.SaveAsync(Document, false)).Outcome).IsEqualTo(RuleSaveOutcome.Applied);
    }

    [Test]
    public async Task SecondEditorWaitsForFirstReload()
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        var service = new RuleSaveService((_, _) =>
        {
            writes++;
            return Task.FromResult(0);
        }, () => "rule", () => pending.Task);
        var first = service.SaveAsync(Document, false);
        var second = service.SaveAsync(string.Empty, true);
        var writesBeforeReload = writes;
        pending.SetResult(true);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(writesBeforeReload).IsEqualTo(1);
        await Assert.That(writes).IsEqualTo(2);
    }

    [Test]
    [Arguments(true, 0)]
    [Arguments(false, 0)]
    [Arguments(true, -1)]
    [Arguments(false, -1)]
    public async Task OnlySuccessfulWritesPublishTheSelectedField(bool global, int writeResult)
    {
        var live = new Config { V2FluxItem = new() { GlobalRulesText = "G", UserRulesText = "R" } };
        var original = live.V2FluxItem;
        var result = await ConfigTextHandler.SaveRulesAsync(live, Document, global, async snapshot =>
        {
            await Assert.That(snapshot.V2FluxItem.GlobalRulesText).IsEqualTo(global ? Document : "G");
            await Assert.That(snapshot.V2FluxItem.UserRulesText).IsEqualTo(global ? "R" : Document);
            await Assert.That(original.GlobalRulesText).IsEqualTo("G");
            await Assert.That(original.UserRulesText).IsEqualTo("R");
            original.RoutingMode = "global";
            return writeResult;
        });

        await Assert.That(result).IsEqualTo(writeResult);
        await Assert.That(ReferenceEquals(original, live.V2FluxItem)).IsTrue();
        await Assert.That(original.RoutingMode).IsEqualTo("global");
        await Assert.That(original.GlobalRulesText).IsEqualTo(global && result == 0 ? Document : "G");
        await Assert.That(original.UserRulesText).IsEqualTo(!global && result == 0 ? Document : "R");
    }

    [Test]
    public async Task RulesSavedEventFiresOnlyOnSuccessfulWrite()
    {
        var savedTargets = new List<bool>();
        var writeResult = -1;
        var service = new RuleSaveService((_, _) => Task.FromResult(writeResult),
            () => "rule", () => Task.FromResult(true));
        service.RulesSaved += target => savedTargets.Add(target);

        var invalid = await service.SaveAsync("not a rule", false);
        await Assert.That(invalid.Outcome).IsEqualTo(RuleSaveOutcome.Invalid);
        await Assert.That(savedTargets.Count).IsEqualTo(0);

        var failed = await service.SaveAsync(Document, false);
        await Assert.That(failed.Outcome).IsEqualTo(RuleSaveOutcome.WriteFailed);
        await Assert.That(savedTargets.Count).IsEqualTo(0);

        writeResult = 0;
        var okUser = await service.SaveAsync(Document, false);
        await Assert.That(okUser.Outcome).IsEqualTo(RuleSaveOutcome.Applied);
        var okGlobal = await service.SaveAsync(Document, true);
        await Assert.That(okGlobal.Outcome).IsEqualTo(RuleSaveOutcome.Inactive);

        await Assert.That(savedTargets.SequenceEqual([false, true])).IsTrue();
    }
}
