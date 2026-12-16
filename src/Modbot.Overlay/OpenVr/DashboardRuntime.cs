using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Modbot.Overlay.Rendering;

namespace Modbot.Overlay.OpenVr;

/// <summary>What SteamVR's own laser did on the dashboard tab.</summary>
public enum DashboardPointerKind
{
    Move,
    Down,
    Up,

    /// <summary>The tab went out of sight, so whatever was being held is let go.</summary>
    Gone,
}

/// <summary>
/// One thing SteamVR's laser did on the dashboard tab, in the tab's own pixels with the top left
/// at 0,0, the way the view is laid out.
/// </summary>
/// <param name="Age">
/// How long SteamVR had held it before it was read, as SteamVR says. Kept for the log, so a press
/// that reaches the tab late can be told apart from one that was drawn late.
/// </param>
public readonly record struct DashboardPointer(DashboardPointerKind Kind, double X, double Y, TimeSpan Age = default);

/// <summary>The dashboard tab's side of SteamVR, behind an interface so the rest can be tested.</summary>
public interface IDashboardRuntime : IDisposable
{
    OverlayRuntimeStatus Status { get; }

    /// <summary>
    /// Attaches to SteamVR if it is running and makes the tab. Never starts SteamVR. Safe to call
    /// again while the answer is <see cref="OverlayRuntimeState.NotStarted"/>.
    /// </summary>
    OverlayRuntimeStatus Start();

    /// <summary>
    /// Hears what SteamVR has said since the last call: the laser's moves and presses, which are
    /// kept for <see cref="TakePointer"/>, and SteamVR closing, which lets the tab go.
    /// </summary>
    void Poll();

    /// <summary>What the laser did since the last call, oldest first.</summary>
    IReadOnlyList<DashboardPointer> TakePointer();

    /// <summary>Hands SteamVR the tab's picture. Cheap, and only called on a change.</summary>
    bool Submit(IOverlaySurface surface);

    /// <summary>Hands SteamVR the small picture on the tab's button.</summary>
    bool SubmitThumbnail(IOverlaySurface surface);

    /// <summary>
    /// What SteamVR answered at each step of making the tab, one line a step, since the last call.
    /// For the log: a headset whose dashboard shows no tab can be told apart by these.
    /// </summary>
    IReadOnlyList<string> TakeReport();
}

/// <summary>
/// Modbot's tab in the SteamVR dashboard, the menu the system button opens, through OpenVR's
/// <c>CreateDashboardOverlay</c>.
/// </summary>
/// <remarks>
/// <para><strong>Two overlays, made together.</strong> SteamVR answers <c>CreateDashboardOverlay</c>
/// with a main overlay, the page shown while the tab is chosen, and a thumbnail overlay, the
/// picture on the tab's button. SteamVR places both, shows the page only while its tab is the one
/// chosen, and destroys the thumbnail with the page.</para>
/// <para><strong>SteamVR's own laser, not Modbot's.</strong> The floating panels draw their own
/// pointer because SteamVR draws a laser only for dashboard overlays. This is one, so it asks
/// for <c>VROverlayInputMethod_Mouse</c> and is sent mouse events: a move, a press and a release,
/// at a point on the page. The mouse scale is set to the texture's size, so a point arrives in the
/// texture's own pixels; SteamVR counts up from the bottom, and the view is laid out from the
/// top, so the height is turned the right way up here.</para>
/// <para><strong>The same attachment as the floating panels.</strong> It joins
/// <see cref="OpenVrSession"/> like they do and owns only its own handles, so any of them can come
/// and go without the others.</para>
/// <para><strong>SteamVR only.</strong> WiVRn and Monado have no dashboard to put a tab in, and
/// xrizer refuses an overlay application anyway, so on those this reports the refusal and does
/// nothing else.</para>
/// <para>Like the panels, it talks to SteamVR on this machine and to nothing else. It writes two
/// files for SteamVR to read: the button's picture as a PNG, and the app file that puts Modbot in
/// SteamVR's app list (<see cref="AppManifest"/>).</para>
/// </remarks>
public sealed class OpenVrDashboardRuntime : IDashboardRuntime
{
    /// <summary>
    /// Stable for the life of the product: SteamVR remembers the tab by this string, and two
    /// overlays may not share one, so it is not the floating panel's key.
    /// </summary>
    public const string DashboardKey = "moe.bin.modbot.dashboard";

    /// <summary>The tab's name under its button.</summary>
    public const string DashboardName = "Modbot";

    /// <summary>
    /// How wide the page is in the dashboard. SteamVR's own pages and OVR Advanced Settings sit
    /// about this wide.
    /// </summary>
    public const float WidthInMetres = 2.5f;

