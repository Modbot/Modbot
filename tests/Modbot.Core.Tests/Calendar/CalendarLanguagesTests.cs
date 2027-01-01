using Modbot.Core.Calendar;

namespace Modbot.Core.Tests.Calendar;

/// <summary>
/// The languages VRChat's calendar takes (seen 2026-12-31: it refused "english" and listed its own
/// codes). The web app keeps the same list in calendarLanguages.ts and tests it against the same codes.
/// </summary>
public class CalendarLanguagesTests
{
    private const string VRChatList =
        "eng spa jpn zho deu fra rus por kor pol ita tha nld ara swe nor tur dan mlt ukr ind vie ces hrv fin ron hun heb sfr ben bul cmn cym ell est fil gla gle hin hmn hye isl lav lit ltz mar mkd msa sco slk slv tel mri wuu yue tws asf ase bfi nzs jsl gsg fsl kvk dse epo tok zxx";

    [Fact]
    public void TheListIsVRChatsOwn()
    {
        Assert.Equal(VRChatList.Split(' '), CalendarLanguages.All.Select(l => l.Code));
    }

    [Fact]
    public void EveryCodeHasAName()
    {
        Assert.All(CalendarLanguages.All, l => Assert.False(string.IsNullOrWhiteSpace(l.Name)));
    }

    [Theory]
    [InlineData("english", "eng")]
    [InlineData("English", "eng")]
    [InlineData("ENGLISH", "eng")]
    [InlineData("en", "eng")]
    [InlineData("en-US", "eng")]
    [InlineData("  spanish ", "spa")]
    [InlineData("es", "spa")]
    [InlineData("ENG", "eng")]
    [InlineData("tl", "fil")]
    [InlineData("nb", "nor")]
    [InlineData("American Sign Language", "ase")]
    public void ANameOrAnIsoCodeBecomesVRChatsCode(string saved, string code)
    {
        Assert.Equal(code, CalendarLanguages.ToCode(saved));
    }

    [Theory]
    [InlineData("klingon")]
    [InlineData("")]
    [InlineData("xx")]
    public void AnythingElseHasNoCode(string saved)
    {
        Assert.Null(CalendarLanguages.ToCode(saved));
    }

    [Fact]
    public void NormalizeKeepsOrderOnceEachAndLeavesUnknownValuesAlone()
    {
        Assert.Equal(["eng", "klingon", "jpn"], CalendarLanguages.Normalize(["english", "en", "klingon", "jpn"]));
    }

    [Fact]
    public void SendableLeavesOutWhatVRChatWouldRefuse()
    {
        Assert.Equal(["eng", "spa"], CalendarLanguages.Sendable(["english", "klingon", "spa"]));
        Assert.Equal(["klingon"], CalendarLanguages.Unknown(["english", "klingon", "spa"]));
    }
}
