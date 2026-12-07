using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;

namespace Modbot.Core.Tests.Calendar;

/// <summary>Calendar-on-Twitch plan §4.3: which events go to the Twitch schedule, and when Twitch counts as set up.</summary>
public class CalendarTwitchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static Settings Ready() => new()
    {
        Id = 1,
        TwitchClientId = "client",
        TwitchClientSecretEncrypted = "sealed",
        TwitchChannelLogin = "ourgroup",
        TwitchChannelId = "1234",
        TwitchCheckedAt = Now,
    };

    private static CalendarEvent Event(string repeat = CalendarRepeats.None)
    {
        var e = CalendarRepeatTests.Event(new DateTimeOffset(2026, 12, 10, 19, 0, 0, TimeSpan.Zero), TimeSpan.FromHours(2), repeat);
        e.Visibility = "public";
        return e;
    }

    [Fact]
    public void SetUpNeedsCredentialsACheckAndTheOwnersSignIn()
    {
        Assert.True(CalendarTwitch.SetUp(Ready(), signedIn: true));
        Assert.False(CalendarTwitch.SetUp(Ready(), signedIn: false));

        var notChecked = Ready();
        notChecked.TwitchCheckedAt = null;
        Assert.False(CalendarTwitch.SetUp(notChecked, signedIn: true));

        var refused = Ready();
        refused.TwitchProblem = "Twitch did not accept the client id or secret.";
        Assert.False(CalendarTwitch.SetUp(refused, signedIn: true));

        var noSecret = Ready();
        noSecret.TwitchClientSecretEncrypted = null;
        Assert.False(CalendarTwitch.SetUp(noSecret, signedIn: true));
    }

    [Fact]
    public void ReadyIsSetUpWithTheSwitchOn_AndNotWhileRemoving()
    {
        Assert.True(CalendarTwitch.Ready(Ready(), signedIn: true, scheduleOn: true, removing: false));
        Assert.False(CalendarTwitch.Ready(Ready(), signedIn: true, scheduleOn: false, removing: false));
        Assert.False(CalendarTwitch.Ready(Ready(), signedIn: true, scheduleOn: true, removing: true));
        Assert.False(CalendarTwitch.Ready(Ready(), signedIn: false, scheduleOn: true, removing: false));
    }

    [Fact]
    public void AMembersOnlyEventNeverGoes()
    {
        var group = Event();
        group.Visibility = "group";
        Assert.True(CalendarTwitch.MembersOnly(group));
        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(group, publishToTwitch: true, Now));

        var someRoles = Event();
        someRoles.VRChatRoleIds = ["grol_staff"];
        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(someRoles, publishToTwitch: true, Now));
    }

    [Fact]
    public void ANewEventIsTickedWhenTwitchIsSetUpAndEveryoneMaySeeIt()
    {
        Assert.True(CalendarTwitch.TicksByDefault(Ready(), signedIn: true, Event()));
        Assert.False(CalendarTwitch.TicksByDefault(Ready(), signedIn: false, Event()));

        var group = Event();
        group.Visibility = "group";
        Assert.False(CalendarTwitch.TicksByDefault(Ready(), signedIn: true, group));

        var notChecked = Ready();
        notChecked.TwitchCheckedAt = null;
        Assert.False(CalendarTwitch.TicksByDefault(notChecked, signedIn: true, Event()));
    }

    [Fact]
    public void LiveEventsGo_FinishedOnesStay_DraftsDeletedAndUntickedOnesDoNot()
    {
        var e = Event();
        Assert.Equal(CalendarTwitchWants.There, CalendarTwitch.WantsOf(e, true, Now));
        Assert.True(CalendarTwitch.Wants(e, true, Ready(), signedIn: true, scheduleOn: true, removing: false, Now));
        Assert.False(CalendarTwitch.Wants(e, true, Ready(), signedIn: true, scheduleOn: false, removing: false, Now));

        e.State = CalendarEventStates.Open;
        Assert.Equal(CalendarTwitchWants.There, CalendarTwitch.WantsOf(e, true, Now));

        e.State = CalendarEventStates.Finished;
        Assert.Equal(CalendarTwitchWants.KeptOnly, CalendarTwitch.WantsOf(e, true, Now.AddDays(30)));

        e.State = CalendarEventStates.Draft;
        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(e, true, Now));

        e.State = CalendarEventStates.Scheduled;
        e.DeletedAt = Now;
        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(e, true, Now));

        e.DeletedAt = null;
        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(e, publishToTwitch: false, Now));
    }

    [Fact]
    public void ACancelledSingleEventStaysMarkedUntilADayAfterItsDateEnds()
    {
        var e = Event();
        e.State = CalendarEventStates.Cancelled;

        var until = e.EndsAt + CalendarTwitch.KeepCancelledFor;

        Assert.Equal(until, CalendarTwitch.KeptUntil(e));
        Assert.Equal(CalendarTwitchWants.There, CalendarTwitch.WantsOf(e, true, until.AddMinutes(-1)));
        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(e, true, until));
    }

    [Fact]
    public void ACancelledWeeklyEventIsTakenOffAtOnce()
    {
        var e = Event(CalendarRepeats.Weekly);
        e.State = CalendarEventStates.Cancelled;

        Assert.Equal(CalendarTwitchWants.Nothing, CalendarTwitch.WantsOf(e, true, e.StartsAt));
    }
}