    /// <summary>The most events read in one poll, so a runtime that never stops answering cannot hold the UI thread.</summary>
    private const int MostEventsAPoll = 64;

    private readonly OpenVrSession _session;
    private readonly int _width;
    private readonly int _height;
    private readonly List<DashboardPointer> _pointer = [];
    private readonly List<string> _report = [];
    private readonly string? _pictureFile;
    private readonly string? _manifestFile;
    private readonly string? _programFile;

    /// <summary>
    /// Draws the button's picture. Set by <see cref="DashboardHost"/>, so the picture the app file
    /// names is there before SteamVR is told of that file.
    /// </summary>
    internal Func<IOverlaySurface>? ButtonPicture { get; set; }

    private ulong _page;
    private ulong _thumbnail;
    private int _generation;
    private bool _holdsSession;
    private byte[]? _rgba;
    private byte[]? _thumbnailRgba;

    // Each picture is reported once for each tab SteamVR makes, not on every redraw.
    private bool _pagePictureReported;
    private bool _buttonPictureReported;

    /// <param name="width">The page's texture, across, in pixels; the mouse is scaled to it.</param>
    /// <param name="height">And down.</param>
    /// <param name="session">The attachment to share. Null takes the client's one.</param>
    /// <param name="pictureFile">
    /// Where the button's picture is written as a PNG for SteamVR to read. Null hands the picture
    /// over as bytes.
    /// </param>
    /// <param name="manifestFile">
    /// Where the app file is written for SteamVR to read. Null leaves SteamVR's app list alone.
    /// </param>
    /// <param name="programFile">The program the app file names: the companion's own.</param>
    public OpenVrDashboardRuntime(
        int width,
        int height,
        OpenVrSession? session = null,
        string? pictureFile = null,
        string? manifestFile = null,
        string? programFile = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        _width = width;
        _height = height;
        _session = session ?? OpenVrSession.Shared;
        _pictureFile = pictureFile;
        _manifestFile = manifestFile;
        _programFile = programFile;
    }

    public OverlayRuntimeStatus Status { get; private set; } = new(OverlayRuntimeState.NotStarted, Detail: "SteamVR has not been looked for yet.");

    public OverlayRuntimeStatus Start()
    {
        if (Status.State is OverlayRuntimeState.Running && _page != 0 && _generation == _session.Generation)
            return Status;

        var opened = _session.Open();
        if (opened.State is not OverlayRuntimeState.Running)
            return Status = opened;

        _holdsSession = true;
        _generation = _session.Generation;

        // Before the tab, so SteamVR knows which app the tab belongs to. Steam Frame's dashboard
        // may show no tab for a process it cannot tie to an app; not yet seen on a headset.
        if (_manifestFile is { } manifest && _programFile is { } program)
        {
            WriteButtonPictureFirst();
            AppManifest.Register(_session, manifest, program, _pictureFile, _report);
        }

        if (CreateTab() is { } failure)
        {
            _holdsSession = false;
            _session.Release();
            return Status = failure;
        }

        return Status = new(OverlayRuntimeState.Running, Detail: "In the SteamVR dashboard.");
    }

    public void Poll()
    {
        // A floating panel heard SteamVR close and let the whole attachment go. These handles
        // belong to an attachment that no longer exists, so they are dropped, never destroyed.
        if (_page != 0 && _generation != _session.Generation)
        {
            _page = 0;
            _thumbnail = 0;
            _holdsSession = false;
            _pointer.Add(new DashboardPointer(DashboardPointerKind.Gone, 0, 0));
            Status = new(OverlayRuntimeState.NotStarted, Detail: "SteamVR closed.");
            return;
        }

        if (_page == 0)
            return;

        unsafe
        {
            var poll = (delegate* unmanaged[Stdcall]<ulong, VrEvent*, uint, byte>)_session.Slot(OverlaySlot.PollNextOverlayEvent);
            VrEvent vrEvent;

            for (var i = 0; i < MostEventsAPoll && poll(_page, &vrEvent, VrEvent.PlatformSize) != 0; i++)
            {
                if (vrEvent.EventType is OpenVrInterop.EventQuit or OpenVrInterop.EventProcessQuit)
                {
                    // SteamVR is closing and expects every overlay to let go; the next Start()
                    // makes the tab again when it is back.
                    DestroyTab();
                    _holdsSession = false;
                    _session.Close();
                    _pointer.Add(new DashboardPointer(DashboardPointerKind.Gone, 0, 0));
                    Status = new(OverlayRuntimeState.NotStarted, Detail: "SteamVR closed.");
                    return;
                }

                if (Read(vrEvent, _height) is { } pointer)
                    _pointer.Add(pointer);
            }

            // Nothing on the button is listened to, but its queue is emptied all the same so
            // SteamVR is not left holding events nobody will read.
            for (var i = 0; _thumbnail != 0 && i < MostEventsAPoll && poll(_thumbnail, &vrEvent, VrEvent.PlatformSize) != 0; i++)
            {
            }
        }
    }

