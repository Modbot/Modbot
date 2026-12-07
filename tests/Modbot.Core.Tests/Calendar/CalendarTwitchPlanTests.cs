using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;

namespace Modbot.Core.Tests.Calendar;

/// <summary>
/// Calendar-on-Twitch plan §4.4 and §4.5: what an event is on the schedule, for every kind of repeat and for
/// the dates changed on their own. Pure rules: no Twitch, no clock (the time is passed in).
/// </summary>
public class CalendarTwitchPlanTests
{
    /// <summary>A Saturday.</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan TwoHours = TimeSpan.FromHours(2);

    private static DateTimeOffset At(int month, int day, int hour = 20, int year = 2026) =>
        new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    private static CalendarEvent Event(
        DateTimeOffset startsAt,
        TimeSpan length,
        string repeat = CalendarRepeats.None,
        string zone = "UTC",
        DateOnly? until = null,
        params string[] days)
    {
        var e = CalendarRepeatTests.Event(startsAt, length, repeat, zone, until, days);
        e.Visibility = "public";
        return e;
    }

    /// <summary>Every Wednesday at 20:00 UTC, from 4 November.</summary>
    private static CalendarEvent WeeklyOnWednesdays() =>
        Event(At(11, 4), TwoHours, CalendarRepeats.Weekly, days: ["WE"]);

    /// <summary>Every day at 19:00 UTC for an hour, from 1 December.</summary>
    private static CalendarEvent Daily(DateOnly? until = null) =>
        Event(At(12, 1, 19), TimeSpan.FromHours(1), CalendarRepeats.Daily, until: until);

    private static CalendarTwitchPlan Plan(
        CalendarEvent e, DateTimeOffset? now = null, string? category = null, bool? canMakeSingles = null) =>
        CalendarTwitchPlan.For(e, publishToTwitch: true, now ?? Now, category, canMakeSingles);

    private static CalendarDateChange Change(CalendarEvent e, DateTimeOffset planned) =>
        new() { EventId = e.Id, PlannedStartsAt = planned };

    private static CalendarDateChange Cancel(CalendarEvent e, DateTimeOffset planned)
    {
        var change = Change(e, planned);
        change.Cancelled = true;
        e.DateChanges.Add(change);
        return change;
    }

    // ── Which kind of entry ──────────────────────────────────────────────────────────────

    [Fact]
    public void OnlyAWeeklyEventEveryOneWeekIsMadeOfWeeklyEntries()
    {
        Assert.Equal(CalendarTwitchKind.Weekly, CalendarTwitchPlan.KindOf(WeeklyOnWednesdays()));
        Assert.Equal(CalendarTwitchKind.Single, CalendarTwitchPlan.KindOf(Event(At(12, 10), TwoHours)));
        Assert.Equal(CalendarTwitchKind.Single, CalendarTwitchPlan.KindOf(Daily()));
        Assert.Equal(CalendarTwitchKind.Single, CalendarTwitchPlan.KindOf(Event(At(11, 15), TwoHours, CalendarRepeats.Monthly)));

        var everyOtherWeek = WeeklyOnWednesdays();
        everyOtherWeek.RepeatEvery = 2;
        Assert.Equal(CalendarTwitchKind.Single, CalendarTwitchPlan.KindOf(everyOtherWeek));
    }

    [Fact]
    public void AnEventThatDoesNotGoHasNoEntries()
    {
        var group = Event(At(12, 10), TwoHours);
        group.Visibility = "group";
        var plan = Plan(group);
        Assert.Equal(CalendarTwitchWants.Nothing, plan.Wants);
        Assert.Empty(plan.Entries);

        var unticked = CalendarTwitchPlan.For(Event(At(12, 10), TwoHours), publishToTwitch: false, Now, null, null);
        Assert.Equal(CalendarTwitchWants.Nothing, unticked.Wants);
        Assert.Empty(unticked.Entries);

        var finished = Event(At(12, 10), TwoHours);
        finished.State = CalendarEventStates.Finished;
        var kept = Plan(finished);
        Assert.Equal(CalendarTwitchWants.KeptOnly, kept.Wants);
        Assert.Empty(kept.Entries);
    }

    // ── Non-repeating ────────────────────────────────────────────────────────────────────

