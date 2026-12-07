using Modbot.Core.Calendar;
using NodaTime;

namespace Modbot.Core.Tests.Calendar;

/// <summary>Calendar-on-Twitch plan §4.4: what one schedule entry says, and Twitch's limits on it.</summary>
public class CalendarTwitchBodyTests
{
    private static readonly Guid EventId = Guid.Parse("01923456-7890-7abc-8def-0123456789ab");
    private static readonly DateTimeOffset Wed = new(2026, 12, 9, 20, 0, 0, TimeSpan.Zero);

    private static CalendarTwitchBody Single(string title = "Movie night", int minutes = 120, string? category = null) => new(
        CalendarTwitchKind.Single,
        CalendarTwitchBody.DateKey(Wed),
        title,
        Wed,
        minutes,
        "UTC",
        category);

    private static CalendarTwitchBody Weekly(DateTimeOffset startsAt, string key = "weekly:WE@20:00") => new(
        CalendarTwitchKind.Weekly,
        key,
        "Movie night",
        startsAt,
        120,
        "UTC",
        null);

    [Fact]
    public void ATitleAtTheLimitIsKept_AndALongerOneIsCutWithAnEllipsis()
    {
        var exact = new string('a', CalendarTwitchBody.LongestTitle);
        Assert.Equal(exact, CalendarTwitchBody.TitleOf(exact));

        var cut = CalendarTwitchBody.TitleOf(new string('a', CalendarTwitchBody.LongestTitle + 1));
        Assert.Equal(CalendarTwitchBody.LongestTitle, cut.Length);
        Assert.EndsWith("…", cut);
    }

    [Fact]
    public void ACutTitleNeverSplitsACharacterMadeOfTwoHalves()
    {
        // 138 letters, then a two-half character that would have to be cut between its halves.
        var title = new string('a', CalendarTwitchBody.LongestTitle - 2) + "\U0001F600" + "tail";
        var cut = CalendarTwitchBody.TitleOf(title);

        Assert.True(cut.Length <= CalendarTwitchBody.LongestTitle);
        Assert.EndsWith("…", cut);
        Assert.False(char.IsHighSurrogate(cut[^2]));
    }

    [Fact]
    public void ATitleIsTrimmed_AndNoTitleIsEmpty()
    {
        Assert.Equal("Movie night", CalendarTwitchBody.TitleOf("  Movie night \n"));
        Assert.Equal(string.Empty, CalendarTwitchBody.TitleOf(null));
    }

    [Theory]
    [InlineData(20, 30)]
    [InlineData(30, 30)]
    [InlineData(90, 90)]
    [InlineData(1380, 1380)]
    [InlineData(25 * 60, 1380)]
    public void ALengthIsAtLeast30AndAtMost1380Minutes(int minutes, int expected) =>
        Assert.Equal(expected, CalendarTwitchBody.MinutesOf(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void ALengthWithSecondsIsRoundedUp() =>
        Assert.Equal(61, CalendarTwitchBody.MinutesOf(TimeSpan.FromSeconds(60 * 60 + 1)));

    [Fact]
    public void TheStartIsRfc3339InUtc() =>
        Assert.Equal("2026-12-09T20:00:00Z", Single().StartTime);

    [Fact]
    public void TheStartIsTheSameInstantWhateverOffsetItWasGivenWith()
    {
        var body = Single() with { StartsAt = new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.FromHours(-5)) };
        Assert.Equal("2026-12-09T20:00:00Z", body.StartTime);
    }

    [Fact]
    public void TheKeysNameTheDateOrTheWeekdayAndTime()
    {
        Assert.Equal("date:2026-12-09T20:00:00Z", CalendarTwitchBody.DateKey(Wed));
        Assert.Equal("weekly:WE@20:00", CalendarTwitchBody.WeekKey("WE", new LocalTime(20, 0)));
        Assert.Equal("weekly:SU@09:05", CalendarTwitchBody.WeekKey("SU", new LocalTime(9, 5)));
    }

    [Fact]
    public void ASingleMarkerChangesWithAnythingTwitchIsSent()
    {
        var marker = Single().Marker(EventId);

        Assert.Equal(marker, Single().Marker(EventId));
        Assert.NotEqual(marker, Single(title: "Other").Marker(EventId));
        Assert.NotEqual(marker, Single(minutes: 90).Marker(EventId));
        Assert.NotEqual(marker, Single(category: "509658").Marker(EventId));
        Assert.NotEqual(marker, (Single() with { StartsAt = Wed.AddHours(1) }).Marker(EventId));
        Assert.NotEqual(marker, (Single() with { TimeZone = "Europe/London" }).Marker(EventId));
        Assert.NotEqual(marker, Single().Marker(Guid.NewGuid()));
    }

    [Fact]
    public void AWeeklyMarkerDoesNotChangeAsTheNextDateMovesOn()
    {
        Assert.Equal(Weekly(Wed).Marker(EventId), Weekly(Wed.AddDays(7)).Marker(EventId));
        Assert.NotEqual(Weekly(Wed).Marker(EventId), Weekly(Wed, "weekly:WE@21:00").Marker(EventId));
        Assert.NotEqual(Weekly(Wed).Marker(EventId), Single().Marker(EventId));
    }
}
