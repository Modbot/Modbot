using System.Diagnostics;
using System.Runtime.InteropServices;
using Modbot.Companion.Clips;
using Modbot.Core.Time;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace Modbot.Companion.App;

/// <summary>
/// The one file in Modbot's client that records a picture of a screen.
/// </summary>
/// <remarks>
/// <para><strong>This reverses a promise the client used to make.</strong> Until 2026-09-19 the
/// client said, in this program's own source and in its documentation, that it never captured the
/// screen by any route. It can now, because a moderator asked to be able to keep the last few
/// minutes and save them when something happens. The rules that make that a bounded capability
/// rather than an open one are in the clips design spec and are enforced here and in
/// <c>CompanionSourceGuardTests</c>: one file may record, and no other file the client ships may
/// name a capture API.</para>
/// <para><strong>What it records: VRChat's window, and VRChat's sound.</strong> Not the monitor and
/// not the machine's sound. It gets VRChat's own window by name from <c>VRChatWindow.cs</c> (the one
/// file that asks Windows about another program's window), asks Windows for that one window's own
/// picture, takes the part of it inside the title bar and borders, and records that, shrunk to at
/// most 1280 pixels wide, at 15 frames a second. It also has that one window say which process
/// VRChat is, which is how
/// <see cref="ClipSound"/> can be handed one program rather than the speakers. It does not ask
/// Windows for a list of the programs that are running or a list of their windows, and it never
/// has.</para>
/// <para><strong>The picture fills the frame.</strong> The frame's size is fixed when recording
/// starts, because a video file cannot change size part way through and closing both rolling files
/// on every resize would throw away the minutes a moderator is about to want. So VRChat's window as
/// it is now is scaled into that frame — by the same amount across and down, so nobody is
/// stretched — rather than drawn at whatever size it happens to come out at with the rest painted
/// black. A window that changes size changes the scale. <see cref="ClipWindowRule.Fit"/> decides
/// where it goes and <see cref="ClipPicture"/> draws it, and both are arithmetic that can be
/// checked without a screen.</para>
/// <para><strong>What can still end up in a clip.</strong> The way a clip is normally made is
/// Windows' own picture of VRChat's window (<c>WindowCapture</c>, below), which is what VRChat drew
/// in it and nothing else. A chat program's window, a notification or Modbot's own panel over the
/// game is not in that picture, however much of VRChat it covers, and VRChat can be on any screen
/// and behind anything. A window that is minimised has no picture to hand over, so the last one is
/// written again. Only when Windows will not do this (a version of Windows older than 1903, or a PC
/// that refuses) is the older way used: a copy of the screen VRChat is on, cut down to VRChat's
/// rectangle, with the rule that nothing is copied unless VRChat is the window in front. That way
/// is what the client always did, and it is the only way anything drawn over VRChat can end up in a
/// clip. In both ways a clip is never the rest of the screen.</para>
/// <para><strong>It never hands over a file with nothing in it.</strong> Having a window, a
/// graphics device and an encoder does not mean a picture has been captured — the rule while
/// VRChat has no picture to give is to write the last picture of it again, and before the
/// first one there is no last picture. Writing then would give a file that opens, runs for the
/// right number of minutes and is black, which a moderator would find out about at the moment they
/// needed it. So no encoder is opened and no frame written until the first real picture lands
/// (<see cref="AnyPictureTaken"/>), a save asked for before then is refused in words, and both the
/// settings screen and the overlay say <em>Nothing recorded yet</em> rather than offering a Save.
/// What it is doing instead — which graphics card and screen, where VRChat's window is, how many
/// pictures have been copied and how many frames held — goes into the client's own log file, so a
/// clip that still comes out wrong can be read about rather than guessed at.</para>
/// <para><strong>Sound: VRChat's own, and Discord's only if that was switched on.</strong> Until
/// 2026-09-19 a clip was a silent picture and this paragraph said so. It now carries the sound
/// VRChat is playing — which in an instance is what the people around the moderator said — because
/// a silent picture of somebody being abusive shows nothing. Discord's sound is a second switch,
/// off unless a person turned it on. <strong>Nothing else the machine is playing is ever
/// recorded</strong>: not music, not a browser, not another chat program, not Windows' own sounds.
/// Windows hands over one named program's sound rather than the speakers', which is what makes that
/// a fact rather than a promise; the capture itself is in <see cref="ClipSound"/>, the one file
/// allowed to do it, and this one only writes what it is handed into the same file as the picture.
/// No microphone is opened here or there. No keyboard, no clipboard, no file anywhere else on the
/// disk.</para>
/// <para><strong>When it records.</strong> Only while the Clips switch is on — off unless a person
/// turned it on — and only while VRChat is running, which the client knows because lines are
/// arriving in VRChat's log (<see cref="ClipRecordingRule"/>). VRChat closing stops it and deletes
/// what was kept.</para>
/// <para><strong>What it writes to your disk.</strong> Two files under <c>%APPDATA%\Modbot\clips</c>,
/// each holding at most the chosen number of minutes, each replaced by a fresh one as it fills, and
/// both deleted when recording stops or the client quits. Saving a clip moves the older of the two
/// into the folder named on the settings screen. A clip request from a paired server (only while
/// Send clips for my actions automatically is ticked) takes one of the two the same way, into a
/// folder of its own, to be cut and sent by <see cref="ClipSender"/>.</para>
/// <para><strong>What leaves the machine: nothing, from this file.</strong> It opens no socket and
/// sends no frame, no clip and no fact that a clip exists. The one thing that sends a clip is
/// <see cref="HttpClipUploader"/>, for a request the paired server made, with that switch ticked.
/// Otherwise attaching a clip to a case is what it always was — a moderator, in Modbot's web
/// interface, in a browser, choosing a file.</para>
/// <para><strong>Its own thread.</strong> Capturing and encoding must never hold up the loop that
/// reads VRChat's log and reports presence, which is the job that cannot be filled in later. It runs
/// on one background thread that does nothing else, and every failure it can have ends as a sentence
/// on the settings screen rather than as a stopped client.</para>
/// </remarks>
internal sealed class ScreenRecording : IDisposable
{
    /// <summary>Frames a second. Low on purpose: a moderator's frame rate matters more than clip quality.</summary>
    private const int FramesPerSecond = 15;

    /// <summary>How long one frame lasts, in the hundred-nanosecond units Media Foundation counts in.</summary>
    private const long FrameDuration = 10_000_000L / FramesPerSecond;

    /// <summary>Bits a second given to the encoder. About 11 MB a minute.</summary>
    private const int Bitrate = 1_500_000;

    /// <summary>Bits a second given to the sound track (AAC), as set up in <see cref="AddSound"/>.</summary>
    private const int SoundBitrate = 128_000;

    /// <summary>Picture and sound together, in bits a second: what a clip's size is worked out from.</summary>
    public static long BitsPerSecond => Bitrate + SoundBitrate;

    /// <summary>A full frame at least this often, so a saved clip can start near where it was cut.</summary>
    private const int KeyFrameEverySeconds = 2;

    /// <summary>DXGI's "nothing has changed on screen yet".</summary>
    private const int WaitTimeout = unchecked((int)0x887A0027);

    /// <summary>DXGI's "somebody else took the duplication, or the mode changed". Start again.</summary>
    private const int AccessLost = unchecked((int)0x887A0026);

    /// <summary>
    /// DXGI's "this screen cannot be handed over at all". A machine where the screen VRChat is on
    /// belongs to a graphics card that will not duplicate it.
    /// </summary>
    private const int CannotBeHandedOver = unchecked((int)0x887A0004);

    /// <summary>How often Windows is asked again for VRChat's window while there is not one.</summary>
    private static readonly TimeSpan LookAgainEvery = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// How long Windows is given to hand over a picture while there has not been one yet.
    /// </summary>
    /// <remarks>
    /// Normally the answer is wanted straight away: nothing has changed on the screen since the
    /// last frame is an ordinary answer and the last picture is written again. But the first
    /// picture is not ordinary — nothing can be saved until it lands, and asking with no patience
    /// at all fifteen times a second is how a recorder spends its first seconds finding nothing.
    /// So it waits, but only until it has one.
    /// </remarks>
    private const int WaitForTheFirstPictureMs = 250;

    /// <summary>How often the log is told how the recording is actually going.</summary>
    private static readonly TimeSpan SayHowItIsGoingEvery = TimeSpan.FromMinutes(1);

    /// <summary>How long the recording thread is given to stop before waiting on it is given up.</summary>
    private static readonly TimeSpan HowLongToWaitForTheThread = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A recording thread that was asked to stop and had not stopped in
    /// <see cref="HowLongToWaitForTheThread"/>.
    /// </summary>
    /// <remarks>
    /// <para>It is kept because a thread that will not stop is still holding a graphics device, a
    /// duplication, an encoder and the two rolling files — and letting go of the only handle to it
    /// while pretending it had stopped is how the client would end up with a second recorder
    /// running beside it and with the files it is still writing deleted underneath it.</para>
    /// <para>Written and read on the UI thread only: <see cref="Stop"/> is called from there, and
    /// so is the one place that builds a recorder.</para>
    /// </remarks>
    private static Thread? _wouldNotStop;

    /// <summary>
    /// Whether a recording that was asked to stop is still running. No second recorder is built
    /// while this is true.
    /// </summary>
    public static bool StillStopping => _wouldNotStop is { IsAlive: true };

    /// <summary>
    /// The earliest frame at which the recorder may follow VRChat onto another monitor. Touched
    /// only by the recording thread.
    /// </summary>
    /// <remarks>
    /// A window that is genuinely on no monitor — dragged off the edge and left there — would
    /// otherwise cost a duplication taken and thrown away fifteen times a second for as long as it
    /// stayed there. Once a second is fast enough to follow a window somebody just dragged.
    /// </remarks>
    private long _followTheWindowAtFrame;

    /// <summary>
    /// How the recording is actually going, so a bug report can be read rather than guessed at.
    /// Touched only by the recording thread, and written to the client's own log file.
    /// </summary>
    /// <remarks>
    /// A clip that turns out black is the one failure a moderator cannot see happening, and the
    /// difference between its causes — VRChat never in front, Windows handing over nothing, the
    /// window on a screen that is not being read — is invisible in the file itself. These are what
    /// tells them apart afterwards.
    /// </remarks>
    /// <summary>
    /// The earliest frame at which a change in how VRChat's picture sits in the frame may be
    /// written to the log. Touched only by the recording thread.
    /// </summary>
    /// <remarks>
    /// Somebody dragging a window by its corner changes it fifteen times a second for as long as
    /// they hold the mouse down, and a log line each would bury everything else. Once a second is
    /// enough to read what happened afterwards.
    /// </remarks>
    private long _sayTheFitAtFrame;

