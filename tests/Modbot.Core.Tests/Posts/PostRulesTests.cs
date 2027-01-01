using Modbot.Core.Data.Entities;
using Modbot.Core.Posts;

namespace Modbot.Core.Tests.Posts;

/// <summary>
/// The shared sending rules (posts design §3.4): what is due, what holds a site, how late is too
/// late (decision 5), the hourly cap, and which lists a post is in (§2.3).
/// </summary>
public class PostRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 3, 18, 0, 0, TimeSpan.Zero);

    private static (Post Post, PostDestination Destination) Scheduled(DateTimeOffset sendAt, DateTimeOffset? waitingSince = null)
    {
        var destination = new PostDestination
        {
            Id = Guid.NewGuid(),
            Network = PostNetworks.Discord,
            Target = "222",
            State = PostDestinationStates.Waiting,
            UpdatedAt = waitingSince ?? sendAt - TimeSpan.FromDays(1),
        };

        var post = new Post
        {
            Id = Guid.NewGuid(),
            Text = "Movie night",
            Status = PostStatuses.Scheduled,
            SendAt = sendAt,
            Destinations = [destination],
        };

        destination.PostId = post.Id;
        return (post, destination);
    }

    [Fact]
    public void APostIsDueOnceItsTimeHasCome()
    {
        var (post, destination) = Scheduled(Now + TimeSpan.FromMinutes(5));
        Assert.False(PostRules.IsDue(post, destination, Now));

        Assert.True(PostRules.IsDue(post, destination, Now + TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void ADraftOrACancelledPostIsNeverDue()
    {
        var (post, destination) = Scheduled(Now - TimeSpan.FromMinutes(1));

        post.Status = PostStatuses.Draft;
        Assert.False(PostRules.IsDue(post, destination, Now));

        post.Status = PostStatuses.Cancelled;
        Assert.False(PostRules.IsDue(post, destination, Now));
    }

    [Fact]
    public void OnlyAWaitingDestinationIsDue()
    {
        var (post, destination) = Scheduled(Now - TimeSpan.FromMinutes(1));

        foreach (var state in new[] { PostDestinationStates.Sending, PostDestinationStates.Checking, PostDestinationStates.Posted, PostDestinationStates.Failed })
        {
            destination.State = state;
            Assert.False(PostRules.IsDue(post, destination, Now));
        }
    }

    [Fact]
    public void UpToAnHourLateIsStillSent_LaterThanThatIsNot()
    {
        var (post, destination) = Scheduled(Now - TimeSpan.FromMinutes(59));
        Assert.False(PostRules.IsLate(post, destination, Now));

        post.SendAt = Now - TimeSpan.FromMinutes(61);
        Assert.True(PostRules.IsLate(post, destination, Now));
    }

    [Fact]
    public void AReminderSentAtTheStartIsStaleAfterFifteenMinutes()
    {
        var starts = Now;
        var (post, destination) = Scheduled(starts);
        post.Kind = PostKinds.EventDate;
        post.DateStartsAt = starts;

        Assert.Equal(TimeSpan.FromMinutes(15), PostRules.AtStartLateLimit);
        Assert.Equal(TimeSpan.FromMinutes(15), PostRules.LateLimitFor(post));
        Assert.False(PostRules.IsLate(post, destination, starts + TimeSpan.FromMinutes(14)));
        Assert.True(PostRules.IsLate(post, destination, starts + TimeSpan.FromMinutes(16)));
    }

    [Fact]
    public void AReminderSentBeforeTheStartKeepsTheHour()
    {
        var starts = Now;
        var (post, destination) = Scheduled(starts - TimeSpan.FromHours(1));
        post.Kind = PostKinds.EventDate;
        post.DateStartsAt = starts;

        Assert.Equal(PostRules.LateLimit, PostRules.LateLimitFor(post));
        Assert.False(PostRules.IsLate(post, destination, starts - TimeSpan.FromMinutes(1)));
    }

    [Theory]
    [InlineData(PostKinds.Announced)]
    [InlineData(PostKinds.Cancelled)]
    public void AnAnnouncementOrACancelledPostKeepsTheHour(string kind)
    {
        var (post, _) = Scheduled(Now);
        post.Kind = kind;
        post.DateStartsAt = Now;

        Assert.Equal(PostRules.LateLimit, PostRules.LateLimitFor(post));
    }

    [Fact]
    public void ATwitchLivePostIsStillStaleAfterFifteenMinutes()
    {
        var (post, _) = Scheduled(Now);
        post.Kind = PostKinds.TwitchLive;
        post.DateStartsAt = Now;

        Assert.Equal(PostRules.TwitchLiveLateLimit, PostRules.LateLimitFor(post));
        Assert.Equal(TimeSpan.FromMinutes(15), PostRules.LateLimitFor(PostKinds.TwitchLive, Now, null));
    }

    [Fact]
    public void AnEventDateWithNoStartOrSendTimeKeepsTheHour()
    {
        Assert.Equal(PostRules.LateLimit, PostRules.LateLimitFor(PostKinds.EventDate, null, Now));
        Assert.Equal(PostRules.LateLimit, PostRules.LateLimitFor(PostKinds.EventDate, Now, null));
        Assert.Equal(PostRules.LateLimit, PostRules.LateLimitFor(null, null, null));
    }

    [Fact]
    public void TryAgainOrPostNowStartsTheHourAgain()
    {
        // Due two hours ago, but a person sent it on its way a minute ago.
        var (post, destination) = Scheduled(Now - TimeSpan.FromHours(2), waitingSince: Now - TimeSpan.FromMinutes(1));

        Assert.False(PostRules.IsLate(post, destination, Now));
    }

    [Fact]
    public void PauseHoldsEverySite()
    {
        var sites = new PostSites(Paused: true, DiscordOn: true, DiscordSetUp: true);

        Assert.Equal(PostHolds.Paused, sites.HoldFor(PostNetworks.Discord));
        Assert.Equal(PostHolds.Paused, sites.HoldFor(PostNetworks.VRChat));
    }

    [Fact]
    public void DiscordOffOrNotSetUpHoldsDiscord()
    {
        Assert.Equal(PostHolds.Off, new PostSites(false, DiscordOn: false, DiscordSetUp: true).HoldFor(PostNetworks.Discord));
        Assert.Equal(PostHolds.NotSetUp, new PostSites(false, DiscordOn: true, DiscordSetUp: false).HoldFor(PostNetworks.Discord));
        Assert.Null(new PostSites(false, DiscordOn: true, DiscordSetUp: true).HoldFor(PostNetworks.Discord));
    }

    [Fact]
    public void ASiteNotBuiltYetIsNeverSetUp()
    {
        // Bluesky used to be the example; 75c2bf17 built it, so it has its own switch and rule now
        // (next test). A network name the code has no case for stands in for the next site.
        var sites = new PostSites(false, true, true, VRChatOn: true, VRChatSetUp: true, BlueskyOn: true, BlueskySetUp: true);

        Assert.Equal(PostHolds.NotSetUp, sites.HoldFor("mastodon"));
    }

    [Fact]
    public void BlueskyOffOrNotSetUpHoldsBlueskyOnly()
    {
        Assert.Equal(PostHolds.Off, new PostSites(false, true, true, BlueskyOn: false, BlueskySetUp: true).HoldFor(PostNetworks.Bluesky));
        Assert.Equal(PostHolds.NotSetUp, new PostSites(false, true, true, BlueskyOn: true, BlueskySetUp: false).HoldFor(PostNetworks.Bluesky));
        Assert.Null(new PostSites(false, true, true, BlueskyOn: true, BlueskySetUp: true).HoldFor(PostNetworks.Bluesky));

        // Bluesky's switch says nothing about Discord or VRChat.
        Assert.Null(new PostSites(false, true, true, VRChatOn: true, VRChatSetUp: true, BlueskyOn: false, BlueskySetUp: false).HoldFor(PostNetworks.VRChat));
    }

    [Fact]
    public void VRChatOffOrNotSetUpHoldsVRChatOnly()
    {
        Assert.Equal(PostHolds.Off, new PostSites(false, true, true, VRChatOn: false, VRChatSetUp: true).HoldFor(PostNetworks.VRChat));
        Assert.Equal(PostHolds.NotSetUp, new PostSites(false, true, true, VRChatOn: true, VRChatSetUp: false).HoldFor(PostNetworks.VRChat));
        Assert.Null(new PostSites(false, true, true, VRChatOn: true, VRChatSetUp: true).HoldFor(PostNetworks.VRChat));

        // Discord's switch says nothing about VRChat, and the other way round.
        Assert.Null(new PostSites(false, DiscordOn: false, DiscordSetUp: false, VRChatOn: true, VRChatSetUp: true).HoldFor(PostNetworks.VRChat));
        Assert.Null(new PostSites(false, DiscordOn: true, DiscordSetUp: true, VRChatOn: false, VRChatSetUp: false).HoldFor(PostNetworks.Discord));
    }

    [Fact]
    public void VRChatIsReadyWithAGroupAndAnAccount()
    {
        var settings = new Settings
        {
            ManagedGroupId = "grp_test",
            VRChatUsername = "modbot",
            VRChatPasswordEncrypted = "sealed",
        };

        Assert.True(PostSites.VRChatReady(settings));
        Assert.False(PostSites.VRChatReady(null));
        Assert.False(PostSites.VRChatReady(new Settings { VRChatUsername = "modbot", VRChatPasswordEncrypted = "sealed" }));
        Assert.False(PostSites.VRChatReady(new Settings { ManagedGroupId = "grp_test" }));
    }

    [Fact]
    public void TheHourlyCapStopsTheEleventh()
    {
        Assert.True(PostRules.UnderHourlyCap(PostRules.PerSitePerHour - 1));
        Assert.False(PostRules.UnderHourlyCap(PostRules.PerSitePerHour));
    }

    [Fact]
    public void AWaitingDestinationShowsWhyItWaits()
    {
        var (_, destination) = Scheduled(Now);

        Assert.Equal(PostHolds.Paused, PostRules.Shown(destination, new PostSites(true, true, true)));
        Assert.Equal(PostHolds.Off, PostRules.Shown(destination, new PostSites(false, false, true)));
        Assert.Equal(PostDestinationStates.Waiting, PostRules.Shown(destination, new PostSites(false, true, true)));

        destination.State = PostDestinationStates.Checking;
        Assert.Equal(PostDestinationStates.Sending, PostRules.Shown(destination, new PostSites(true, true, true)));
    }

    [Fact]
    public void TheListsFollowTheDestinations()
    {
        var (post, destination) = Scheduled(Now);
        Assert.Equal([PostLists.Scheduled], PostRules.ListsOf(post));

        destination.State = PostDestinationStates.Posted;
        Assert.Equal([PostLists.Sent], PostRules.ListsOf(post));

        destination.State = PostDestinationStates.Failed;
        Assert.Equal([PostLists.Failed], PostRules.ListsOf(post));

        post.Status = PostStatuses.Draft;
        Assert.Equal([PostLists.Drafts], PostRules.ListsOf(post));

        post.Status = PostStatuses.Cancelled;
        Assert.Equal([PostLists.Cancelled], PostRules.ListsOf(post));
    }

    [Fact]
    public void APostFailedOnOneSiteAndWaitingOnAnotherIsInBothLists()
    {
        var (post, destination) = Scheduled(Now);
        destination.State = PostDestinationStates.Failed;
        post.Destinations.Add(new PostDestination { Network = PostNetworks.VRChat, State = PostDestinationStates.Waiting });

        Assert.Equal([PostLists.Scheduled, PostLists.Failed], PostRules.ListsOf(post));
    }

    [Fact]
    public void AWholePostCannotBeChangedWhileItIsBeingSent()
    {
        var (post, destination) = Scheduled(Now);
        Assert.Null(PostRules.CannotEdit(post));

        destination.State = PostDestinationStates.Sending;
        Assert.Equal(PostRules.BeingSent, PostRules.CannotEdit(post));

        destination.State = PostDestinationStates.Checking;
        Assert.Equal(PostRules.BeingSent, PostRules.CannotEdit(post));

        destination.State = PostDestinationStates.Posted;
        Assert.NotNull(PostRules.CannotEdit(post));

        destination.State = PostDestinationStates.Failed;
        destination.MayBeSent = true;
        Assert.NotNull(PostRules.CannotEdit(post));

        destination.MayBeSent = false;
        Assert.Null(PostRules.CannotEdit(post));
    }

    [Fact]
    public void TryAgainLooksFirstWhenTheSiteMayHaveThePost()
    {
        var (post, destination) = Scheduled(Now - TimeSpan.FromHours(3));
        destination.State = PostDestinationStates.Failed;
        destination.MayBeSent = true;
        var version = post.Version;

        PostChanges.TryAgain(post, destination, Now);

        Assert.Equal(PostDestinationStates.Checking, destination.State);
        Assert.True(destination.SendIfMissing);
        Assert.Equal(Now, destination.CheckAt);
        Assert.Equal(version + 1, post.Version);
    }

    [Fact]
    public void TryAgainAfterAClearRefusalWaitsToBeSent_AndIsNotLate()
    {
        var (post, destination) = Scheduled(Now - TimeSpan.FromHours(3));
        destination.State = PostDestinationStates.Failed;
        destination.Error = "Missing Permissions";

        PostChanges.TryAgain(post, destination, Now);

        Assert.Equal(PostDestinationStates.Waiting, destination.State);
        Assert.Null(destination.Error);
        Assert.False(PostRules.IsLate(post, destination, Now));
    }

    [Fact]
    public void CancelSkipsWhatHasNotGone_AndKeepsWhatMayBeOnTheSite()
    {
        var (post, destination) = Scheduled(Now + TimeSpan.FromHours(1));
        var maybe = new PostDestination { Network = PostNetworks.VRChat, State = PostDestinationStates.Failed, MayBeSent = true };
        post.Destinations.Add(maybe);

        PostChanges.Cancel(post, Now);

        Assert.Equal(PostStatuses.Cancelled, post.Status);
        Assert.Equal(PostDestinationStates.Skipped, destination.State);
        Assert.Equal(PostDestinationStates.Failed, maybe.State);
    }

    [Fact]
    public void PostNowSendsAtOnce_AndPutsALateOneBackToWaiting()
    {
        var (post, destination) = Scheduled(Now - TimeSpan.FromHours(3));
        destination.State = PostDestinationStates.Failed;
        destination.Error = PostRules.NotSentOnTime;

        PostChanges.SendNow(post, Now);

        Assert.Equal(Now, post.SendAt);
        Assert.Equal(PostDestinationStates.Waiting, destination.State);
        Assert.True(PostRules.IsDue(post, destination, Now));
        Assert.False(PostRules.IsLate(post, destination, Now));
    }

    [Fact]
    public void ADiscordIdSaysWhenItWasMade()
    {
        var at = new DateTimeOffset(2026, 10, 3, 18, 0, 0, 123, TimeSpan.Zero);

        Assert.Equal(at, PostRules.DiscordTimeOf(PostRules.DiscordIdAt(at)));
        Assert.Null(PostRules.DiscordTimeOf("not an id"));
        Assert.Null(PostRules.DiscordTimeOf(null));
    }

    [Fact]
    public void TheLookReadsFromADiscordIdMadeFromTheTime()
    {
        // Discord's own example: 175928847299117063 was made at 2016-04-30 11:18:25.796 UTC.
        var at = DateTimeOffset.FromUnixTimeMilliseconds(1462015105796);
        var id = ulong.Parse(PostRules.DiscordIdAt(at), System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(175928847299117063UL >> 22, id >> 22);
        Assert.Equal(0UL, id & ((1UL << 22) - 1));
    }
}
