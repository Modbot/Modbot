using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Facts;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Analytics.Tests.Facts;

/// <summary>
/// Which automatic feature and rule caused a fact. The rows go beside the fact, and a failure to
/// write them must never cost the fact.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class FactCauseTests : FactTestBase
{
    public FactCauseTests(PostgresFixture db) : base(db) { }

    private static FactRecord Caused(string subjectId, IReadOnlyList<CauseRef>? causedBy)
        => new()
        {
            Type = FactType.MemberBanned,
            OccurredAt = Now,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = subjectId,
            Source = FactSource.Modbot,
            CausedBy = causedBy,
        };

    private async Task<List<FactCause>> CausesAsync(long factId)
    {
        await using var context = Db.NewContext();
        return await context.FactCauses.AsNoTracking()
            .Where(c => c.FactId == factId)
            .OrderBy(c => c.RuleId)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AFactWithTwoCauses_GetsTwoRows_StampedFromTheClock()
    {
        var ct = TestContext.Current.CancellationToken;
        var foundAt = Now.AddSeconds(5);

        await using var context = Db.NewContext();
        var result = await NewWriter(context, new FakeClock(foundAt)).WriteAsync(
            Caused(
                UniqueId("usr"),
                [
                    new CauseRef(CauseFeatures.AutoMod, "rule-a", "Slurs"),
                    new CauseRef(CauseFeatures.AutoMod, "rule-b", "Scam links"),
                ]),
            ct);

        var rows = await CausesAsync(result.Id);

        Assert.Equal(["rule-a", "rule-b"], rows.Select(r => r.RuleId));
        Assert.Equal(["Slurs", "Scam links"], rows.Select(r => r.RuleName));
        Assert.All(rows, r =>
        {
            Assert.Equal(CauseFeatures.AutoMod, r.Feature);
            Assert.Equal(Now, r.OccurredAt);
            Assert.Equal(foundAt, r.FoundAt);
        });
    }

    [Fact]
    public async Task AFeatureWithNoRule_IsStoredWithAnEmptyRuleId()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var context = Db.NewContext();
        var result = await NewWriter(context, new FakeClock(Now)).WriteAsync(
            Caused(UniqueId("usr"), [new CauseRef(CauseFeatures.BanCopy, string.Empty, string.Empty)]),
            ct);

        var row = Assert.Single(await CausesAsync(result.Id));
        Assert.Equal(CauseFeatures.BanCopy, row.Feature);
        Assert.Equal(string.Empty, row.RuleId);
    }

    [Fact]
    public async Task TheSameCauseAskedForTwice_IsWrittenOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var twice = new CauseRef(CauseFeatures.AutomaticRoles, "rule-a", "Moderators");

        await using var context = Db.NewContext();
        var result = await NewWriter(context, new FakeClock(Now)).WriteAsync(
            Caused(UniqueId("usr"), [twice, twice]), ct);

        Assert.Single(await CausesAsync(result.Id));
    }

    [Fact]
    public async Task AFactWithNoCauses_GetsNoRows()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var context = Db.NewContext();
        var writer = NewWriter(context, new FakeClock(Now));

        var none = await writer.WriteAsync(Caused(UniqueId("usr"), null), ct);
        var empty = await writer.WriteAsync(Caused(UniqueId("usr"), []), ct);

        Assert.Empty(await CausesAsync(none.Id));
        Assert.Empty(await CausesAsync(empty.Id));
    }

    /// <summary>
    /// A rule id too long for the table's key is a cause insert that really fails in the database.
    /// </summary>
    private static readonly string TooLongToIndex = string.Concat(Enumerable.Range(0, 400).Select(_ => Guid.NewGuid().ToString("N")));

    [Fact]
    public async Task AFailedCauseInsert_StillLeavesTheFactWritten()
    {
        var ct = TestContext.Current.CancellationToken;
        var subject = UniqueId("usr");

        await using var context = Db.NewContext();
        var result = await NewWriter(context, new FakeClock(Now)).WriteAsync(
            Caused(subject, [new CauseRef(CauseFeatures.AutoMod, TooLongToIndex, "Slurs")]),
            ct);

        Assert.Empty(await CausesAsync(result.Id));

        await using var read = Db.NewContext();
        Assert.Equal(1, await read.Events.CountAsync(e => e.SubjectId == subject, ct));

        // The context is still usable for the next write: only the cause rows were dropped.
        var next = await NewWriter(context, new FakeClock(Now)).WriteAsync(
            Caused(UniqueId("usr"), [new CauseRef(CauseFeatures.AutoMod, "rule-a", "Slurs")]), ct);
        Assert.Single(await CausesAsync(next.Id));
    }

    [Fact]
    public async Task ADuplicateClientReport_WritesNoCauses()
    {
        var ct = TestContext.Current.CancellationToken;
        var subject = UniqueId("usr");
        var cause = new[] { new CauseRef(CauseFeatures.AutoMod, "rule-a", "Slurs") };

        await using var context = Db.NewContext();
        var writer = NewWriter(context, new FakeClock(Now));

        var first = await writer.WriteAsync(Presence(subject, Now), ct);
        var second = await writer.WriteAsync(Presence(subject, Now.AddSeconds(1)) with { CausedBy = cause }, ct);

        Assert.True(second.WasDeduplicated);
        Assert.Equal(first.Id, second.Id);
        Assert.Empty(await CausesAsync(first.Id));
    }

    [Fact]
    public void EveryFeatureKeyHasALabel()
    {
        Assert.Equal(10, CauseFeatures.Keys.Count);
        Assert.All(CauseFeatures.Keys, key => Assert.False(string.IsNullOrWhiteSpace(CauseFeatures.LabelOf(key))));
        Assert.Null(CauseFeatures.LabelOf("not-a-feature"));
    }
}
