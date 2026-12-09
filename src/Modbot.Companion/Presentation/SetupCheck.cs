using Modbot.Companion.Clips;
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

/// <summary>How one part came out.</summary>
public enum SetupOutcome
{
    /// <summary>It was tried and it works.</summary>
    Passed,

    /// <summary>It does not work.</summary>
    Failed,

    /// <summary>The moderator switched it off, so it is not counted either way.</summary>
    Off,

    /// <summary>Not tested: it could not be tried just now, so it is not counted either way.</summary>
    NotTested,
}

/// <summary>One part's answer: how it came out, what was found, and how to fix it when it failed.</summary>
/// <param name="Detail">What was found, in one sentence.</param>
/// <param name="Fix">What to do about it, or null unless the part failed.</param>
public sealed record SetupRow(SetupPart Part, SetupOutcome Outcome, string Detail, string? Fix)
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
    public int PassedCount => Rows.Count(r => r.Outcome is SetupOutcome.Passed);

    /// <summary>How many parts failed.</summary>
    public int FailedCount => Rows.Count(r => r.Outcome is SetupOutcome.Failed);

    /// <summary>How many parts are switched off.</summary>
    public int OffCount => Rows.Count(r => r.Outcome is SetupOutcome.Off);

    /// <summary>How many parts could not be tested.</summary>
    public int NotTestedCount => Rows.Count(r => r.Outcome is SetupOutcome.NotTested);

    /// <summary>The result in a few words.</summary>
    public string Summary
    {
        get
        {
            if (FailedCount > 0)
            {
                var failed = $"{FailedCount} of {Rows.Count} failed";
                return NotTestedCount > 0 ? $"{failed}, {NotTestedCount} not tested" : failed;
            }

            (int Count, string Word)[] kinds = [(PassedCount, "passed"), (NotTestedCount, "not tested"), (OffCount, "off")];
            var found = kinds.Where(k => k.Count > 0).ToList();

            return found is [var only]
                ? $"All {only.Count} {only.Word}"
                : string.Join(", ", found.Select(k => $"{k.Count} {k.Word}"));
        }
    }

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
        var failed = Rows.Where(r => r.Outcome is SetupOutcome.Failed).ToList();

        var cards = failed
            .Select(row => new PopUp(
                SetupCheck.CardId(row.Part),
                SetupCheck.Title + " · " + row.Name,
                "Failed",
                row.Fix,
                PopUpTone.Problem))
            .ToList();

        cards.Add(new PopUp(
            SetupCheck.SummaryCardId,
            SetupCheck.Title,
            Summary,
            failed.Count == 0 ? null : string.Join(", ", failed.Select(r => r.Name)),
            failed.Count == 0 ? PopUpTone.Plain : PopUpTone.Problem));

        return cards;
    }
}

/// <summary>
/// The Check my setup page's rules: each part is tried as it is now, and passes, fails, is off or
/// could not be tested.
/// </summary>
/// <remarks>
/// <para><strong>It tries the part rather than trusting what the client last saw.</strong> The
/// microphone is opened, the site is called, a test clip is made and the panel is asked where it is.
/// All of that goes through <see cref="ISetupDevices"/>; nothing here touches a device or the network
/// itself. Only the log is judged from the snapshot, because the reader is already reading it.</para>
/// <para><strong>A part the moderator switched off is Off</strong>, not failed, and nothing is asked
/// about it.</para>
/// <para><strong>A part that could not be tried is Not tested</strong>, never passed.</para>
/// <para><strong>The checks run side by side and each has a time limit</strong>, so one that hangs
/// fails on its own and the page still answers.</para>
/// <para>Called on the UI thread and kept there, because the panel and the recorder are looked at
/// from it.</para>
/// </remarks>
public static class SetupCheck
{
    /// <summary>The page's name, and the heading on its headset cards.</summary>
    public const string Title = "Check my setup";

