using System.Text.Json.Nodes;
using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;

namespace Modbot.Core.Tests.Calendar;

/// <summary>Google Calendar changes come back (issue #38): reading what Google holds of an event.</summary>
public class CalendarGoogleReadTests
{
    private static JsonObject Timed(string summary = "Movie night") => new()
    {
        ["summary"] = summary,
        ["description"] = "Bring snacks",
        ["location"] = "The Great Pug",
        ["colorId"] = "5",
        ["transparency"] = "transparent",
        ["recurrence"] = new JsonArray("RRULE:FREQ=WEEKLY"),
        ["start"] = new JsonObject { ["dateTime"] = "2026-09-20T19:00:00Z", ["timeZone"] = "Europe/London" },
        ["end"] = new JsonObject { ["dateTime"] = "2026-09-20T21:00:00Z", ["timeZone"] = "Europe/London" },
        ["updated"] = "2026-09-21T08:30:00.000Z",
    };

    [Fact]
    public void SeenOfReadsTheTitleAndTheStartAndEnd()
    {
        var seen = CalendarGoogleRead.SeenOf(Timed());

        Assert.Equal("Movie night", seen.Title);
        Assert.Equal(new DateTimeOffset(2026, 9, 20, 19, 0, 0, TimeSpan.Zero), seen.StartsAt);
        Assert.Equal(new DateTimeOffset(2026, 9, 20, 21, 0, 0, TimeSpan.Zero), seen.EndsAt);
        Assert.NotNull(seen.Rest);
        Assert.True(seen.Known);
    }

    [Fact]
    public void SeenOfHasNoTimeForAnAllDayEvent()
    {
        var googleEvent = Timed();
        googleEvent["start"] = new JsonObject { ["date"] = "2026-09-20" };
        googleEvent["end"] = new JsonObject { ["date"] = "2026-09-21" };

        var seen = CalendarGoogleRead.SeenOf(googleEvent);

        Assert.Null(seen.StartsAt);
        Assert.Null(seen.EndsAt);
        Assert.True(CalendarGoogleRead.IsAllDay(googleEvent));
        Assert.False(CalendarGoogleRead.IsAllDay(Timed()));
    }

    [Fact]
    public void SeenOfWithNoTitleKeepsAnEmptyOneSoTheEventCountsAsSeen()
    {
        var googleEvent = Timed();
        googleEvent.Remove("summary");

        var seen = CalendarGoogleRead.SeenOf(googleEvent);

        Assert.Equal(string.Empty, seen.Title);
        Assert.True(seen.Known);
    }

    [Fact]
    public void SeenOfTreatsNoBusyOrFreeAsBusy()
    {
        var withoutIt = Timed();
        withoutIt.Remove("transparency");
        var opaque = Timed();
        opaque["transparency"] = "opaque";

        Assert.Equal(CalendarGoogleRead.SeenOf(opaque).Rest, CalendarGoogleRead.SeenOf(withoutIt).Rest);
        Assert.NotEqual(CalendarGoogleRead.SeenOf(Timed()).Rest, CalendarGoogleRead.SeenOf(withoutIt).Rest);
    }

    [Fact]
    public void CompareFindsNothingWhenGoogleHoldsWhatWasSeen()
    {
        var seen = CalendarGoogleRead.SeenOf(Timed());
        var again = CalendarGoogleRead.SeenOf(Timed());

        Assert.False(CalendarGoogleRead.Compare(seen, again).Any);
    }

    [Fact]
    public void CompareNamesTheTitleTheTimeAndTheRestApart()
    {
        var seen = CalendarGoogleRead.SeenOf(Timed());

        var newTitle = CalendarGoogleRead.Compare(seen, CalendarGoogleRead.SeenOf(Timed("Game night")));
        Assert.True(newTitle.Title);
        Assert.False(newTitle.Time);
        Assert.False(newTitle.Rest);

        var later = Timed();
        later["end"] = new JsonObject { ["dateTime"] = "2026-09-20T22:00:00Z", ["timeZone"] = "Europe/London" };
        var newTime = CalendarGoogleRead.Compare(seen, CalendarGoogleRead.SeenOf(later));
        Assert.False(newTime.Title);
        Assert.True(newTime.Time);
        Assert.False(newTime.Rest);

        var described = Timed();
        described["description"] = "Bring drinks";
        var newRest = CalendarGoogleRead.Compare(seen, CalendarGoogleRead.SeenOf(described));
        Assert.False(newRest.Title);
        Assert.False(newRest.Time);
        Assert.True(newRest.Rest);
    }

    [Fact]
    public void CompareCountsAChangedColourOrRepeatAsTheRest()
    {
        var seen = CalendarGoogleRead.SeenOf(Timed());

        var colour = Timed();
        colour["colorId"] = "7";
        Assert.True(CalendarGoogleRead.Compare(seen, CalendarGoogleRead.SeenOf(colour)).Rest);

        var repeat = Timed();
        repeat["recurrence"] = new JsonArray("RRULE:FREQ=DAILY");
        Assert.True(CalendarGoogleRead.Compare(seen, CalendarGoogleRead.SeenOf(repeat)).Rest);
    }