    [Fact]
    public void ANonRepeatingEventIsOneSingleEntry()
    {
        var e = Event(At(12, 10, 19), TwoHours);
        e.Title = "Movie night";

        var plan = Plan(e, category: "509658");
        var entry = Assert.Single(plan.Entries);

        Assert.Equal(CalendarTwitchWants.There, plan.Wants);
        Assert.Null(plan.Held);
        Assert.Empty(plan.Dates);
        Assert.Equal(CalendarTwitchKind.Single, entry.Body.Kind);
        Assert.Equal(CalendarTwitchBody.DateKey(At(12, 10, 19)), entry.Body.Key);
        Assert.Equal("Movie night", entry.Body.Title);
        Assert.Equal(At(12, 10, 19), entry.Body.StartsAt);
        Assert.Equal(120, entry.Body.DurationMinutes);
        Assert.Equal("UTC", entry.Body.TimeZone);
        Assert.Equal("509658", entry.Body.CategoryId);
        Assert.Equal(CalendarTwitchState.Active, entry.State);
        Assert.True(entry.CanMake);
    }

    [Fact]
    public void ADateMoreThan28DaysAwayIsNotOnTwitchYet()
    {
        var edge = Event(Now.AddDays(28).AddMinutes(-1), TwoHours);
        Assert.Single(Plan(edge).Entries);

        var beyond = Event(Now.AddDays(28), TwoHours);
        Assert.Empty(Plan(beyond).Entries);
    }

    [Fact]
    public void TheTitleIsCutAt140CharactersInTheEntry()
    {
        var e = Event(At(12, 10), TwoHours);
        e.Title = new string('x', 200);

        var entry = Assert.Single(Plan(e).Entries);
        Assert.Equal(CalendarTwitchBody.LongestTitle, entry.Body.Title.Length);
        Assert.EndsWith("…", entry.Body.Title);
    }

    [Fact]
    public void AnEventOf20MinutesIsSentAs30_AndOneOf25HoursAs1380()
    {
        var short20 = Event(At(12, 10), TimeSpan.FromMinutes(20));
        Assert.Equal(30, Assert.Single(Plan(short20).Entries).Body.DurationMinutes);

        var long25 = Event(At(12, 10), TimeSpan.FromHours(25));
        Assert.Equal(1380, Assert.Single(Plan(long25).Entries).Body.DurationMinutes);

        var weekly20 = Event(At(11, 4), TimeSpan.FromMinutes(20), CalendarRepeats.Weekly, days: ["WE"]);
        Assert.Equal(30, Assert.Single(Plan(weekly20).Entries).Body.DurationMinutes);
    }

    [Fact]
    public void AStartInThePastIsListedButNeverMade()
    {
        // Started an hour ago, still running: it is on the schedule if it was made, but it is not made now.
        var running = Event(Now.AddHours(-1), TwoHours);
        var entry = Assert.Single(Plan(running).Entries);
        Assert.False(entry.CanMake);
        Assert.Equal(CalendarTwitchState.Active, entry.State);

        // Over: nothing is listed.
        var over = Event(Now.AddHours(-5), TwoHours);
        Assert.Empty(Plan(over).Entries);
    }

    [Fact]
    public void ASingleEntryOnAChannelThatCannotMakeThemIsHeldWithASentence()
    {
        var e = Event(At(12, 10), TwoHours);

        var plan = Plan(e, canMakeSingles: false);
        Assert.Empty(plan.Entries);
        Assert.Equal(CalendarTwitchPlan.SinglesNeedAnAffiliate, plan.Held);
        Assert.Equal("Twitch only takes single entries from Affiliates and Partners.", plan.Held);

        Assert.Single(Plan(e, canMakeSingles: true).Entries);

        // Not known: Twitch's own refusal is shown if it comes.
        var unknown = Plan(e, canMakeSingles: null);
        Assert.Single(unknown.Entries);
        Assert.Null(unknown.Held);
    }