    /// <summary>The button's words while the checks are running.</summary>
    public const string Checking = "Checking...";

    /// <summary>The id of the headset card that sums the result up.</summary>
    public const string SummaryCardId = "setup:summary";

    private const string LogFileFix = "See the log file in %APPDATA%\\Modbot\\logs.";

    private const string MicrophoneFix = "Close programs using it, or pick another on the Listening card.";

    private static readonly TimeSpan RecordingPoll = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// How much longer the microphone is waited for than it is given. The try closes the microphone
    /// when its token fires, so the wait has to outlast the token or the token is thrown away unfired.
    /// </summary>
    private static readonly TimeSpan MicrophoneGrace = TimeSpan.FromSeconds(1);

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

    /// <summary>Checks every part now.</summary>
    /// <param name="microphoneOpen">
    /// Told true as the microphone is about to be opened and false once it has been let go, so the
    /// window can say it is open. Not told anything when no microphone is tried.
    /// </param>
    public static async Task<SetupResult> RunAsync(
        CompanionAppSnapshot snapshot,
        ISetupDevices devices,
        SetupTimeouts? timeouts = null,
        Action<bool>? microphoneOpen = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(devices);

        var limits = timeouts ?? SetupTimeouts.Default;

        var rows = await Task.WhenAll(
            Task.FromResult(Log(snapshot)),
            Guarded(SetupPart.Microphone, () => MicrophoneAsync(snapshot.ListeningOrNone, devices, limits, microphoneOpen)),
            Guarded(SetupPart.Clips, () => ClipsAsync(snapshot.ClipsOrNone, devices, limits)),
            Guarded(SetupPart.Overlay, () => Task.FromResult(Overlay(devices.Overlay()))),
            Guarded(SetupPart.Site, () => SiteAsync(devices, limits)));

        return new SetupResult(rows);
    }

    /// <summary>A check that throws fails its own part and leaves the others their answers.</summary>
    private static async Task<SetupRow> Guarded(SetupPart part, Func<Task<SetupRow>> check)
    {
        try
        {
            return await check();
        }
        catch (Exception ex)
        {
            return Fail(part, $"The check failed: {ex.GetType().Name}.", LogFileFix);
        }
    }

    private static SetupRow Pass(SetupPart part, string detail) => new(part, SetupOutcome.Passed, detail, null);

    private static SetupRow Fail(SetupPart part, string detail, string fix) => new(part, SetupOutcome.Failed, detail, fix);

    private static SetupRow SwitchedOff(SetupPart part, string detail) => new(part, SetupOutcome.Off, detail, null);

    private static SetupRow Untested(SetupPart part, string detail) => new(part, SetupOutcome.NotTested, detail, null);

    private static SetupRow Log(CompanionAppSnapshot snapshot)
    {
        const string flagsFix = "Restart VRChat with verbose logging on, or update Modbot.";

        if (snapshot.LogStatus is LogHealthStatus.NotUnderstood)
        {
            return Fail(
                SetupPart.Log,
                "VRChat is writing the lines Modbot reads and none of them were understood recently.",
                flagsFix);
        }

        // The look at the start of VRChat's log raises the same warning at once, until a line is
        // understood (Healthy) settles it the other way.
        if (snapshot.LogSetup.IsProblem() && snapshot.LogStatus is not LogHealthStatus.Healthy)
        {
            return Fail(
                SetupPart.Log,
                "VRChat is writing its log, but not the lines Modbot reads.",
                flagsFix);
        }

        // The reading fault is set by the reader itself and cleared when reading works again, so
        // it is asked after the log's own status: a log that is not understood is the louder fault.
        if (snapshot.ReadingFault is { } fault)
        {
            return Fail(
                SetupPart.Log,
                $"Reading VRChat's log failed: {fault}.",
                "Check the folder on the VRChat log page.");
        }

        return snapshot.LogStatus is LogHealthStatus.Idle
            ? Untested(SetupPart.Log, "VRChat is not running, so there is nothing to read yet.")
            : Pass(SetupPart.Log, $"Reading VRChat's log: {snapshot.RecognisedEvents:N0} events understood.");
    }