    /// <summary>
    /// One SteamVR event as the laser's doing on the page, or null for an event that is not one.
    /// The mouse is scaled to the texture, bottom left at 0,0; the page is laid out from the top.
    /// </summary>
    public static DashboardPointer? Read(VrEvent vrEvent, int height)
    {
        var kind = vrEvent.EventType switch
        {
            OpenVrInterop.EventMouseMove => DashboardPointerKind.Move,
            OpenVrInterop.EventMouseButtonDown => DashboardPointerKind.Down,
            OpenVrInterop.EventMouseButtonUp => DashboardPointerKind.Up,
            OpenVrInterop.EventOverlayHidden => DashboardPointerKind.Gone,
            _ => (DashboardPointerKind?)null,
        };

        if (kind is not { } known)
            return null;

        if (known is DashboardPointerKind.Gone)
            return new DashboardPointer(known, 0, 0);

        var mouse = vrEvent.Mouse;

        // Only the trigger presses and lets go. Another button SteamVR maps to the mouse is not a
        // press on anything here.
        if ((known is DashboardPointerKind.Down or DashboardPointerKind.Up) && mouse.Button != OpenVrInterop.MouseButtonLeft)
            return null;

        var age = float.IsFinite(vrEvent.EventAgeSeconds) && vrEvent.EventAgeSeconds > 0
            ? TimeSpan.FromSeconds(vrEvent.EventAgeSeconds)
            : TimeSpan.Zero;

        return new DashboardPointer(known, mouse.X, height - mouse.Y, age);
    }

    public IReadOnlyList<DashboardPointer> TakePointer()
    {
        if (_pointer.Count == 0)
            return [];

        var taken = _pointer.ToArray();
        _pointer.Clear();
        return taken;
    }

    public bool Submit(IOverlaySurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        if (_page == 0)
            return false;

        var error = OpenVrPicture.Send(_session, _page, surface, ref _rgba);
        if (!_pagePictureReported)
        {
            _pagePictureReported = true;
            _report.Add($"First page picture: {PictureAnswer(surface, error)}");
        }

        return error == 0;
    }

    public bool SubmitThumbnail(IOverlaySurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        if (_page == 0)
            return false;

        if (_thumbnail == 0)
        {
            ReportButtonPicture("not sent, SteamVR gave no overlay for the button");
            return false;
        }

        string? fileFailure = null;
        if (_pictureFile is { } file)
        {
            fileFailure = SendFile(_thumbnail, file, surface);
            if (fileFailure is null)
            {
                ReportButtonPicture($"from a file, SetOverlayFromFile answered {OpenVrInterop.OverlayAnswer(0)}");
                return true;
            }
        }

        var error = OpenVrPicture.Send(_session, _thumbnail, surface, ref _thumbnailRgba);
        ReportButtonPicture(fileFailure is null
            ? $"as bytes, {PictureAnswer(surface, error)}"
            : $"as bytes, {PictureAnswer(surface, error)}; the file was not used: {fileFailure}");
        return error == 0;
    }

    public IReadOnlyList<string> TakeReport()
    {
        if (_report.Count == 0)
            return [];

        var taken = _report.ToArray();
        _report.Clear();
        return taken;
    }

    private void WriteButtonPictureFirst()
    {
        if (_pictureFile is not { } file || ButtonPicture is not { } draw)
            return;

        try
        {
            using var surface = draw();
            WritePng(file, surface);
        }
        catch (Exception ex)
        {
            _report.Add($"SteamVR app list: the app's picture could not be written ({ex.GetType().Name}: {ex.Message})");
        }
    }

    private void ReportButtonPicture(string what)
    {
        if (_buttonPictureReported)
            return;

        _buttonPictureReported = true;
        _report.Add($"Button picture: {what}");
    }

    private static string PictureAnswer(IOverlaySurface surface, int? error)
    {
        var call = surface.TextureHandle != 0 ? "SetOverlayTexture" : "SetOverlayRaw";
        return error is { } answered
            ? $"{call} answered {OpenVrInterop.OverlayAnswer(answered)}"
            : $"{call} not called, there was no picture to send";
    }