    // ── Weekly ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AWeeklyEventOnOneDayIsOneWeeklyEntryStartingAtTheNextDate()
    {
        var e = WeeklyOnWednesdays();
        e.Title = "Movie night";

        var plan = Plan(e, category: "509658");
        var entry = Assert.Single(plan.Entries);

        Assert.Equal(CalendarTwitchKind.Weekly, entry.Body.Kind);
        Assert.Equal("weekly:WE@20:00", entry.Body.Key);
        Assert.Equal("Movie night", entry.Body.Title);
        Assert.Equal(At(12, 9), entry.Body.StartsAt);
        Assert.Equal(120, entry.Body.DurationMinutes);
        Assert.Equal("509658", entry.Body.CategoryId);
        Assert.True(entry.CanMake);
        Assert.Empty(plan.Dates);
        Assert.Null(plan.Held);
    }

    [Fact]
    public void AWeeklyEventOnTwoDaysIsTwoWeeklyEntries_MondayFirst()
    {
        var e = Event(At(11, 4), TwoHours, CalendarRepeats.Weekly, days: ["WE", "MO"]);

        var plan = Plan(e);

        Assert.Equal(["weekly:MO@20:00", "weekly:WE@20:00"], plan.Entries.Select(x => x.Body.Key));
        Assert.Equal([At(12, 7), At(12, 9)], plan.Entries.Select(x => x.Body.StartsAt));
        Assert.All(plan.Entries, x => Assert.Equal(CalendarTwitchKind.Weekly, x.Body.Kind));
    }

    [Fact]
    public void AWeeklyEntryIsTheSameEntryWhenItsNextDateMovesOn()
    {
        var e = WeeklyOnWednesdays();

        var thisWeek = Assert.Single(Plan(e).Entries);
        var nextWeek = Assert.Single(Plan(e, At(12, 10)).Entries);

        Assert.Equal(At(12, 9), thisWeek.Body.StartsAt);
        Assert.Equal(At(12, 16), nextWeek.Body.StartsAt);
        Assert.Equal(thisWeek.Body.Key, nextWeek.Body.Key);
        Assert.Equal(thisWeek.Body.Marker(e.Id), nextWeek.Body.Marker(e.Id));
    }

    [Fact]
    public void ChangingTheTimeOrTheDayOfAWeeklyEventMakesANewEntry_ChangingTheTitleDoesNot()
    {
        var e = WeeklyOnWednesdays();
        e.Title = "Movie night";
        var before = Assert.Single(Plan(e).Entries).Body;

        e.Title = "Games night";
        var retitled = Assert.Single(Plan(e).Entries).Body;
        Assert.Equal(before.Key, retitled.Key);
        Assert.NotEqual(before.Marker(e.Id), retitled.Marker(e.Id));

        e.StartsAt = At(11, 4, 21);
        e.EndsAt = At(11, 4, 21) + TwoHours;
        var later = Assert.Single(Plan(e).Entries).Body;
        Assert.Equal("weekly:WE@21:00", later.Key);

        e.StartsAt = At(11, 5);
        e.EndsAt = At(11, 5) + TwoHours;
        e.RepeatDays = ["TH"];
        var otherDay = Assert.Single(Plan(e).Entries).Body;
        Assert.Equal("weekly:TH@20:00", otherDay.Key);
    }

    [Fact]
    public void AWeeklyEntryStaysOnItsWallClockTimeAcrossTheClocksChanging()
    {
        // Sundays at 20:00 in New York; the clocks go forward on 14 March 2027.
        // 20:00 is 01:00 UTC the next day in winter and 00:00 UTC the next day in summer.
        var e = Event(At(3, 8, 1, 2027), TwoHours, CalendarRepeats.Weekly, "America/New_York", days: ["SU"]);

        var winter = Assert.Single(Plan(e, At(3, 3, 12, 2027)).Entries);
        var beforeChange = Assert.Single(Plan(e, At(3, 9, 12, 2027)).Entries);
        var afterChange = Assert.Single(Plan(e, At(3, 16, 12, 2027)).Entries);

        Assert.Equal("weekly:SU@20:00", winter.Body.Key);
        Assert.Equal("America/New_York", winter.Body.TimeZone);
        Assert.Equal(At(3, 8, 1, 2027), winter.Body.StartsAt);
        Assert.Equal(At(3, 15, 0, 2027), beforeChange.Body.StartsAt);
        Assert.Equal(At(3, 22, 0, 2027), afterChange.Body.StartsAt);

        // The entry is the same one across the change: Twitch keeps it at the wall-clock time itself.
        Assert.Equal(winter.Body.Key, afterChange.Body.Key);
        Assert.Equal(winter.Body.Marker(e.Id), afterChange.Body.Marker(e.Id));
        Assert.Equal(beforeChange.Body.Marker(e.Id), afterChange.Body.Marker(e.Id));
    }

