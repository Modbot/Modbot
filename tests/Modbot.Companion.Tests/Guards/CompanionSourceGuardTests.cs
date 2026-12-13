using System.Reflection;
using System.Text.RegularExpressions;

namespace Modbot.Companion.Tests.Guards;

/// <summary>
/// Guards that scan the client's own source.
/// </summary>
/// <remarks>
/// These cannot be unit tests, because the things they forbid all compile perfectly well. They are
/// the enforcement behind two promises: that the client has one clock, and that its source is
/// honest about what it does with a moderator's machine.
/// </remarks>
public class CompanionSourceGuardTests
{
    /// <summary>
    /// The Process type reached through any name: <c>Process.Start</c>, <c>new Process(</c>, or
    /// <c>Diagnostics.Process</c>. Not <c>ProcessMessage</c> or <c>_processed</c>, which need the
    /// word to run straight into a dot or an opening bracket.
    /// </summary>
    private static readonly Regex ProcessTypeUse = new(
        @"\bProcess\s*\.|\bnew\s+Process\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex SystemClockUse = new(
        @"\bDateTime(Offset)?\s*\.\s*(UtcNow|Now|Today)\b",
        RegexOptions.Compiled);

    /// <summary>Anything that reads the disk, or puts bytes on the network -- sockets included.</summary>
    private static readonly Regex TouchesTheOutsideWorld = new(
        @"\b(File|Directory|FileStream|StreamReader|StreamWriter|HttpClient|HttpRequestMessage|HttpMessageHandler|ClientWebSocket)\b",
        RegexOptions.Compiled);

