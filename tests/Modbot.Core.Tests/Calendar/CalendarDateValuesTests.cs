using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;

namespace Modbot.Core.Tests.Calendar;

/// <summary>
/// One date of a repeating event with values of its own: the event as it is on that date, which words win,
/// and that only differences are kept.
/// </summary>
public class CalendarDateValuesTests
{
    private static readonly DateTimeOffset Sep20 = new(2026, 9, 20, 19, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Sep27 = new(2026, 9, 27, 19, 0, 0, TimeSpan.Zero);

    private static CalendarEvent Series()
    {
        var e = CalendarRepeatTests.Event(Sep20, TimeSpan.FromHours(2), CalendarRepeats.Weekly, "Europe/London", null, "SU");
        e.Title = "Movie night";
        e.Description = "Every week";
        e.Region = "us";
        e.Tags = ["movies"];
        e.MentionRoleId = "111";
        e.PublishToVRChat = true;
        e.NotifyMembers = true;
        e.WorldListId = Guid.CreateVersion7();
        return e;
    }

    private static CalendarDateChange Change(CalendarEvent e, DateTimeOffset planned) => new()
    {
        Id = Guid.CreateVersion7(),
        EventId = e.Id,
        PlannedStartsAt = planned,
    };

    [Fact]
    public void EveryFieldAnOwnValueStandsForExistsOnTheEventWithTheSameType()
    {
        foreach (var field in CalendarDateValues.Fields)
            Assert.Equal(field.Event.PropertyType, field.Own.PropertyType.GetGenericArguments()[0]);
    }

    [Fact]
    public void ADateWithNoChangeIsTheSeriesAsOneDate()
    {
        var series = Series();

        var onDate = CalendarDateValues.EventOn(series, null);

        Assert.Equal(CalendarRepeats.None, onDate.Repeat);
        Assert.Equal(series.StartsAt, onDate.StartsAt);
        Assert.Equal(series.EndsAt, onDate.EndsAt);
        Assert.Equal("Movie night", onDate.Title);
        Assert.Equal(["movies"], onDate.Tags);
        Assert.Equal(CalendarRepeats.Weekly, series.Repeat);
    }

    [Fact]
    public void TheDatesOwnTimesAreUsedAndThePlannedOnesWhenItHasNone()
    {
        var series = Series();
        var change = Change(series, Sep27);

        var planned = CalendarDateValues.EventOn(series, change);

        Assert.Equal(Sep27, planned.StartsAt);
        Assert.Equal(Sep27 + TimeSpan.FromHours(2), planned.EndsAt);

        change.StartsAt = Sep27.AddHours(1);
        change.EndsAt = Sep27.AddHours(4);

        var moved = CalendarDateValues.EventOn(series, change);

        Assert.Equal(Sep27.AddHours(1), moved.StartsAt);
        Assert.Equal(Sep27.AddHours(4), moved.EndsAt);
    }

    [Fact]
    public void AnOwnValueReplacesTheSeriesAndTheRestFollowsTheSeries()
    {
        var series = Series();
        var change = Change(series, Sep27);
        change.OwnValues = new CalendarDateOwnValues
        {
            Region = new("eu"),
            Tags = new(["quiz"]),
        };

        var onDate = CalendarDateValues.EventOn(series, change);

        Assert.Equal("eu", onDate.Region);
        Assert.Equal(["quiz"], onDate.Tags);
        Assert.Equal("111", onDate.MentionRoleId);

        // Later edits of the series reach what the date did not change.
        series.MentionRoleId = "222";
        series.Region = "jp";

        onDate = CalendarDateValues.EventOn(series, change);

        Assert.Equal("222", onDate.MentionRoleId);
        Assert.Equal("eu", onDate.Region);
    }

    [Fact]
    public void AnOwnValueThatIsNullSaysNone()
    {
        var series = Series();
        var change = Change(series, Sep27);
        change.OwnValues = new CalendarDateOwnValues { MentionRoleId = new(null) };

        Assert.Null(CalendarDateValues.EventOn(series, change).MentionRoleId);
        Assert.Equal("111", series.MentionRoleId);

        var stored = CalendarDateValues.Read(CalendarDateValues.Write(change.OwnValues));

        Assert.NotNull(stored);
        Assert.NotNull(stored.MentionRoleId);
        Assert.Null(stored.MentionRoleId.Value);
        Assert.Null(stored.Region);
    }

    [Fact]
    public void ADateWithItsOwnWorldComesFromNoList()
    {
        var series = Series();
        series.WorldId = "wrld_series";
        var change = Change(series, Sep27);
        change.OwnValues = new CalendarDateOwnValues { WorldId = new("wrld_date") };

        var onDate = CalendarDateValues.EventOn(series, change);

        Assert.Equal("wrld_date", onDate.WorldId);
        Assert.Null(onDate.WorldListId);
        Assert.NotNull(series.WorldListId);
    }

    [Fact]
    public void EditingTheCopyNeverEditsTheSeries()
    {
        var series = Series();

        var onDate = CalendarDateValues.EventOn(series, null);
        onDate.Tags.Add("other");
        onDate.Title = "Changed";

        Assert.Equal(["movies"], series.Tags);
        Assert.Equal("Movie night", series.Title);
    }

    [Fact]
    public void TheWordsGoInTheOrderOwnSiteWordsThenTheDatesWordsThenTheSeriesSiteWordsThenTheSharedWords()
    {
        var series = Series();
        series.VRChatTitle = "Series VRChat";
        series.DiscordTitle = "Series Discord";
        series.GoogleTitle = "Series Google";
        series.VRChatDescription = "Series VRChat words";
        var change = Change(series, Sep27);

        // Nothing of its own: the series' site words, then the shared ones.
        var plain = CalendarDateValues.EventOn(series, change);
        Assert.Equal("Series VRChat", CalendarSiteText.Title(plain, CalendarSite.VRChat));
        Assert.Equal("Movie night", CalendarSiteText.Title(plain, CalendarSite.Bluesky));
        Assert.Equal("Series VRChat words", CalendarSiteText.Description(plain, CalendarSite.VRChat));
        Assert.Equal("Every week", CalendarSiteText.Description(plain, CalendarSite.Discord));

        // The date's own title: every site says it, whatever the series' site words are.
        change.Title = "Date title";
        change.Description = "Date words";
        var worded = CalendarDateValues.EventOn(series, change);
        Assert.Equal("Date title", CalendarSiteText.Title(worded, CalendarSite.VRChat));
        Assert.Equal("Date title", CalendarSiteText.Title(worded, CalendarSite.Discord));
        Assert.Equal("Date title", CalendarSiteText.Title(worded, CalendarSite.Google));
        Assert.Equal("Date words", CalendarSiteText.Description(worded, CalendarSite.VRChat));

        // A site's own word for the date beats the date's all-sites words, for that site only.
        change.OwnValues = new CalendarDateOwnValues { DiscordTitle = new("Date Discord") };
        var siteWorded = CalendarDateValues.EventOn(series, change);
        Assert.Equal("Date Discord", CalendarSiteText.Title(siteWorded, CalendarSite.Discord));
        Assert.Equal("Date title", CalendarSiteText.Title(siteWorded, CalendarSite.Google));
        Assert.Equal("Date title", CalendarSiteText.Title(siteWorded, CalendarSite.VRChat));
        Assert.Equal("Series Discord", series.DiscordTitle);

        // A site's own word saying "the shared words" drops the series' site word, and with no all-sites title
        // the shared words are the series'.
        change.Title = null;
        change.OwnValues = new CalendarDateOwnValues { VRChatTitle = new(null) };
        var shared = CalendarDateValues.EventOn(series, change);
        Assert.Equal("Movie night", CalendarSiteText.Title(shared, CalendarSite.VRChat));
        Assert.Equal("Series Discord", CalendarSiteText.Title(shared, CalendarSite.Discord));
    }

    [Fact]
    public void OnlyTheDifferencesAreKept()
    {
        var series = Series();
        var effective = CalendarDateValues.EventOn(series, null);

        Assert.Null(CalendarDateValues.OwnValuesOf(series, effective));

        effective.Region = "eu";
        effective.Tags = ["movies"];
        effective.MentionRoleId = null;
        effective.AutoOpen = true;

        var own = CalendarDateValues.OwnValuesOf(series, effective);

        Assert.NotNull(own);
        Assert.Equal("eu", own.Region?.Value);
        Assert.NotNull(own.MentionRoleId);
        Assert.Null(own.MentionRoleId.Value);
        Assert.True(own.AutoOpen?.Value);
        Assert.Null(own.Tags);
        Assert.Null(own.Category);
        Assert.Null(own.VRChatTitle);
        Assert.Null(own.OpenMinutesBefore);
    }

    [Fact]
    public void AListThatReadsTheSameIsNotAChangeAndOneInAnotherOrderIs()
    {
        var series = Series();
        series.Languages = ["en", "de"];
        var effective = CalendarDateValues.EventOn(series, null);
        effective.Languages = ["en", "de"];

        Assert.Null(CalendarDateValues.OwnValuesOf(series, effective));

        effective.Languages = ["de", "en"];

        Assert.NotNull(CalendarDateValues.OwnValuesOf(series, effective)?.Languages);
    }

    [Fact]
    public void TheDatesAllSitesWordsAreNotCountedAsSiteWordsOfItsOwn()
    {
        var series = Series();
        series.GoogleTitle = "Series Google";
        var change = Change(series, Sep27);
        change.Title = "Date title";

        var effective = CalendarDateValues.EventOn(series, change);

        Assert.Null(CalendarDateValues.OwnValuesOf(series, effective, change));
    }

    [Fact]
    public void WhatTheDateCannotDifferInIsNotAnOwnValue()
    {
        var names = CalendarDateValues.Fields.Select(f => f.Name).ToHashSet();

        foreach (var cannot in new[]
        {
            nameof(CalendarEvent.Repeat), nameof(CalendarEvent.RepeatDays), nameof(CalendarEvent.RepeatEvery),
            nameof(CalendarEvent.RepeatUntil), nameof(CalendarEvent.RepeatTimes), nameof(CalendarEvent.TimeZone),
            nameof(CalendarEvent.NotifyMembers), nameof(CalendarEvent.PublishToVRChat), nameof(CalendarEvent.PublishToDiscord),
            nameof(CalendarEvent.PostToChannel), nameof(CalendarEvent.PublishToGoogle), nameof(CalendarEvent.PublishToBluesky),
            nameof(CalendarEvent.Categories), nameof(CalendarEvent.WorldListId), nameof(CalendarEvent.State),
        })
        {
            Assert.DoesNotContain(cannot, names);
        }
    }

    [Fact]
    public void OwnValuesWriteOutOnlyWhatTheyHoldAndNothingIsNothing()
    {
        Assert.Null(CalendarDateValues.Write(null));
        Assert.Null(CalendarDateValues.Write(new CalendarDateOwnValues()));
        Assert.Null(CalendarDateValues.Read(null));
        Assert.Null(CalendarDateValues.Read("{}"));
        Assert.Null(CalendarDateValues.Read("not json"));

        var own = new CalendarDateOwnValues
        {
            CoverPictureId = new(Guid.CreateVersion7()),
            BlueskyPictures = new([new BlueskyPostPicture(Guid.CreateVersion7(), "alt")]),
            PostColour = new(0x112233),
        };

        var back = CalendarDateValues.Read(CalendarDateValues.Write(own));

        Assert.Equal(CalendarDateValues.Write(own), CalendarDateValues.Write(back));
        Assert.Equal(own.CoverPictureId!.Value, back?.OwnCover);
        Assert.Equal(own.OwnBlueskyPictures, back?.OwnBlueskyPictures);
    }

    [Fact]
    public void ADateWithOwnValuesIsNotPlainSoItsRowStays()
    {
        var series = Series();
        var length = CalendarRepeat.LengthOf(series);
        var change = Change(series, Sep27);

        Assert.True(CalendarDates.IsPlain(change, length));
        Assert.True(CalendarDates.CanForget(change, length));

        change.OwnValues = new CalendarDateOwnValues();
        Assert.True(CalendarDates.IsPlain(change, length));

        change.OwnValues = new CalendarDateOwnValues { Region = new("eu") };
        Assert.False(CalendarDates.IsPlain(change, length));
        Assert.False(CalendarDates.CanForget(change, length));
    }

    [Fact]
    public void ADateWithOwnValuesFollowsASeriesTimeChangeByDay()
    {
        var series = Series();
        var change = Change(series, Sep27);
        change.OwnValues = new CalendarDateOwnValues { Region = new("eu") };
        series.DateChanges.Add(change);

        // The series moves an hour later: the date stays, on the same day, with its own values.
        var zone = CalendarRepeat.ZoneOf(series);
        series.StartsAt = series.StartsAt.AddHours(1);
        series.EndsAt = series.EndsAt.AddHours(1);
        CalendarDates.Rematch(series, zone, Sep20);

        var kept = Assert.Single(series.DateChanges);
        Assert.Equal(Sep27.AddHours(1), kept.PlannedStartsAt);
        Assert.Equal("eu", kept.OwnValues?.Region?.Value);
    }

    [Fact]
    public void OnDateIsTheSeriesItselfForADateWithNoOwnValues()
    {
        var series = Series();
        var change = Change(series, Sep27);
        change.Title = "Date title";
        series.DateChanges.Add(change);

        var occurrence = CalendarRepeat.StartingAt(series, Sep27)!.Value;

        Assert.Same(series, CalendarDateValues.OnDate(series, occurrence));
        Assert.Same(series, CalendarDateValues.OnDateAt(series, Sep27));

        // A date the repeat does not have is the series too.
        Assert.Same(series, CalendarDateValues.OnDateAt(series, Sep27.AddHours(1)));
    }

    [Fact]
    public void OnDateIsTheEventOnThatDateForADateWithOwnValues()
    {
        var series = Series();
        var change = Change(series, Sep27);
        change.OwnValues = new CalendarDateOwnValues { Region = new("eu"), BlueskyPostBeforeMinutes = new(4320) };
        series.DateChanges.Add(change);

        var occurrence = CalendarRepeat.StartingAt(series, Sep27)!.Value;

        foreach (var onDate in new[] { CalendarDateValues.OnDate(series, occurrence), CalendarDateValues.OnDateAt(series, Sep27) })
        {
            Assert.NotSame(series, onDate);
            Assert.Equal("eu", onDate.Region);
            Assert.Equal(4320, onDate.BlueskyPostBeforeMinutes);
            Assert.Equal(CalendarRepeats.None, onDate.Repeat);
            Assert.Equal(Sep27, onDate.OccurrenceStartsAt);
            Assert.Equal(Sep27, onDate.StartsAt);
        }

        Assert.Equal("us", series.Region);
        Assert.Equal(CalendarBlueskyText.DefaultBeforeMinutes, series.BlueskyPostBeforeMinutes);
    }

    [Fact]
    public void ADatesOwnSiteWordsAreWhatTheSiteSaysForThatDate()
    {
        var series = Series();
        series.DiscordTitle = "Series Discord";
        var change = Change(series, Sep27);
        change.OwnValues = new CalendarDateOwnValues
        {
            DiscordTitle = new("Date Discord"),
            VRChatDescription = new("Date VRChat words"),
        };
        series.DateChanges.Add(change);

        var occurrence = CalendarRepeat.StartingAt(series, Sep27)!.Value;
        var other = CalendarRepeat.StartingAt(series, Sep20)!.Value;

        Assert.Equal("Date Discord", CalendarRepeat.TitleOf(series, occurrence, CalendarSite.Discord));
        Assert.Equal("Movie night", CalendarRepeat.TitleOf(series, occurrence, CalendarSite.Google));
        Assert.Equal("Date VRChat words", CalendarRepeat.DescriptionOf(series, occurrence, CalendarSite.VRChat));
        Assert.Equal("Every week", CalendarRepeat.DescriptionOf(series, occurrence, CalendarSite.Discord));

        // Another date of the series says the series' words.
        Assert.Equal("Series Discord", CalendarRepeat.TitleOf(series, other, CalendarSite.Discord));
    }

    [Fact]
    public void ADateOpensAtItsOwnTimeAndOthersAtTheSeries()
    {
        var series = Series();
        series.AutoOpen = true;
        series.OpenMinutesBefore = 15;
        var change = Change(series, Sep27);
        change.OwnValues = new CalendarDateOwnValues { OpenMinutesBefore = new(45) };
        series.DateChanges.Add(change);

        Assert.Equal(Sep27.AddMinutes(-45), CalendarRepeat.OpensAt(series, CalendarRepeat.StartingAt(series, Sep27)!.Value));
        Assert.Equal(Sep20.AddMinutes(-15), CalendarRepeat.OpensAt(series, CalendarRepeat.StartingAt(series, Sep20)!.Value));
    }

    [Fact]
    public void TheBlueskyPostForADateGoesOutAtItsOwnTime()
    {
        var series = Series();
        series.BlueskyPostBeforeMinutes = 1440;
        var change = Change(series, Sep27);
        change.OwnValues = new CalendarDateOwnValues { BlueskyPostBeforeMinutes = new(60) };
        series.DateChanges.Add(change);

        Assert.Equal(Sep27.AddHours(-1), CalendarBlueskyText.SendAt(series, CalendarRepeat.StartingAt(series, Sep27)!.Value));
        Assert.Equal(Sep20.AddDays(-1), CalendarBlueskyText.SendAt(series, CalendarRepeat.StartingAt(series, Sep20)!.Value));
    }
}