    [Fact]
    public void AWeeklyEntryWithALastDateStaysUntilThatDateHasEnded()
    {
        var e = Event(At(11, 4), TwoHours, CalendarRepeats.Weekly, until: new DateOnly(2026, 12, 9), days: ["WE"]);

        Assert.Single(Plan(e).Entries);

        // The last date is running: it stays, and is not made again.
        var running = Assert.Single(Plan(e, At(12, 9, 21)).Entries);
        Assert.False(running.CanMake);
        Assert.Equal(At(12, 9), running.Body.StartsAt);

        // Over: no longer listed, so the sending loop takes it off.
        Assert.Empty(Plan(e, At(12, 9, 22)).Entries);
    }

    [Fact]
    public void AWeeklyEntryWithANumberOfTimesGoesWhenTheLastOfThemHasEnded()
    {
        var threeTimes = WeeklyOnWednesdays();
        threeTimes.StartsAt = At(11, 18);
        threeTimes.EndsAt = At(11, 18) + TwoHours;
        threeTimes.RepeatTimes = 3;

        // 18 November, 25 November, 2 December: all over by the 5th.
        Assert.Empty(Plan(threeTimes).Entries);

        var fourTimes = WeeklyOnWednesdays();
        fourTimes.StartsAt = At(11, 18);
        fourTimes.EndsAt = At(11, 18) + TwoHours;
        fourTimes.RepeatTimes = 4;

        Assert.Equal(At(12, 9), Assert.Single(Plan(fourTimes).Entries).Body.StartsAt);
        Assert.Empty(Plan(fourTimes, At(12, 9, 22)).Entries);
    }

    [Fact]
    public void ADayThatEndsBeforeTheOtherDaysGoesOnItsOwn()
    {
        // Monday and Wednesday, three times from Wednesday 18 November: Wed 18, Mon 23, Wed 25. Over after the 25th.
        var e = Event(At(11, 18), TwoHours, CalendarRepeats.Weekly, days: ["MO", "WE"]);
        e.RepeatTimes = 3;

        Assert.Empty(Plan(e, At(11, 26)).Entries);

        var onTheMonday = Plan(e, At(11, 19));
        Assert.Equal(["weekly:MO@20:00", "weekly:WE@20:00"], onTheMonday.Entries.Select(x => x.Body.Key));

        var afterTheMonday = Plan(e, At(11, 24));
        Assert.Equal(["weekly:WE@20:00"], afterTheMonday.Entries.Select(x => x.Body.Key));
    }

    [Fact]
    public void AWeeklyEventThatStartsLaterIsListedWithItsFirstDate()
    {
        var e = Event(At(12, 23), TwoHours, CalendarRepeats.Weekly, days: ["WE"]);

        var entry = Assert.Single(Plan(e).Entries);
        Assert.Equal(At(12, 23), entry.Body.StartsAt);
        Assert.True(entry.CanMake);
    }

    [Fact]
    public void AWeeklyEventNeedsNoAffiliate()
    {
        var plan = Plan(WeeklyOnWednesdays(), canMakeSingles: false);

        Assert.Single(plan.Entries);
        Assert.Null(plan.Held);
    }

    // ── Single entries for repeats that are not weekly ───────────────────────────────────

    [Fact]
    public void EveryOtherWeekIsSingleEntriesForTheDatesInThe28Days()
    {
        var e = WeeklyOnWednesdays();
        e.RepeatEvery = 2;

        // 4, 18 November; 2, 16, 30 December: the 16th and the 30th are ahead and start before 2 January.
        var plan = Plan(e);

        Assert.Equal(
            [CalendarTwitchBody.DateKey(At(12, 16)), CalendarTwitchBody.DateKey(At(12, 30))],
            plan.Entries.Select(x => x.Body.Key));
        Assert.All(plan.Entries, x => Assert.Equal(CalendarTwitchKind.Single, x.Body.Kind));
    }

