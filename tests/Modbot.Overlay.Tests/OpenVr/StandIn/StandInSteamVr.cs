using System.Runtime.InteropServices;
using Modbot.Overlay.OpenVr;

namespace Modbot.Overlay.Tests.OpenVr.StandIn;

/// <summary>
/// A stand-in for SteamVR: answers the four <c>openvr_api</c> calls and hands back function
/// tables of its own, so the real <see cref="OpenVrSession"/>, <see cref="OpenVrOverlayRuntime"/>
/// and <see cref="OpenVrSystem"/> run against it with no headset.
/// </summary>
/// <remarks>
/// <para><strong>Why native tables.</strong> The code under test calls
/// <c>delegate* unmanaged[Stdcall]</c> through slot numbers copied by hand from Valve's header. A
/// hand-written <c>IOverlayRuntime</c> would skip all of that, so a wrong slot, a wrong argument
/// order or a wrong matrix would pass. These tables are filled by slot number, so the numbers
/// <see cref="OverlaySlot"/> and the system slots hold are the ones that are exercised.</para>
/// <para><strong>One at a time.</strong> The table's functions cannot capture, so they find the
/// stand-in through <see cref="s_live"/>. The constructor refuses a second one, and every test class
/// that makes one is in <see cref="OpenVrCollection"/>, which already keeps tests off each other
/// because OpenVR's init is process-wide.</para>
/// <para><strong>The calling convention.</strong> The real code calls through
/// <c>[Stdcall]</c>; on x64, Windows and Linux alike, that is the one convention there is, so the
/// functions here use the platform default and are called the same way. The stand-in is not run on
/// ARM or 32-bit.</para>
/// <para><strong>Plain values only.</strong> It records what it was given and answers what a test
/// told it to. It does not work out where a panel should be, which would be a second copy of the
/// code under test.</para>
/// </remarks>
internal sealed unsafe partial class StandInSteamVr : IOpenVrApi, IDisposable
{
    /// <summary>
    /// Slots in the overlay table, above the highest <see cref="OverlaySlot"/> the runtime uses.
    /// A test checks that, so adding a slot to <see cref="OverlaySlot"/> past the end fails there
    /// and not as a read off the end of the table.
    /// </summary>
    internal const int OverlaySlots = 100;

    /// <summary>Slots in the system table, above the highest slot <c>OpenVrSystem</c> uses (37).</summary>
    internal const int SystemSlots = 64;

    private static StandInSteamVr? s_live;
    private static int s_unexpected;

    private readonly Lock _gate = new();
    private readonly List<string> _calls = [];
    private readonly List<string> _problems = [];
    private readonly List<StandInOverlay> _overlays = [];
    private readonly nint* _overlayTable;
    private readonly nint* _systemTable;
    private ulong _nextHandle = 1000;
    private bool _initialised;

    internal StandInSteamVr()
    {
        if (Interlocked.CompareExchange(ref s_live, this, null) is not null)
            throw new InvalidOperationException(
                "Another stand-in for SteamVR is live. Its tests must share OpenVrCollection and dispose it.");

        s_unexpected = 0;
        _overlayTable = (nint*)NativeMemory.AllocZeroed((nuint)(OverlaySlots * sizeof(nint)));
        FillOverlayTable();
        _systemTable = (nint*)NativeMemory.AllocZeroed((nuint)(SystemSlots * sizeof(nint)));
        FillSystemTable();
        _applicationTable = (nint*)NativeMemory.AllocZeroed((nuint)(ApplicationSlots * sizeof(nint)));
        FillApplicationTable();
    }

    /// <summary>Whether <c>VR_IsRuntimeInstalled</c> says yes.</summary>
    internal bool IsInstalled { get; set; } = true;

    /// <summary>Whether SteamVR is running. A background knock is refused while it is not.</summary>
    internal bool IsRunning { get; private set; }

    /// <summary>When set, an overlay application's init is refused with this, as xrizer does.</summary>
    internal VrInitError? RefuseOverlayInit { get; set; }

    /// <summary>When set, <c>CreateOverlay</c> fails.</summary>
    internal bool RefuseToCreateOverlays { get; set; }