    /// <summary>
    /// The plain-language disclosure a suspicious reader is owed: what is read, what is written, and
    /// what leaves the machine.
    /// </summary>
    private static readonly Regex Discloses = new(
        @"leaves the machine|transmit|is sent|sends|What this reads|written to your disk|never stored",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// The engine: the half that reads the log and reports.
    /// </summary>
    private static IEnumerable<string> ClientSources() => SourcesUnder("Modbot.Companion");

    /// <summary>
    /// The engine <em>and</em> the window.
    /// </summary>
    /// <remarks>
    /// The bans below cover both, because a UI project is exactly where somebody would add "attach
    /// a screenshot" with entirely good intentions. Everything else here is about the engine,
    /// which is deliberately kept small enough that its claims stay checkable.
    /// </remarks>
    private static IEnumerable<string> EverythingTheClientShips()
        => SourcesUnder("Modbot.Companion").Concat(SourcesUnder("Modbot.Companion.App"));

    private static IEnumerable<string> SourcesUnder(string project)
    {
        var root = Path.Combine(FindRepoRoot(), "src", project);

        return Directory
            .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
    }

    [Fact]
    public void NoFileInTheClientReadsTheSystemClock()
    {
        // The client is the reason IModbotClock exists: its timestamps come from machines Modbot
        // does not control, and a PC ten minutes out would silently corrupt every session duration
        // rather than fail. Foundation 4.4.
        var offenders = ClientSources()
            .Where(f => SystemClockUse.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.True(
            offenders.Count == 0,
            $"These client files read the system clock instead of IModbotClock: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void EveryFileThatTouchesDiskOrNetworkSaysWhatItDoes()
    {
        // Foundation 3.2: every function that reads from disk, captures data or transmits it
        // carries a plain-language comment saying what it reads, why, what leaves the machine and
        // what does not -- written for a suspicious moderator, not for a compiler. This checks the
        // shape of that promise, not its prose; a reviewer still has to read the words.
        var offenders = new List<string>();

        foreach (var file in ClientSources())
        {
            var source = File.ReadAllText(file);
            if (!TouchesTheOutsideWorld.IsMatch(source))
                continue;

            if (!source.Contains("<remarks>", StringComparison.Ordinal) || !Discloses.IsMatch(source))
                offenders.Add(Path.GetFileName(file));
        }

        Assert.True(
            offenders.Count == 0,
            "These client files read or send data without saying so in plain language: "
            + string.Join(", ", offenders.Order()));
    }

    [Theory]
    [InlineData("System.Diagnostics.Process", "the client does not attach to, inspect or launch processes itself -- the installer's own updater is started by Velopack, from Updates.cs only (see TheOnlyFileThatTalksToTheInstallerIsUpdatesCs)")]
    [InlineData("localconfig.vdf", "the client does not read Steam's configuration -- M3 2.3.1")]
    [InlineData("GetAsyncKeyState", "the client does not read the keyboard")]
    public void TheClientDoesNotDoTheThingsThatWouldMakeItAnActualInfostealer(string forbidden, string why)
    {
        // The client is, feature for feature, shaped like spyware: it runs unattended on a personal
        // PC, watches a file, and posts what it sees to a server. What separates it is that its
        // behaviour is bounded and checkable. These are the bounds, as a test.
        var offenders = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains(forbidden, StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(offenders.Count == 0, $"{why}; found in {string.Join(", ", offenders)}");
    }

    /// <summary>
    /// The only files allowed to name the clipboard: Copy crash details, under Bugs and feedback,
    /// and the person card's Copy name.
    /// </summary>
    private static readonly string[] ClipboardFiles = ["CompanionHost.PersonCard.cs", "MainWindow.Crash.cs"];

    /// <summary>Every way Avalonia offers to read what is on the clipboard.</summary>
    private static readonly Regex ReadsTheClipboard = new(
        @"\b(GetTextAsync|TryGetTextAsync|GetDataAsync|TryGetDataAsync|GetFormatsAsync|GetDataFormatsAsync|TryGetInProcessDataObjectAsync)\b",
        RegexOptions.Compiled);

    [Fact]
    public void OnlyTwoFilesTouchTheClipboardAndTheyOnlyWrite()
    {
        // This ban used to be total: "the client does not read the clipboard". It is narrowed by
        // exactly two files, for Copy crash details (clips design spec 16.3) and the person card's
        // Copy name, and only in the direction that cannot take anything: the text is put on the
        // clipboard when a moderator presses the button, and nothing anywhere in the client reads
        // what is already there.
        var naming = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("Clipboard", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal(ClipboardFiles, naming);

        var reading = EverythingTheClientShips()
            .Where(f => ReadsTheClipboard.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(reading.Count == 0, $"the client does not read the clipboard; found in {string.Join(", ", reading)}");

        foreach (var name in ClipboardFiles)
        {
            var writer = File.ReadAllText(EverythingTheClientShips().Single(f => Path.GetFileName(f) == name));
            Assert.Contains("SetTextAsync", writer, StringComparison.Ordinal);
        }

        Assert.Matches(ReadsTheClipboard, "var text = await clipboard.GetTextAsync();");
        Assert.DoesNotMatch(ReadsTheClipboard, "await clipboard.SetTextAsync(text);");
    }

    /// <summary>The same ban, written so importing the namespace does not walk around it.</summary>
    /// <remarks>
    /// The theory above looks for the literal <c>System.Diagnostics.Process</c>. A file that says
    /// <c>using System.Diagnostics;</c> and then <c>Process.Start(...)</c> contains neither of
    /// those words together and would have passed. The client uses that namespace for Stopwatch
    /// and nothing else, so the type itself is what has to be named.
    /// </remarks>
    [Fact]
    public void TheClientDoesNotStartAProcessUnderAShorterName()
    {
        var offenders = EverythingTheClientShips()
            .Where(f => ProcessTypeUse.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "These client files use System.Diagnostics.Process through a shorter name: "
            + string.Join(", ", offenders));
    }

    /// <summary>The three files allowed to touch the registry, and the keys each may touch.</summary>
    private const string SchemeRegistrationFile = "UrlSchemeRegistration.cs";

    private const string SchemeRegistrationKey = @"Software\Classes\";

    private const string StartupRegistrationFile = "StartupRegistration.cs";

    private const string PaletteRegistryFile = "VRChatPaletteRegistry.cs";

    [Fact]
    public void TheOnlyRegistryKeysTheClientTouchesAreItsLinkRegistrationAndItsStartupEntry()
    {
        // Pairing starts in the browser, and a browser can only hand a modbot-companion:// link to
        // this program if Windows has been told the scheme is ours: one key under Software\Classes.
        // Starting with Windows is one value in the current user's own Run key, plus reading
        // Task Manager's record of whether the user turned it off. That is the whole of what the
        // client does with the registry besides one read: the colour palette selected in VRChat, so
        // the desktop overlay can match it. It does not read Steam's keys or anybody else's.
        //
        // The ban used to be total, then narrowed to the link registration; it is widened by exactly
        // one file for the startup entry and one for the palette, so no file can quietly grow a
        // second purpose.
        var touching = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("Microsoft.Win32.Registry", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal([StartupRegistrationFile, SchemeRegistrationFile, PaletteRegistryFile], touching);

        var registration = File.ReadAllText(EverythingTheClientShips()
            .Single(f => Path.GetFileName(f) == SchemeRegistrationFile));

        Assert.Contains(SchemeRegistrationKey, registration, StringComparison.Ordinal);

        var startup = File.ReadAllText(EverythingTheClientShips()
            .Single(f => Path.GetFileName(f) == StartupRegistrationFile));

        Assert.Contains(@"Software\Microsoft\Windows\CurrentVersion\Run", startup, StringComparison.Ordinal);

        // Task Manager's record is read and never written: the one write-capable call in that file
        // opens the Run key, not StartupApproved.
        Assert.DoesNotContain("ApprovedKeyPath, writable", startup, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateSubKey(ApprovedKeyPath", startup, StringComparison.Ordinal);

        // The palette file reads one key under the current user and only opens it read-only.
        var palette = File.ReadAllText(EverythingTheClientShips()
            .Single(f => Path.GetFileName(f) == PaletteRegistryFile));

        Assert.Contains(@"Software\VRChat\VRChat", palette, StringComparison.Ordinal);
        Assert.Contains("writable: false", palette, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateSubKey", palette, StringComparison.Ordinal);
        Assert.DoesNotContain("SetValue", palette, StringComparison.Ordinal);
        Assert.DoesNotContain("DeleteValue", palette, StringComparison.Ordinal);
        Assert.DoesNotContain("DeleteSubKey", palette, StringComparison.Ordinal);

        foreach (var source in new[] { registration, startup, palette })
        {
            Assert.DoesNotContain("LocalMachine", source, StringComparison.Ordinal);
            Assert.DoesNotContain("HKEY_LOCAL_MACHINE", source, StringComparison.Ordinal);
        }
    }

    /// <summary>The one file allowed to talk to the installer and updater.</summary>
    private const string UpdatesFile = "Updates.cs";

    [Fact]
    public void TheOnlyFileThatTalksToTheInstallerIsUpdatesCs()
    {
        // The client ships inside Velopack's installer, and Velopack is how it learns about and
        // downloads newer versions of itself. That library is also the one thing in the client
        // that starts another program: its own Update.exe, from Modbot's install folder, to swap
        // the files while Modbot is not running. The ban on System.Diagnostics.Process above still
        // covers every file the client ships -- including this one -- so the client's own code
        // never launches anything; and the library that does is reachable from exactly one file,
        // which has to carry the plain-language disclosure of what it reads, downloads and never
        // does (M3 9.2: updates are visible, never forced, and can be turned off).
        var touching = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("Velopack", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal([UpdatesFile], touching);

        var updates = File.ReadAllText(EverythingTheClientShips().Single(f => Path.GetFileName(f) == UpdatesFile));

        Assert.Contains("<remarks>", updates, StringComparison.Ordinal);
        Assert.Matches(Discloses, updates);
        Assert.Contains("never restarts Modbot while Modbot is running", updates, StringComparison.Ordinal);
        Assert.Contains("SetAutoApplyOnStartup(false)", updates, StringComparison.Ordinal);
    }

    /// <summary>Anything that would capture what is on a screen, by any route.</summary>
    /// <remarks>
    /// The list grew on 2026-09-19 with the routes the clips recorder itself uses — the desktop
    /// duplication and the encoder — so that the way in which the ban was narrowed cannot be used a
    /// second time by a second file. Exactly one file is allowed to match this, and
    /// <see cref="TheOnlyFileThatCanRecordIsScreenRecordingCs"/> names it.
    /// </remarks>
    private static readonly Regex ScreenCapture = new(
        @"\b(CopyFromScreen|BitBlt|PrintWindow|GetDC|GraphicsCaptureItem|GraphicsCapturePicker"
        + @"|Direct3D11CaptureFrame|DwmGetWindow|RenderTargetBitmap|CaptureScreen|Screenshot"
        + @"|DuplicateOutput|IDXGIOutputDuplication|AcquireNextFrame|MFCreateSinkWriterFromURL"
        + @"|IMFSinkWriter|MFCreateSinkWriterFromMediaSink)\b",
        RegexOptions.Compiled);

    /// <summary>Anywhere a screenshot would be sitting on disk waiting to be read.</summary>
    /// <remarks>
    /// The Videos folder came out of this list on 2026-09-19 and got a rule of its own
    /// (<see cref="TheOnlyFileThatNamesYourVideosFolderIsClipsFolderCs"/>), because one file now
    /// writes clips there. Pictures, Documents, the Desktop and VRChat's own screenshot folder are
    /// still banned everywhere, that file included: writing a clip a moderator asked for is a
    /// different act from reading pictures they did not.
    /// </remarks>
    private static readonly Regex ScreenshotFolders = new(
        @"(SpecialFolder\s*\.\s*(MyPictures|MyDocuments|Desktop)"
        + @"|VRChat[\\/]{1,2}Screenshots|VRChat[\\/]{1,2}Pictures|""Screenshots"")",
        RegexOptions.Compiled);

    /// <summary>The moderator's own video folder, which one file writes saved clips into.</summary>
    private static readonly Regex VideosFolder = new(
        @"SpecialFolder\s*\.\s*MyVideos\b",
        RegexOptions.Compiled);

    /// <summary>Anything that asks Windows about another program's window.</summary>
    /// <remarks>
    /// Added on 2026-09-19, when a clip became VRChat's window rather than the whole monitor. The
    /// recorder has to be told where VRChat is drawn and whether it is the window in front, which
    /// means asking Windows about a window that is not Modbot's. That is one named ask for one
    /// named window; the client still never enumerates windows and never enumerates processes, and
    /// exactly one file is allowed to match this.
    /// On 2026-10-05 the question moved out of the recorder into its own small file,
    /// <c>VRChatWindow.cs</c>, because the desktop overlay needs the same answer to sit beside
    /// VRChat's menu; two users of one question are served by one place, and the rule stays at one
    /// file rather than growing to two.
    /// </remarks>
    private static readonly Regex AsksAboutAnotherWindow = new(
        @"\b(FindWindowW|FindWindowExW|EnumWindows|EnumChildWindows|GetForegroundWindow|GetClientRect"
        + @"|GetWindowRect|ClientToScreen|IsIconic|GetWindowThreadProcessId|WindowFromPoint|GetClassNameW|DwmGetWindowAttribute)\b",
        RegexOptions.Compiled);

    /// <summary>The one file allowed to record a picture of a screen.</summary>
    private const string RecordingFile = "ScreenRecording.cs";

    /// <summary>The file that cuts a shorter copy out of a recording that already exists.</summary>
    private const string CutterFile = "WindowsClipCutter.cs";

    /// <summary>The routes to a picture of a screen: <see cref="ScreenCapture"/> without the two names for the video writer.</summary>
    private static readonly Regex TakesAPictureOfAScreen = new(
        @"\b(CopyFromScreen|BitBlt|PrintWindow|GetDC|GraphicsCaptureItem|GraphicsCapturePicker"
        + @"|Direct3D11CaptureFrame|DwmGetWindow|RenderTargetBitmap|CaptureScreen|Screenshot"
        + @"|DuplicateOutput|IDXGIOutputDuplication|AcquireNextFrame)\b",
        RegexOptions.Compiled);

    /// <summary>The one file allowed to ask Windows about another program's window.</summary>
    private const string WindowLookupFile = "VRChatWindow.cs";

    /// <summary>The one file allowed to name the moderator's own Videos folder.</summary>
    private const string ClipsFolderFile = "ClipsFolder.cs";

    [Fact]
    public void TheGuardsAreActuallyLookingAtSomething()
    {
        // A scan over an empty file set passes every ban in this class while proving nothing, and
        // it would pass silently the day somebody renames a project directory.
        Assert.True(ClientSources().Count() > 20, "The engine's source files were not found.");
        Assert.True(EverythingTheClientShips().Count() > ClientSources().Count(),
            "The window's source files were not found.");

        // And the bans catch what they are aimed at, rather than being regexes that match nothing.
        Assert.Matches(ScreenCapture, "var bitmap = Graphics.CopyFromScreen(0, 0, 0, 0, size);");
        Assert.Matches(ScreenCapture, "var duplication = output1.DuplicateOutput(device);");
        Assert.Matches(ScreenshotFolders, @"Path.Combine(pictures, ""VRChat\Screenshots"")");
        Assert.Matches(ScreenshotFolders, "Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)");
        Assert.Matches(VideosFolder, "Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)");
        Assert.Matches(AsksAboutAnotherWindow, "var handle = FindWindowW(null, \"VRChat\");");
        Assert.Matches(AsksAboutAnotherWindow, "EnumWindows(callback, IntPtr.Zero);");
        Assert.DoesNotMatch(AsksAboutAnotherWindow, "var placement = Window.Position;");
        Assert.DoesNotMatch(ScreenshotFolders, "Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)");
        Assert.Matches(SoundCapture, "using var capture = new WasapiCapture(device);");
        Assert.Matches(SoundCapture, "enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)");
        Assert.Matches(SoundCapture, "enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active)");
        Assert.Matches(SoundCapture, "var mic = capture.CaptureOpenDevice(null, 16000, BufferFormat.Mono16, 1024);");
        Assert.Matches(SoundCapture, "var recorder = new WasapiRecorderBuilder().WithSharedMode().Build();");
        Assert.Matches(SoundCapture, "var matcher = new KeywordSpotter(config);");
        Assert.Matches(SoundCapture, "stream.AcceptWaveform(16000, samples);");
        Assert.DoesNotMatch(SoundCapture, "enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)");
        Assert.DoesNotMatch(SoundCapture, "await player.PlayAsync(clip, device, cancellationToken);");
        Assert.Matches(SoundCapture, "await AudioClient.ActivateProcessLoopbackAsync(id, mode);");
        Assert.Matches(WholeMachineSound, "using var everything = new WasapiLoopbackCapture();");
        Assert.Matches(WholeMachineSound, "builder.WithLoopbackCapture().Build();");
        Assert.DoesNotMatch(WholeMachineSound, "builder.WithProcessLoopback(id, ProcessLoopbackMode.IncludeTargetProcessTree);");
        Assert.Matches(ListsWhatElseIsRunning, "var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);");
        Assert.Matches(ListsWhatElseIsRunning, "foreach (var session in device.AudioSessionManager.Sessions)");
        Assert.Matches(AsksWhoPublishedAPipe, "if (GetNamedPipeServerProcessId(pipe, out var owner))");
        Assert.DoesNotMatch(AsksWhoPublishedAPipe, "var client = new NamedPipeClientStream(\".\", pipeName);");
    }

    [Fact]
    public void TheOnlyFileThatCanRecordIsScreenRecordingCs()
    {
        // This ban used to be total. M3 3.1.1 said screen capture was forbidden permanently, and
        // that was the right rule for a client that had no reason to want it. On 2026-09-19 a
        // moderator asked to be able to keep the last few minutes and save them when something
        // happens, and the rule was narrowed rather than dropped: the capability exists, in one
        // file, off unless a person switches it on, with nothing it records leaving the PC except
        // a cut copy for a clip request the server made (HttpClipUploader.cs, 2026-10-24).
        // The clips design spec carries the whole argument.
        //
        // The shape of the narrowing matters as much as the narrowing. A capability in one named
        // file is answerable -- "show me where this program records" has a one-word answer. A
        // capability anywhere is not. So the ban stands everywhere else, this list of routes grew
        // to include the ones the new file uses, and a second file learning any of them fails the
        // build.
        var recording = EverythingTheClientShips()
            .Where(f => ScreenCapture.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        // The second name is the clip cutter (2026-10-24): it has to write a video file to make a
        // shorter copy of one the recorder already wrote, so it names the same video writer. What
        // keeps it from being a second recorder is that it takes a path, not a picture, and that
        // none of the routes to a screen below appear in it.
        Assert.Equal([RecordingFile, CutterFile], recording);

        var cutter = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == CutterFile));
        Assert.DoesNotMatch(TakesAPictureOfAScreen, cutter);

        var source = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == RecordingFile));

        // The same plain-language disclosure every reading and sending file carries, and the two
        // claims that make this one bounded.
        //
        // One of those two used to be "No sound". It was true until 2026-09-19 and it is not true
        // now: a clip carries VRChat's own sound, and pretending otherwise in the file that writes
        // the clip would be the worst place in the codebase to leave a stale promise. What stands
        // in its place is the claim that survived -- two named programs and never the machine --
        // and the one that never moved: nothing leaves the PC.
        Assert.Contains("<remarks>", source, StringComparison.Ordinal);
        Assert.Matches(Discloses, source);
        Assert.DoesNotContain("No sound.", source, StringComparison.Ordinal);
        Assert.Contains("Nothing else the machine is playing is ever", source, StringComparison.Ordinal);
        Assert.Contains("What leaves the machine: nothing", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRecorderIsOnlyEverBuiltInOnePlaceAndIsOffUntilItIsSwitchedOn()
    {
        // "What does this program start, and when" has to stay answerable now that one of the
        // answers is a screen recorder. One place builds it, that place is the same one that owns
        // every other switch, and the settings it reads default to off -- so an existing client
        // updated into a version that can record does not start recording.
        var building = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("new ScreenRecording(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal(["Program.cs"], building);

        var settings = File.ReadAllText(Path.Combine(
            FindRepoRoot(), "src", "Modbot.Companion", "Clips", "ClipSettings.cs"));

        Assert.Contains("bool On = false", settings, StringComparison.Ordinal);
    }

    [Fact]
    public void RecordingIsWindowsOnlyAndSaysSoRatherThanFailingQuietly()
    {
        // Linux was looked at again on 2026-09-19 and left alone, and the reasoning is in the clips
        // design spec: capturing one window is possible under X11 and under the Wayland portal, but
        // there is no encoder a client that may not start a process can reach, and a recorder that
        // wrote corrupt files would be worse than an honest "only on Windows".
        //
        // So the answer has to stay one plain sentence rather than a silent nothing, and the
        // decision has to stay in the one place that can make it.
        var source = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == RecordingFile));

        Assert.Contains("Supported => OperatingSystem.IsWindows()", source, StringComparison.Ordinal);
        Assert.Contains("only works on Windows", source, StringComparison.Ordinal);

        // And nothing anywhere in the client runs another program to do the encoding, which is the
        // route a Linux recorder would have had to take. The Process ban above is the whole of it;
        // this names the two libraries somebody would reach for instead.
        foreach (var forbidden in new[] { "ffmpeg", "libavcodec" })
        {
            var offenders = EverythingTheClientShips()
                .Where(f => File.ReadAllText(f).Contains(forbidden, StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .Order()
                .ToList();

            Assert.True(
                offenders.Count == 0,
                $"The client does not ship or drive an encoder of its own; found {forbidden} in "
                + string.Join(", ", offenders));
        }
    }

    [Fact]
    public void ARecorderWithNoPictureSaysSoRatherThanHandingOverABlackFile()
    {
        // The failure this exists for was real: a clip file of exactly the right length whose
        // picture was black, because the rule while VRChat is not the window in front is to write
        // the last picture of it again and there had never been a first one. A moderator finds
        // that out at the moment they need the clip, which is the worst possible moment.
        //
        // The fix is a shape rather than a patch: nothing is written and no encoder is even opened
        // until one real picture has been copied, and a save asked for before that is refused in
        // words. There is no screen in CI, so this is checked where it can be -- that the recorder
        // still carries the flag and still refuses -- with the state machine either side of it
        // tested properly in ClipRecordingRuleTests and ClipButtonRuleTests.
        var source = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == RecordingFile));

        Assert.Contains("public bool AnyPictureTaken", source, StringComparison.Ordinal);
        Assert.Contains("Nothing has been recorded from VRChat's window yet.", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SwitchingRecordingOffGivesBackEverythingItTook()
    {
        // "Off means nothing is built" is only half a promise if off does not also mean nothing is
        // still held. Two ways it was not: Media Foundation was started and never given back, so
        // switching Clips off released the graphics device, the duplication and the encoder and
        // left the platform up for the rest of the session; and a recording thread that did not
        // stop when it was asked had its only handle dropped while it still held all of that, at
        // which point a second recorder could be built beside it and the two files it was still
        // writing were deleted underneath it.
        //
        // There is no screen in CI, so this checks what it can: that the pair exists in the one
        // file allowed to record, and that the one place that builds a recorder asks first.
        var source = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == RecordingFile));

        Assert.Contains("MFStartup", source, StringComparison.Ordinal);
        Assert.Contains("MFShutdown", source, StringComparison.Ordinal);
        Assert.Contains("public static bool StillStopping", source, StringComparison.Ordinal);

        var building = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == "Program.cs"));

        Assert.Contains("ScreenRecording.StillStopping", building, StringComparison.Ordinal);
    }

    [Fact]
    public void NothingTheClientShipsGoesLookingForScreenshotsOnDisk()
    {
        // Reading a folder full of screenshots is the same disclosure as taking one, reached by a
        // different route, and it is the route somebody would take while believing they had
        // avoided the ban above.
        var offenders = EverythingTheClientShips()
            .Where(f => ScreenshotFolders.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "The client reads VRChat's log directory and nothing else; found picture or screenshot "
            + "paths in " + string.Join(", ", offenders));
    }

    [Fact]
    public void TheOnlyFileThatAsksWindowsAboutVRChatsWindowIsVRChatWindowCs()
    {
        // A clip is VRChat's window, so the recorder has to be told where that window is drawn and
        // whether it is the one in front; the desktop overlay is told the same to sit beside
        // VRChat's menu. That is a real capability -- knowing something about a program that is
        // not Modbot -- and it is held to the same shape as the recording itself: one named file,
        // asking for one named window, for whoever needs the answer.
        //
        // What is still banned everywhere, this file included, is a *list*: the client does not
        // enumerate windows and does not enumerate processes (the System.Diagnostics.Process ban
        // above). "What does this program know about the rest of your PC" therefore still has a
        // short answer -- VRChat's window, its size, and whether you are looking at it.
        var asking = EverythingTheClientShips()
            .Where(f => AsksAboutAnotherWindow.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal([WindowLookupFile], asking);

        var source = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == WindowLookupFile));

        // It looks for VRChat by name, rather than walking what else is open.
        Assert.Contains("\"VRChat\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("EnumWindows", source, StringComparison.Ordinal);
        Assert.DoesNotContain("EnumChildWindows", source, StringComparison.Ordinal);

        // By name *and* class, never by name alone. On 2026-10-10 the fallback to the title alone
        // let the bubble and the overlay panel attach to Steam's launch-options dialog for VRChat,
        // which is also titled "VRChat". Only a Unity game's window has the class, so the class
        // is what tells VRChat from a dialog that borrows its name, without ever looking at what
        // else is running.
        Assert.DoesNotMatch(new Regex(@"FindWindowW\s*\(\s*null\b"), source);
        Assert.Contains("FindWindowW(UnityWindowClass, Title)", source, StringComparison.Ordinal);
        Assert.Contains("GetClassNameW(", source, StringComparison.Ordinal);

        // It reads no key and watches no event: no keyboard hook, no key-state call, no event hook.
        foreach (var forbidden in new[] { "SetWindowsHookEx", "GetAsyncKeyState", "GetKeyState", "SetWinEventHook" })
            Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);

        // The recorder asks it, and asks nothing of Windows itself.
        var recorder = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == RecordingFile));
        Assert.Contains("VRChatWindow.Look(", recorder, StringComparison.Ordinal);
    }

    [Fact]
    public void TheOnlyFileThatNamesYourVideosFolderIsClipsFolderCs()
    {
        // Saved clips go into the machine's own Videos folder, so exactly one file asks Windows
        // where that is -- to write into it, never to read what is already there. Pictures,
        // Documents, the Desktop and VRChat's own screenshot folder stay banned everywhere by the
        // rule above, this file included, because a folder a moderator asked Modbot to write into
        // is a different thing from a folder full of things they did not.
        var naming = EverythingTheClientShips()
            .Where(f => VideosFolder.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal([ClipsFolderFile], naming);
    }

    [Fact]
    public void OnlyTheEighteenDeclaredPlacesMakeOutboundRequests()
    {
        // "What does this program send, and where" should have a short, complete answer findable
        // by somebody who has never seen the codebase. Eighteen files, each with a remarks block
        // saying what it sends: one posts observations, one asks the time, one trades a pairing
        // code for a token, one reads the overlay's context, one holds the overlay's live
        // WebSocket open, one backs the client's events up to Modbot Cloud (cloud event backup
        // spec), one fetches the voice -- once, from one pinned address, with nothing attached --
        // one fetches the phrase model the same way, added on 2026-09-19, and one reads the
        // sponsors, early adopters and contributors the Credits page shows, and one sends a
        // staff heads-up when a moderator presses Place or Clear (HeadsUps.cs, added 2026-10-02,
        // one POST per press and nothing ahead of it), and one sends the recorded clip for a clip
        // request the server made (HttpClipUploader.cs, added 2026-10-24: one upload, or one short
        // answer, per request -- a short answer also follows an upload that failed, and a server
        // that refuses the "not recording" answer is sent a second one -- only while Send clips for
        // my actions is ticked, to the server that asked, with the device token), and one fetches
        // the speech model for Dictate the same way
        // as the phrase model (DictationDownload.cs, added 2026-11-05: one download, the first time
        // somebody taps Dictate, never in a test copy), and one asks AI Chat whether the owner may use it and
        // sends the text that was dictated (HttpChatClient.cs, added 2026-11-05: a GET with no body, and
        // one POST of text per message, to the paired server only, with the device token), and one asks
        // whether the owner may send feedback, has the words tidied and saves the feedback they confirmed
        // (HttpFeedbackClient.cs, added 2026-11-18: a GET with no body, one POST of the words per
        // tidy and one POST of the confirmed text per send, to the paired server only, with the device
        // token, never to Modbot Cloud or GitHub; since 2026-12-12 the tidy POST also carries the words
        // of a listening session, the moderator's and what others said in VRChat), and one marks a person's avatar as a problem when a
        // moderator presses Mark avatar on their card (ProblemAvatars.cs, added 2026-11-17: one POST per
        // press carrying only the person's VRChat id, to the paired server only, with the device token),
        // and one asks each paired server whether it is there when somebody presses Check my setup
        // (SetupSiteProbe.cs, added 2026-12-06: one GET of the group's rules with no body, to the paired
        // server only, with the device token), and one reads where the device's owner stands on the automatic
        // roles (StandingClient.cs, added 2026-12-06: a GET with no body per paired server, at most once a
        // minute, with the device token), and one tells each paired server how the companion is doing
        // (HttpCompanionHealthClient.cs, added 2026-12-06: one POST of the health report about once a
        // minute, to the paired server only, with the device token, nothing while paused or in a test
        // copy, and one last note when Send health to the server is turned off), and one sends what was
        // said in a clip the moderator saved, written out on their PC (ClipTexts.cs, added 2026-12-08: one
        // POST of the words per saved clip, with the clip's fingerprint and where it was saved, to the
        // paired server whose group owns the instance only, with the device token, only while Tell the
        // group's Modbot when I save a clip is ticked, never the clip or any sound of it). Nothing else
        // reaches the network.
        //
        // The ninth is a download and nothing else, and so is the twelfth. The thirteenth and the
        // fourteenth send text and never a sound. Nothing a microphone hears reaches the network
        // from anywhere in this client, and the file that opens the microphone cannot reach it at
        // all (NothingTheClientShipsCanKeepOrSendWhatAMicrophoneHeard).
        //
        // Two of the fourteen are the overlay's: HttpOverlayReadClient and LiveSocket. The overlay's
        // driver is the only thing that builds them for a panel, so while both overlays are
        // switched off they run for one reason only: the clip link (ClipLinks.cs), which is a
        // second user of the same two and adds no sender of its own. It stays open while the
        // companion runs, and it asks for no presence, only clip requests, which are acted on only
        // while Send clips for my actions is on
        // (TheClipLinkIsBuiltOnlyInProgramAndWantedWhetherOrNotSendClipsIsOn). The notification overlay is
        // fed by the same two, so it is reason enough on its own for them to be running -- which
        // is exactly what a moderator asking to be told about flagged arrivals has asked for.
        var senders = ClientSources()
            .Where(f => Regex.IsMatch(
                File.ReadAllText(f),
                @"\b_?http\s*\.(SendAsync|GetAsync|PostAsync|PutAsync|DeleteAsync)|new ClientWebSocket\("))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal(
            [
                "ClipTexts.cs",
                "CloudCredits.cs",
                "DictationDownload.cs",
                "HeadsUps.cs",
                "HttpChatClient.cs",
                "HttpClipUploader.cs",
                "HttpCloudLogClient.cs",
                "HttpCompanionHealthClient.cs",
                "HttpFeedbackClient.cs",
                "HttpIngestTransport.cs",
                "HttpOverlayReadClient.cs",
                "HttpPairingClient.cs",
                "HttpServerTimeProbe.cs",
                "LiveSocket.cs",
                "PhraseDownload.cs",
                "ProblemAvatars.cs",
                "SetupSiteProbe.cs",
                "StandingClient.cs",
                "VoiceDownload.cs",
            ],
            senders);
    }

    [Fact]
    public void TheClipLinkIsBuiltOnlyInProgramAndWantedWhetherOrNotSendClipsIsOn()
    {
        var building = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("new ClipLinks(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal(["Program.cs"], building);

        var program = File.ReadAllText(EverythingTheClientShips().Single(f => Path.GetFileName(f) == "Program.cs"));

        // Open the whole time the companion runs, so the server sees it as open and paired; what a
        // clip request on it does is decided by the switch, in ClipSender.
        Assert.Contains("_clipLinks?.Want(_livePairings", program, StringComparison.Ordinal);
        Assert.DoesNotContain("_clipLinks?.Want(settings.SendForActions", program, StringComparison.Ordinal);
        Assert.Contains("sendIsOn: () => _state?.Settings.Clips.SendForActions == true", program, StringComparison.Ordinal);
    }

    [Fact]
    public void ATestCopyBuildsNoCloudClientNoCreditsReadAndNoDownload()
    {
        // A test copy (MODBOT_DATA_FOLDER) once backed a real VRChat log's events up to Modbot
        // Cloud, registered a Cloud install and read the credits, because event backup is on in a
        // fresh settings file (2026-10-04). A test copy makes no request of its own now: the only
        // place each of these is built checks the data folder first and returns before building
        // it, and none of them is built anywhere else.
        var program = File.ReadAllText(EverythingTheClientShips().Single(f => Path.GetFileName(f) == "Program.cs"));
        var voice = File.ReadAllText(EverythingTheClientShips().Single(f => Path.GetFileName(f) == "VoiceHost.cs"));
        var dictation = File.ReadAllText(EverythingTheClientShips().Single(f => Path.GetFileName(f) == "CompanionHost.Dictation.cs"));

        GuardedFirst(program, "private void StartCloudBackup(", "if (!_data.MayUseCloud)", "new HttpCloudLogClient(");
        GuardedFirst(program, "private void StartCloudBackup(", "if (!_data.MayUseCloud)", "new DpapiCloudInstallStore(");
        GuardedFirst(program, "private void StartCloudBackup(", "if (!_data.MayUseCloud)", "Event backup to Modbot Cloud is on");
        GuardedFirst(program, "private void StartCredits(", "if (!_data.MayUseCloud)", "new CloudCredits(");
        GuardedFirst(program, "private void StartPhraseDownload(", "if (!_data.MayDownload)", "new PhraseDownload(");
        GuardedFirst(dictation, "private async Task<string?> PrepareDictationModel(", "if (!_data.MayDownload)", "new DictationDownload(");
        GuardedFirst(voice, "private void StartDownload()", "if (!_mayDownload)", "new VoiceDownload(");
        Assert.Contains("mayDownload: _data.MayDownload", program, StringComparison.Ordinal);
        Assert.Contains("Test copy: event backup to Modbot Cloud is off", program, StringComparison.Ordinal);

        foreach (var (made, file) in new[]
                 {
                     ("new HttpCloudLogClient(", "Program.cs"),
                     ("new DpapiCloudInstallStore(", "Program.cs"),
                     ("new CloudCredits(", "Program.cs"),
                     ("new PhraseDownload(", "Program.cs"),
                     ("new DictationDownload(", "CompanionHost.Dictation.cs"),
                     ("new VoiceDownload(", "VoiceHost.cs"),
                     ("new CloudEventBackup(", "Program.cs"),
                 })
        {
            var building = EverythingTheClientShips()
                .Where(f => File.ReadAllText(f).Contains(made, StringComparison.Ordinal))
                .Select(Path.GetFileName)
                .ToList();

            Assert.Equal([file], building);

            var source = file switch
            {
                "Program.cs" => program,
                "CompanionHost.Dictation.cs" => dictation,
                _ => voice,
            };
            Assert.Equal(source.IndexOf(made, StringComparison.Ordinal), source.LastIndexOf(made, StringComparison.Ordinal));
        }
    }

    /// <summary>In the method that starts at <paramref name="method"/>, <paramref name="guard"/> comes before <paramref name="made"/>.</summary>
    private static void GuardedFirst(string source, string method, string guard, string made)
    {
        var start = source.IndexOf(method, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{method} was not found");

        var guarded = source.IndexOf(guard, start, StringComparison.Ordinal);
        var building = source.IndexOf(made, start, StringComparison.Ordinal);

        Assert.True(guarded > start, $"{method} does not check {guard}");
        Assert.True(building > guarded, $"{method} reaches {made} before checking {guard}");

        // The check belongs to this method, not the next one down.
        var next = source.IndexOf("    private ", start + method.Length, StringComparison.Ordinal);
        Assert.True(next < 0 || guarded < next, $"{guard} is not inside {method}");
    }

    /// <summary>Anything that would record sound, by any route: a microphone, a line-in, the
    /// machine's own output, or one named program's output.</summary>
    /// <remarks>
    /// <para>The list grew on 2026-09-19 with the routes the phrase listener itself uses — the
    /// WASAPI recorder, the callback it hands sound over on, and the phrase matcher and its
    /// neighbours in the same library — so that the way in which this ban was narrowed cannot be
    /// used a second time by a second file.</para>
    /// <para>It grew again the same day, with the routes the clip recorder's sound uses — the
    /// per-program activation, its parameter block and the flag that asks for a program's output —
    /// for exactly the same reason. <strong>Two</strong> files were allowed to match this then, and
    /// each is named by its own test: <see cref="TheOnlyFileThatCanListenIsPhraseListeningCs"/> and
    /// <see cref="TheOnlyFileThatCanRecordAProgramsSoundIsClipSoundCs"/>.</para>
    /// <para>It was narrowed again on 2026-11-05, for Dictate: a third file,
    /// <c>DictationListening.cs</c>, may match, so that a moderator can speak a message to the AI
    /// chat. It opens the microphone through the phrase listener's own shared-mode class and holds
    /// the speech engine (<c>AcceptWaveform</c> is why it matches), keeps nothing it hears and
    /// sends nothing. Three files, each named, and nothing else may name a sound-recording API at
    /// all.</para>
    /// </remarks>
    private static readonly Regex SoundCapture = new(
        @"\b(WaveIn|WaveInEvent|WaveInProvider|WasapiCapture|WasapiLoopbackCapture|AudioCaptureClient|IAudioCaptureClient"
        + @"|CaptureOpenDevice|CaptureStart|CaptureSamples|CaptureStop|CaptureCloseDevice|alcCaptureOpenDevice"
        + @"|MediaCapture|AudioRecord|SoundRecorder|eCapture"
        + @"|WasapiRecorder|WasapiRecorderBuilder|CaptureDataAvailableHandler|CaptureBufferLease"
        + @"|WithLoopbackCapture|WithProcessLoopback|StartRecording"
        + @"|ActivateProcessLoopbackAsync|ProcessLoopbackMode|AudioClientActivationParams"
        + @"|AudioClientProcessLoopbackParams|VirtualAudioDeviceProcessLoopback|ActivateAudioInterfaceAsync"
        + @"|KeywordSpotter|KeywordSpotterConfig|KeywordResult|OnlineRecognizer|VoiceActivityDetector"
        + @"|AcceptWaveform|SoundArrived)\b"
        + @"|DataFlow\s*\.\s*(Capture|All)\b"
        + @"|AudioClientStreamFlags\s*\.\s*Loopback\b"
        + @"|Extensions\s*\.\s*EXT\s*\.\s*Capture\b",
        RegexOptions.Compiled);

    /// <summary>
    /// Anything that would hand over <em>everything</em> a PC is playing rather than one named
    /// program's sound.
    /// </summary>
    /// <remarks>
    /// This is the line between recording VRChat and recording somebody's music, and it is banned
    /// everywhere — in the file allowed to record a program's sound as much as anywhere else. There
    /// is no carve-out and there is not meant to be one: a clip may carry VRChat's sound and
    /// Discord's, and a route that hands over the speakers would make "nothing else on your PC" a
    /// promise instead of a fact.
    /// </remarks>
    private static readonly Regex WholeMachineSound = new(
        @"\b(WasapiLoopbackCapture|WithLoopbackCapture|GetDefaultLoopbackCaptureDevice)\b",
        RegexOptions.Compiled);

    /// <summary>
    /// Anything that would tell the client what else is running on the machine.
    /// </summary>
    /// <remarks>
    /// Banned everywhere, with no exception anywhere, including in the two files that record.
    /// Recording one program's sound means naming that program, and there are three easy ways to
    /// name one that all amount to reading a list of somebody's programs: walking what is running,
    /// walking what has windows, or asking the sound system which programs are playing through it.
    /// None of them is used. VRChat is named by its own window and Discord by the connection point
    /// it publishes for other programs to find it by (see
    /// <see cref="TheOnlyFileThatAsksWhichProgramDiscordIsIsClipSoundCs"/>).
    /// </remarks>
    private static readonly Regex ListsWhatElseIsRunning = new(
        @"\b(CreateToolhelp32Snapshot|Process32First|Process32Next|EnumProcesses|OpenProcess"
        + @"|QueryFullProcessImageName|NtQuerySystemInformation|GetProcessesByName"
        + @"|IAudioSessionManager|IAudioSessionManager2|AudioSessionManager|AudioSessionControl"
        + @"|IAudioSessionControl2|GetSessionEnumerator|GetSessionIdentifier)\b",
        RegexOptions.Compiled);

    /// <summary>Anything that asks Windows which program published a named connection point.</summary>
    /// <remarks>
    /// The connection point itself is not the capability and is not banned: the client already
    /// opens one of its own, so that a second copy started by a browser link hands the link to the
    /// copy already running (<c>PairingLinkInbox</c>). What is held to one file is asking Windows
    /// <em>whose</em> a connection point is, which is how Discord is named without reading a list
    /// of somebody's programs.
    /// </remarks>
    private static readonly Regex AsksWhoPublishedAPipe = new(
        @"\bGetNamedPipeServerProcessId\b",
        RegexOptions.Compiled);

    /// <summary>The file allowed to open a microphone while listening for a phrase.</summary>
    private const string ListeningFile = "PhraseListening.cs";

    /// <summary>
    /// The file allowed to open a microphone for Dictate, and the only one that writes speech out as
    /// text. Added 2026-11-05, a narrowing of "one file may open a microphone".
    /// </summary>
    private const string DictationFile = "DictationListening.cs";

    /// <summary>The one file allowed to record another program's sound.</summary>
    private const string ClipSoundFile = "ClipSound.cs";

    [Fact]
    public void TheOnlyFileThatCanListenIsPhraseListeningCs()
    {
        // This ban used to be total. The voice gave the client an audio library, an audio library
        // has a recording half, and the rule was that the client plays and never listens: voice
        // chat sat in the never-recorded column beside keystrokes and the process list (M3 10).
        //
        // On 2026-09-19 a moderator asked to be able to say "Modbot, clip that" inside a headset,
        // where there is no keyboard and no settings screen to reach, and the rule was narrowed
        // rather than dropped: the capability exists, in one file, off unless a person switches it
        // on, only while VRChat is running, with nothing recorded, kept or sent. The listening
        // design spec carries the whole argument.
        //
        // Narrowed again on 2026-11-05 for Dictate (speak a message to the AI chat): a third file,
        // DictationListening.cs, may match. It opens the microphone only through the class in
        // PhraseListening.cs that asks for shared mode, only between a tap and the next tap (or
        // sixty seconds), and writes the sound out as text and drops it. The rules below hold for
        // it as they do for the first, in its own test.
        //
        // The shape of the narrowing matters as much as the narrowing. A capability in one named
        // file is answerable -- "show me where this program listens" has a one-word answer. So the
        // ban stands everywhere else, the list of routes above grew to include the ones the new
        // file uses, and a second file learning any of them fails the build.
        //
        // What moved later the same day, and what did not. A clip is no longer silent: it carries
        // VRChat's own sound, which means voices, and ClipSound.cs is the second file allowed to
        // match the ban above. That is a second file, not a wider rule -- it records what a named
        // program *plays* and cannot open a microphone, and this file can open a microphone and
        // still keeps nothing it hears. Neither of them can record what the machine is playing.
        var listening = EverythingTheClientShips()
            .Where(f => SoundCapture.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal([ClipSoundFile, DictationFile, ListeningFile], listening);

        var source = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == ListeningFile));

        // The same plain-language disclosure every reading and sending file carries, and the three
        // claims that make this one bounded: nothing kept, nothing sent, and a shared device.
        Assert.Contains("<remarks>", source, StringComparison.Ordinal);
        Assert.Matches(Discloses, source);
        Assert.Contains("Nothing is recorded. Nothing is kept. Nothing is sent.", source, StringComparison.Ordinal);
        Assert.Contains("What leaves the machine: nothing", source, StringComparison.Ordinal);

        // Shared mode, never exclusive. This is the line that keeps VRChat's own microphone
        // working while Modbot listens, and the call that would break it must never appear.
        Assert.Contains("WithSharedMode()", source, StringComparison.Ordinal);
        Assert.DoesNotContain("WithExclusiveMode", source, StringComparison.Ordinal);
        Assert.DoesNotContain("AudioClientShareMode.Exclusive", source, StringComparison.Ordinal);

        // And it listens to a microphone, never to what the PC is playing.
        Assert.DoesNotContain("Loopback", source, StringComparison.Ordinal);

        // Built the slow way, and never the quick one. Windows sets the routing that follows the
        // default microphone up asynchronously and refuses the plain build outright, which is how
        // this file spent its first evening never opening a microphone once -- every moderator who
        // switched listening on got the audio library's own complaint in red on the settings card
        // and nothing else. Naming it here means the next person to touch this file finds out at
        // build time rather than on somebody's PC.
        Assert.Contains("BuildAsync()", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"\.Build\s*\("), source);
    }

    [Fact]
    public void TheDictationFileKeepsAndSendsNothingAndOpensTheMicrophoneOnlyShared()
    {
        // The third file allowed to match the sound ban (2026-11-05, see SoundCapture). It is
        // held to the same promises as the phrase listener: nothing kept, nothing sent, a shared
        // microphone, never what the PC is playing.
        var source = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == DictationFile));

        Assert.Contains("<remarks>", source, StringComparison.Ordinal);
        Assert.Matches(Discloses, source);
        Assert.Contains("Nothing is saved. Nothing is sent.", source, StringComparison.Ordinal);
        Assert.Contains("What leaves the machine: nothing", source, StringComparison.Ordinal);

        // The microphone comes from the one class that asks for shared mode, so this file has no
        // way to ask for the exclusive mode that would lock VRChat out, and does not try.
        Assert.Contains("PhraseListening.SharedMicrophone", source, StringComparison.Ordinal);
        Assert.DoesNotContain("WithExclusiveMode", source, StringComparison.Ordinal);
        Assert.DoesNotContain("AudioClientShareMode.Exclusive", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Loopback", source, StringComparison.Ordinal);

        // It asks Windows for no list of devices: the caller hands it the id.
        Assert.DoesNotContain("MMDeviceEnumerator", source, StringComparison.Ordinal);
        Assert.DoesNotContain("DataFlow", source, StringComparison.Ordinal);

        // The speech engine is in this file and the phrase listener, which has its own, and nowhere else.
        var engine = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("AcceptWaveform", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal([DictationFile, ListeningFile], engine);
    }

    [Fact]
    public void TheOnlyFileThatCanRecordAProgramsSoundIsClipSoundCs()
    {
        // A clip was a silent picture until 2026-09-19, and the client said so in its source, on
        // its documentation site and in its privacy policy. A moderator asked for clips to carry
        // VRChat's own sound, because a silent picture of somebody being abusive shows nothing,
        // and the promise was narrowed rather than dropped: one file may record sound a program is
        // playing, VRChat always and Discord only when somebody ticked that box, with nothing else
        // the machine is playing reachable from anywhere in the client.
        //
        // The shape is the same as every other narrowing here. One named file, so "show me where
        // this program records sound" has a two-word answer; the ban list above grew to include
        // the routes this file uses, so a second file cannot reuse the exception; and the route
        // that would hand over the speakers is banned everywhere, this file included, which is
        // what makes "never your music" a fact rather than a promise.
        var recording = EverythingTheClientShips()
            .Where(f => AsksWhoPublishedAPipe.IsMatch(File.ReadAllText(f))
                || File.ReadAllText(f).Contains("WithProcessLoopback", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal([ClipSoundFile], recording);

        // Clips' recording is started in one place: the recorder, which only exists while Clips is
        // on and VRChat is running. The one other time VRChat's sound is taken is a listening
        // session somebody asked for, whose class is built in one place too.
        var session = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("new GameSound(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Equal(["CompanionHost.Session.cs"], session);

        var starting = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("ClipSound.Start(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal([RecordingFile], starting);

        var source = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == ClipSoundFile));

        // The same plain-language disclosure every reading and sending file carries.
        Assert.Contains("<remarks>", source, StringComparison.Ordinal);
        Assert.Matches(Discloses, source);
        Assert.Contains("What leaves the machine: nothing", source, StringComparison.Ordinal);

        // One named program at a time, and its own children -- because the part of a program that
        // plays the sound is rarely the part with the window.
        Assert.Contains(
            "WithProcessLoopback(processId, ProcessLoopbackMode.IncludeTargetProcessTree)",
            source,
            StringComparison.Ordinal);

        // It records what a program plays. It is not a microphone, does not ask for one, and does
        // not ask Windows which recording devices exist.
        Assert.DoesNotContain("WithDefaultDeviceStreamRouting", source, StringComparison.Ordinal);
        Assert.DoesNotContain("MMDeviceEnumerator", source, StringComparison.Ordinal);
        Assert.DoesNotContain("WithExclusiveMode", source, StringComparison.Ordinal);

        // And it keeps nothing and sends nothing of its own: the sound it hands over goes into the
        // clip the recorder is already writing, on the same disk, and nowhere else.
        foreach (var forbidden in new[]
                 {
                     "File.", "FileStream", "StreamWriter", "Directory.",
                     "HttpClient", "ClientWebSocket", "WaveFileWriter",
                 })
        {
            Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NothingTheClientShipsCanRecordWhatTheWholeMachineIsPlaying()
    {
        // This is the whole of the difference between recording VRChat and recording somebody's
        // music, and it is the thing the moderator who asked for sound in clips asked for by name:
        // VRChat, optionally Discord, and no other system audio.
        //
        // There is no carve-out, not even for the file that records a program's sound. A clip is
        // built from one named program's output at a time. Handing over the speakers and filtering
        // afterwards is not the same thing and is not available here.
        var offenders = EverythingTheClientShips()
            .Where(f => WholeMachineSound.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "A clip carries VRChat's sound and Discord's, never the machine's; found a route to "
            + "everything this PC is playing in " + string.Join(", ", offenders));
    }

    [Fact]
    public void NothingTheClientShipsAsksWhatElseIsRunningOnThePc()
    {
        // Recording one program's sound means naming that program, and the three obvious ways to
        // name one all come down to reading a list of somebody's programs: walking what is
        // running, walking what has windows, or asking the sound system which programs are playing
        // through it. Taking any of them to get sound into a clip would have cost a promise this
        // client makes everywhere -- no list of your processes, no list of your windows -- for a
        // convenience.
        //
        // So none of them is used. VRChat is named by its own window, which the recorder already
        // had, and Discord by the connection point Discord itself publishes for other programs to
        // find it by. This is the ban that keeps the alternatives out.
        var offenders = EverythingTheClientShips()
            .Where(f => ListsWhatElseIsRunning.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "The client never asks what else is running on the machine; found it in "
            + string.Join(", ", offenders));
    }

    [Fact]
    public void TheOnlyFileThatAsksWhichProgramDiscordIsIsClipSoundCs()
    {
        // Discord has no window Windows can be asked for by name -- its title is whichever channel
        // is open -- so it is named by the connection point it publishes so that games can tell it
        // what somebody is playing. One named ask for one named thing, the same shape as asking
        // for VRChat's window by name.
        //
        // What that ask may do is as narrow as the ask itself: it opens the connection, asks
        // Windows which process published it, and closes it. Nothing is written to it and nothing
        // is read from it, so Discord is never spoken to and no account, presence or anything else
        // is exchanged.
        var asking = EverythingTheClientShips()
            .Where(f => AsksWhoPublishedAPipe.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal([ClipSoundFile], asking);

        var source = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == ClipSoundFile));

        Assert.Contains("GetNamedPipeServerProcessId", source, StringComparison.Ordinal);

        // Nothing is ever written to it or read from it.
        foreach (var forbidden in new[] { ".Write(", ".WriteAsync(", ".Read(", ".ReadAsync(", "StreamReader" })
            Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
    }

    [Fact]
    public void ThereIsNoSettingForAnythingButVRChatsSoundAndDiscords()
    {
        // The settings file is the other place a "record everything" could appear, and it would
        // look entirely reasonable sitting beside the folder and the minutes. There are two sound
        // fields and there is meant to be no third: VRChat's, which has no field at all because it
        // is what Clips means, and Discord's, which is its own and is off.
        var settings = File.ReadAllText(Path.Combine(
            FindRepoRoot(), "src", "Modbot.Companion", "Clips", "ClipSettings.cs"));

        Assert.Contains("bool DiscordSound = false", settings, StringComparison.Ordinal);

        foreach (var forbidden in new[] { "SystemSound", "AllSound", "DesktopSound", "MachineSound" })
            Assert.DoesNotContain(forbidden, settings, StringComparison.Ordinal);
    }

    [Fact]
    public void ListeningIsOnlyEverBuiltInOnePlaceAndIsOffUntilItIsSwitchedOn()
    {
        // "What does this program start, and when" has to stay answerable now that one of the
        // answers is a microphone. One place builds the listener, that place is the same one that
        // owns every other switch, and the settings it reads default to off -- so an existing
        // client updated into a version that can listen does not open a microphone.
        var building = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("new PhraseListening(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal(["Program.cs"], building);

        var settings = File.ReadAllText(Path.Combine(
            FindRepoRoot(), "src", "Modbot.Companion", "Listening", "ListeningSettings.cs"));

        Assert.Contains("bool On = false", settings, StringComparison.Ordinal);
    }

    [Fact]
    public void TheOnlyEndpointsAskedForOutsideTheListenerAreOutputs()
    {
        // Belt and braces for the ban above: every place the Windows audio system is asked for
        // devices names a direction explicitly, so nothing enumerates "all" and picks.
        //
        // This test did not have to move when the microphone ban was first narrowed on
        // 2026-09-19, because the listener asked Windows to route whichever device was the default
        // microphone rather than asking which microphones this PC had. Later the same day a
        // moderator asked to be able to pick between a headset microphone and a desk one, and
        // asking for that list is asking for capture endpoints. So this is narrowed the same way
        // everything else about listening is narrowed: ONE named file may ask, the file is the one
        // that was already allowed to open a microphone, and every other file the client ships
        // still asks only for outputs.
        //
        // The exception cannot be reused. "DataFlow.Capture" is in the SoundCapture ban above, so
        // a second file naming it fails TheOnlyFileThatCanListenIsPhraseListeningCs before it gets
        // here, and "DataFlow.All" -- ask for everything and pick -- stays banned everywhere
        // including inside the listener.
        var audio = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("MMDeviceEnumerator", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(audio);

        foreach (var file in audio)
        {
            var source = File.ReadAllText(file);
            var listener = Path.GetFileName(file) == ListeningFile;

            // Nothing anywhere asks for every direction at once, the listener included.
            Assert.DoesNotContain("DataFlow.All", source, StringComparison.Ordinal);

            foreach (Match ask in Regex.Matches(source, @"(EnumerateAudioEndPoints|GetDefaultAudioEndpoint|HasDefaultAudioEndpoint)\s*\(\s*DataFlow\s*\.\s*(\w+)"))
            {
                var direction = ask.Groups[2].Value;

                if (listener)
                    Assert.Equal("Capture", direction);
                else
                    Assert.Equal("Render", direction);
            }
        }

        // And the one file that may ask says, in its own words, that this is the only place it
        // happens and that the switch being off means nothing is asked at all.
        var listening = File.ReadAllText(
            EverythingTheClientShips().Single(f => Path.GetFileName(f) == ListeningFile));

        Assert.Contains("only while listening is switched on", listening, StringComparison.Ordinal);
    }

    [Fact]
    public void NothingTheClientShipsCanKeepOrSendWhatAMicrophoneHeard()
    {
        // The narrowing above is "it may listen", not "it may record". So the one file allowed to
        // open a microphone is held to a second rule: it writes nothing and it sends nothing.
        // Everything else in the client is still barred from a microphone entirely, so this is the
        // whole of the surface that has to be checked.
        // Dictate's file (2026-11-05) is held to the same list: its model paths come in as text from
        // DictationModel in the library, so it never touches the disk itself.
        foreach (var name in new[] { ListeningFile, DictationFile })
        {
            var source = File.ReadAllText(
                EverythingTheClientShips().Single(f => Path.GetFileName(f) == name));

            foreach (var forbidden in new[]
                     {
                         "File.", "FileStream", "StreamWriter", "Directory.",
                         "HttpClient", "ClientWebSocket", "WaveFileWriter",
                     })
            {
                Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void WhatDictateWritesOutGoesToTheChatAsTextAndTheMicrophoneFileKnowsNothingOfTheChat()
    {
        // Dictate's words go to AI Chat as a typed message would; the sound never does. The chat
        // client is built in one place, which wires the controller's text (not the recorder, not
        // the samples) to the conversation, and the file that opens the microphone cannot reach it.
        var host = File.ReadAllText(EverythingTheClientShips().Single(f => Path.GetFileName(f) == "CompanionHost.Dictation.cs"));
        var microphone = File.ReadAllText(EverythingTheClientShips().Single(f => Path.GetFileName(f) == DictationFile));

        Assert.Contains("controller.Finished += text =>", host, StringComparison.Ordinal);
        // The words reach the conversation through the pop-up chats' own ask, which sends text only.
        var popups = File.ReadAllText(EverythingTheClientShips().Single(f => Path.GetFileName(f) == "CompanionHost.ChatPopups.cs"));
        Assert.Contains("AskChat(text)", host, StringComparison.Ordinal);
        Assert.Contains("session.AskAsync(text)", popups, StringComparison.Ordinal);
        Assert.DoesNotContain("float[]", host, StringComparison.Ordinal);
        Assert.DoesNotContain("ChatClient", microphone, StringComparison.Ordinal);
        Assert.DoesNotContain("ChatSession", microphone, StringComparison.Ordinal);

        var building = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("new HttpChatClient(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Equal(["CompanionHost.Dictation.cs"], building);
    }

    [Fact]
    public void TheOverlaysAreOnlyEverBuiltThroughTheirOnOffSwitches()
    {
        // "What does this program start, and when" should stay as answerable as "what does it
        // send". A panel connects to SteamVR and the driver behind it opens a live connection to a
        // paired server, so a moderator who switched an overlay off must not get either by some
        // second path that forgot to ask. (The one other live connection is the clip link, which
        // only Send clips for my actions starts; its own test says so.) There are three switches now -- the main headset panel,
        // the notification panel and the desktop overlay -- and one place builds each; only its own
        // switch calls that place, and the driver behind them is asked whether anything still
        // wants it rather than being stopped because one switch went off.
        var building = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("OverlayHost.Create", StringComparison.Ordinal)
                || File.ReadAllText(f).Contains("NotificationHost.Create", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal(["Program.cs"], building);

        var program = File.ReadAllText(EverythingTheClientShips().Single(f => Path.GetFileName(f) == "Program.cs"));

        Assert.Contains("new OverlaySwitch(StartOverlay, StopOverlay", program, StringComparison.Ordinal);
        Assert.Contains("new OverlaySwitch(StartNotifyOverlay, StopNotifyOverlay", program, StringComparison.Ordinal);
        Assert.Contains("new OverlaySwitch(StartDesktopOverlay, StopDesktopOverlay", program, StringComparison.Ordinal);

        foreach (var direct in new[]
                 {
                     "StartOverlay();", "StopOverlay();",
                     "StartNotifyOverlay();", "StopNotifyOverlay();",
                     "StartDesktopOverlay();", "StopDesktopOverlay();",
                 })
            Assert.DoesNotContain(direct, program, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWindowHasNoModbotCloudSwitch()
    {
        // Where the event backup goes, and whether it is sent, is set in settings.json or the
        // environment on this PC (cloud event backup spec 3.1) -- never a control in the window.
        var window = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "Modbot.Companion.App", "MainWindow.cs"));

        var toggles = window.Split('\n')
            .Where(line => line.Contains("CheckBox", StringComparison.Ordinal)
                || line.Contains("ToggleSwitch", StringComparison.Ordinal)
                || line.Contains("ToggleButton", StringComparison.Ordinal));

        Assert.DoesNotContain(toggles, line => line.Contains("Cloud", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The two files allowed to know the backup has a name of its own.</summary>
    /// <remarks>
    /// One declares it and one writes it into the journal file. Nothing else needs it, because
    /// nothing else is allowed to put it in front of a moderator.
    /// </remarks>
    private static readonly string[] MayNameTheBackup = ["CloudEventBackup.cs", "SentJournal.cs"];

    [Fact]
    public void NothingTheWindowDrawsCanNameTheBackupOrReadItsState()
    {
        // The Events page used to name Modbot Cloud on every row, with its own sent/waiting pill
        // and its own value on the Destination filter. That was the earlier decision: the page
        // showed every place an event went, on the reasoning that a moderator being asked to trust
        // a background program is owed the whole picture. It is narrowed here, on 2026-09-19 at the
        // maintainer's request: the backup is not announced, not shown and not filterable, and a
        // moderator who wants to know it exists reads the privacy policy, which describes it, what
        // it sends and how to turn it off.
        //
        // The narrowing is worth nothing unless it holds, and "did anybody put it back" is not a
        // question a reviewer should have to ask every time. So the window cannot see the backup at
        // all: not its name, not its per-row state, not the destination it is written under. What
        // the screen shows is JournalRow.State, one word per event.
        var offenders = SourcesUnder("Modbot.Companion.App")
            .Where(f => Regex.IsMatch(
                File.ReadAllText(f),
                @"\bCloudName\b|\bCloudState\b|\bJournalDestination\s*\.\s*Cloud\b"))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "The window must not name the backup or read its state; found it in "
            + string.Join(", ", offenders));

        // And in the engine, its name belongs to the backup itself and to the file it is written
        // into -- never to anything that builds a screen.
        var naming = ClientSources()
            .Where(f => File.ReadAllText(f).Contains("CloudName", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order()
            .ToList();

        Assert.Equal(MayNameTheBackup, naming);
    }

    [Fact]
    public void TheBackupStillWritesItsOwnLinesToTheJournalFile()
    {
        // The other half of the same decision, and the reason it is honest rather than a cover-up:
        // hiding the backup from the screen does not hide it from the record. Every line it wrote
        // is still appended to sent.jsonl under the moderator's own profile, still says what it
        // sent and where, and the client's log still carries what the backup did -- which is what
        // makes the privacy policy's account of it checkable by anybody who cares to look.
        var backup = File.ReadAllText(
            ClientSources().Single(f => Path.GetFileName(f) == "CloudEventBackup.cs"));

        Assert.Contains("_journal.RecordSent(SentJournal.CloudName", backup, StringComparison.Ordinal);
        Assert.Contains("_journal.RecordFailed(SentJournal.CloudName", backup, StringComparison.Ordinal);
        Assert.Matches(@"RecordQueued\(\s*SentJournal\.CloudName,\s*JournalDestination\.Cloud", backup);
    }

    [Fact]
    public void TheOnlyFilesReadAreVRChatsOwnLogs()
    {
        // One glob, in one place. Everything else on the disk is untouched.
        var patterns = ClientSources()
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"""\*?[\w\-]*\*[\w\-]*\.\w+""")
                .Select(m => m.Value))
            .Distinct()
            .ToList();

        Assert.Equal(["\"output_log_*.txt\""], patterns);
    }

    [Fact]
    public void OnlyTheTalkFeatureOpensAnOscSocketOrPressesAKey()
    {
        // Talk in Discord or VRChat (design spec 2026-10-17) and the away value: the one UDP
        // socket and the one SendInput call in the client belong to them, so a reader of the
        // source finds every keystroke Modbot ever sends, and every packet, in two named files.
        var withSocket = EverythingTheClientShips()
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"\b(UdpClient|OSCQueryService\w*|MeaModDiscovery)\b"))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Equal(["VRChatOsc.cs"], withSocket);

        var pressing = EverythingTheClientShips()
            .Where(f => File.ReadAllText(f).Contains("SendInput", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Equal(["WindowsKeyPresser.cs"], pressing);
    }

    [Fact]
    public void TheOscServiceOnlyEverAddressesThisPcsOwnLoopback()
    {
        // VRChat is on this PC, so every packet goes to the loopback address and the service is
        // told to bind there. An address typed in, looked up or broadcast has no place in it.
        var source = File.ReadAllText(ClientSources().Single(f => Path.GetFileName(f) == "VRChatOsc.cs"));

        foreach (var forbidden in new[] { "IPAddress.Parse", "IPAddress.Broadcast", "IPAddress.Any", "IPAddress.IPv6", "Dns.", "Multicast" })
            Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);

        Assert.DoesNotMatch(@"new\s+IPEndPoint\(\s*(?!IPAddress\.Loopback)", source);
        Assert.Contains(".WithHostIP(IPAddress.Loopback)", source, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Modbot.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("Could not locate Modbot.slnx.");
    }
}