    [Fact]
    public void ADailyEventIsOneSingleEntryForEachOfTheNext28Days()
    {
        var plan = Plan(Daily());

        Assert.Equal(28, plan.Entries.Count);
        Assert.Equal(At(12, 5, 19), plan.Entries[0].Body.StartsAt);
        Assert.Equal(At(1, 1, 19, 2027), plan.Entries[^1].Body.StartsAt);
        Assert.All(plan.Entries, x => Assert.Equal(60, x.Body.DurationMinutes));
    }

    [Fact]
    public void AMonthlyEventIsTheDatesInTheNext28DaysOnly()
    {
        var e = Event(At(11, 15, 19), TwoHours, CalendarRepeats.Monthly);

        var entry = Assert.Single(Plan(e).Entries);
        Assert.Equal(At(12, 15, 19), entry.Body.StartsAt);
    }

    [Fact]
    public void ADailyEventWithALastDateStopsAtIt()
    {
        var plan = Plan(Daily(until: new DateOnly(2026, 12, 7)));

        Assert.Equal([At(12, 5, 19), At(12, 6, 19), At(12, 7, 19)], plan.Entries.Select(x => x.Body.StartsAt));
    }

    // ── A date changed on its own: single entries ────────────────────────────────────────

    [Fact]
    public void ACancelledDateOfSingleEntriesIsListedCancelled()
    {
        var e = Daily(until: new DateOnly(2026, 12, 8));
        Cancel(e, At(12, 7, 19));

        var plan = Plan(e);

        Assert.Equal(
            [CalendarTwitchState.Active, CalendarTwitchState.Active, CalendarTwitchState.Cancelled, CalendarTwitchState.Active],
            plan.Entries.Select(x => x.State));
        Assert.Equal(CalendarTwitchBody.DateKey(At(12, 7, 19)), plan.Entries[2].Body.Key);
        Assert.False(plan.Entries[2].CanMake);
    }

    [Fact]
    public void ACancelledDateStaysMarkedForADayAfterItEnds()
    {
        var e = Daily(until: new DateOnly(2026, 12, 8));

        // 4 December ended at 20:00, within the day before "now"; 3 December ended too long ago.
        Cancel(e, At(12, 4, 19));
        Cancel(e, At(12, 3, 19));

        var plan = Plan(e);

        Assert.Equal(CalendarTwitchState.Cancelled, plan.Entries[0].State);
        Assert.Equal(CalendarTwitchBody.DateKey(At(12, 4, 19)), plan.Entries[0].Body.Key);
        Assert.DoesNotContain(plan.Entries, x => x.Body.Key == CalendarTwitchBody.DateKey(At(12, 3, 19)));
    }

    [Fact]
    public void AMovedDateOfSingleEntriesKeepsItsKeyAndTakesItsNewTimeAndTitle()
    {
        var e = Daily(until: new DateOnly(2026, 12, 7));
        var moved = Change(e, At(12, 6, 19));
        moved.StartsAt = At(12, 6, 21);
        moved.EndsAt = At(12, 6, 23);
        moved.Title = "Late show";
        e.DateChanges.Add(moved);

        var entry = Assert.Single(Plan(e).Entries, x => x.Body.Key == CalendarTwitchBody.DateKey(At(12, 6, 19)));

        Assert.Equal(At(12, 6, 21), entry.Body.StartsAt);
        Assert.Equal(120, entry.Body.DurationMinutes);
        Assert.Equal("Late show", entry.Body.Title);
        Assert.Equal(3, Plan(e).Entries.Count);
    }

    [Fact]
    public void ACancelledSingleEventIsMarkedCancelledAndGoesADayAfterItsDate()
    {
        var e = Event(At(12, 10, 19), TwoHours);
        e.State = CalendarEventStates.Cancelled;

        var plan = Plan(e);
        var entry = Assert.Single(plan.Entries);

        Assert.Equal(CalendarTwitchWants.There, plan.Wants);
        Assert.Equal(CalendarTwitchState.Cancelled, entry.State);
        Assert.False(entry.CanMake);

        var after = Plan(e, e.EndsAt + CalendarTwitch.KeepCancelledFor);
        Assert.Equal(CalendarTwitchWants.Nothing, after.Wants);
        Assert.Empty(after.Entries);
    }