    /// <summary>What <c>CreateDashboardOverlay</c> answers; anything but zero makes no tab.</summary>
    internal int DashboardError { get; set; }

    /// <summary>What <c>SetOverlayFromFile</c> answers; anything but zero takes no picture.</summary>
    internal int FromFileError { get; set; }

    /// <summary>Every call the code under test made, in order, one short line each.</summary>
    internal IReadOnlyList<string> Calls
    {
        get
        {
            lock (_gate)
                return [.. _calls];
        }
    }

    /// <summary>Things the code under test did that SteamVR would not allow: init twice, shut down twice.</summary>
    internal IReadOnlyList<string> Problems
    {
        get
        {
            lock (_gate)
                return [.. _problems];
        }
    }

    /// <summary>How many functions in a table were called that the stand-in has no answer for.</summary>
    internal int UnexpectedCalls => Volatile.Read(ref s_unexpected);

    /// <summary>Every overlay made, destroyed ones too, in the order they were made.</summary>
    internal IReadOnlyList<StandInOverlay> Overlays
    {
        get
        {
            lock (_gate)
                return [.. _overlays];
        }
    }

    /// <summary>Whether the library is initialised right now.</summary>
    internal bool IsInitialised
    {
        get
        {
            lock (_gate)
                return _initialised;
        }
    }

    /// <summary>SteamVR is running. The next attach is answered.</summary>
    internal void Attach()
    {
        lock (_gate)
            IsRunning = true;
    }

    /// <summary>
    /// SteamVR is closing: it is not running any more, and every live overlay is told to let go,
    /// as SteamVR does with a quit event.
    /// </summary>
    internal void SteamVrCloses()
    {
        lock (_gate)
        {
            IsRunning = false;
            foreach (var overlay in _overlays.Where(overlay => !overlay.Destroyed))
                overlay.Events.Enqueue(new VrEvent { EventType = OpenVrInterop.EventQuit });
        }
    }

    /// <summary>The newest overlay made under <paramref name="key"/>, or null.</summary>
    internal StandInOverlay? OverlayOf(string key)
    {
        lock (_gate)
            return _overlays.LastOrDefault(overlay => overlay.Key == key);
    }

    /// <summary>The newest overlay under <paramref name="key"/> that has not been destroyed, or null.</summary>
    internal StandInOverlay? LiveOverlayOf(string key)
    {
        lock (_gate)
            return _overlays.LastOrDefault(overlay => overlay.Key == key && !overlay.Destroyed);
    }

    /// <summary>The last transform the overlay under <paramref name="key"/> was given, or null.</summary>
    internal StandInTransform? LastTransformOf(string key) => OverlayOf(key)?.Transform;

    /// <summary>The last picture the overlay under <paramref name="key"/> was given, or null.</summary>
    internal byte[]? LastPictureOf(string key) => OverlayOf(key)?.Picture;

    /// <summary>Puts an event in the queue of the overlay under <paramref name="key"/>.</summary>
    internal void Raise(string key, VrEvent vrEvent)
    {
        lock (_gate)
            (_overlays.LastOrDefault(overlay => overlay.Key == key && !overlay.Destroyed)
                ?? throw new InvalidOperationException($"No live overlay under {key}.")).Events.Enqueue(vrEvent);
    }

    /// <summary>A matrix as twelve numbers rounded to four places, so tests compare it and read a failure.</summary>
    internal static float[] Flat(HmdMatrix34 m) =>
        [.. new[] { m.M00, m.M01, m.M02, m.M03, m.M10, m.M11, m.M12, m.M13, m.M20, m.M21, m.M22, m.M23 }
            .Select(value => MathF.Round(value, 4) + 0f)];

    public bool IsRuntimeInstalled()
    {
        Record("IsRuntimeInstalled");
        return IsInstalled;
    }

    public nint Init(out VrInitError error, int applicationType)
    {
        lock (_gate)
        {
            _calls.Add($"Init {applicationType}");
            error = VrInitError.None;

            if (!IsRunning)
            {
                error = applicationType == OpenVrInterop.ApplicationTypeBackground
                    ? VrInitError.Init_NoServerForBackgroundApp
                    : VrInitError.Init_HmdNotFound;
                return 0;
            }

            if (applicationType == OpenVrInterop.ApplicationTypeOverlay && RefuseOverlayInit is { } refusal)
            {
                error = refusal;
                return 0;
            }

            if (_initialised)
                _problems.Add($"Init {applicationType} while already initialised");

            _initialised = true;
            return 1;
        }
    }

