using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;

namespace Modbot.Core.Tests.Calendar;

/// <summary>Twitch schedule plan §4.4 to §4.6: which entries an event has, and the table for one date of a weekly entry.</summary>
public class CalendarTwitchPlannerTests
{
    // Sunday 20 September 2026, 19:00 UTC.
    private static readonly DateTimeOffset Sep20 = new(2026, 9, 20, 19, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Sep21 = new(2026, 9, 21, 0, 0, 0, TimeSpan.Zero);

    private static CalendarEvent Event(
        DateTimeOffset startsAt,
        TimeSpan length,
        string repeat = CalendarRepeats.None,
        string timeZone = "UTC",
        DateOnly? until = null,
        params string[] days)
    {
        var e = CalendarRepeatTests.Event(startsAt, length, repeat, timeZone, until, days);
        e.Visibility = "public";
        return e;
    }

    private static CalendarEvent WeeklySunday()
    {
        var e = Event(Sep20, TimeSpan.FromHours(2), CalendarRepeats.Weekly, days: ["SU"]);
        return e;
    }

    private static CalendarTwitchPlan Plan(CalendarEvent e, DateTimeOffset now, CalendarTwitchSettings? settings = null) =>
        CalendarTwitchPlanner.Plan(e, true, settings ?? CalendarTwitchTests.Ready(), now);

    [Fact]
    public void ANonRepeatingEventIsOneSingleEntryWhenItStartsWithin28Days()
    {
        var e = Event(Sep20.AddDays(3), TimeSpan.FromHours(2));

        var plan = Plan(e, Sep21);

        Assert.Equal(CalendarTwitchMode.Sync, plan.Mode);
        var entry = Assert.Single(plan.Entries);
        Assert.Equal(CalendarTwitchEntryKind.Single, entry.Body.Kind);
        Assert.Equal(Sep20.AddDays(3), entry.Body.StartsAt);
        Assert.Equal(120, entry.Body.Minutes);
        Assert.False(entry.Started);
        Assert.Equal("Event", entry.Body.Title);
    }

    [Fact]
    public void ADateMoreThan28DaysAwayIsNotOnTwitchYet()
    {
        var e = Event(Sep21.AddDays(29), TimeSpan.FromHours(2));

        Assert.Empty(Plan(e, Sep21).Entries);
    }

    [Fact]
    public void AnEventThatAlreadyStartedIsMarkedStartedSoItIsNeverMade()
    {
        var e = Event(Sep20, TimeSpan.FromHours(2));

        var entry = Assert.Single(Plan(e, Sep20.AddHours(1)).Entries);

        Assert.True(entry.Started);
    }

    [Fact]
    public void AWeeklyEventOnOneDayIsOneWeeklyEntryStartingAtItsNextDate()
    {
        var plan = Plan(WeeklySunday(), Sep21);

        var entry = Assert.Single(plan.Entries);
        Assert.Equal(CalendarTwitchEntryKind.Weekly, entry.Body.Kind);
        Assert.Equal("weekly:SU:19:00", entry.Slot);
        Assert.Equal(Sep20.AddDays(7), entry.Body.StartsAt);
        Assert.False(entry.Started);
        Assert.Empty(plan.Dates);
    }

    [Fact]
    public void AWeeklyEventOnTwoDaysIsOneWeeklyEntryPerDay()
    {
        // Monday 21 September 2026, 18:00.
        var e = Event(new DateTimeOffset(2026, 9, 21, 18, 0, 0, TimeSpan.Zero), TimeSpan.FromHours(1), CalendarRepeats.Weekly, days: ["MO", "TH"]);

        var plan = Plan(e, new DateTimeOffset(2026, 9, 22, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(["weekly:TH:18:00", "weekly:MO:18:00"], plan.Entries.Select(x => x.Slot));
        Assert.Equal(
            [new DateTimeOffset(2026, 9, 24, 18, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 9, 28, 18, 0, 0, TimeSpan.Zero)],
            plan.Entries.Select(x => x.Body.StartsAt));
        Assert.All(plan.Entries, x => Assert.Equal(CalendarTwitchEntryKind.Weekly, x.Body.Kind));
    }

    [Fact]
    public void AWeeklyEntryKeepsItsMarkerAsTheWeeksGoBy()
    {
        var e = WeeklySunday();

        var now = Assert.Single(Plan(e, Sep21).Entries).Body.Fingerprint();
        var later = Assert.Single(Plan(e, Sep21.AddDays(14)).Entries).Body.Fingerprint();

        Assert.Equal(now, later);
    }

    [Fact]
    public void ANewTimeIsAnotherSlotAndANewTitleOrLengthIsTheSameSlotWithAnotherMarker()
    {
        var e = WeeklySunday();
        var before = Assert.Single(Plan(e, Sep21).Entries);

        e.Title = "New title";
        e.EndsAt = e.StartsAt.AddHours(3);
        var edited = Assert.Single(Plan(e, Sep21).Entries);
        Assert.Equal(before.Slot, edited.Slot);
        Assert.NotEqual(before.Body.Fingerprint(), edited.Body.Fingerprint());
        Assert.Equal(180, edited.Body.Minutes);

        var moved = WeeklySunday();
        moved.StartsAt = Sep20.AddHours(1);
        moved.EndsAt = moved.StartsAt.AddHours(2);
        Assert.NotEqual(before.Slot, Assert.Single(Plan(moved, Sep21).Entries).Slot);
    }

    [Fact]
    public void EveryOtherWeekIsSingleEntries()
    {
        var e = WeeklySunday();
        e.RepeatEvery = 2;

        var plan = Plan(e, Sep20.AddHours(-1));

        Assert.Equal([Sep20, Sep20.AddDays(14)], plan.Entries.Select(x => x.Body.StartsAt));
        Assert.All(plan.Entries, x => Assert.Equal(CalendarTwitchEntryKind.Single, x.Body.Kind));
    }

    [Fact]
    public void ADailyEventIsSingleEntriesForTheNext28Days()
    {
        var e = Event(Sep20, TimeSpan.FromHours(1), CalendarRepeats.Daily);

        var plan = Plan(e, Sep20.AddHours(-1));

        Assert.Equal(28, plan.Entries.Count);
        Assert.Equal(Sep20.AddDays(27), plan.Entries[^1].Body.StartsAt);
        Assert.All(plan.Entries, x => Assert.Equal(CalendarTwitchEntryKind.Single, x.Body.Kind));
    }

    [Fact]
    public void AMonthlyEventIsASingleEntryWhenItsDateIsWithin28Days()
    {
        var e = Event(Sep20, TimeSpan.FromHours(1), CalendarRepeats.Monthly);

        var entry = Assert.Single(Plan(e, Sep20.AddDays(5)).Entries);

        Assert.Equal(new DateTimeOffset(2026, 10, 20, 19, 0, 0, TimeSpan.Zero), entry.Body.StartsAt);
        Assert.Equal(CalendarTwitchEntryKind.Single, entry.Body.Kind);
    }

    [Fact]
    public void ADailyEventWithANumberOfTimesHasOnlyThoseDates()
    {
        var e = Event(Sep20, TimeSpan.FromHours(1), CalendarRepeats.Daily);
        e.RepeatTimes = 3;

        Assert.Equal(3, Plan(e, Sep20.AddHours(-1)).Entries.Count);
    }

    [Fact]
    public void AWeeklyEntryIsDeletedOnceTheLastDateOfAnEndedSeriesHasEnded()
    {
        var withUntil = WeeklySunday();
        withUntil.RepeatUntil = new DateOnly(2026, 9, 27);

        var withTimes = WeeklySunday();
        withTimes.RepeatTimes = 2;

        foreach (var e in new[] { withUntil, withTimes })
        {
            // The second date runs 27 September 19:00 to 21:00.
            Assert.Equal(CalendarTwitchMode.Sync, Plan(e, Sep20.AddDays(7).AddHours(1)).Mode);
            Assert.Equal(CalendarTwitchMode.Remove, Plan(e, Sep20.AddDays(7).AddHours(2)).Mode);
        }

        Assert.Null(CalendarTwitchPlanner.SeriesEndsAt(WeeklySunday()));
    }

    [Fact]
    public void ACancelledDateOfAWeeklyEntryIsCancelledOnlyWhenItIsTheNextOne()
    {
        var e = WeeklySunday();
        e.DateChanges.Add(new CalendarDateChange { PlannedStartsAt = Sep20.AddDays(7), Cancelled = true });
        e.DateChanges.Add(new CalendarDateChange { PlannedStartsAt = Sep20.AddDays(14), Cancelled = true });

        var plan = Plan(e, Sep21);

        Assert.Equal(CalendarTwitchMode.Sync, plan.Mode);
        Assert.Equal(CalendarTwitchDateAction.CancelNow, plan.Dates[0].Action);
        Assert.Null(plan.Dates[0].Message);
        Assert.Equal(CalendarTwitchDateAction.Waiting, plan.Dates[1].Action);
        Assert.Equal("Waiting for Twitch", plan.Dates[1].Message);
        Assert.Equal("weekly:SU:19:00", plan.Dates[1].Slot);
        Assert.Single(plan.Entries);

        // The week after the first went by, the second is the next one.
        var later = Plan(e, Sep20.AddDays(8));
        Assert.Equal(CalendarTwitchDateAction.CancelNow, Assert.Single(later.Dates).Action);
    }

    [Fact]
    public void ACancelledDateThatAlreadyStartedNeedsNothing()
    {
        var e = WeeklySunday();
        e.DateChanges.Add(new CalendarDateChange { PlannedStartsAt = Sep20, Cancelled = true });

        Assert.Empty(Plan(e, Sep20.AddHours(1)).Dates);
    }

    [Fact]
    public void AMovedDateOfAWeeklyEntryIsASingleEntryAndTheWeeksWeeklyDateIsCancelled()
    {
        var planned = Sep20.AddDays(7);
        var e = WeeklySunday();
        e.DateChanges.Add(new CalendarDateChange
        {
            PlannedStartsAt = planned,
            StartsAt = planned.AddDays(1),
            EndsAt = planned.AddDays(1).AddHours(2),
        });

        var plan = Plan(e, Sep21, CalendarTwitchTests.Ready(CalendarTwitchChannelKind.Affiliate));

        Assert.Equal(["weekly:SU:19:00", "single:20260927T190000Z"], plan.Entries.Select(x => x.Slot));
        Assert.Equal(planned.AddDays(1), plan.Entries[1].Body.StartsAt);
        Assert.Equal(CalendarTwitchDateAction.CancelNow, Assert.Single(plan.Dates).Action);
    }

    [Fact]
    public void AMovedDateOfAWeeklyEntryIsHeldWhenTheChannelCannotMakeSingleEntries()
    {
        var planned = Sep20.AddDays(7);
        var e = WeeklySunday();
        e.DateChanges.Add(new CalendarDateChange { PlannedStartsAt = planned, StartsAt = planned.AddDays(1), EndsAt = planned.AddDays(1).AddHours(2) });

        var plan = Plan(e, Sep21, CalendarTwitchTests.Ready(CalendarTwitchChannelKind.Neither));

        var date = Assert.Single(plan.Dates);
        Assert.Equal(CalendarTwitchDateAction.Held, date.Action);
        Assert.Equal("Twitch can't change one date of a weekly entry.", date.Message);
        Assert.Equal(CalendarTwitchEntryKind.Weekly, Assert.Single(plan.Entries).Body.Kind);
    }

    [Fact]
    public void ADateWithOnlyItsOwnTitleChangesNothingOnAWeeklyEntry()
    {
        var e = WeeklySunday();
        e.DateChanges.Add(new CalendarDateChange { PlannedStartsAt = Sep20.AddDays(7), Title = "Special" });

        var plan = Plan(e, Sep21);

        Assert.Empty(plan.Dates);
        Assert.Equal("Event", Assert.Single(plan.Entries).Body.Title);
    }

    [Fact]
    public void ACancelledAndAMovedDateOfSingleEntriesAreOwnEntries()
    {
        var e = Event(Sep20, TimeSpan.FromHours(1), CalendarRepeats.Daily);
        e.DateChanges.Add(new CalendarDateChange { PlannedStartsAt = Sep20.AddDays(2), Cancelled = true });
        e.DateChanges.Add(new CalendarDateChange { PlannedStartsAt = Sep20.AddDays(3), StartsAt = Sep20.AddDays(3).AddHours(2), EndsAt = Sep20.AddDays(3).AddHours(3) });

        var plan = Plan(e, Sep21);

        var cancelled = plan.Entries.Single(x => x.Slot == "single:20260922T190000Z");
        Assert.True(cancelled.Body.Cancelled);
        Assert.Equal(1, plan.Entries.Count(x => x.Body.Cancelled));

        var moved = plan.Entries.Single(x => x.Slot == "single:20260923T190000Z");
        Assert.Equal(Sep20.AddDays(3).AddHours(2), moved.Body.StartsAt);
        Assert.False(moved.Body.Cancelled);
    }

    [Fact]
    public void ADateChangesWithTheClocksButKeepsItsWallClockTime()
    {
        // 20:00 in London on Sunday 18 October 2026 is 19:00 UTC; the clocks go back on 25 October.
        var e = Event(new DateTimeOffset(2026, 10, 18, 19, 0, 0, TimeSpan.Zero), TimeSpan.FromHours(2), CalendarRepeats.Weekly, "Europe/London", days: ["SU"]);

        var weekly = Assert.Single(Plan(e, new DateTimeOffset(2026, 10, 19, 0, 0, 0, TimeSpan.Zero)).Entries);
        Assert.Equal("weekly:SU:20:00", weekly.Slot);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 20, 0, 0, TimeSpan.Zero), weekly.Body.StartsAt);
        Assert.Equal("Europe/London", weekly.Body.TimeZone);

        e.RepeatEvery = 2;
        var singles = Plan(e, new DateTimeOffset(2026, 10, 18, 0, 0, 0, TimeSpan.Zero)).Entries;
        Assert.Equal(new DateTimeOffset(2026, 10, 18, 19, 0, 0, TimeSpan.Zero), singles[0].Body.StartsAt);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 20, 0, 0, TimeSpan.Zero), singles[1].Body.StartsAt);
    }

    [Fact]
    public void AShortEventIsSentAs30MinutesAndALongOneAs1380()
    {
        var shortOne = Event(Sep20.AddDays(1), TimeSpan.FromMinutes(20));
        var longOne = Event(Sep20.AddDays(1), TimeSpan.FromHours(25));

        Assert.Equal(30, Assert.Single(Plan(shortOne, Sep21).Entries).Body.Minutes);
        Assert.Equal(1380, Assert.Single(Plan(longOne, Sep21).Entries).Body.Minutes);
    }

    [Fact]
    public void TheCategoryAndADatesOwnTitleGoOnASingleEntry()
    {
        var e = Event(Sep20, TimeSpan.FromHours(1), CalendarRepeats.Daily);
        e.DateChanges.Add(new CalendarDateChange { PlannedStartsAt = Sep20.AddDays(2), Title = "Special" });

        var plan = Plan(e, Sep21, CalendarTwitchTests.Ready(category: "509658"));

        Assert.All(plan.Entries, x => Assert.Equal("509658", x.Body.CategoryId));
        Assert.Equal("Special", plan.Entries.Single(x => x.Slot == "single:20260922T190000Z").Body.Title);
    }

    [Fact]
    public void ACancelledSingleEventIsKeptCancelledForADayAndThenRemoved()
    {
        var e = Event(Sep20.AddDays(3), TimeSpan.FromHours(2));
        e.State = CalendarEventStates.Cancelled;

        var plan = Plan(e, Sep21);
        Assert.Equal(CalendarTwitchMode.Sync, plan.Mode);
        Assert.True(Assert.Single(plan.Entries).Body.Cancelled);

        Assert.Equal(CalendarTwitchMode.Remove, Plan(e, e.EndsAt.AddDays(1)).Mode);
    }

    [Fact]
    public void ACancelledOrFinishedWeeklyEventIsDeletedAtOnce()
    {
        var cancelled = WeeklySunday();
        cancelled.State = CalendarEventStates.Cancelled;
        Assert.Equal(CalendarTwitchMode.Remove, Plan(cancelled, Sep21).Mode);

        var finished = WeeklySunday();
        finished.State = CalendarEventStates.Finished;
        Assert.Equal(CalendarTwitchMode.Remove, Plan(finished, Sep21).Mode);
    }

    [Fact]
    public void AFinishedSingleEventIsLeftAlone()
    {
        var e = Event(Sep20, TimeSpan.FromHours(2));
        e.State = CalendarEventStates.Finished;

        var plan = Plan(e, Sep21);

        Assert.Equal(CalendarTwitchMode.Keep, plan.Mode);
        Assert.Empty(plan.Entries);
    }

    [Fact]
    public void AnUntickedMembersOnlyOrDeletedEventIsRemoved()
    {
        var e = Event(Sep20.AddDays(3), TimeSpan.FromHours(2));
        Assert.Equal(CalendarTwitchMode.Remove, CalendarTwitchPlanner.Plan(e, false, CalendarTwitchTests.Ready(), Sep21).Mode);

        e.Visibility = "group";
        Assert.Equal(CalendarTwitchMode.Remove, Plan(e, Sep21).Mode);

        e.Visibility = "public";
        e.DeletedAt = Sep21;
        Assert.Equal(CalendarTwitchMode.Remove, Plan(e, Sep21).Mode);
    }

    [Fact]
    public void ASingleEntryIsNotSentWhenTheChannelIsNeitherAnAffiliateNorAPartner()
    {
        var e = Event(Sep20.AddDays(3), TimeSpan.FromHours(2));

        var plan = Plan(e, Sep21, CalendarTwitchTests.Ready(CalendarTwitchChannelKind.Neither));

        Assert.Equal(CalendarTwitchMode.Keep, plan.Mode);
        Assert.Empty(plan.Entries);
        Assert.Equal("Twitch only takes single entries from Affiliates and Partners.", plan.Problem);
    }

    [Fact]
    public void ACancelledSingleEventOnAChannelWithoutSinglesStillGoesToTheCancelPlan()
    {
        var e = Event(Sep20.AddDays(3), TimeSpan.FromHours(2));
        e.State = CalendarEventStates.Cancelled;

        var plan = Plan(e, Sep21, CalendarTwitchTests.Ready(CalendarTwitchChannelKind.Neither));

        Assert.Equal(CalendarTwitchMode.Sync, plan.Mode);
        Assert.Null(plan.Problem);
    }

    [Fact]
    public void AnUnknownChannelKindStillTriesSingleEntries()
    {
        var e = Event(Sep20.AddDays(3), TimeSpan.FromHours(2));

        Assert.Single(Plan(e, Sep21, CalendarTwitchTests.Ready(CalendarTwitchChannelKind.Unknown)).Entries);
    }
}