    private long _picturesCopied;
    private long _picturesAtLastLine;
    private long _framesHeld;
    private long _framesWritten;
    private long _nothingChanged;
    private long _screenTakenAway;
    private long _windowOffThisScreen;

    /// <summary>
    /// Samples a second in the clip's sound, or zero when this clip is a silent picture.
    /// </summary>
    /// <remarks>
    /// Settled once, when the sound is opened, and read by every rolling file made afterwards: a
    /// video file's sound cannot change rate part way through any more than its picture can change
    /// size. Zero — no sound could be opened, or this machine cannot hand over one program's sound
    /// — means no sound track is put in the file at all, which is a silent clip rather than a
    /// broken one. Touched only by the recording thread.
    /// </remarks>
    private int _soundRate;

    private readonly IModbotClock _clock;
    private readonly string _temporaryFolder;
    private readonly Action<string, Exception?> _log;

    private Thread? _thread;
    private volatile bool _stopping;

    /// <summary>
    /// How loud each program is in the clip, as a percent. Read on every picture by the recording
    /// thread and set from the settings screen's, which is how a slider moved while recording is
    /// heard at once without throwing away the minutes already kept.
    /// </summary>
    private volatile int _vrchatPercent = ClipSettings.DefaultVolume;

    private volatile int _discordPercent = ClipSettings.DefaultVolume;

    /// <summary>Whether this recorder has already waited its five seconds for its thread.</summary>
    private bool _waitedForTheThread;

    /// <summary>Where the next saved clip should be written. Set by the UI thread, taken by ours.</summary>
    private string? _saveTo;

    private readonly Lock _gate = new();

    /// <summary>The file name of the clip saved most recently, for the settings screen.</summary>
    public string? LastSaved { get; private set; }

    /// <summary>What went wrong most recently, in one sentence, or null.</summary>
    public string? LastProblem { get; private set; }

    /// <summary>Whether the thread is up and frames are going into a file.</summary>
    public bool IsRecording { get; private set; }

    /// <summary>
    /// Whether Windows has handed over VRChat's window. False while VRChat is starting, and while
    /// it is running without one; the settings screen and the overlay say so rather than offering a
    /// Save that would keep nothing.
    /// </summary>
    public bool WindowFound { get; private set; }

    /// <summary>Whether VRChat's window was minimised the last time it was looked at.</summary>
    public bool WindowMinimised { get; private set; }

    /// <summary>
    /// Where the pictures come from, or null before that is decided: VRChat's own window when
    /// Windows can hand it over, and for the rest of the run the copy of the screen when it cannot.
    /// </summary>
    public ClipPictureSource? PictureSource => Volatile.Read(ref _sourceNumber) is var number and >= 0
        ? (ClipPictureSource)number
        : null;

    /// <summary>
    /// The way chosen, as a number, or -1 before one is. Written by the recording thread and read
    /// by whoever draws the settings screen, so it is a plain number that can be read whole.
    /// </summary>
    private int _sourceNumber = -1;

    private void ChooseSource(ClipPictureSource? source)
        => Volatile.Write(ref _sourceNumber, source is { } chosen ? (int)chosen : -1);

    /// <summary>
    /// Whether one picture of VRChat's window has ever been captured this run.
    /// </summary>
    /// <remarks>
    /// <para>This is the difference between a clip and a black file. Having a window, a graphics
    /// device and an encoder does not mean a picture has been copied: VRChat may not have been the
    /// window in front since recording started, in which case the rule is to write the last
    /// picture of VRChat again — and there is no last picture, so what would be written is an
    /// empty buffer, fifteen times a second, for as long as it went on. The file that came out of
    /// that would open, would run for the right number of minutes, and would be black.</para>
    /// <para>So nothing is written at all until this is true, no encoder is even opened until this
    /// is true, and a save asked for while it is false is refused and says so. A moderator finding
    /// out at the moment they need the clip is the outcome the whole feature exists to avoid.</para>
    /// </remarks>
    public bool AnyPictureTaken { get; private set; }

    /// <summary>Whether this machine could record at all. Windows only; Linux has no path here.</summary>
    public static bool Supported => OperatingSystem.IsWindows();