    private static async Task<SetupRow> MicrophoneAsync(
        ListeningStatus listening,
        ISetupDevices devices,
        SetupTimeouts timeouts,
        Action<bool>? microphoneOpen)
    {
        const SetupPart part = SetupPart.Microphone;

        switch (listening.State)
        {
            // Nothing is asked: a client with listening off asks Windows' audio system nothing.
            case ListeningState.Off:
                return SwitchedOff(part, "Listening is switched off.");

            case ListeningState.NotOnThisMachine:
                return Fail(part, "This PC cannot listen.", "Listening only works on Windows.");

            case ListeningState.Getting:
                return Fail(
                    part,
                    "The phrase model is still being fetched.",
                    "Wait for the download on the Listening card, then check again.");

            case ListeningState.NoModel:
                return Fail(
                    part,
                    listening.LastProblem ?? "The phrase model could not be fetched.",
                    "Check the internet, then switch Listening off and on.");
        }

        var choice = MicrophoneChoice.Resolve(listening.Settings.MicrophoneId, devices.Microphones());

        if (choice.FellBack)
        {
            return Fail(
                part,
                "The microphone you picked is not plugged in.",
                "Plug it in, or pick another on the Listening card.");
        }

        var name = choice.Microphone?.Name ?? "The Windows default microphone";

        using var stop = new CancellationTokenSource(timeouts.Quick);

        try
        {
            var heard = await TryMicrophoneAsync(devices, choice.Microphone?.Id, microphoneOpen, stop.Token)
                .WaitAsync(timeouts.Quick + MicrophoneGrace);

            return heard
                ? Pass(part, $"{name} is sending sound.")
                : Fail(part, $"{name} sent no sound.", MicrophoneFix);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            return Fail(part, $"{name} sent no sound.", MicrophoneFix);
        }
        catch (Exception)
        {
            return Fail(part, $"{name} could not be opened.", MicrophoneFix);
        }
    }

    /// <summary>
    /// The try itself, with the window told for exactly as long as it runs: a try that is no longer
    /// waited for may still hold the microphone, so this does not end with the wait.
    /// </summary>
    private static async Task<bool> TryMicrophoneAsync(
        ISetupDevices devices,
        string? microphoneId,
        Action<bool>? microphoneOpen,
        CancellationToken ct)
    {
        try
        {
            microphoneOpen?.Invoke(true);

            // Back on the caller's thread afterwards, which for the window is the one it is drawn on.
            return await devices.MicrophoneHearsAsync(microphoneId, ct);
        }
        finally
        {
            microphoneOpen?.Invoke(false);
        }
    }