    [Fact]
    public void ACancelledDailyEventIsCancelledUpToTheDateItWasCancelledOnAndNotAfter()
    {
        var e = Daily();
        e.State = CalendarEventStates.Cancelled;
        e.OccurrenceStartsAt = At(12, 7, 19);

        var plan = Plan(e);

        Assert.Equal(CalendarTwitchWants.There, plan.Wants);
        Assert.Equal(
            [At(12, 4, 19), At(12, 5, 19), At(12, 6, 19), At(12, 7, 19)],
            plan.Entries.Select(x => x.Body.StartsAt));
        Assert.All(plan.Entries, x => Assert.Equal(CalendarTwitchState.Cancelled, x.State));
    }

    [Fact]
    public void ACancelledWeeklyEventHasNoEntries_ItsEntriesAreTakenOffAtOnce()
    {
        var e = WeeklyOnWednesdays();
        e.State = CalendarEventStates.Cancelled;
        e.OccurrenceStartsAt = At(12, 9);

        var plan = Plan(e);

        Assert.Equal(CalendarTwitchWants.Nothing, plan.Wants);
        Assert.Empty(plan.Entries);
    }

    // ── A date changed on its own: weekly entries (§4.5) ─────────────────────────────────

    [Fact]
    public void ACancelledDateThatIsTheNextOneIsCancelledNow()
    {
        var e = WeeklyOnWednesdays();
        Cancel(e, At(12, 9));

        var plan = Plan(e);

        var date = Assert.Single(plan.Dates);
        Assert.Equal(CalendarTwitchDateAction.CancelNext, date.Action);
        Assert.Equal(At(12, 9), date.PlannedStartsAt);
        Assert.Equal("weekly:WE@20:00", date.WeeklyKey);
        Assert.Null(date.Held);
        Assert.Single(plan.Entries);
    }

    [Fact]
    public void ACancelledDateThatIsNotTheNextOneWaitsForTwitch()
    {
        var e = WeeklyOnWednesdays();
        Cancel(e, At(12, 16));

        var date = Assert.Single(Plan(e).Dates);

        Assert.Equal(CalendarTwitchDateAction.Wait, date.Action);
        Assert.Equal("Waiting for Twitch", CalendarTwitchPlan.WaitingForTwitch);

        // A week later it is the next one: it is cancelled then.
        var later = Assert.Single(Plan(e, At(12, 10)).Dates);
        Assert.Equal(CalendarTwitchDateAction.CancelNext, later.Action);
    }

    [Fact]
    public void TwoCancelledWeeksInARowAreCancelledOneAtATime()
    {
        var e = WeeklyOnWednesdays();
        Cancel(e, At(12, 9));
        Cancel(e, At(12, 16));

        var dates = Plan(e).Dates;

        Assert.Equal([CalendarTwitchDateAction.CancelNext, CalendarTwitchDateAction.Wait], dates.Select(d => d.Action));
        Assert.Equal([At(12, 9), At(12, 16)], dates.Select(d => d.PlannedStartsAt));
    }

    [Fact]
    public void ACancelledDateIsWaitedForOnItsOwnDayOnly()
    {
        var twoDays = Event(At(11, 4), TwoHours, CalendarRepeats.Weekly, days: ["MO", "WE"]);

        // The Wednesday after next, while the Monday's next date comes first: each day is its own entry.
        Cancel(twoDays, At(12, 16));

        var date = Assert.Single(Plan(twoDays).Dates);
        Assert.Equal(CalendarTwitchDateAction.Wait, date.Action);
        Assert.Equal("weekly:WE@20:00", date.WeeklyKey);

        var monday = Event(At(11, 4), TwoHours, CalendarRepeats.Weekly, days: ["MO", "WE"]);
        Cancel(monday, At(12, 7));

        var next = Assert.Single(Plan(monday).Dates);
        Assert.Equal(CalendarTwitchDateAction.CancelNext, next.Action);
        Assert.Equal("weekly:MO@20:00", next.WeeklyKey);
    }