    /// <param name="temporaryFolder">Where the two rolling files live. Emptied when recording stops.</param>
    public ScreenRecording(IModbotClock clock, string temporaryFolder, Action<string, Exception?> log)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _temporaryFolder = temporaryFolder;
        _log = log;
    }

    /// <summary>
    /// Starts keeping the last <paramref name="length"/> of VRChat's window and its sound. Returns
    /// false, having changed nothing, when this machine cannot do it; the reason is in
    /// <see cref="LastProblem"/>.
    /// </summary>
    /// <param name="discordSound">
    /// Whether Discord's sound goes into the clip beside VRChat's. Nothing else the machine is
    /// playing is ever recorded, whatever this says.
    /// </param>
    /// <param name="vrchatVolume">How loud VRChat is in the clip, as a percent.</param>
    /// <param name="discordVolume">How loud Discord is in the clip, as a percent.</param>
    public bool Start(
        TimeSpan length,
        bool discordSound = false,
        int vrchatVolume = ClipSettings.DefaultVolume,
        int discordVolume = ClipSettings.DefaultVolume)
    {
        if (_thread is not null)
            return true;

        if (!Supported)
        {
            LastProblem = "Keeping the last few minutes only works on Windows.";
            return false;
        }

        _stopping = false;
        LastProblem = null;
        SetVolumes(vrchatVolume, discordVolume);

        // An earlier thread that would not stop has ended by now, or the one place that builds a
        // recorder would not have built this one. Its handle is let go of with it.
        if (_wouldNotStop is { IsAlive: false })
            _wouldNotStop = null;

        _thread = new Thread(() => Run(length, discordSound))
        {
            IsBackground = true,
            Name = "Modbot clips",

            // Below everything the game and the client's own loops do. A moderator's frame rate is
            // the thing this feature must not cost.
            Priority = ThreadPriority.BelowNormal,
        };

        _thread.Start();
        return true;
    }

    /// <summary>
    /// Turns VRChat's and Discord's sound in the clip up or down, from the next picture on. Safe
    /// whether or not anything is running, and never starts or restarts the recording.
    /// </summary>
    public void SetVolumes(int vrchatVolume, int discordVolume)
    {
        _vrchatPercent = ClipSettings.ClampVolume(vrchatVolume);
        _discordPercent = ClipSettings.ClampVolume(discordVolume);
    }

    /// <summary>
    /// Stops recording and deletes the two rolling files. Safe when nothing is running.
    /// </summary>
    /// <remarks>
    /// <para><strong>A thread that will not stop is said out loud rather than forgotten.</strong>
    /// The recording thread is asked to stop and given <see cref="HowLongToWaitForTheThread"/>. It
    /// almost always goes in a fraction of that. When it does not — stuck in a graphics driver
    /// call, or in Windows' own encoder — this used to drop the only handle to it, say the
    /// recording had stopped and empty the folder it was still writing into, which left a thread
    /// holding a graphics device, a duplication, a staging texture and a frame buffer with nothing
    /// able to reach it, and let a second recorder be built beside it.</para>
    /// <para>So a thread that did not stop keeps its handle, this recorder goes on saying it is
    /// recording because it is, the two rolling files are left where they are, and
    /// <see cref="StillStopping"/> stays true until the thread really ends — which is what stops a
    /// second recorder being built. The thread lets go of everything it holds itself, on its way
    /// out, whenever that comes.</para>
    /// </remarks>
    public void Stop()
    {
        if (_thread is not { } thread)
            return;

        _stopping = true;

        // Zero the second time: Dispose follows Stop, and a second five seconds would be the
        // window frozen twice over for a thread already known not to be stopping.
        if (!thread.Join(_waitedForTheThread ? TimeSpan.Zero : HowLongToWaitForTheThread))
        {
            _waitedForTheThread = true;
            _wouldNotStop = thread;

            LastProblem = "The last recording has not stopped yet.";
            _log(
                "The recording thread did not stop when it was asked to. It still holds the "
                + "graphics device and the two rolling files, so those are left alone and no "
                + "second recording is started until it ends.",
                null);

            return;
        }

        _thread = null;
        _waitedForTheThread = false;
        IsRecording = false;
        WindowFound = false;
        WindowMinimised = false;
        AnyPictureTaken = false;
        ChooseSource(null);
        _soundRate = 0;
        EmptyTemporaryFolder();
    }

    public void Dispose() => Stop();

    /// <summary>
    /// Asks for the last few minutes to be written to <paramref name="destination"/>. The recording
    /// thread does it on its next turn; the outcome shows up in <see cref="LastSaved"/> or
    /// <see cref="LastProblem"/> within a moment.
    /// </summary>
    public void AskToSave(string destination)
    {
        lock (_gate)
            _saveTo = destination;
    }

    private string? TakeSaveRequest()
    {
        lock (_gate)
        {
            var wanted = _saveTo;
            _saveTo = null;
            return wanted;
        }
    }

    /// <summary>One open rolling file as the rest of the program may see it. Replaced as a whole, never changed.</summary>
    private sealed record LegSpan(string Path, DateTimeOffset StartedAt, long StartedAtFrame);

    /// <summary>A request to close one rolling file and hand it over, kept apart from Save a clip.</summary>
    private sealed record CopyRequest(string From, string To, TaskCompletionSource<SavedRecording?> Done);

    private volatile LegSpan[] _spans = [];
    private CopyRequest? _copy;

    /// <summary>The frame the loop is on. Read from other threads to say how long each open file runs.</summary>
    private long _frameNow;

    /// <summary>When frame 0 was due, on the machine's clock. Frames are paced in real time, so frame time is wall time.</summary>
    private DateTimeOffset _loopStartedAt;

    /// <summary>Set by the loop when a rolling file begins or ends, so the list in <see cref="_spans"/> is made again.</summary>
    private bool _spansChanged;

    /// <summary>The rolling files being written now: which, when each began and how long each runs so far.</summary>
    public IReadOnlyList<RecordingSpan> Spans()
    {
        var now = Volatile.Read(ref _frameNow);

        return
        [
            .. _spans.Select(leg => new RecordingSpan(
                leg.Path,
                leg.StartedAt,
                TimeSpan.FromSeconds((now - leg.StartedAtFrame + 1) / (double)FramesPerSecond))),
        ];
    }

    /// <summary>
    /// Closes the rolling file at <paramref name="rollingPath"/> and moves it to
    /// <paramref name="destination"/>; a fresh one is started in its place. Null when that file is no
    /// longer being written, when nothing is recording, or when it could not be moved. Apart from the
    /// moderator's own Save a clip: <see cref="LastSaved"/> and <see cref="LastProblem"/> are left alone.
    /// </summary>
    public async Task<SavedRecording?> CopyAsync(string rollingPath, string destination, CancellationToken ct)
    {
        var request = new CopyRequest(
            rollingPath, destination, new TaskCompletionSource<SavedRecording?>(TaskCreationOptions.RunContinuationsAsynchronously));

        lock (_gate)
        {
            if (!IsRecording || _copy is not null)
                return null;

            _copy = request;
        }

        try
        {
            return await request.Done.Task.WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private CopyRequest? TakeCopyRequest()
    {
        lock (_gate)
        {
            var request = _copy;
            _copy = null;
            return request;
        }
    }

    private void PublishSpans(Leg[] legs)
    {
        _spans =
        [
            .. legs
                .Where(leg => leg.Writer is not null && leg.Path.Length > 0)
                .Select(leg => new LegSpan(leg.Path, leg.StartedAt, leg.StartedAtFrame)),
        ];

        _spansChanged = false;
    }

    /// <summary>One rolling file, and the writer filling it.</summary>
    private sealed class Leg
    {
        public IMFSinkWriter? Writer;
        public int Stream;

        /// <summary>Where the sound goes, or -1 when this clip is a silent picture.</summary>
        public int SoundStream = -1;

        /// <summary>
        /// How much sound has gone into this file. What places the next stretch of it: the sound is
        /// positioned by how much of it there is, exactly as the picture is positioned by how many
        /// frames there have been, so the two describe the same moment however long the file runs.
        /// </summary>
        public long SoundSamples;

        public string Path = string.Empty;
        public long StartedAtFrame;

        /// <summary>When this file's first picture was taken, on the machine's clock.</summary>
        public DateTimeOffset StartedAt;
        public long RotateAtFrame;
        public int Serial;
        public int Index;
    }

    /// <summary>One monitor's place on the desktop, so a window can be found inside its picture.</summary>
    private readonly record struct Monitor(int Left, int Top, int Width, int Height);

    /// <summary>What one turn of the loop produced.</summary>
    private enum Grabbed
    {
        /// <summary>A fresh picture of VRChat's window is in hand.</summary>
        Picture,

        /// <summary>Nothing new. The picture already in hand stands, if there is one.</summary>
        Held,

        /// <summary>The duplication had to be taken again; this turn produced nothing at all.</summary>
        Nothing,
    }

    private void Run(TimeSpan length, bool discordSound)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var mediaFoundationStarted = false;

        ClipSound? sound = null;
        ID3D11Device? device = null;
        ID3D11DeviceContext? context = null;
        IDXGIOutputDuplication? duplication = null;
        WindowCapture? capture = null;
        nint capturedHandle = 0;
        ID3D11Texture2D? windowCopy = null;
        ID3D11ShaderResourceView? windowView = null;
        ID3D11Texture2D? staging = null;

        // Null until the first picture of VRChat's window lands. No encoder is opened and no file
        // is created before then, so a rolling file can never begin with frames of nothing.
        Leg[]? legs = null;

        try
        {
            StartMediaFoundation();
            mediaFoundationStarted = true;

            Directory.CreateDirectory(_temporaryFolder);

            // Nothing is recorded until Windows has handed over VRChat's window, because a clip is
            // that window and its size is what the encoder has to be told once and for good.
            var found = WaitForTheGameWindow();
            if (_stopping || found is not { } start)
                return;

            var (width, height) = ClipWindowRule.RecordedSize(start.Window.Width, start.Window.Height);

            // VRChat's own sound, and Discord's when that was switched on. Nothing else the machine
            // is playing, ever. A program that will not hand its sound over costs the clip that
            // program's sound and nothing else — the picture is recorded exactly as before.
            sound = ClipSound.Start(
                start.Owner, discordSound, () => _vrchatPercent, () => _discordPercent, _clock.UtcNow, _log);
            _soundRate = sound?.SampleRate ?? 0;

            // The graphics card that drives the screen VRChat is on, rather than whichever card
            // Windows lists first. On a laptop with two of them those are routinely not the same
            // card, and a duplication asked of the wrong one gives nothing that can be recorded.
            var (adapter, screen) = ChooseTheScreen(start.CentreX, start.CentreY);

            using (adapter)
            {
                D3D11.D3D11CreateDevice(
                    adapter,
                    adapter is null ? DriverType.Hardware : DriverType.Unknown,
                    DeviceCreationFlags.BgraSupport,
                    [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
                    out device,
                    out _,
                    out context).CheckError();
            }

            _log(
                $"Recording on {screen.AdapterName ?? "the graphics card Windows chose"}, "
                + $"screen {screen.OutputName ?? "whichever that card lists first"}. "
                + $"VRChat's window is {start.Window.Width}×{start.Window.Height} at ({start.Left}, {start.Top})",
                null);

            var monitor = screen.Area;

            // The older way, for good: once Windows has failed to hand over VRChat's window, the
            // copy of the screen is used for the rest of the run rather than trying again every
            // few seconds. The copy of the screen is only asked for here, because asking for it
            // can fail on a screen a game holds in the old full-screen way, and that must not
            // stop a recording that never needed it.
            // A recorder that is not recording yet and has a sentence in LastProblem reads as one
            // that has died (Program and ClipWhyNotRecording both read it so), so a fall-back at
            // the start holds its sentence here and only says it once recording is on.
            string? olderWayAtTheStart = null;

            void FallBackToTheOlderWay(OlderWayReason why, Exception? error, GameWindowLook where)
            {
                capture?.Dispose();
                capture = null;
                ChooseSource(ClipPictureSource.DesktopCopy);

                var sentence = ClipPictureSourceRule.Sentence(why);
                if (IsRecording)
                    LastProblem = sentence;
                else
                    olderWayAtTheStart = sentence;
                _log(sentence, error);

                duplication = Duplicate(device!, ref monitor, where.CentreX, where.CentreY);
            }

            // VRChat's own window, so what is recorded is VRChat's whether or not anything is in
            // front of it, and the window can be on any screen.
            var cannotCapture = ClipPictureSourceRule.WhyNotCapture(
                Environment.OSVersion.Version.Build,
                WindowCapture.IsSupported());

            if (cannotCapture is { } cannot)
            {
                FallBackToTheOlderWay(cannot, null, start);
            }
            else
            {
                try
                {
                    capture = OpenCapture(device!, start.Handle);
                    capturedHandle = start.Handle;
                    ChooseSource(ClipPictureSource.WindowCapture);
                    _log("Recording VRChat's own window, whether or not it is in front", null);
                }
                catch (Exception ex) when (WindowCapture.IsWindowsSaying(ex) || ex is SharpGenException)
                {
                    FallBackToTheOlderWay(OlderWayReason.CouldNotStart, ex, start);
                }
            }

            var framesPerLeg = Math.Max(2, (long)(length.TotalSeconds * FramesPerSecond));

            IsRecording = true;
            if (olderWayAtTheStart is not null)
                LastProblem = olderWayAtTheStart;
            _log($"Keeping the last {length.TotalMinutes:0} minutes of VRChat's window at {width}×{height}, {FramesPerSecond} frames a second", null);

            var pixels = new byte[width * height * 4];

            // Where VRChat's picture last landed in the frame. When it moves, the frame is painted
            // black once rather than on every turn.
            var drawnAt = default(ClipFit?);

            // One buffer for the sound that goes beside one picture, made once at the most any
            // picture can call for. Empty when this machine has no sound to record.
            var soundBytes = _soundRate == 0
                ? Array.Empty<byte>()
                : new byte[ClipSoundRule.MostSamplesInAFrame(_soundRate, FramesPerSecond) * ClipSoundRule.BytesPerSample];
            _loopStartedAt = _clock.UtcNow;
            var clock = Stopwatch.StartNew();
            long frame = 0;
            var lookAgainAt = TimeSpan.Zero;
            var sayHowItIsGoingAt = SayHowItIsGoingEvery;
            var window = start;
            TimeSpan? waitingSince = null;

            // Whether the window Windows is handing over now has given a picture yet. Reset when
            // VRChat's window is a new one, so the new one gets the same wait before the older way.
            var pictureSinceOpen = false;

            while (!_stopping)
            {
                // Paced off a monotonic timer rather than the machine's clock, so a clock change
                // part-way through an evening cannot make a clip run backwards.
                var dueAt = TimeSpan.FromTicks(frame * TimeSpan.TicksPerSecond / FramesPerSecond);
                var wait = dueAt - clock.Elapsed;
                if (wait > TimeSpan.Zero)
                    Thread.Sleep(wait < TimeSpan.FromMilliseconds(2) ? 1 : (int)wait.TotalMilliseconds);

                // Where VRChat's window is now: moved, resized, minimised, behind something else,
                // or gone. Asked again only every half second while there is none, so a VRChat that
                // has closed does not cost a search fifteen times a second.
                if (window.Window.Found || clock.Elapsed >= lookAgainAt)
                {
                    window = VRChatWindow.Look(window.Handle);
                    if (!window.Window.Found)
                        lookAgainAt = clock.Elapsed + LookAgainEvery;
                }

                WindowFound = window.Window.Found;
                WindowMinimised = window.Window.Minimised;

                // VRChat restarted, so its window is a new one and the old one's pictures have
                // stopped. Asked again for the new one; if Windows will not, the older way for good.
                if (PictureSource is ClipPictureSource.WindowCapture
                    && window.Window.Found
                    && window.Handle != capturedHandle)
                {
                    capture?.Dispose();
                    capture = null;

                    try
                    {
                        capture = OpenCapture(device!, window.Handle);
                        capturedHandle = window.Handle;
                        waitingSince = null;
                        pictureSinceOpen = false;
                        _log("VRChat's window is a new one; recording that", null);
                    }
                    catch (Exception ex) when (WindowCapture.IsWindowsSaying(ex) || ex is SharpGenException)
                    {
                        FallBackToTheOlderWay(OlderWayReason.CouldNotStart, ex, window);
                    }
                }

                // The first picture is waited for, but not for ever: a window Windows has never
                // handed a picture of is a window to copy from the screen instead. Only a window
                // that has something to show is waited on, so a minimised one never runs this out.
                if (PictureSource is ClipPictureSource.WindowCapture && !pictureSinceOpen)
                {
                    if (!window.Window.HasPicture)
                    {
                        waitingSince = null;
                    }
                    else
                    {
                        waitingSince ??= clock.Elapsed;

                        if (ClipPictureSourceRule.GaveUpWaiting(clock.Elapsed - waitingSince.Value))
                        {
                            FallBackToTheOlderWay(OlderWayReason.NoPictureCame, null, window);
                            waitingSince = null;
                        }
                    }
                }

                Grabbed grabbed;

                // Windows failing to hand over a picture, or to follow a resize, is the older way
                // for the rest of the run rather than the end of the recording. This turn's picture
                // is the one before.
                try
                {
                    grabbed = capture is not null && PictureSource is ClipPictureSource.WindowCapture
                        ? GrabFromWindow(
                            capture,
                            context!,
                            device!,
                            window,
                            frame,
                            width,
                            height,
                            pixels,
                            ref windowCopy,
                            ref windowView,
                            ref staging,
                            ref drawnAt)
                        : Grab(
                            duplication!,
                            context!,
                            device!,
                            ref monitor,
                            window,
                            frame,
                            width,
                            height,
                            pixels,
                            ref windowCopy,
                            ref windowView,
                            ref staging,
                            ref drawnAt,
                            ref duplication);
                }
                catch (Exception ex) when (PictureSource is ClipPictureSource.WindowCapture
                    && (WindowCapture.IsWindowsSaying(ex) || ex is SharpGenException))
                {
                    FallBackToTheOlderWay(OlderWayReason.CouldNotStart, ex, window);
                    waitingSince = null;
                    grabbed = Grabbed.Held;
                }

                if (grabbed is Grabbed.Picture && PictureSource is ClipPictureSource.WindowCapture)
                    pictureSinceOpen = true;

                if (grabbed is Grabbed.Picture && !AnyPictureTaken)
                {
                    AnyPictureTaken = true;
                    _log($"The first picture of VRChat's window landed after {clock.Elapsed.TotalSeconds:0.0} seconds", null);
                }

                if (clock.Elapsed >= sayHowItIsGoingAt)
                {
                    sayHowItIsGoingAt = clock.Elapsed + SayHowItIsGoingEvery;
                    SayHowItIsGoing(window);
                }

                var wanted = TakeSaveRequest();

                // Answered now rather than left waiting. A save that sat in hand until a picture
                // finally arrived would leave the panel saying nothing had happened and then put
                // a file on the disk minutes later.
                if (wanted is not null && !AnyPictureTaken)
                {
                    LastProblem = "Nothing has been recorded from VRChat's window yet.";
                    _log("A clip was asked for before any picture of VRChat's window had been captured", null);
                    wanted = null;
                }

                if (grabbed is Grabbed.Nothing)
                {
                    // This turn produced nothing to save from. The ask goes back rather than being
                    // dropped; the next turn is a fifteenth of a second away.
                    if (wanted is not null)
                        AskToSave(wanted);

                    frame++;
                    continue;
                }

                // Nothing is written until there is something real to write. Until the first
                // picture lands, what would go into the file is an empty buffer — a clip that
                // opens, runs for the right number of minutes, and is black.
                if (!AnyPictureTaken)
                {
                    frame++;
                    continue;
                }

                // The two rolling files start at the first picture rather than at the first turn
                // of the loop.
                if (legs is null)
                {
                    legs =
                    [
                        // The two are staggered by half the chosen length, so whichever has been
                        // running longer always holds between half and all of it.
                        OpenLeg(0, frame, frame + (framesPerLeg / 2), width, height),
                        OpenLeg(1, frame, frame + framesPerLeg, width, height),
                    ];

                    // Sound has been gathering since VRChat's window was found, which can be
                    // seconds before the first picture. Putting that in front of the first picture
                    // would be a clip whose sound runs ahead of it, so it is thrown away here and
                    // the two start level.
                    sound?.Forget();
                }

                // How much sound belongs with this one picture, worked out from running totals so
                // that it comes out exact however long the recording runs. One count serves both
                // rolling files, which is right because each keeps its own total of what it has
                // been given and the two rates a clip can be written at — 48,000 and 44,100 — both
                // divide evenly by fifteen pictures a second. Each file therefore starts its sound
                // at zero when it is started again, and stays level with its own picture.
                var soundForThisFrame = sound is null
                    ? 0
                    : ClipSoundRule.SamplesForFrame(frame, _soundRate, FramesPerSecond) * ClipSoundRule.BytesPerSample;

                sound?.Take(soundBytes, soundForThisFrame, _clock.UtcNow);

                foreach (var leg in legs)
                {
                    WriteFrame(leg, frame, pixels);
                    WriteSound(leg, soundBytes, soundForThisFrame, _soundRate);
                }

                _framesWritten++;
                Volatile.Write(ref _frameNow, frame);

                if (wanted is not null)
                    Harvest(legs, frame, wanted, width, height, framesPerLeg);

                if (TakeCopyRequest() is { } copyAsked)
                    CopyOut(legs, frame, copyAsked, width, height, framesPerLeg);

                foreach (var leg in legs)
                {
                    if (frame < leg.RotateAtFrame)
                        continue;

                    leg.RotateAtFrame += framesPerLeg;
                    Finish(leg, discard: true);
                    Recycle(leg, width, height, frame);
                }

                if (_spansChanged)
                    PublishSpans(legs);

                frame++;
            }
        }
        catch (Exception ex)
        {
            // Every way this can fail — no Direct3D, no encoder, a monitor unplugged, a full disk —
            // ends here, as one line the settings screen shows. Presence reporting is untouched.
            LastProblem = Plainly(ex);
            _log("Keeping the last few minutes stopped", ex);
        }
        finally
        {
            IsRecording = false;
            WindowFound = false;
            WindowMinimised = false;
            AnyPictureTaken = false;
            ChooseSource(null);

            // Nothing is being written any more, so nothing can be handed over.
            _spans = [];
            TakeCopyRequest()?.Done.TrySetResult(null);

            _log(
                $"Recording ended: {_picturesCopied} pictures copied, {_framesHeld} frames held, "
                + $"{_framesWritten} frames written, {_nothingChanged} turns with nothing changed on screen, "
                + $"{_screenTakenAway} times the screen was taken away, "
                + $"{_windowOffThisScreen} turns with VRChat's window off this screen",
                null);

            if (legs is not null)
            {
                foreach (var leg in legs)
                    Finish(leg, discard: true);
            }

            sound?.Dispose();
            staging?.Dispose();
            windowView?.Dispose();
            windowCopy?.Dispose();
            capture?.Dispose();
            duplication?.Dispose();
            context?.Dispose();
            device?.Dispose();

            // Last, because everything above that Media Foundation made — the encoders, the
            // samples, the buffers — has to be let go of before the platform it made them with.
            if (mediaFoundationStarted)
                StopMediaFoundation();
        }
    }

    /// <summary>
    /// Waits for VRChat's window to appear, giving up only when the recorder is being stopped.
    /// </summary>
    /// <remarks>
    /// VRChat's log starts moving a moment before, or a moment after, its window exists, and
    /// neither order is worth treating as a fault. Nothing is recorded in the meantime.
    /// </remarks>
    private GameWindowLook? WaitForTheGameWindow()
    {
        while (!_stopping)
        {
            var look = VRChatWindow.Look(0);
            WindowFound = look.Window.Found;

            // Set here as well as once recording is going: a window that was minimised from the
            // start would otherwise be reported as a recorder that is not running.
            WindowMinimised = look.Window.Minimised;

            if (look.Window.HasPicture)
                return look;

            Thread.Sleep(LookAgainEvery);
        }

        return null;
    }

    /// <summary>
    /// Media Foundation's encoders, brought up for as long as this recording runs. The light
    /// version, which is the one that does not bring up Media Foundation's networking.
    /// </summary>
    /// <remarks>
    /// <para>Started and shut down on the recording thread, at the two ends of the one method that
    /// runs on it, so the pair can neither be split across threads nor be left half done: the
    /// shutdown is in that method's <c>finally</c> and runs whether the recording ended because it
    /// was switched off, because VRChat closed, or because something failed.</para>
    /// <para>It used to be started once and never shut down, so turning Clips off gave back the
    /// graphics device, the duplication, the encoder and the sound buffers and left Media
    /// Foundation up for the rest of the session. Windows counts the starts, so a second recording
    /// after a first one has ended brings it up again — and two recordings that overlapped would
    /// each hold their own count, which is why pairing them per recording is safe rather than
    /// clever.</para>
    /// </remarks>
    private static void StartMediaFoundation() => MediaFactory.MFStartup(true).CheckError();

    /// <summary>Gives Media Foundation back. One of these for every <see cref="StartMediaFoundation"/>.</summary>
    private static void StopMediaFoundation() => MediaFactory.MFShutdown();

    /// <summary>Which graphics card and which screen VRChat's window is on, and where it sits.</summary>
    /// <param name="AdapterName">The graphics card's own name, for the log file.</param>
    /// <param name="OutputName">Windows' own name for the screen, for the log file.</param>
    /// <param name="Area">Where that screen sits on the whole desktop.</param>
    private readonly record struct ScreenChoice(string AdapterName, string OutputName, Monitor Area);

    /// <summary>
    /// The graphics card driving the screen VRChat's window is on, and where that screen sits.
    /// </summary>
    /// <remarks>
    /// <para><strong>Why the card is chosen rather than taken.</strong> A screen can only be handed
    /// over by the card it is plugged into. Modbot used to make a graphics device with no card
    /// named — Windows picks one, usually the first — and then look for VRChat's screen among that
    /// card's screens. On a machine with one card those are the same thing. On a laptop with two,
    /// which is most gaming laptops and therefore a lot of moderators, they are routinely not:
    /// asking the wrong card gives either no screens at all or one Windows refuses to duplicate,
    /// and what came out was a failure at best and an empty picture at worst.</para>
    /// <para>So every card's screens are looked at, the one holding the middle of VRChat's window
    /// wins, and the graphics device is made on the card that owns it. A window whose middle is on
    /// no screen — dragged off the edge and left there — falls back to the first screen there is.
    /// Nothing here asks for a list of anybody's windows or of what is running; screens are not
    /// programs.</para>
    /// <para>The caller owns the card that comes back and must dispose it. Null means the cards
    /// could not be listed at all, and then the device is made the old way and Windows chooses.</para>
    /// </remarks>
    private (IDXGIAdapter1? Adapter, ScreenChoice Screen) ChooseTheScreen(int pointX, int pointY)
    {
        var fallback = default((uint Adapter, ScreenChoice Screen)?);

        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();

            for (uint index = 0; factory.EnumAdapters1(index, out var card).Success && card is not null; index++)
            {
                using (card)
                {
                    var cardName = card.Description1.Description;

                    for (uint at = 0; card.EnumOutputs(at, out var output).Success && output is not null; at++)
                    {
                        using (output)
                        {
                            var told = output.Description;
                            if (!told.AttachedToDesktop)
                                continue;

                            var area = told.DesktopCoordinates;
                            var screen = new ScreenChoice(
                                cardName,
                                told.DeviceName,
                                new Monitor(area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top));

                            _log($"Found screen {told.DeviceName} on {cardName} at ({area.Left}, {area.Top}) {area.Right - area.Left}×{area.Bottom - area.Top}", null);

                            fallback ??= (index, screen);

                            if (pointX >= area.Left && pointX < area.Right
                                && pointY >= area.Top && pointY < area.Bottom)
                            {
                                fallback = (index, screen);
                                return (Card(factory, index), screen);
                            }
                        }
                    }
                }
            }

            if (fallback is { } only)
            {
                _log($"VRChat's window is not on any screen Modbot can see; falling back to {only.Screen.OutputName}", null);
                return (Card(factory, only.Adapter), only.Screen);
            }

            throw new InvalidOperationException("This machine has no screen Modbot can record.");
        }
        catch (SharpGenException ex)
        {
            // Listing the cards is not itself the recording, so a machine that will not do it is
            // given the old answer — Windows picks a card — rather than being stopped here.
            _log("Windows would not list this machine's graphics cards", ex);
            return (null, default);
        }

        static IDXGIAdapter1? Card(IDXGIFactory1 factory, uint index)
            => factory.EnumAdapters1(index, out var card).Success ? card : null;
    }

    /// <summary>
    /// The duplication of the monitor VRChat's window is on. Windows hands over a copy of what the
    /// desktop compositor already drew; nothing here draws, and nothing asks for a list of
    /// anybody's windows.
    /// </summary>
    /// <remarks>
    /// The monitor is chosen by which one holds the middle of VRChat's window, among the monitors
    /// the graphics device's own card drives — which is the card that screen is plugged into,
    /// because <see cref="ChooseTheScreen"/> made the device on it. A window whose middle is on
    /// none of them falls back to the first.
    /// </remarks>
    private IDXGIOutputDuplication Duplicate(
        ID3D11Device device,
        ref Monitor monitor,
        int pointX,
        int pointY)
    {
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgi.GetAdapter();

        var monitors = new List<IDXGIOutput>();

        for (uint index = 0; adapter.EnumOutputs(index, out var output).Success && output is not null; index++)
            monitors.Add(output);

        if (monitors.Count == 0)
            throw new InvalidOperationException("This machine has no monitor Modbot can record.");

        try
        {
            var chosen = monitors.FirstOrDefault(Holds) ?? monitors[0];
            var area = chosen.Description.DesktopCoordinates;

            monitor = new Monitor(area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top);

            using var output1 = chosen.QueryInterface<IDXGIOutput1>();

            try
            {
                return output1.DuplicateOutput(device);
            }
            catch (SharpGenException ex) when (ex.ResultCode.Code == CannotBeHandedOver)
            {
                // Windows refuses this screen outright. A graphics card that does not own it, or a
                // game holding the screen in the old exclusive full-screen way, both end here.
                throw new InvalidOperationException(
                    "Windows would not hand Modbot a picture of the screen VRChat is on.", ex);
            }
        }
        finally
        {
            foreach (var one in monitors)
                one.Dispose();
        }

        bool Holds(IDXGIOutput output)
        {
            var area = output.Description.DesktopCoordinates;
            return pointX >= area.Left && pointX < area.Right
                && pointY >= area.Top && pointY < area.Bottom;
        }
    }

    /// <summary>
    /// What the recorder is actually doing, once a minute, in the client's own log file.
    /// </summary>
    /// <remarks>
    /// A clip that turns out black looks exactly like a clip that turned out fine until somebody
    /// opens it, and the file itself says nothing about why. These counts do: no pictures copied
    /// with VRChat never in front is one cause, no pictures copied with VRChat in front the whole
    /// time is a different one, and pictures copied with the window off this screen is a third.
    /// </remarks>
    private void SayHowItIsGoing(GameWindowLook window)
    {
        _log(
            ClipLogText.For(new ClipLogText.Minute(
                PictureSource,
                _picturesCopied - _picturesAtLastLine,
                _picturesCopied,
                _framesHeld,
                _framesWritten,
                window.Window.Found,
                window.Window.InFront,
                window.Window.Minimised,
                window.Window.Width,
                window.Window.Height,
                window.Left,
                window.Top)),
            null);

        _picturesAtLastLine = _picturesCopied;
    }

    /// <summary>One rolling file, opened and started.</summary>
    private Leg OpenLeg(int index, long frame, long rotateAtFrame, int width, int height)
    {
        var leg = new Leg { Index = index, RotateAtFrame = rotateAtFrame };
        Recycle(leg, width, height, frame);
        return leg;
    }

    /// <summary>
    /// The texture the processor reads the shrunk picture out of, remade when the size the
    /// graphics card hands over changes.
    /// </summary>
    /// <remarks>
    /// It is the size of the card's own smaller copy rather than the size of the frame, because
    /// the card can only halve and the last step down to the frame is the processor's. In the
    /// ordinary case — a window that has not changed size — those are the same number and nothing
    /// extra is read back at all.
    /// </remarks>
    private static void MakeStaging(ID3D11Device device, int width, int height, ref ID3D11Texture2D? texture)
    {
        if (texture is not null && texture.Description.Width == (uint)width && texture.Description.Height == (uint)height)
            return;

        texture?.Dispose();

        texture = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        });
    }

    /// <summary>Starts being handed pictures of VRChat's own window, on the card the recorder uses.</summary>
    private static WindowCapture OpenCapture(ID3D11Device device, nint handle)
    {
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        return WindowCapture.Open(handle, dxgi.NativePointer);
    }

    /// <summary>
    /// A texture the size of VRChat's window, with a chain of smaller copies the graphics card
    /// makes itself. Remade when the window's size changes, which is the cheap half of a resize —
    /// the encoder is never disturbed, so the clip carries on being one file.
    /// </summary>
    private static void MakeWindowCopy(
        ID3D11Device device,
        int width,
        int height,
        ref ID3D11Texture2D? texture,
        ref ID3D11ShaderResourceView? view)
    {
        if (texture is not null && texture.Description.Width == (uint)width && texture.Description.Height == (uint)height)
            return;

        view?.Dispose();
        texture?.Dispose();

        texture = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 0,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.GenerateMips,
        });

        view = device.CreateShaderResourceView(texture);
    }

    /// <summary>
    /// One frame: ask Windows for the desktop's own picture, take the part of it VRChat is drawn
    /// in, let the graphics card shrink that, and copy the small result into
    /// <paramref name="pixels"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="Grabbed.Picture"/> means a fresh picture of VRChat is in
    /// <paramref name="pixels"/>. <see cref="Grabbed.Held"/> means there was nothing new to copy —
    /// VRChat is not the window in front, or nothing moved on the screen — so the last picture
    /// stands. <see cref="Grabbed.Nothing"/> means the duplication had to be taken again and this
    /// turn produced nothing at all, which is ordinary.
    /// </remarks>
    private Grabbed Grab(
        IDXGIOutputDuplication duplication,
        ID3D11DeviceContext context,
        ID3D11Device device,
        ref Monitor monitor,
        GameWindowLook window,
        long frame,
        int width,
        int height,
        byte[] pixels,
        ref ID3D11Texture2D? windowCopy,
        ref ID3D11ShaderResourceView? windowView,
        ref ID3D11Texture2D? staging,
        ref ClipFit? drawnAt,
        ref IDXGIOutputDuplication? live)
    {
        // VRChat minimised, closed, or behind whatever the moderator has alt-tabbed to. The last
        // picture of VRChat is written again: the clip keeps its steady rate and holds nothing of
        // what they moved to. Until there has been a first picture there is nothing to write
        // again, which is what the caller checks before writing anything at all.
        if (ClipWindowRule.Decide(window.Window, ClipPictureSource.DesktopCopy) is ClipFrame.HoldLastPicture)
        {
            _framesHeld++;
            return Grabbed.Held;
        }

        var box = ClipWindowRule.BoxOnMonitor(
            window.Left, window.Top, window.Window.Width, window.Window.Height,
            monitor.Left, monitor.Top, monitor.Width, monitor.Height);

        if (box.Width < 2 || box.Height < 2)
        {
            _windowOffThisScreen++;

            // None of VRChat's window is on the monitor being read — it has been dragged to
            // another screen. Follow it, at most once a second, so a window that is genuinely on
            // no monitor does not cost a duplication fifteen times a second.
            if (frame >= _followTheWindowAtFrame)
            {
                _followTheWindowAtFrame = frame + FramesPerSecond;

                _log(
                    $"VRChat's window is {window.Window.Width}×{window.Window.Height} at "
                    + $"({window.Left}, {window.Top}), off the screen being recorded at "
                    + $"({monitor.Left}, {monitor.Top}) {monitor.Width}×{monitor.Height}; following it",
                    null);

                // Let go of the old one before asking for the new one, so a machine that refuses
                // the second ask ends with nothing held rather than with something disposed.
                live = null;
                duplication.Dispose();
                live = Duplicate(device, ref monitor, window.CentreX, window.CentreY);
            }

            _framesHeld++;
            return Grabbed.Held;
        }

        // No patience at all once a picture has landed: nothing having changed on screen is an
        // ordinary answer and the last picture is written again. Patience until then, because the
        // first picture is the one nothing can be saved without.
        var result = duplication.AcquireNextFrame(
            AnyPictureTaken ? 0u : WaitForTheFirstPictureMs,
            out _,
            out var desktop);

        if (result.Code == WaitTimeout)
        {
            // Nothing moved on the screen. The frame already in hand is written again by the
            // caller's schedule, so the clip keeps running at a steady rate.
            _nothingChanged++;
            _framesHeld++;
            return Grabbed.Held;
        }

        if (result.Code == AccessLost)
        {
            // A full-screen game starting, a resolution change, or another program taking the
            // duplication. Ask again; this is ordinary and happens several times an evening. The
            // monitor is worked out again with it, because a resolution or arrangement change is
            // one of the things that causes this.
            _screenTakenAway++;
            live = null;
            duplication.Dispose();
            live = Duplicate(device, ref monitor, window.CentreX, window.CentreY);
            return Grabbed.Nothing;
        }

        result.CheckError();

        try
        {
            using var desktopPicture = desktop.QueryInterface<ID3D11Texture2D>();

            TakeBox(
                context, device, desktopPicture, box, frame, width, height, pixels,
                ref windowCopy, ref windowView, ref staging, ref drawnAt);
        }
        finally
        {
            desktop.Dispose();
            duplication.ReleaseFrame();
        }

        // The first time this line is reached, a picture of VRChat's window exists. Before it,
        // nothing may be written: there is nothing to write except an empty buffer.
        _picturesCopied++;

        if (_picturesCopied == 1)
        {
            _log(
                $"Copying VRChat's window from ({box.X}, {box.Y}) {box.Width}×{box.Height} "
                + $"on the screen at ({monitor.Left}, {monitor.Top}) {monitor.Width}×{monitor.Height}",
                null);
        }

        return Grabbed.Picture;
    }

    /// <summary>
    /// One frame, the new way: the newest picture Windows has handed over of VRChat's own window,
    /// cut down to the part inside its title bar and borders.
    /// </summary>
    /// <remarks>
    /// <see cref="Grabbed.Picture"/> and <see cref="Grabbed.Held"/> mean what they mean for
    /// <see cref="Grab"/>. Whether VRChat is in front does not come into it: what Windows hands
    /// over is the window's own picture, which is not what is drawn over it. A window that is
    /// minimised, or that has not changed since the last turn, is held.
    /// </remarks>
    private Grabbed GrabFromWindow(
        WindowCapture capture,
        ID3D11DeviceContext context,
        ID3D11Device device,
        GameWindowLook window,
        long frame,
        int width,
        int height,
        byte[] pixels,
        ref ID3D11Texture2D? windowCopy,
        ref ID3D11ShaderResourceView? windowView,
        ref ID3D11Texture2D? staging,
        ref ClipFit? drawnAt)
    {
        if (ClipWindowRule.Decide(window.Window, ClipPictureSource.WindowCapture) is ClipFrame.HoldLastPicture
            || !capture.TryGetPicture(out var picture))
        {
            _framesHeld++;
            return Grabbed.Held;
        }

        try
        {
            // The texture is one reference this turn owns, let go of with the picture.
            using var texture = new ID3D11Texture2D(picture.Texture);
            var description = texture.Description;

            // VRChat's own picture sits inside the window's, past the title bar and the borders.
            // The window's picture can be bigger than what Windows says is in it after a resize,
            // so the box is kept to the smaller of the two.
            var box = ClipWindowRule.BoxOnMonitor(
                window.ClientInsetX,
                window.ClientInsetY,
                window.Window.Width,
                window.Window.Height,
                0,
                0,
                Math.Min(picture.Width, (int)description.Width),
                Math.Min(picture.Height, (int)description.Height));

            if (box.Width < 2 || box.Height < 2)
            {
                _framesHeld++;
                return Grabbed.Held;
            }

            TakeBox(
                context, device, texture, box, frame, width, height, pixels,
                ref windowCopy, ref windowView, ref staging, ref drawnAt);

            _picturesCopied++;

            if (_picturesCopied == 1)
            {
                _log(
                    $"Windows handed over {picture.Width}×{picture.Height} of VRChat's window; its own "
                    + $"picture is {window.Window.Width}×{window.Window.Height}, starting "
                    + $"({window.ClientInsetX}, {window.ClientInsetY}) inside it; copying {box.Width}×{box.Height} from ({box.X}, {box.Y})",
                    null);
            }

            return Grabbed.Picture;
        }
        finally
        {
            capture.Done(picture);
        }
    }

    /// <summary>
    /// The one step both ways of getting a picture share: the part of VRChat's window inside
    /// <paramref name="box"/> is copied out of <paramref name="source"/>, shrunk by the graphics card,
    /// and drawn into <paramref name="pixels"/> where <see cref="ClipWindowRule.Fit"/> puts it.
    /// </summary>
    /// <remarks>
    /// The caller says where VRChat's own picture is in <paramref name="source"/>: a place on the
    /// screen's copy for the older way, or a place inside the picture of the window itself, past its
    /// title bar, for the window capture. Nothing outside that box is read.
    /// </remarks>
    private void TakeBox(
        ID3D11DeviceContext context,
        ID3D11Device device,
        ID3D11Texture2D source,
        (int X, int Y, int Width, int Height) box,
        long frame,
        int width,
        int height,
        byte[] pixels,
        ref ID3D11Texture2D? windowCopy,
        ref ID3D11ShaderResourceView? windowView,
        ref ID3D11Texture2D? staging,
        ref ClipFit? drawnAt)
    {
        MakeWindowCopy(device, box.Width, box.Height, ref windowCopy, ref windowView);

        context.CopySubresourceRegion(
            windowCopy!, 0, 0, 0, 0, source, 0,
            new Vortice.Mathematics.Box(box.X, box.Y, 0, box.X + box.Width, box.Y + box.Height, 1));

        context.GenerateMips(windowView!);

        // Where VRChat's picture goes in the frame, and which of the card's ready-made smaller
        // copies to read it from. The card halves as far as it can for free; the last step —
        // less than a halving, and none at all when the window has not changed size — is the
        // processor's, in ClipPicture.
        var fit = ClipWindowRule.Fit(box.Width, box.Height, width, height);

        MakeStaging(device, fit.SourceWidth, fit.SourceHeight, ref staging);

        context.CopySubresourceRegion(
            staging!, 0, 0, 0, 0, windowCopy!, (uint)fit.Level,
            new Vortice.Mathematics.Box(0, 0, 0, fit.SourceWidth, fit.SourceHeight, 1));

        // A window whose shape no longer matches the frame's leaves a strip over. It is
        // painted black once, when it moves, rather than on every turn.
        if (drawnAt != fit)
        {
            Array.Clear(pixels);
            drawnAt = fit;

            // Once a second at most: a window being dragged by its corner changes this fifteen
            // times a second and a line each would bury everything else in the file.
            if (frame >= _sayTheFitAtFrame)
            {
                _sayTheFitAtFrame = frame + FramesPerSecond;

                _log(
                    $"VRChat's window is {box.Width}×{box.Height}; drawing it {fit.Width}×{fit.Height} "
                    + $"at ({fit.Left}, {fit.Top}) in a {width}×{height} frame, "
                    + $"from a {fit.SourceWidth}×{fit.SourceHeight} copy",
                    null);
            }
        }

        var mapped = context.Map(staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            unsafe
            {
                var copy = new ReadOnlySpan<byte>(
                    (void*)mapped.DataPointer, (int)mapped.RowPitch * fit.SourceHeight);

                ClipPicture.DrawInto(
                    copy,
                    (int)mapped.RowPitch,
                    fit.SourceWidth,
                    fit.SourceHeight,
                    pixels,
                    width * 4,
                    fit.Left,
                    fit.Top,
                    fit.Width,
                    fit.Height);
            }
        }
        finally
        {
            context.Unmap(staging!, 0);
        }
    }

    /// <summary>Puts one frame into one rolling file.</summary>
    private static void WriteFrame(Leg leg, long frame, byte[] pixels)
    {
        if (leg.Writer is not { } writer)
            return;

        using var buffer = MediaFactory.MFCreateMemoryBuffer(pixels.Length);
        buffer.Lock(out var target, out _, out _);
        Marshal.Copy(pixels, 0, target, pixels.Length);
        buffer.Unlock();
        buffer.CurrentLength = pixels.Length;

        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = (frame - leg.StartedAtFrame) * FrameDuration;
        sample.SampleDuration = FrameDuration;

        writer.WriteSample(leg.Stream, sample);
    }

    /// <summary>Puts the sound that belongs with one picture into one rolling file.</summary>
    /// <remarks>
    /// <para>Where it goes in the file is worked out from how much sound has already gone in,
    /// never from a clock — so the sound is placed by how much of it there is, exactly as the
    /// picture is placed by how many frames there have been, and the two cannot drift apart
    /// (<see cref="ClipSoundRule"/>).</para>
    /// <para>A file with no sound track — this machine could not hand over one program's sound, or
    /// nothing could be opened — passes straight through here, and what comes out is a silent clip
    /// rather than a failed one.</para>
    /// </remarks>
    private static void WriteSound(Leg leg, byte[] bytes, int count, int sampleRate)
    {
        if (leg.Writer is not { } writer || leg.SoundStream < 0 || count <= 0 || sampleRate <= 0)
            return;

        var samples = count / ClipSoundRule.BytesPerSample;

        using var buffer = MediaFactory.MFCreateMemoryBuffer(count);
        buffer.Lock(out var target, out _, out _);
        Marshal.Copy(bytes, 0, target, count);
        buffer.Unlock();
        buffer.CurrentLength = count;

        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = ClipSoundRule.TimeFor(leg.SoundSamples, sampleRate);
        sample.SampleDuration = ClipSoundRule.TimeFor(samples, sampleRate);

        writer.WriteSample(leg.SoundStream, sample);

        leg.SoundSamples += samples;
    }

    /// <summary>
    /// Saves the last few minutes: the rolling file that has been running longer is closed, moved
    /// into the moderator's clips folder, and started again.
    /// </summary>
    /// <remarks>
    /// The longer-running of the two is the one that holds the most history — between half and all
    /// of the chosen length. Saving twice within a minute gives a shorter second clip, because the
    /// first save is what started that file.
    /// </remarks>
    private void Harvest(Leg[] legs, long frame, string destination, int width, int height, long framesPerLeg)
    {
        var oldest = legs[0].StartedAtFrame <= legs[1].StartedAtFrame ? legs[0] : legs[1];

        if (oldest.Writer is null || oldest.Path.Length == 0)
        {
            // Asked for before anything was being kept. Nothing to move, and saying so beats
            // moving a file that is not there.
            LastProblem = "Nothing has been recorded yet.";
            return;
        }

        if (!AnyPictureTaken)
        {
            // Belt and braces: the caller already refuses a save with no picture behind it, and
            // this is the second place that has to be true before a file with nothing in it can
            // be handed to somebody as a clip.
            LastProblem = "Nothing has been recorded from VRChat's window yet.";
            return;
        }

        try
        {
            var from = oldest.Path;
            _log($"Saving a clip of {frame - oldest.StartedAtFrame + 1} frames", null);
            Finish(oldest, discard: false);

            if (Path.GetDirectoryName(destination) is { Length: > 0 } folder)
                Directory.CreateDirectory(folder);

            File.Move(from, destination, overwrite: true);

            LastSaved = Path.GetFileName(destination);
            LastProblem = null;
            _log($"Saved a clip of the last few minutes to {destination}", null);
        }
        catch (Exception ex)
        {
            LastProblem = Plainly(ex);
            _log("A clip could not be saved", ex);
        }
        finally
        {
            // Whether or not the move worked, this file is gone and the leg needs a fresh one, or
            // nothing is being kept from here on.
            if (oldest.RotateAtFrame - frame < framesPerLeg / 4)
                oldest.RotateAtFrame += framesPerLeg;

            Recycle(oldest, width, height, frame);
        }
    }

    /// <summary>
    /// Hands over one rolling file for a clip request: it is closed, moved to where the request said,
    /// and started again, the same way <see cref="Harvest"/> does for Save a clip, but without
    /// touching what Save a clip shows.
    /// </summary>
    private void CopyOut(Leg[] legs, long frame, CopyRequest request, int width, int height, long framesPerLeg)
    {
        var leg = legs.FirstOrDefault(l => l.Writer is not null && l.Path == request.From);
        if (leg is null)
        {
            request.Done.TrySetResult(null);
            return;
        }

        SavedRecording? saved = null;

        try
        {
            var startedAt = leg.StartedAt;
            var length = TimeSpan.FromSeconds((frame - leg.StartedAtFrame + 1) / (double)FramesPerSecond);

            Finish(leg, discard: false);

            if (Path.GetDirectoryName(request.To) is { Length: > 0 } folder)
                Directory.CreateDirectory(folder);

            File.Move(request.From, request.To, overwrite: true);
            saved = new SavedRecording(request.To, startedAt, length, new FileInfo(request.To).Length);
        }
        catch (Exception ex)
        {
            _log("A recording for a clip request could not be taken out", ex);
        }
        finally
        {
            request.Done.TrySetResult(saved);

            if (leg.RotateAtFrame - frame < framesPerLeg / 4)
                leg.RotateAtFrame += framesPerLeg;

            Recycle(leg, width, height, frame);
        }
    }

    /// <summary>Closes a rolling file, and deletes it unless it is about to be saved.</summary>
    private void Finish(Leg leg, bool discard)
    {
        if (leg.Writer is { } writer)
        {
            try
            {
                writer.Finalize();
            }
            catch (Exception ex)
            {
                _log("A rolling recording could not be closed cleanly", ex);
            }

            writer.Dispose();
            leg.Writer = null;
        }

        if (!discard || leg.Path.Length == 0)
            return;

        try
        {
            File.Delete(leg.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It will be deleted when recording stops and the folder is emptied.
        }

        leg.Path = string.Empty;
    }

    /// <summary>Starts a fresh rolling file for one leg.</summary>
    private void Recycle(Leg leg, int width, int height, long frame)
    {
        leg.Serial++;
        leg.StartedAtFrame = frame;
        leg.StartedAt = _loopStartedAt + TimeSpan.FromTicks(frame * TimeSpan.TicksPerSecond / FramesPerSecond);
        _spansChanged = true;
        leg.SoundSamples = 0;
        leg.SoundStream = -1;
        leg.Path = Path.Combine(_temporaryFolder, $"rolling-{leg.Index}-{leg.Serial}{ClipLibrary.ClipExtension}");

        using var attributes = MediaFactory.MFCreateAttributes(4);

        // Use the graphics card's own encoder when there is one. That is the difference between
        // this costing a percent of a core and costing several.
        attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
        attributes.Set(SinkWriterAttributeKeys.ReadwriteDisableConverters, 0u);

        var writer = MediaFactory.MFCreateSinkWriterFromURL(leg.Path, null, attributes);

        using var output = MediaFactory.MFCreateMediaType();
        output.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        output.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
        output.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)Bitrate);
        output.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive);
        output.Set(MediaTypeAttributeKeys.FrameSize, Pack(width, height));
        output.Set(MediaTypeAttributeKeys.FrameRate, Pack(FramesPerSecond, 1));
        output.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
        output.Set(MediaTypeAttributeKeys.MaxKeyframeSpacing, (uint)(FramesPerSecond * KeyFrameEverySeconds));

        leg.Stream = writer.AddStream(output);

        using var input = MediaFactory.MFCreateMediaType();
        input.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        input.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
        input.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive);
        input.Set(MediaTypeAttributeKeys.FrameSize, Pack(width, height));
        input.Set(MediaTypeAttributeKeys.FrameRate, Pack(FramesPerSecond, 1));
        input.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));

        // Positive, because Direct3D hands over rows from the top down and Media Foundation would
        // otherwise assume the bottom-up order a Windows bitmap uses and write the clip upside down.
        input.Set(MediaTypeAttributeKeys.DefaultStride, (uint)(width * 4));

        writer.SetInputMediaType(leg.Stream, input, null);

        // The sound, beside the picture, in the same file. Windows' own encoder again — nothing is
        // shipped for this and no other program is started. A clip with no sound to put in it gets
        // no sound track at all, which plays everywhere as a silent video rather than as a broken
        // one.
        if (_soundRate > 0)
        {
            try
            {
                AddSound(writer, leg, _soundRate);
            }
            catch (Exception ex)
            {
                // A machine whose encoder will not take the sound gets a clip of the picture
                // rather than no clip. Said once: the rate goes to zero, so the rolling files made
                // after this one are silent too rather than trying and failing every few minutes.
                leg.SoundStream = -1;
                _soundRate = 0;
                _log("The clip's sound could not be set up on this machine, so clips are silent.", ex);
            }
        }

        writer.BeginWriting();

        leg.Writer = writer;
    }

    /// <summary>Adds the sound track to one rolling file, and says where to write it.</summary>
    /// <remarks>
    /// <para>What goes in is plain sound as Windows handed it over — two channels, sixteen bits, at
    /// the rate the programs were opened at. What comes out is AAC, which is what an <c>.mp4</c>
    /// carries and what every player and every browser can open, at 128 kilobits a second: about a
    /// megabyte a minute, beside the picture's eleven.</para>
    /// <para>The sound is added after the picture, so the picture is the first track in the file.
    /// Both are added before writing starts, because a video file cannot grow a track part way
    /// through.</para>
    /// </remarks>
    private static void AddSound(IMFSinkWriter writer, Leg leg, int sampleRate)
    {
        // 16,000 bytes a second — 128 kilobits — which is one of the handful of rates Windows'
        // own AAC encoder accepts. A rate it does not accept is not a worse clip; it is no clip.
        const int BytesASecond = SoundBitrate / 8;

        // AAC Profile L2, which is what Windows' encoder produces for two channels at these rates.
        const uint ProfileLevel = 0x29;

        using var output = MediaFactory.MFCreateMediaType();
        output.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
        output.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac);
        output.Set(MediaTypeAttributeKeys.AudioBitsPerSample, (uint)(ClipSoundRule.BytesPerChannel * 8));
        output.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)sampleRate);
        output.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)ClipSoundRule.Channels);
        output.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)BytesASecond);
        output.Set(MediaTypeAttributeKeys.AacPayloadType, 0u);
        output.Set(MediaTypeAttributeKeys.AacAudioProfileLevelIndication, ProfileLevel);

        leg.SoundStream = writer.AddStream(output);

        using var input = MediaFactory.MFCreateMediaType();
        input.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
        input.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm);
        input.Set(MediaTypeAttributeKeys.AudioBitsPerSample, (uint)(ClipSoundRule.BytesPerChannel * 8));
        input.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)sampleRate);
        input.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)ClipSoundRule.Channels);
        input.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)ClipSoundRule.BytesPerSample);
        input.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(sampleRate * ClipSoundRule.BytesPerSample));

        writer.SetInputMediaType(leg.SoundStream, input, null);
    }

    /// <summary>Two numbers in the one value Media Foundation stores a size or a rate as.</summary>
    private static ulong Pack(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;

    private void EmptyTemporaryFolder()
    {
        try
        {
            if (!Directory.Exists(_temporaryFolder))
                return;

            foreach (var path in Directory.EnumerateFiles(_temporaryFolder))
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Next time.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Next time.
        }
    }

    /// <summary>One sentence a moderator can act on, rather than a stack trace.</summary>
    private static string Plainly(Exception ex) => ex switch
    {
        DllNotFoundException => "This machine is missing the Windows parts Modbot records with.",
        SharpGenException => "Windows would not start a recording on this machine: " + ex.Message,
        UnauthorizedAccessException => "Modbot is not allowed to write where clips are kept.",
        IOException => "Writing the recording failed: " + ex.Message,
        _ => ex.Message,
    };

    /// <summary>The moment a clip was saved, for whoever wants to name it. Never the system clock.</summary>
    public DateTimeOffset Now => _clock.UtcNow;

    // <window-capture>
    /// <summary>
    /// Windows' own way of handing over one window's picture, with nothing between this file and
    /// Windows' parts for it.
    /// </summary>
    /// <remarks>
    /// <para><strong>What it reads.</strong> The picture of the one window it is given, which
    /// Windows draws for it whether or not another window covers that one and on whichever screen
    /// it is on. Nothing of what covers the window is in it, which is the point.</para>
    /// <para><strong>Why the calls are written out.</strong> The client is one program for every
    /// system it runs on, so it does not carry Windows' own wrappers for these parts. They are
    /// called straight through their tables of functions, which is all those wrappers do. Every
    /// pointer that comes back is let go of, every picture is closed after it has been copied out,
    /// and <see cref="Dispose"/> closes and lets go of all that is left.</para>
    /// <para><strong>What it needs.</strong> Windows 10 version 1903 or newer
    /// (<see cref="ClipPictureSourceRule.CanCapture"/>). Windows draws a yellow border round a window
    /// while it is handed over, and a program like this one cannot switch that off.</para>
    /// </remarks>
    private sealed unsafe class WindowCapture : IDisposable
    {
        /// <summary>How many pictures Windows may be keeping for this at once.</summary>
        private const int PicturesKept = 3;

        /// <summary>The pixel layout Windows hands pictures over in: blue, green, red, alpha, one byte each.</summary>
        private const int PixelLayout = 87;

        private static readonly Guid ItemMaker = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        private static readonly Guid Item = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        private static readonly Guid PoolMaker = new("589B103F-6BBC-5DF5-A991-02E28B3B66D5");
        private static readonly Guid SessionFacts = new("2224A540-5974-49AA-B232-0882536F4CB5");
        private static readonly Guid SessionMore = new("2C39AE40-7D2E-5044-804E-8B6799D4CF9E");
        private static readonly Guid GraphicsDevice = new("A37624AB-8D5F-4650-9D3E-9EAE3D9BC670");
        private static readonly Guid SurfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
        private static readonly Guid Closable = new("30D5A829-7FA4-4026-83BB-D75BAE4EA99E");
        private static readonly Guid TextureId = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

        private void* _item;
        private void* _device;
        private void* _pool;
        private void* _session;
        private SizeInt32 _poolSize;

        private WindowCapture()
        {
        }

        /// <summary>One window's size, the way Windows writes it down.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct SizeInt32
        {
            public int Width;
            public int Height;
        }

        /// <summary>One picture of the window, as handed over by <see cref="TryGetPicture"/>.</summary>
        /// <param name="Texture">
        /// The picture on the graphics card. One reference to it belongs to whoever holds this, who
        /// lets it go before calling <see cref="Done"/>.
        /// </param>
        /// <param name="Width">How wide what is in it is. The texture can be bigger after a resize.</param>
        /// <param name="Height">How tall what is in it is.</param>
        /// <param name="Frame">Windows' own handle for this picture, for <see cref="Done"/>.</param>
        public readonly record struct Picture(nint Texture, int Width, int Height, nint Frame);

        /// <summary>Whether Windows says it can hand over a single window's picture here.</summary>
        public static bool IsSupported()
        {
            void* facts = null;

            try
            {
                facts = Factory("Windows.Graphics.Capture.GraphicsCaptureSession", SessionFacts);
                byte yes = 0;
                var result = ((delegate* unmanaged<void*, byte*, int>)Slot(facts, 6))(facts, &yes);
                return result >= 0 && yes != 0;
            }
            catch (Exception ex) when (IsWindowsSaying(ex))
            {
                return false;
            }
            finally
            {
                Release(facts);
            }
        }

        /// <summary>Whether this is a way Windows' parts can fail, as opposed to a bug here.</summary>
        public static bool IsWindowsSaying(Exception ex)
            => ex is InvalidOperationException or COMException or DllNotFoundException or EntryPointNotFoundException;

        /// <summary>
        /// Starts being handed pictures of <paramref name="window"/>. Throws, having let go of
        /// everything it had made, when Windows will not.
        /// </summary>
        /// <param name="window">Windows' handle for VRChat's window.</param>
        /// <param name="graphicsDevice">
        /// The graphics card's device, as Windows' graphics interface knows it, so pictures arrive
        /// on the card the recorder is already using.
        /// </param>
        public static WindowCapture Open(nint window, nint graphicsDevice)
        {
            var capture = new WindowCapture();

            try
            {
                capture.Start(window, graphicsDevice);
                return capture;
            }
            catch
            {
                capture.Dispose();
                throw;
            }
        }

        private void Start(nint window, nint graphicsDevice)
        {
            void* maker = null;

            try
            {
                maker = Factory("Windows.Graphics.Capture.GraphicsCaptureItem", ItemMaker);
                var wanted = Item;
                void* item;
                Check(
                    ((delegate* unmanaged<void*, nint, Guid*, void**, int>)Slot(maker, 3))(maker, window, &wanted, &item),
                    "Windows would not hand over VRChat's window");
                _item = item;
            }
            finally
            {
                Release(maker);
            }

            SizeInt32 size;
            Check(
                ((delegate* unmanaged<void*, SizeInt32*, int>)Slot(_item, 7))(_item, &size),
                "Windows would not say how big VRChat's window is");
            _poolSize = size;

            void* plain;
            Check(CreateDirect3D11DeviceFromDXGIDevice(graphicsDevice, &plain), "Windows would not share the graphics device");

            try
            {
                Check(Query(plain, GraphicsDevice, out _device), "Windows would not share the graphics device");
            }
            finally
            {
                Release(plain);
            }

            void* poolMaker = null;

            try
            {
                poolMaker = Factory("Windows.Graphics.Capture.Direct3D11CaptureFramePool", PoolMaker);
                void* pool;
                Check(
                    ((delegate* unmanaged<void*, void*, int, int, SizeInt32, void**, int>)Slot(poolMaker, 6))(
                        poolMaker, _device, PixelLayout, PicturesKept, size, &pool),
                    "Windows would not set up the pictures of VRChat's window");
                _pool = pool;
            }
            finally
            {
                Release(poolMaker);
            }

            void* session;
            Check(
                ((delegate* unmanaged<void*, void*, void**, int>)Slot(_pool, 10))(_pool, _item, &session),
                "Windows would not start the pictures of VRChat's window");
            _session = session;

            // The mouse pointer is not part of the window and is left out. Windows older than
            // version 2004 has no switch for it, which is not worth stopping for.
            if (Query(_session, SessionMore, out var more) >= 0)
            {
                try
                {
                    _ = ((delegate* unmanaged<void*, byte, int>)Slot(more, 7))(more, 0);
                }
                finally
                {
                    Release(more);
                }
            }

            Check(
                ((delegate* unmanaged<void*, int>)Slot(_session, 6))(_session),
                "Windows would not start the pictures of VRChat's window");
        }

        /// <summary>
        /// The newest picture Windows has handed over since the last call, or false when there is
        /// none. Older ones that arrived in between are closed unused.
        /// </summary>
        public bool TryGetPicture(out Picture picture)
        {
            picture = default;

            if (_pool is null)
                return false;

            void* newest = null;

            try
            {
                while (true)
                {
                    void* next;
                    Check(
                        ((delegate* unmanaged<void*, void**, int>)Slot(_pool, 7))(_pool, &next),
                        "Windows would not hand over a picture of VRChat's window");

                    if (next is null)
                        break;

                    CloseFrame(newest);
                    newest = next;
                }
            }
            catch
            {
                CloseFrame(newest);
                throw;
            }

            if (newest is null)
                return false;

            try
            {
                SizeInt32 content;
                Check(
                    ((delegate* unmanaged<void*, SizeInt32*, int>)Slot(newest, 8))(newest, &content),
                    "Windows would not say how big the picture of VRChat's window is");

                void* surface;
                Check(
                    ((delegate* unmanaged<void*, void**, int>)Slot(newest, 6))(newest, &surface),
                    "Windows would not hand over a picture of VRChat's window");

                void* texture;

                try
                {
                    Check(Query(surface, SurfaceAccess, out var access), "Windows would not hand over a picture of VRChat's window");

                    try
                    {
                        var wanted = TextureId;
                        Check(
                            ((delegate* unmanaged<void*, Guid*, void**, int>)Slot(access, 3))(access, &wanted, &texture),
                            "Windows would not hand over a picture of VRChat's window");
                    }
                    finally
                    {
                        Release(access);
                    }
                }
                finally
                {
                    Release(surface);
                }

                picture = new Picture((nint)texture, content.Width, content.Height, (nint)newest);
                return true;
            }
            catch
            {
                CloseFrame(newest);
                throw;
            }
        }

        /// <summary>
        /// Closes a picture after it has been copied out. A window that has changed size gets
        /// pictures at its new size from then on.
        /// </summary>
        public void Done(Picture picture)
        {
            CloseFrame((void*)picture.Frame);

            if (_pool is null
                || picture.Width < 1
                || picture.Height < 1
                || (picture.Width == _poolSize.Width && picture.Height == _poolSize.Height))
            {
                return;
            }

            var size = new SizeInt32 { Width = picture.Width, Height = picture.Height };
            Check(
                ((delegate* unmanaged<void*, void*, int, int, SizeInt32, int>)Slot(_pool, 6))(
                    _pool, _device, PixelLayout, PicturesKept, size),
                "Windows would not follow VRChat's window being resized");
            _poolSize = size;
        }

        /// <summary>Stops the pictures and lets go of everything this made.</summary>
        public void Dispose()
        {
            CloseAndRelease(ref _session);
            CloseAndRelease(ref _pool);
            Release(_item);
            _item = null;
            Release(_device);
            _device = null;
        }

        private static void CloseFrame(void* frame) => CloseAndRelease(ref frame);

        /// <summary>Closes something Windows lets be closed, then lets go of it.</summary>
        private static void CloseAndRelease(ref void* thing)
        {
            if (thing is null)
                return;

            var held = thing;
            thing = null;

            try
            {
                if (Query(held, Closable, out var closable) >= 0)
                {
                    try
                    {
                        _ = ((delegate* unmanaged<void*, int>)Slot(closable, 6))(closable);
                    }
                    finally
                    {
                        Release(closable);
                    }
                }
            }
            finally
            {
                Release(held);
            }
        }

        /// <summary>The way into one of Windows' parts by name.</summary>
        private static void* Factory(string name, Guid wanted)
        {
            Check(WindowsCreateString(name, name.Length, out var text), "Windows has no " + name);

            try
            {
                void* factory;
                Check(RoGetActivationFactory(text, &wanted, &factory), "Windows has no " + name);
                return factory;
            }
            finally
            {
                _ = WindowsDeleteString(text);
            }
        }

        private static void* Slot(void* self, int index) => (*(void***)self)[index];

        private static int Query(void* self, Guid wanted, out void* found)
        {
            void* answer = null;
            var result = ((delegate* unmanaged<void*, Guid*, void**, int>)Slot(self, 0))(self, &wanted, &answer);
            found = answer;
            return result;
        }

        private static void Release(void* self)
        {
            if (self is not null)
                _ = ((delegate* unmanaged<void*, uint>)Slot(self, 2))(self);
        }

        private static void Check(int result, string what)
        {
            if (result < 0)
                throw new InvalidOperationException($"{what} (Windows said 0x{result:X8}).");
        }

        [DllImport("combase.dll", ExactSpelling = true)]
        private static extern int RoGetActivationFactory(nint className, Guid* wanted, void** factory);

        [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int WindowsCreateString(string text, int length, out nint handle);

        [DllImport("combase.dll", ExactSpelling = true)]
        private static extern int WindowsDeleteString(nint handle);

        [DllImport("d3d11.dll", ExactSpelling = true)]
        private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, void** graphicsDevice);
    }
    // </window-capture>
}