    public void Shutdown()
    {
        lock (_gate)
        {
            _calls.Add("Shutdown");
            if (!_initialised)
                _problems.Add("Shutdown while not initialised");

            _initialised = false;
        }
    }

    public nint GetGenericInterface(string interfaceVersion, out VrInitError error)
    {
        lock (_gate)
        {
            _calls.Add($"GetGenericInterface {interfaceVersion}");

            if (!_initialised)
            {
                error = VrInitError.Init_NotInitialized;
                return 0;
            }

            error = VrInitError.None;
            if (interfaceVersion == OpenVrInterop.OverlayInterfaceVersion)
                return (nint)_overlayTable;

            if (interfaceVersion == OpenVrSystem.InterfaceVersion)
                return (nint)_systemTable;

            if (interfaceVersion == OpenVrInterop.ApplicationsInterfaceVersion && HasApplicationList)
                return (nint)_applicationTable;

            // Init_InterfaceNotFound: SteamVR knows no such version. IVRInput lands here too, so
            // the legacy controller read is the one that runs.
            error = (VrInitError)105;
            return 0;
        }
    }

    public void Dispose()
    {
        Interlocked.CompareExchange(ref s_live, null, this);
        NativeMemory.Free(_overlayTable);
        NativeMemory.Free(_systemTable);
        NativeMemory.Free(_applicationTable);
    }

    private void Record(string call)
    {
        lock (_gate)
            _calls.Add(call);
    }

    /// <summary>The functions have no way to say they cannot be answered, so an unknown slot is counted.</summary>
    [UnmanagedCallersOnly]
    private static int UnexpectedCall()
    {
        Interlocked.Increment(ref s_unexpected);
        return 0;
    }
}

/// <summary>What kind of place a transform put an overlay in.</summary>
internal enum StandInAnchor
{
    /// <summary>Fixed in the room (<c>SetOverlayTransformAbsolute</c>).</summary>
    Room,

    /// <summary>On a tracked device, the headset or a controller (<c>SetOverlayTransformTrackedDeviceRelative</c>).</summary>
    Device,
}

/// <summary>A transform as SteamVR was handed it.</summary>
/// <param name="Anchor">Room or a device.</param>
/// <param name="Device">The device index for <see cref="StandInAnchor.Device"/>; zero is the headset.</param>
/// <param name="Origin">The tracking universe for <see cref="StandInAnchor.Room"/>.</param>
/// <param name="Matrix">The 3 by 4 matrix, exactly as received.</param>
internal sealed record StandInTransform(StandInAnchor Anchor, uint Device, int Origin, HmdMatrix34 Matrix);

/// <summary>One overlay the stand-in made, and everything the code under test did to it.</summary>
internal sealed class StandInOverlay
{
    internal StandInOverlay(ulong handle, string key, string name)
    {
        Handle = handle;
        Key = key;
        Name = name;
    }

    internal ulong Handle { get; }

    internal string Key { get; }

    internal string Name { get; }

    internal float Width { get; set; }

    internal float Curve { get; set; }

    internal uint SortOrder { get; set; }

    internal bool Visible { get; set; }

    internal bool Destroyed { get; set; }

    /// <summary>The last transform, or null if none was set.</summary>
    internal StandInTransform? Transform { get; set; }

    /// <summary>How many transforms were set, so a test can say "nothing moved".</summary>
    internal int TransformCount { get; set; }

    /// <summary>The last picture's bytes, as given (RGBA), or null.</summary>
    internal byte[]? Picture { get; set; }

    internal uint PictureWidth { get; set; }

    internal uint PictureHeight { get; set; }

    internal int PictureCount { get; set; }

    /// <summary>The path <c>SetOverlayFromFile</c> was given, or null.</summary>
    internal string? PictureFile { get; set; }

    /// <summary>What <c>PollNextOverlayEvent</c> hands out next.</summary>
    internal Queue<VrEvent> Events { get; } = new();
}
