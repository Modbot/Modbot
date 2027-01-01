using System.Text.Json;
using Modbot.Core.Data.Entities;
using Modbot.VRChat.Calendar;

namespace Modbot.VRChat.Tests.Calendar;

/// <summary>
/// VRChat refused an event saved with the language "english" (2026-12-31): it takes only its own
/// codes. What is sent is the codes, and a value that is none of them is left out.
/// </summary>
public class CalendarLanguagesBodyTests
{
    private static CalendarEvent WithLanguages(params string[] languages) => new()
    {
        Id = Guid.CreateVersion7(),
        Title = "Movie night",
        Description = "Bring snacks",
        StartsAt = new DateTimeOffset(2026, 10, 9, 19, 0, 0, TimeSpan.Zero),
        EndsAt = new DateTimeOffset(2026, 10, 9, 21, 0, 0, TimeSpan.Zero),
        TimeZone = "Europe/London",
        Repeat = CalendarRepeats.None,
        Visibility = "group",
        State = CalendarEventStates.Scheduled,
        Languages = [.. languages],
    };

    private static string[] Sent(string json) =>
        [.. JsonDocument.Parse(json).RootElement.GetProperty("languages").EnumerateArray().Select(l => l.GetString()!)];

    [Fact]
    public void ACreateSendsTheCodeForAName_AndLeavesOutAValueVRChatDoesNotKnow()
    {
        var e = WithLanguages("english", "klingon", "jpn");

        Assert.Equal(["eng", "jpn"], Sent(CalendarVRChatRequests.Create(e).ToJson()));
    }

    [Fact]
    public void AnUpdateSendsTheSameCodes()
    {
        var e = WithLanguages("Spanish", "klingon");

        Assert.Equal(["spa"], Sent(CalendarVRChatRequests.Update(e).ToJson()));
    }

    [Fact]
    public void AnEventSavedWithAName_AndOneSavedWithItsCode_HaveTheSameFingerprint()
    {
        Assert.Equal(
            CalendarVRChatRequests.Fingerprint(WithLanguages("eng")),
            CalendarVRChatRequests.Fingerprint(WithLanguages("english", "klingon")));
    }
}