    /// <summary>
    /// Writes the picture as a PNG and hands SteamVR its path. Null when SteamVR took it, else why
    /// not. The file stays, because SteamVR reads it in its own time.
    /// </summary>
    private unsafe string? SendFile(ulong handle, string file, IOverlaySurface surface)
    {
        try
        {
            WritePng(file, surface);
        }
        catch (Exception ex)
        {
            return $"it could not be written ({ex.GetType().Name}: {ex.Message})";
        }

        var path = System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(file) + "\0");
        fixed (byte* bytes = path)
        {
            var setFile = (delegate* unmanaged[Stdcall]<ulong, byte*, int>)_session.Slot(OverlaySlot.SetOverlayFromFile);
            var error = setFile(handle, bytes);
            return error == 0 ? null : $"SetOverlayFromFile answered {OpenVrInterop.OverlayAnswer(error)}";
        }
    }

    private static unsafe void WritePng(string file, IOverlaySurface surface)
    {
        if (Path.GetDirectoryName(file) is { Length: > 0 } folder)
            Directory.CreateDirectory(folder);

        var pixels = surface.Pixels.Span;
        var row = surface.Width * 4;

        using var bitmap = new WriteableBitmap(
            new PixelSize(surface.Width, surface.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var locked = bitmap.Lock())
        {
            for (var y = 0; y < surface.Height; y++)
                pixels.Slice(y * row, row).CopyTo(new Span<byte>((byte*)locked.Address + (y * locked.RowBytes), row));
        }

        bitmap.Save(file);
    }

    public void Dispose()
    {
        if (_generation == _session.Generation)
        {
            DestroyTab();
        }
        else
        {
            _page = 0;
            _thumbnail = 0;
        }

        if (_holdsSession)
        {
            _holdsSession = false;
            _session.Release();
        }

        Status = new(OverlayRuntimeState.NotStarted, Detail: "The dashboard tab has been let go.");
    }

    private void DestroyTab()
    {
        if (_page == 0)
            return;

        // The thumbnail goes with the page; SteamVR refuses to destroy it on its own.
        unsafe
        {
            ((delegate* unmanaged[Stdcall]<ulong, int>)_session.Slot(OverlaySlot.DestroyOverlay))(_page);
        }

        _page = 0;
        _thumbnail = 0;
    }

    private unsafe OverlayRuntimeStatus? CreateTab()
    {
        ulong page = 0;
        ulong thumbnail = 0;
        var keyBytes = System.Text.Encoding.UTF8.GetBytes(DashboardKey + "\0");
        var nameBytes = System.Text.Encoding.UTF8.GetBytes(DashboardName + "\0");

        int created;
        fixed (byte* key = keyBytes)
        fixed (byte* name = nameBytes)
        {
            var create = (delegate* unmanaged[Stdcall]<byte*, byte*, ulong*, ulong*, int>)_session.Slot(OverlaySlot.CreateDashboardOverlay);
            created = create(key, name, &page, &thumbnail);
        }

        _report.Add($"CreateDashboardOverlay answered {OpenVrInterop.OverlayAnswer(created)}");

        if (created != 0 || page == 0)
        {
            return new(
                OverlayRuntimeState.Refused,
                Detail: $"SteamVR refused to make the dashboard tab (error {created}, {OpenVrInterop.OverlayErrorName(created)}).");
        }

        _page = page;
        _thumbnail = thumbnail;
        _pagePictureReported = false;
        _buttonPictureReported = false;

        var widthError = ((delegate* unmanaged[Stdcall]<ulong, float, int>)_session.Slot(OverlaySlot.SetOverlayWidthInMeters))(page, WidthInMetres);
        _report.Add(FormattableString.Invariant(
            $"SetOverlayWidthInMeters {WidthInMetres} answered {OpenVrInterop.OverlayAnswer(widthError)}"));

        var inputError = ((delegate* unmanaged[Stdcall]<ulong, int, int>)_session.Slot(OverlaySlot.SetOverlayInputMethod))(page, OpenVrInterop.InputMethodMouse);
        _report.Add($"SetOverlayInputMethod Mouse answered {OpenVrInterop.OverlayAnswer(inputError)}");

        var scale = new HmdVector2 { X = _width, Y = _height };
        var scaleError = ((delegate* unmanaged[Stdcall]<ulong, HmdVector2*, int>)_session.Slot(OverlaySlot.SetOverlayMouseScale))(page, &scale);
        _report.Add($"SetOverlayMouseScale {_width}x{_height} answered {OpenVrInterop.OverlayAnswer(scaleError)}");

        return null;
    }
}
