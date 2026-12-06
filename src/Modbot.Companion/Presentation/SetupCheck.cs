using Modbot.Companion.Clips;
using Modbot.Companion.Ingest;
using Modbot.Companion.Listening;
using Modbot.Companion.LogReading;
using Modbot.Companion.Overlay;
using Modbot.Companion.Pipeline;

namespace Modbot.Companion.Presentation;

/// <summary>The five parts the Check my setup page looks at.</summary>
public enum SetupPart
{
    /// <summary>Reading VRChat's log.</summary>
    Log,

    /// <summary>The microphone that listening opens.</summary>
    Microphone,

    /// <summary>Keeping the last few minutes, so a clip can be saved.</summary>
    Clips,

    /// <summary>The panel in the headset.</summary>
    Overlay,

    /// <summary>The link to the site: the paired servers.</summary>
    Site,
}

/// <summary>One part's answer: whether it works, what was found, and how to fix it when it does not.</summary>
/// <param name="Detail">What was found, in one sentence.</param>
/// <param name="Fix">What to do about it, or null when the part passed.</param>
public sealed record SetupRow(SetupPart Part, bool Passed, string Detail, string? Fix)
{
    /// <summary>The part's name, as the page and the headset card call it.</summary>
    public string Name => SetupCheck.NameOf(Part);
}

/// <summary>What one press of Check my setup found.</summary>
/// <remarks>
/// Kept as one value in the app's state and handed to the window in every snapshot, so it is the
/// same list every time and the window does not draw the page again for it.
/// </remarks>
public sealed record SetupResult(IReadOnlyList<SetupRow> Rows)
{
    /// <summary>How many parts passed.</summary>
    public int PassedCount => Rows.Count(r => r.Passed);

    /// <summary>Whether every part passed.</summary>
    public bool AllPassed => PassedCount == Rows.Count;

    /// <summary>
    /// The headset cards for this result: one for each part that failed, with how to fix it, and
    /// a last one that sums it up, which the pop-ups show on top.
    /// </summary>
    /// <remarks>
    /// The pop-ups keep only a few at once and drop the oldest, so the summary, which names every
    /// part that failed, is the one that is always there.
    /// </remarks>
    public IReadOnlyList<PopUp> Cards()
    {
        var cards = new List<PopUp>();

        foreach (var row in Rows.Where(r => !r.Passed))
        {
            cards.Add(new PopUp(
                SetupCheck.CardId(row.Part),
                SetupCheck.Title + " · " + row.Name,
                "Failed",
                row.Fix,
                PopUpTone.Problem));
        }

        var failed = Rows.Where(r => !r.Passed).Select(r => r.Name).ToList();

        cards.Add(new PopUp(
            SetupCheck.SummaryCardId,
            SetupCheck.Title,
            AllPassed ? $"All {Rows.Count} passed" : $"{failed.Count} of {Rows.Count} failed",
            AllPassed ? null : string.Join(", ", failed),
            AllPassed ? PopUpTone.Plain : PopUpTone.Problem));

        return cards;
    }
}

/// <summary>
/// The Check my setup page's rules: what makes each part pass or fail, from what the client
/// already knows.
/// </summary>
/// <remarks>
/// <para><strong>It reads nothing and sends nothing.</strong> It looks at the same snapshot the
/// window draws from, the same facts the warnings and the cards already show, and answers pass or
/// fail for each part with the fix beside it. There is no path from here to the network, the disk
/// or a microphone.</para>
/// <para><strong>A part that is switched off fails</strong>, with the switch as its fix: the page
/// answers "does this work", and a switched-off part does not.</para>
/// <para><strong>A part that is waiting for VRChat passes.</strong> The log reader, the recorder
/// and the microphone all start with VRChat; before it runs there is nothing to find wrong.</para>
/// </remarks>
public static class SetupCheck
{
    /// <summary>The page's name, and the heading on its headset cards.</summary>
    public const string Title = "Check my setup";

    /// <summary>The id of the headset card that sums the result up.</summary>
    public const string SummaryCardId = "setup:summary";

    /// <summary>Every part, in the order the page lists them.</summary>
    public static IReadOnlyList<SetupPart> Parts { get; } =
        [SetupPart.Log, SetupPart.Microphone, SetupPart.Clips, SetupPart.Overlay, SetupPart.Site];

