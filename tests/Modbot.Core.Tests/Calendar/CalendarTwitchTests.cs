using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;

namespace Modbot.Core.Tests.Calendar;

/// <summary>Twitch schedule plan §4.3 and §4.4: which events go to Twitch, and what an entry is sent as.</summary>
public class CalendarTwitchTests
{
    private static readonly DateTimeOffset Sep20 = new(2026, 9, 20, 19, 0, 0, TimeSpan.Zero);

    internal static CalendarTwitchSettings Ready(CalendarTwitchChannelKind kind = CalendarTwitchChannelKind.Unknown, string? category = null) =>
        new(HasClient: true, ChannelChecked: true, SignedIn: true, SignInProblem: false, ScheduleOn: true, Removing: false, kind, category);

    private static CalendarEvent Event()
    {
        var e = CalendarRepeatTests.Event(Sep20, TimeSpan.FromHours(2));
        e.Visibility = "public";
        return e;
    }

    [Fact]
    public void SetUpNeedsAClientACheckedChannelAndAnOwnerWhoSignedIn()
    {
        Assert.True(CalendarTwitch.SetUp(Ready()));

        Assert.False(CalendarTwitch.SetUp(Ready() with { HasClient = false }));
        Assert.False(CalendarTwitch.SetUp(Ready() with { ChannelChecked = false }));
        Assert.False(CalendarTwitch.SetUp(Ready() with { SignedIn = false }));
        Assert.False(CalendarTwitch.SetUp(Ready() with { SignInProblem = true }));
    }

    [Fact]
    public void ReadyIsSetUpWithTheSwitchOn_AndNotWhileRemoving()
    {
        Assert.True(CalendarTwitch.Ready(Ready()));
        Assert.False(CalendarTwitch.Ready(Ready() with { ScheduleOn = false }));
        Assert.False(CalendarTwitch.Ready(Ready() with { Removing = true }));
    }

    [Fact]
    public void AMembersOnlyEventNeverGoes()
    {
        var group = Event();
        group.Visibility = "group";
        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(group, true, Sep20));
        Assert.False(CalendarTwitch.Wants(group, true, Ready(), Sep20));

