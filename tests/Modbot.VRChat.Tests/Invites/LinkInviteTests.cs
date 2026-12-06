using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Facts;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;
using Modbot.VRChat.Invites;

namespace Modbot.VRChat.Tests.Invites;

/// <summary>
/// The invite offered when somebody links their Discord account to VRChat: it goes out when the
/// switch is on, and always inside the auto-invite limits.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class LinkInviteTests(PostgresFixture fixture) : AutoInviteTestBase(fixture)
{
    /// <summary>The offer, in its own scope, the way the link page's request makes it.</summary>
    private async Task<LinkInviteResult?> OfferAsync(string userId)
    {
        await using var context = Database.NewContext();

        return await new GroupAutoInvites(
            context,
            new Modbot.Analytics.Giveaways.GiveawayRuleChecker(context, Clock),
            new GroupInvites(Gate, context, Clock),
            new FactWriter(context, Clock),
            new EventPartitionMaintainer(context, Clock),
            Clock).OfferAfterLinkAsync(userId, Ct);
    }

    /// <summary>
    /// The switch on the account linking card. Auto-invites themselves stay off: the two are
    /// separate switches and share only the limits.
    /// </summary>
    private async Task SwitchOnOfferAsync(int againAfterDays = 30)
    {
        await using var context = Database.NewContext();
        var settings = await context.GetSettingsAsync(Ct);

        settings.VRChatSessionUserId = Modbot;
        settings.DiscordLinkOfferGroupInvite = true;
        settings.GroupAutoInviteAgainAfterDays = againAfterDays;

        await context.SaveChangesAsync(Ct);
    }

    private async Task ThrownOutAsync(string userId)
    {
        await using var context = Database.NewContext();
        await new EventPartitionMaintainer(context, Clock).EnsureAsync(Ct);

        await new FactWriter(context, Clock).WriteAsync(
            new FactRecord
            {
                Type = FactType.MemberKicked,
                OccurredAt = Now.AddDays(-30),
                SubjectPlatform = FactPlatform.VRChat,
                SubjectId = userId,
                Source = FactSource.AuditLog,
            },
            Ct);
    }

    [Fact]
    public async Task NothingIsOfferedWhileTheSwitchIsOff()
    {
        Assert.Null(await OfferAsync(Stranger));

        Assert.Empty(VRChat.Groups.InvitedUserIds);
        Assert.Null(await InviteRowAsync(Stranger));
    }

    [Fact]
    public async Task SomebodyWhoLinksIsInvitedToTheGroup()
    {
        await SwitchOnOfferAsync();

        Assert.Equal(LinkInviteResult.Invited, await OfferAsync(Stranger));
        Assert.Equal([Stranger], VRChat.Groups.InvitedUserIds);

        var row = await InviteRowAsync(Stranger);
        Assert.NotNull(row);
        Assert.True(row.Worked);

        // Written down as an auto-invite that followed a link.
        await using var context = Database.NewContext();
        var fact = await context.Events.AsNoTracking()
            .SingleAsync(e => e.Type == FactType.GroupAutoInvited && e.SubjectId == Stranger, Ct);
        Assert.Contains("afterLinking", fact.Data, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheAutoInviteSwitchIsNotNeeded()
    {
        await SwitchOnOfferAsync();

        await using (var context = Database.NewContext())
        {
            Assert.False((await context.GetSettingsAsync(Ct)).GroupAutoInviteEnabled);
        }

        Assert.Equal(LinkInviteResult.Invited, await OfferAsync(Stranger));
    }

    [Fact]
    public async Task SomebodyAlreadyInTheGroupIsToldSoAndNotInvited()
    {
        await AddMemberAsync(Stranger);
        await SwitchOnOfferAsync();

        Assert.Equal(LinkInviteResult.AlreadyInGroup, await OfferAsync(Stranger));
        Assert.Empty(VRChat.Groups.InvitedUserIds);
    }

    [Fact]
    public async Task SomebodyBannedIsNotInvited()
    {
        await AddBanAsync(Stranger);
        await SwitchOnOfferAsync();

        Assert.Equal(LinkInviteResult.NotNow, await OfferAsync(Stranger));
        Assert.Empty(VRChat.Groups.InvitedUserIds);
    }

    [Fact]
    public async Task SomebodyTheGroupHasKickedBeforeIsNotInvited()
    {
        await ThrownOutAsync(Stranger);
        await SwitchOnOfferAsync();

        Assert.Equal(LinkInviteResult.NotNow, await OfferAsync(Stranger));
        Assert.Empty(VRChat.Groups.InvitedUserIds);
    }

    [Fact]
    public async Task TheAccountModbotSignsInAsIsNotInvited()
    {
        await SwitchOnOfferAsync();

        Assert.Equal(LinkInviteResult.NotNow, await OfferAsync(Modbot));
        Assert.Empty(VRChat.Groups.InvitedUserIds);
    }

    [Fact]
    public async Task NoInviteGoesOutLessThanThirtySecondsAfterAnother()
    {
        await SwitchOnOfferAsync();

        Assert.Equal(LinkInviteResult.Invited, await OfferAsync("usr_a"));

        // Skipped, not queued: nothing was sent and nothing was written for this person.
        Clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(LinkInviteResult.NotNow, await OfferAsync("usr_b"));
        Assert.Equal(["usr_a"], VRChat.Groups.InvitedUserIds);
        Assert.Null(await InviteRowAsync("usr_b"));

        Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(LinkInviteResult.Invited, await OfferAsync("usr_b"));
        Assert.Equal(["usr_a", "usr_b"], VRChat.Groups.InvitedUserIds);
    }

    [Fact]
    public async Task TheGapIsSharedWithAutoInvites()
    {
        await AddCompanionAsync();
        await OpenInstanceAsync();
        await AddPersonAsync("usr_a", accountDays: 400);
        await WatchedArrivalAsync("usr_a", Clock.UtcNow.AddMinutes(-10));
        await SwitchOnAsync();
        await SwitchOnOfferAsync();

        // An auto-invite goes out first; the link's offer, seconds later, has to wait its turn.
        Assert.True(await RunAsync());

        Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(LinkInviteResult.NotNow, await OfferAsync(Stranger));
        Assert.Equal(["usr_a"], VRChat.Groups.InvitedUserIds);
    }

    [Fact]
    public async Task SomebodyInvitedRecentlyIsNotInvitedAgainUntilTheWaitHasPassed()
    {
        await SwitchOnOfferAsync(againAfterDays: 1);

        Assert.Equal(LinkInviteResult.Invited, await OfferAsync(Stranger));

        // Well past the thirty seconds, so only the "invite again after" days can be stopping it.
        Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(LinkInviteResult.NotNow, await OfferAsync(Stranger));
        Assert.Single(VRChat.Groups.InvitedUserIds);

        Clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(LinkInviteResult.Invited, await OfferAsync(Stranger));
        Assert.Equal([Stranger, Stranger], VRChat.Groups.InvitedUserIds);
    }

    [Fact]
    public async Task AnInviteVRChatRefusedIsNotNowAndCountsAsAnAttempt()
    {
        await SwitchOnOfferAsync();
        VRChat.Groups.InviteStatus = System.Net.HttpStatusCode.Forbidden;

        Assert.Equal(LinkInviteResult.NotNow, await OfferAsync(Stranger));

        var row = await InviteRowAsync(Stranger);
        Assert.NotNull(row);
        Assert.False(row.Worked);
        Assert.Equal(1, row.Attempts);

        // Not retried, however long it is until they link again.
        Clock.Advance(TimeSpan.FromHours(2));
        VRChat.Groups.InviteStatus = System.Net.HttpStatusCode.OK;

        Assert.Equal(LinkInviteResult.NotNow, await OfferAsync(Stranger));
        Assert.Single(VRChat.Groups.InvitedUserIds);
    }

    [Fact]
    public async Task NothingIsOfferedWithoutAManagedGroup()
    {
        await SwitchOnOfferAsync();

        await using (var context = Database.NewContext())
        {
            (await context.GetSettingsAsync(Ct)).ManagedGroupId = null;
            await context.SaveChangesAsync(Ct);
        }

        Assert.Null(await OfferAsync(Stranger));
        Assert.Empty(VRChat.Groups.InvitedUserIds);
    }
}