    /// <summary>The part's name, as the page and the headset card call it.</summary>
    public static string NameOf(SetupPart part) => part switch
    {
        SetupPart.Log => "Log reading",
        SetupPart.Microphone => "Microphone",
        SetupPart.Clips => "Clips",
        SetupPart.Overlay => "Overlay",
        _ => "Link to the site",
    };

    /// <summary>The id of one part's headset card.</summary>
    public static string CardId(SetupPart part) => "setup:" + part;

    /// <summary>Every id a result can put on the headset, so the last result's cards can be taken away first.</summary>
    public static IEnumerable<string> CardIds() => Parts.Select(CardId).Append(SummaryCardId);

    /// <summary>Checks every part against what the window is showing now.</summary>
    public static SetupResult Run(CompanionAppSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return new SetupResult(
        [
            Log(snapshot),
            Microphone(snapshot.ListeningOrNone),
            Clips(snapshot.ClipsOrNone),
            Overlay(snapshot.OverlayOrNone),
            Site(snapshot.Servers),
        ]);
    }

    private static SetupRow Pass(SetupPart part, string detail) => new(part, true, detail, null);

    private static SetupRow Fail(SetupPart part, string detail, string fix) => new(part, false, detail, fix);

    private static SetupRow Log(CompanionAppSnapshot snapshot)
    {
        if (snapshot.LogStatus is LogHealthStatus.NotUnderstood)
        {
            return Fail(
                SetupPart.Log,
                "VRChat is writing the lines Modbot reads and none of them were understood recently.",
                "Start VRChat again with its verbose logging flags on. If you already do, update Modbot: VRChat's log format may have changed.");
        }

        // The look at the start of VRChat's log raises the same warning at once, until a line is
        // understood (Healthy) settles it the other way.
        if (snapshot.LogSetup.IsProblem() && snapshot.LogStatus is not LogHealthStatus.Healthy)
        {
            return Fail(
                SetupPart.Log,
                "VRChat is writing its log, but not the lines Modbot reads.",
                "Start VRChat again with its verbose logging flags on. If you already do, update Modbot: VRChat's log format may have changed.");
        }

        // The reading fault is set by the reader itself and cleared when reading works again, so
        // it is asked after the log's own status: a log that is not understood is the louder fault.
        if (snapshot.ReadingFault is { } fault)
        {
            return Fail(
                SetupPart.Log,
                $"Reading VRChat's log failed: {fault}.",
                "Check the folder on the VRChat log page. The details are in the client's log file under %APPDATA%\\Modbot\\logs.");
        }

        return snapshot.LogStatus is LogHealthStatus.Idle
            ? Pass(SetupPart.Log, "Ready. VRChat is not running, so there is nothing to read yet.")
            : Pass(SetupPart.Log, $"Reading VRChat's log: {snapshot.RecognisedEvents:N0} events understood.");
    }

    private static SetupRow Microphone(ListeningStatus listening)
    {
        const SetupPart part = SetupPart.Microphone;

        return listening.State switch
        {
            ListeningState.Off => Fail(
                part,
                "Listening is switched off, so no microphone is open.",
                "Switch on Listening on the Settings page."),
            ListeningState.NotOnThisMachine => Fail(
                part,
                "This PC cannot listen.",
                "Listening only works on Windows."),
            ListeningState.Getting => Fail(
                part,
                "The phrase model is still being fetched.",
                "Wait for the download on the Listening card to finish, then check again."),
            ListeningState.NoModel => Fail(
                part,
                listening.LastProblem ?? "The phrase model could not be fetched.",
                "Check this PC's internet connection, then switch Listening off and on again to fetch it."),
            ListeningState.NoMicrophone => Fail(
                part,
                "The microphone could not be opened.",
                "Plug in a microphone, or pick another on the Listening card. Another program may be holding this one."),
            _ when listening.MicrophoneMissing => Fail(
                part,
                "The microphone you picked is not plugged in. The Windows default is standing in for it.",
                "Plug it in again, or pick another on the Listening card."),
            ListeningState.Waiting => Pass(part, "Ready. The microphone opens when VRChat starts."),
            _ => Pass(part, "The microphone is open."),
        };
    }