    [Fact]
    public void ACancelledDateThatHasStartedOrIsNotADateNeedsNothing()
    {
        var past = WeeklyOnWednesdays();
        Cancel(past, At(12, 2));
        Assert.Empty(Plan(past).Dates);

        var running = WeeklyOnWednesdays();
        Cancel(running, At(12, 9));
        Assert.Empty(Plan(running, At(12, 9, 21)).Dates);

        var notADate = WeeklyOnWednesdays();
        Cancel(notADate, At(12, 10));
        Assert.Empty(Plan(notADate).Dates);
    }

    [Fact]
    public void AMovedDateIsASingleEntryOfItsOwnAndItsWeeksDateWaits()
    {
        var e = WeeklyOnWednesdays();
        var moved = Change(e, At(12, 16));
        moved.StartsAt = At(12, 17, 21);
        moved.EndsAt = At(12, 17, 23);
        e.DateChanges.Add(moved);

        var plan = Plan(e, canMakeSingles: true);

        var weekly = Assert.Single(plan.Entries, x => x.Body.Kind == CalendarTwitchKind.Weekly);
        var single = Assert.Single(plan.Entries, x => x.Body.Kind == CalendarTwitchKind.Single);
        Assert.Equal(At(12, 9), weekly.Body.StartsAt);
        Assert.Equal(CalendarTwitchBody.DateKey(At(12, 16)), single.Body.Key);
        Assert.Equal(At(12, 17, 21), single.Body.StartsAt);
        Assert.Equal(120, single.Body.DurationMinutes);

        var date = Assert.Single(plan.Dates);
        Assert.Equal(CalendarTwitchDateAction.Wait, date.Action);
        Assert.Equal(At(12, 16), date.PlannedStartsAt);
    }

    [Fact]
    public void AMovedDateThatIsTheNextOneHasItsWeeksDateCancelledNow()
    {
        var e = WeeklyOnWednesdays();
        var moved = Change(e, At(12, 9));
        moved.StartsAt = At(12, 10, 20);
        moved.EndsAt = At(12, 10, 22);
        e.DateChanges.Add(moved);

        var plan = Plan(e);

        Assert.Equal(2, plan.Entries.Count);
        Assert.Equal(CalendarTwitchDateAction.CancelNext, Assert.Single(plan.Dates).Action);
    }

    [Fact]
    public void AMovedDateOnAChannelThatCannotMakeSingleEntriesIsHeld()
    {
        var e = WeeklyOnWednesdays();
        var moved = Change(e, At(12, 16));
        moved.StartsAt = At(12, 17, 21);
        moved.EndsAt = At(12, 17, 23);
        e.DateChanges.Add(moved);

        var plan = Plan(e, canMakeSingles: false);

        var only = Assert.Single(plan.Entries);
        Assert.Equal(CalendarTwitchKind.Weekly, only.Body.Kind);

        var date = Assert.Single(plan.Dates);
        Assert.Equal(CalendarTwitchDateAction.Held, date.Action);
        Assert.Equal("Twitch can't change one date of a weekly entry.", date.Held);
        Assert.Equal(CalendarTwitchPlan.CannotChangeADate, date.Held);
        Assert.Null(plan.Held);
    }

    [Fact]
    public void ADateGivenOnlyItsOwnWordsChangesNothingOnTwitch()
    {
        var e = WeeklyOnWednesdays();
        var words = Change(e, At(12, 16));
        words.Title = "Special night";
        words.Description = "Different words";
        e.DateChanges.Add(words);

        var plan = Plan(e, canMakeSingles: true);

        Assert.Empty(plan.Dates);
        var entry = Assert.Single(plan.Entries);
        Assert.NotEqual("Special night", entry.Body.Title);
    }

    [Fact]
    public void ADateChangeOfAPastDateNeedsNothing()
    {
        var e = WeeklyOnWednesdays();
        var moved = Change(e, At(12, 2));
        moved.StartsAt = At(12, 3, 20);
        moved.EndsAt = At(12, 3, 22);
        e.DateChanges.Add(moved);

        var plan = Plan(e, canMakeSingles: false);

        Assert.Empty(plan.Dates);
        Assert.Single(plan.Entries);
    }
}