        var someRoles = Event();
        someRoles.VRChatRoleIds = ["grol_staff"];
        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(someRoles, true, Sep20));
    }

    [Fact]
    public void ANewEventIsTickedByDefaultOnlyWhenTwitchIsSetUpAndEveryoneMaySeeIt()
    {
        Assert.True(CalendarTwitch.TicksByDefault(Ready(), Event()));

        var group = Event();
        group.Visibility = "group";
        Assert.False(CalendarTwitch.TicksByDefault(Ready(), group));

        Assert.False(CalendarTwitch.TicksByDefault(Ready() with { SignedIn = false }, Event()));
    }

    [Fact]
    public void TheSettingsRowIsReadIntoTheSameRules()
    {
        var row = new Settings
        {
            TwitchClientId = "client",
            TwitchClientSecretEncrypted = "sealed",
            TwitchCheckedAt = Sep20,
            TwitchUserTokenEncrypted = "sealed",
            TwitchChannelKind = "affiliate",
            TwitchScheduleOn = true,
            TwitchScheduleCategoryId = "509658",
        };

        var read = CalendarTwitchSettings.Of(row);
        Assert.Equal(CalendarTwitchChannelKind.Affiliate, read.ChannelKind);
        Assert.Equal("509658", read.CategoryId);
        Assert.True(CalendarTwitch.SetUp(row));
        Assert.True(CalendarTwitch.Ready(row));
        Assert.True(CalendarTwitch.TicksByDefault(row, Event()));

        row.TwitchScheduleOn = false;
        Assert.True(CalendarTwitch.SetUp(row));
        Assert.False(CalendarTwitch.Ready(row));

        row.TwitchScheduleOn = true;
        row.TwitchScheduleRemoving = true;
        Assert.False(CalendarTwitch.Ready(row));

        row.TwitchScheduleProblem = "Sign in again.";
        Assert.False(CalendarTwitch.SetUp(row));
        Assert.False(CalendarTwitch.TicksByDefault(row, Event()));
    }

    [Fact]
    public void LiveEventsGo_FinishedOnesStay_DraftsDeletedAndUntickedOnesDoNot()
    {
        var e = Event();
        Assert.Equal(CalendarTwitchWants.There, CalendarTwitch.WantsOf(e, true, Sep20));
        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(e, false, Sep20));

        e.State = CalendarEventStates.Finished;
        Assert.Equal(CalendarTwitchWants.KeptOnly, CalendarTwitch.WantsOf(e, true, Sep20.AddDays(30)));

        e.State = CalendarEventStates.Draft;
        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(e, true, Sep20));

        e.State = CalendarEventStates.Scheduled;
        e.DeletedAt = Sep20;
        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(e, true, Sep20));
    }

    [Fact]
    public void ACancelledEventStaysUntilADayAfterItsDateEnds()
    {
        var e = Event();
        e.State = CalendarEventStates.Cancelled;

        var until = e.EndsAt + CalendarTwitch.KeepCancelledFor;

        Assert.Equal(until, CalendarTwitch.KeptUntil(e));
        Assert.Equal(CalendarTwitchWants.KeptOnly, CalendarTwitch.WantsOf(e, true, until.AddMinutes(-1)));
        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(e, true, until));
    }

    [Fact]
    public void ATitleOver140CharactersIsCutWithAnEllipsis_AndAShortOneIsLeftAlone()
    {
        var long150 = new string('a', 150);
        var cut = CalendarTwitchBody.TitleOf(long150);

        Assert.Equal(140, cut.Length);
        Assert.EndsWith("…", cut);

        var exactly140 = new string('b', 140);
        Assert.Equal(exactly140, CalendarTwitchBody.TitleOf(exactly140));
        Assert.Equal("Movie night", CalendarTwitchBody.TitleOf("  Movie night "));
    }

    [Fact]
    public void ACutNeverSplitsAPairOfCharacters()
    {
        // 138 letters, then a character that takes two places (positions 138 and 139): keeping 139 would split it.
        var title = new string('a', 138) + "\U0001F600" + "tail";
        var cut = CalendarTwitchBody.TitleOf(title);

        Assert.Equal(new string('a', 138) + "…", cut);
    }

    [Theory]
    [InlineData(20, 30)]
    [InlineData(30, 30)]
    [InlineData(90, 90)]
    [InlineData(1380, 1380)]
    [InlineData(1500, 1380)]
    public void TheLengthIsWithinTwitchsThirtyToThirteenEighty(int eventMinutes, int sent) =>
        Assert.Equal(sent, CalendarTwitchBody.MinutesOf(TimeSpan.FromMinutes(eventMinutes)));

    [Fact]
    public void AnEntryHasTheStartInUtcTheEventsZoneAndTheCategory()
    {
        var e = CalendarRepeatTests.Event(Sep20, TimeSpan.FromMinutes(20), timeZone: "Europe/London");
        var body = CalendarTwitchBody.For(
            e, new CalendarOccurrence(e.StartsAt, e.EndsAt), CalendarTwitchEntryKind.Single, "single:x", e.Title, " 509658 ");

        Assert.Equal("2026-09-20T19:00:00Z", body.StartTime);
        Assert.Equal("Europe/London", body.TimeZone);
        Assert.Equal("509658", body.CategoryId);
        Assert.Equal(30, body.Minutes);
    }

    [Fact]
    public void TheMarkerChangesWithWhatIsSent_AndAWeeklyOnesIgnoresItsStart()
    {
        var e = Event();
        var occurrence = new CalendarOccurrence(e.StartsAt, e.EndsAt);

        var single = CalendarTwitchBody.For(e, occurrence, CalendarTwitchEntryKind.Single, "single:x", "Title", null);
        var later = single with { StartsAt = single.StartsAt.AddDays(1) };
        Assert.NotEqual(single.Fingerprint(), later.Fingerprint());
        Assert.NotEqual(single.Fingerprint(), (single with { Title = "Other" }).Fingerprint());
        Assert.NotEqual(single.Fingerprint(), (single with { Cancelled = true }).Fingerprint());

        var weekly = CalendarTwitchBody.For(e, occurrence, CalendarTwitchEntryKind.Weekly, "weekly:SU:19:00", "Title", null);
        var nextWeek = weekly with { StartsAt = weekly.StartsAt.AddDays(7) };
        Assert.Equal(weekly.Fingerprint(), nextWeek.Fingerprint());
        Assert.NotEqual(weekly.Fingerprint(), (weekly with { Minutes = 60 }).Fingerprint());
    }
}