    private static SetupRow Clips(ClipsStatus clips)
    {
        const SetupPart part = SetupPart.Clips;

        if (!clips.Supported)
            return Fail(part, "This PC cannot keep the last few minutes.", "Clips only work on Windows.");

        return clips.State switch
        {
            ClipRecordingState.Off => Fail(
                part,
                "Clips are switched off, so nothing is being kept.",
                "Switch on Clips on the Settings page."),
            ClipRecordingState.NotOnThisMachine => Fail(
                part,
                "This PC cannot record: it has no video encoder.",
                "Update the graphics card's driver, then restart Modbot."),
            ClipRecordingState.FolderUnusable => Fail(
                part,
                $"The clips folder cannot be used: {clips.Folder.Problem ?? "it cannot be written to"}.",
                "Choose another folder on the Clips card."),
            ClipRecordingState.Failed => Fail(
                part,
                clips.LastProblem ?? "Setting up the recorder failed.",
                "Switch Clips off and on again. If it fails again, the details are in the client's log file under %APPDATA%\\Modbot\\logs."),
            ClipRecordingState.NoWindow => Fail(
                part,
                "Windows has not handed over VRChat's window yet.",
                "Make sure VRChat's window is open and not hidden, then check again."),
            ClipRecordingState.NothingRecordedYet or ClipRecordingState.MinimisedNothingRecordedYet => Fail(
                part,
                "Not one picture of VRChat has been captured yet.",
                "Bring VRChat's window to the front for a moment, then check again."),
            ClipRecordingState.Waiting => Pass(part, "Ready. The last few minutes are kept once VRChat starts."),
            _ => Pass(part, "The last few minutes of VRChat are being kept."),
        };
    }

    private static SetupRow Overlay(OverlayStatus overlay)
    {
        const SetupPart part = SetupPart.Overlay;

        if (!overlay.On)
        {
            return Fail(
                part,
                "The headset overlay is switched off.",
                "Switch on the headset overlay on the Overlay page.");
        }

        if (overlay.Attached)
            return Pass(part, "The panel is up in SteamVR.");

        return overlay.State switch
        {
            "SteamVR not installed" => Fail(
                part,
                "SteamVR is not installed on this PC.",
                "Install SteamVR from Steam, then restart Modbot."),
            "refused" => Fail(
                part,
                "SteamVR refused the panel.",
                "Restart SteamVR, then check again."),
            OverlayStatus.CouldNotStartState => Fail(
                part,
                overlay.Detail.Length > 0 ? overlay.Detail : "The overlay could not start.",
                "Update the graphics card's driver, then restart Modbot."),
            "not set up" => Fail(
                part,
                "The overlay could not be set up on this PC.",
                "The details are in the client's log file under %APPDATA%\\Modbot\\logs."),
            _ => Fail(
                part,
                "SteamVR is not running.",
                "Start SteamVR. The panel attaches within a few seconds, or press Look for SteamVR now on the Overlay page."),
        };
    }

    private static SetupRow Site(IReadOnlyList<ServerRow> servers)
    {
        const SetupPart part = SetupPart.Site;

        if (servers.Count == 0)
        {
            return Fail(
                part,
                "This client is not paired with any server.",
                "Pair with your Modbot on the Servers page.");
        }

        var broken = servers.Where(s => s.State is not ConnectionState.Healthy || s.Live == "Stopped").ToList();

        if (broken.Count == 0)
            return Pass(part, servers.Count == 1 ? $"Connected to {servers[0].GroupName}." : $"Connected to all {servers.Count} servers.");

        var names = string.Join(", ", broken.Select(s => s.GroupName));

        var first = broken[0];

        return first.State switch
        {
            ConnectionState.Stopped => Fail(
                part,
                $"{names} rejected this device, so nothing is being sent.",
                "Pair with that server again on the Servers page. If you were removed from its staff, there is nothing to fix."),
            ConnectionState.NeedsRenegotiation => Fail(
                part,
                $"{names} has been upgraded past what this client speaks.",
                "Update Modbot's client."),
            ConnectionState.Paused => Fail(
                part,
                $"{names} is paused.",
                "Press Resume reporting on that server on the Servers page."),
            ConnectionState.Waiting => Fail(
                part,
                $"Could not reach {names} on the last attempt.",
                "Check this PC's internet connection and that the server is up. Modbot retries on its own."),
            _ => Fail(
                part,
                $"The live link to {names} has stopped.",
                "Pair with that server again on the Servers page."),
        };
    }
}
