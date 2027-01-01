using Modbot.Api.Features.Calendar;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Tests.Features.Calendar;

/// <summary>
/// An event's languages are VRChat's own codes (VRChat refused "english" on 2026-12-31): a known name
/// or ISO code is saved as the code, and a value that is none of them is refused.
/// </summary>
public class CalendarLanguagesRequestTests
{
    private static CalendarEventRequest Request(params string[] languages) => new(
        "Game night", "Bring a controller", "2026-10-09T20:00", "2026-10-09T22:00", "UTC", "none", [], null,
        "wrld_calendar", "members", "us", null, null, "gaming", languages, [], [], "group", false,
        PublishToVRChat: false, PublishToDiscord: false, PostToChannel: false, ChannelId: null,
        AutoOpen: false, OpenMinutesBefore: 10, Draft: false);

    [Fact]
    public void AnEnglishNameIsSavedAsTheCode()
    {
        var e = new CalendarEvent();

        Assert.Null(CalendarEndpoints.Apply(Request("english", "en", "Spanish"), e, preview: true));
        Assert.Equal(["eng", "spa"], e.Languages);
    }

    [Fact]
    public void AValueNotOnVRChatsListIsRefused()
    {
        var e = new CalendarEvent();

        var problem = CalendarEndpoints.Apply(Request("eng", "klingon"), e, preview: true);

        Assert.NotNull(problem);
        Assert.Contains("klingon", problem);
    }
}
