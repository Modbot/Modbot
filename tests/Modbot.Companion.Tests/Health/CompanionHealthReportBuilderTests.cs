using System.Text.Json;
using Modbot.Companion.Clips;
using Modbot.Companion.Health;
using Modbot.Companion.Listening;
using Modbot.Companion.Pipeline;
using Modbot.Companion.Presentation;
using Modbot.Shared.Companion;

namespace Modbot.Companion.Tests.Health;

/// <summary>
/// The words a companion sends about itself (companion health, issue #5). A new state added to the
/// companion without a word fails here, instead of being sent as "off" and read as nothing wrong.
/// </summary>
public class CompanionHealthReportBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static CompanionAppSnapshot Snapshot(
        LogHealthStatus log = LogHealthStatus.Healthy,
        OverlayStatus? overlay = null,
        ClipsStatus? clips = null,
        ListeningStatus? listening = null,
        string logDetail = "",
        IReadOnlyList<CompanionWarning>? warnings = null)
        => new(
            Servers: [],
            Events: [],
            LogStatus: log,
            LogDetail: logDetail,
            LinesRead: 0,
            BehaviourLines: 0,
            RecognisedEvents: 0,
            Warnings: warnings ?? [],
            LastPairing: null,
            PairingPage: "https://modbot.example/pair",
            Overlay: overlay,
            Clips: clips,
            Listening: listening);

    [Fact]
    public void Every_clip_state_has_a_word_the_site_knows()
    {
        foreach (var state in Enum.GetValues<ClipRecordingState>())
        {
            var word = CompanionHealthReportBuilder.Clip(state);

            Assert.Contains(word, CompanionHealthWords.ClipStates);

            if (state != ClipRecordingState.Off)
                Assert.NotEqual("off", word);
        }
    }

    [Fact]
    public void Every_microphone_state_has_a_word_the_site_knows()
    {
        foreach (var state in Enum.GetValues<ListeningState>())
        {
            var word = CompanionHealthReportBuilder.Microphone(state);

            Assert.Contains(word, CompanionHealthWords.MicrophoneStates);

            if (state != ListeningState.Off)
                Assert.NotEqual("off", word);
        }
    }

    [Fact]
    public void Every_log_reading_has_a_word_the_site_knows()
    {
        foreach (var status in Enum.GetValues<LogHealthStatus>())
            Assert.Contains(CompanionHealthReportBuilder.LogReading(status), CompanionHealthWords.LogReadings);

        Assert.Equal("idle", CompanionHealthReportBuilder.LogReading(LogHealthStatus.Idle));
        Assert.Equal("notUnderstood", CompanionHealthReportBuilder.LogReading(LogHealthStatus.NotUnderstood));
    }

    [Fact]
    public void A_failed_clip_recording_and_a_minimised_window_have_their_own_words()
    {
        Assert.Equal("failed", CompanionHealthReportBuilder.Clip(ClipRecordingState.Failed));
        Assert.Equal("minimised", CompanionHealthReportBuilder.Clip(ClipRecordingState.VRChatMinimised));
        Assert.Equal("minimised", CompanionHealthReportBuilder.Clip(ClipRecordingState.MinimisedNothingRecordedYet));
    }

    [Fact]
    public void Every_state_word_fits_the_length_the_server_keeps()
    {
        var words = CompanionHealthWords.LogReadings
            .Concat(CompanionHealthWords.ClipStates)
            .Concat(CompanionHealthWords.MicrophoneStates)
            .Concat(CompanionHealthWords.OverlayStates)
            .Concat(CompanionHealthWords.LiveLinkStates);

        Assert.All(words, w => Assert.True(w.Length <= CompanionHealthWords.MaxWord));
    }

    [Theory]
    [InlineData("Off", "off")]
    [InlineData("Connecting", "connecting")]
    [InlineData("Live", "live")]
    [InlineData("Polling", "polling")]
    [InlineData("Stopped", "stopped")]
    [InlineData("Something new", "off")]
    [InlineData(null, "off")]
    public void The_live_link_goes_as_a_lower_case_word_the_server_knows(string? live, string expected)
    {
        Assert.Equal(expected, CompanionHealthReportBuilder.LiveLink(live));
        Assert.Contains(CompanionHealthReportBuilder.LiveLink(live), CompanionHealthWords.LiveLinkStates);
    }

    [Fact]
    public void The_overlay_goes_as_a_state_word_and_never_its_detail_or_problem()
    {
        Assert.Equal("notSetUp", CompanionHealthReportBuilder.OverlayWord(null));
        Assert.Equal("couldNotStart", CompanionHealthReportBuilder.OverlayWord(OverlayStatus.CouldNotStart(@"Could not open C:\Users\Rin\steam")));
        Assert.Equal("notSetUp", CompanionHealthReportBuilder.OverlayWord(OverlayStatus.None with { State = "not set up" }));
        Assert.Equal("on", CompanionHealthReportBuilder.OverlayWord(OverlayStatus.None with { State = "running", On = true }));
        Assert.Equal("off", CompanionHealthReportBuilder.OverlayWord(OverlayStatus.None with { State = "running", On = false }));
    }

    [Fact]
    public void Free_text_from_the_window_never_reaches_the_report()
    {
        var snapshot = Snapshot(
            overlay: OverlayStatus.CouldNotStart(@"Could not open C:\Users\Rin\steam"),
            logDetail: "Reading C:\\Users\\Rin\\AppData\\LocalLow\\VRChat\\output_log.txt",
            warnings: [new CompanionWarning(WarningSeverity.Critical, "Rin's folder C:\\Users\\Rin is unreadable")]);

        var report = CompanionHealthReportBuilder.Build(snapshot, "Live", 3, [], Now);
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.DoesNotContain("Rin", json);
        Assert.DoesNotContain("C:", json);
        Assert.DoesNotContain("steam", json);
        Assert.Equal("couldNotStart", report.Overlay);
        Assert.Equal("live", report.LiveLink);
        Assert.Equal(3, report.Waiting);
        Assert.Equal(Now, report.SentAt);
    }

    [Fact]
    public void The_notes_carry_their_flag_and_a_closing_note_says_the_live_link_stopped()
    {
        var snapshot = Snapshot();

        Assert.True(CompanionHealthReportBuilder.Build(snapshot, "Live", 0, [], Now, paused: true).Paused);
        Assert.True(CompanionHealthReportBuilder.Build(snapshot, "Live", 0, [], Now, turnedOff: true).TurnedOff);

        var closing = CompanionHealthReportBuilder.Build(snapshot, "Live", 0, [], Now, closing: true);
        Assert.True(closing.Closing);
        Assert.Equal("stopped", closing.LiveLink);

        var plain = CompanionHealthReportBuilder.Build(snapshot, "Live", 0, [], Now);
        Assert.False(plain.Paused);
        Assert.False(plain.TurnedOff);
        Assert.False(plain.Closing);
    }

    [Fact]
    public void No_more_than_twenty_error_lines_go_in_one_report()
    {
        var lines = Enumerable.Range(0, 30)
            .Select(i => new CompanionHealthError(Now, CompanionHealthWords.Error, "area", $"Problem {i}", null, 1))
            .ToList();

        var report = CompanionHealthReportBuilder.Build(Snapshot(), "Live", 0, lines, Now);

        Assert.Equal(CompanionHealthWords.MaxErrorsPerReport, report.Errors!.Count);
    }
}