    [Fact]
    public void TitleInKeepsAPlainTitleTrimmed()
    {
        Assert.Equal("Movie night", CalendarGoogleRead.TitleIn("  Movie night "));
    }

    [Fact]
    public void TitleInTakesOffTheCancelledInFront()
    {
        Assert.Equal("Movie night", CalendarGoogleRead.TitleIn(CalendarGoogle.CancelledTitle + "Movie night"));
    }

    [Fact]
    public void TitleInGivesNothingForAnEmptyTitle()
    {
        Assert.Null(CalendarGoogleRead.TitleIn(string.Empty));
        Assert.Null(CalendarGoogleRead.TitleIn("   "));
        Assert.Null(CalendarGoogleRead.TitleIn(CalendarGoogle.CancelledTitle));
    }

    [Fact]
    public void TitleInGivesNothingForATitleThatIsTooLong()
    {
        Assert.Equal(new string('a', CalendarEvent.MaxTitleLength), CalendarGoogleRead.TitleIn(new string('a', CalendarEvent.MaxTitleLength)));
        Assert.Null(CalendarGoogleRead.TitleIn(new string('a', CalendarEvent.MaxTitleLength + 1)));
    }

    [Fact]
    public void CanKeepTimeNeedsBothEndsAnEndAfterTheStartAndNotTooLong()
    {
        var start = new DateTimeOffset(2026, 9, 20, 19, 0, 0, TimeSpan.Zero);
        var longest = TimeSpan.FromHours(12);

        Assert.True(CalendarGoogleRead.CanKeepTime(new CalendarGoogleSeen("t", start, start.AddHours(2), null), longest));
        Assert.True(CalendarGoogleRead.CanKeepTime(new CalendarGoogleSeen("t", start, start + longest, null), longest));
        Assert.False(CalendarGoogleRead.CanKeepTime(new CalendarGoogleSeen("t", start, start + longest + TimeSpan.FromMinutes(1), null), longest));
        Assert.False(CalendarGoogleRead.CanKeepTime(new CalendarGoogleSeen("t", start, start, null), longest));
        Assert.False(CalendarGoogleRead.CanKeepTime(new CalendarGoogleSeen("t", start, start.AddHours(-1), null), longest));
        Assert.False(CalendarGoogleRead.CanKeepTime(new CalendarGoogleSeen("t", null, null, null), longest));
    }

    [Fact]
    public void NoteOfNamesWhatCameIn()
    {
        Assert.Equal(CalendarGoogleRead.TookTitle, CalendarGoogleRead.NoteOf(true, false, false));
        Assert.Equal(CalendarGoogleRead.TookTime, CalendarGoogleRead.NoteOf(false, true, false));
        Assert.Equal(CalendarGoogleRead.TookTitleAndTime, CalendarGoogleRead.NoteOf(true, true, false));
        Assert.Null(CalendarGoogleRead.NoteOf(false, false, false));
    }

    [Fact]
    public void NoteOfSaysReplacedWhenModbotKeptItsOwn()
    {
        Assert.Equal(CalendarGoogleRead.Replaced, CalendarGoogleRead.NoteOf(false, false, true));
        Assert.Equal(CalendarGoogleRead.Replaced, CalendarGoogleRead.NoteOf(true, true, true));
    }

    [Fact]
    public void UpdatedOfReadsWhenGoogleLastChangedTheEvent()
    {
        Assert.Equal(new DateTimeOffset(2026, 9, 21, 8, 30, 0, TimeSpan.Zero), CalendarGoogleRead.UpdatedOf(Timed()));

        var none = Timed();
        none.Remove("updated");
        Assert.Null(CalendarGoogleRead.UpdatedOf(none));

        var broken = Timed();
        broken["updated"] = "not a date";
        Assert.Null(CalendarGoogleRead.UpdatedOf(broken));
    }

    [Fact]
    public void SeenOfMakesTheSameHashWhetherAFieldIsLeftOutOrEmpty()
    {
        var left = Timed();
        left.Remove("description");
        left.Remove("location");
        left["start"] = new JsonObject { ["dateTime"] = "2026-09-20T20:00:00+01:00", ["timeZone"] = "Europe/London" };

        var empty = Timed();
        empty["description"] = " ";
        empty["location"] = string.Empty;

        Assert.Equal(CalendarGoogleRead.SeenOf(left).Rest, CalendarGoogleRead.SeenOf(empty).Rest);
        Assert.Equal(CalendarGoogleRead.SeenOf(left).StartsAt, CalendarGoogleRead.SeenOf(empty).StartsAt);
    }
}
