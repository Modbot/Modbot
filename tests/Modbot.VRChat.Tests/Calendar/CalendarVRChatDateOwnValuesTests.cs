using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;
using Modbot.VRChat.Calendar;
using CalendarEvent = Modbot.Core.Data.Entities.CalendarEvent;

namespace Modbot.VRChat.Tests.Calendar;

/// <summary>What one date of a repeating event with values of its own sends to VRChat, and when it is written again.</summary>
public class CalendarVRChatDateOwnValuesTests
{
    // A Sunday.
    private static readonly DateTimeOffset Start = new(2026, 7, 26, 18, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan TwoHours = TimeSpan.FromHours(2);

    private static CalendarEvent Series() => new()
    {
        Id = Guid.CreateVersion7(),
        Title = "Movie night",
        Description = "Every week",
        StartsAt = Start,
        EndsAt = Start + TwoHours,
        TimeZone = "UTC",
        Repeat = CalendarRepeats.Weekly,
        RepeatDays = ["SU"],
        Category = "film_media",
        Visibility = "group",
        Tags = ["movies"],
        Languages = ["eng"],
        Platforms = ["standalonewindows"],
        VRChatImageId = "file_series",
    };

    private static CalendarDateChange Change(CalendarEvent e) => new()
    {
        Id = Guid.CreateVersion7(),
        EventId = e.Id,
        PlannedStartsAt = Start.AddDays(7),
    };

    [Fact]
    public void ADateWithNoValuesOfItsOwnSendsTheSeriesValues()
    {
        var e = Series();

        var body = CalendarVRChatRequests.UpdateDate(e, Change(e));

        Assert.Equal("film_media", body.Category);
        Assert.Equal("group", body.AccessType);
        Assert.Equal(["movies"], body.Tags);
        Assert.Equal(["eng"], body.Languages);
        Assert.Equal("file_series", body.ImageId);
        Assert.Equal("Movie night", body.Title);
    }

    [Fact]
    public void ADateWithValuesOfItsOwnSendsThemInPlaceOfTheSeries()
    {
        var e = Series();
        var change = Change(e);
        change.OwnValues = new CalendarDateOwnValues
        {
            Category = new("gaming"),
            Visibility = new("public"),
            Tags = new(["quiz", "prizes"]),
            Languages = new(["fra"]),
            Platforms = new(["android"]),
            VRChatImageId = new("file_date"),
            VRChatTitle = new("Quiz night on VRChat"),
        };

        var body = CalendarVRChatRequests.UpdateDate(e, change);

        Assert.Equal("gaming", body.Category);
        Assert.Equal("public", body.AccessType);
        Assert.Equal(["quiz", "prizes"], body.Tags);
        Assert.Equal(["fra"], body.Languages);
        Assert.Single(body.Platforms);
        Assert.Equal("file_date", body.ImageId);
        Assert.Equal("Quiz night on VRChat", body.Title);

        // The series keeps its own, and a date is one date: no repeat.
        Assert.Equal("film_media", e.Category);
        Assert.Equal(["movies"], e.Tags);
        Assert.Null(body.Recurrence);
    }

    [Fact]
    public void ADatesFingerprintChangesWhenAnOwnValueChanges()
    {
        var e = Series();
        var change = Change(e);
        change.OwnValues = new CalendarDateOwnValues { Category = new("gaming") };

        var before = CalendarVRChatRequests.DateFingerprint(e, change);

        change.OwnValues = new CalendarDateOwnValues { Category = new("music") };
        var otherCategory = CalendarVRChatRequests.DateFingerprint(e, change);

        change.OwnValues = new CalendarDateOwnValues { Category = new("music"), Tags = new(["quiz"]) };
        var withTags = CalendarVRChatRequests.DateFingerprint(e, change);

        Assert.NotEqual(before, otherCategory);
        Assert.NotEqual(otherCategory, withTags);
        Assert.NotEqual(CalendarVRChatRequests.DateFingerprint(e, Change(e)), before);
    }

    [Fact]
    public void ADateWithNoValuesOfItsOwnKeepsItsFingerprintWhateverTheSeriesCategoryIs()
    {
        var e = Series();
        var change = Change(e);

        var before = CalendarVRChatRequests.DateFingerprint(e, change);

        e.Category = "music";
        e.Tags = ["other"];

        Assert.Equal(before, CalendarVRChatRequests.DateFingerprint(e, change));
    }
}