    private static async Task<SetupRow> ClipsAsync(ClipsStatus clips, ISetupDevices devices, SetupTimeouts timeouts)
    {
        const SetupPart part = SetupPart.Clips;

        if (!clips.Supported)
            return Fail(part, "This PC cannot keep the last few minutes.", "Clips only work on Windows.");

        switch (clips.State)
        {
            case ClipRecordingState.Off:
                return SwitchedOff(part, "Clips are switched off.");

            case ClipRecordingState.NotOnThisMachine:
                return Fail(
                    part,
                    "This PC cannot record: it has no video encoder.",
                    "Update the graphics driver, then restart Modbot.");

            case ClipRecordingState.FolderUnusable:
                return Fail(
                    part,
                    $"The clips folder cannot be used: {clips.Folder.Problem ?? "it cannot be written to"}.",
                    "Choose another folder on the Clips card.");

            case ClipRecordingState.Failed:
                return Fail(
                    part,
                    clips.LastProblem ?? "Setting up the recorder failed.",
                    "Switch Clips off and on again.");
        }

        // One limit for the wait for something recorded and the test together. It stops the waiting
        // only: the test is never given it.
        using var deadline = new CancellationTokenSource(timeouts.Clip);

        // A test with too little recorded fails and takes the saved pass with it, so it is not run
        // until there is enough.
        if (!devices.ClipRecorded)
        {
            // Nothing is expected of a recorder that is waiting for VRChat or its window.
            if (clips.State is not (ClipRecordingState.Recording or ClipRecordingState.RecordingOlderWay))
                return Untested(part, "VRChat has not been recorded yet.");

            while (!devices.ClipRecorded && !deadline.IsCancellationRequested)
                await Task.Delay(RecordingPoll);

            if (!devices.ClipRecorded)
                return Fail(part, "Nothing is being recorded.", "Switch Clips off and on again.");
        }

        const string busy = "A clip is recording now.";

        if (devices.RealClipBusy)
            return Untested(part, busy);

        SetupClipAnswer answer;

        try
        {
            // Waited for rather than cancelled: a test stopped half way would count as a failed one.
            answer = await devices.TestClipAsync().WaitAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return Fail(part, "The test clip took too long.", "Check again in a moment.");
        }

        if (answer.Passed)
            return Pass(part, "A test clip was recorded and played back.");

        return answer.Failure == ClipTest.StoppedForRealClip
            ? Untested(part, busy)
            : Fail(part, $"The test clip failed: {answer.Failure ?? "no reason given"}.", LogFileFix);
    }

    private static SetupRow Overlay(OverlayStatus overlay)
    {
        const SetupPart part = SetupPart.Overlay;

        if (!overlay.On)
            return SwitchedOff(part, "The headset overlay is switched off.");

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
                "Update the graphics driver, then restart Modbot."),
            "not set up" => Fail(
                part,
                "The overlay could not be set up on this PC.",
                LogFileFix),
            _ => Fail(
                part,
                "SteamVR is not running.",
                "Start SteamVR, then check again."),
        };
    }

    private static async Task<SetupRow> SiteAsync(ISetupDevices devices, SetupTimeouts timeouts)
    {
        const SetupPart part = SetupPart.Site;

        var servers = devices.Servers();

        if (servers.Count == 0)
            return Fail(part, "This client is not paired with any server.", "Pair on the Servers page.");

        var reporting = servers.Where(s => !s.Paused).ToList();

        if (reporting.Count == 0)
            return SwitchedOff(part, "Reporting is paused.");

        var answers = await Task.WhenAll(reporting.Select(s => AskAsync(s, devices, timeouts)));

        var broken = reporting.Zip(answers).Where(a => a.Second is not SetupSiteAnswer.Reached).ToList();

        if (broken.Count == 0)
        {
            return Pass(
                part,
                reporting.Count == 1 ? $"{reporting[0].Name} answered." : $"All {reporting.Count} servers answered.");
        }

        var first = broken[0].Second;
        var names = string.Join(", ", broken.Where(a => a.Second == first).Select(a => a.First.Name));

        return first switch
        {
            SetupSiteAnswer.SignedOut => Fail(part, $"{names} signed this device out.", "Pair again on the Servers page."),
            SetupSiteAnswer.TooOld => Fail(part, $"{names} needs a newer Modbot.", "Update Modbot."),
            SetupSiteAnswer.SiteError => Fail(part, $"{names} answered with an error.", "Check the site, then check again."),
            _ => Fail(part, $"No answer from {names}.", "Check the internet and that the site is up."),
        };
    }

    private static async Task<SetupSiteAnswer> AskAsync(SetupServer server, ISetupDevices devices, SetupTimeouts timeouts)
    {
        using var stop = new CancellationTokenSource(timeouts.Quick);

        try
        {
            return await devices.AskSiteAsync(server.Pairing, stop.Token).WaitAsync(timeouts.Quick);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or HttpRequestException)
        {
            return SetupSiteAnswer.NoNetwork;
        }
    }
}
