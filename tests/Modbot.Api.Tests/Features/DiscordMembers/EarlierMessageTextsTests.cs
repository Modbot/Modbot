using Modbot.Analytics.Messages;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.DiscordMembers;

/// <summary>
/// The one place that reads an edited message's earlier texts, which the Messages tab, flags,
/// reports and Chat's message tools all go through.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class EarlierMessageTextsTests
{
    private readonly PostgresFixture _db;

    public EarlierMessageTextsTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReturnsEachMessagesEarlierTexts_OldestFirst_AndLeavesOutOnesNeverEdited()
    {
        var sent = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        var edited = $"e_{Guid.NewGuid():N}";
        var alsoEdited = $"e_{Guid.NewGuid():N}";
        var untouched = $"e_{Guid.NewGuid():N}";

        await using var db = _db.NewContext();
        await new MessagePartitionMaintainer(db).EnsureForAsync([sent], Ct);

        // Saved out of order: the order they come back in is by when each was replaced, not by row.
        db.DiscordMessageEdits.AddRange(
            new DiscordMessageEdit { MessageId = edited, SentAt = sent, Text = "second", ReplacedAt = sent.AddMinutes(10) },
            new DiscordMessageEdit { MessageId = edited, SentAt = sent, Text = "first", ReplacedAt = sent.AddMinutes(5) },
            new DiscordMessageEdit { MessageId = alsoEdited, SentAt = sent, Text = "other", ReplacedAt = sent.AddMinutes(1) });
        await db.SaveChangesAsync(Ct);

        var found = await db.EarlierTextsAsync([edited, alsoEdited, untouched], Ct);

        Assert.Equal(["first", "second"], found[edited].Select(e => e.Text));
        Assert.Equal(sent.AddMinutes(5), found[edited][0].ReplacedAt);
        Assert.Equal(["other"], found[alsoEdited].Select(e => e.Text));
        Assert.False(found.ContainsKey(untouched));
    }

    [Fact]
    public async Task AskingForNoMessages_ReturnsNothing()
    {
        await using var db = _db.NewContext();

        Assert.Empty(await db.EarlierTextsAsync([], Ct));
    }
}
