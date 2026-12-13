using System.Runtime.InteropServices;
using Modbot.Overlay.OpenVr;

namespace Modbot.Overlay.Tests.OpenVr.StandIn;

/// <summary>
/// The overlay side: <c>IVROverlay_028</c>, one function for each slot Modbot calls, filled in at
/// the slot's number from <see cref="OverlaySlot"/>.
/// </summary>
internal sealed unsafe partial class StandInSteamVr
{
    // SteamVR's own error numbers (EVROverlayError), as far as the stand-in uses them.
    private const int OverlayUnknown = 10;
    private const int OverlayKeyInUse = 17;
    private const int OverlayCreateRefused = 12;

    /// <summary>The key the stand-in gives a tab's button overlay: the page's, with this after it.</summary>
    internal const string ButtonKeySuffix = "#button";

    private void FillOverlayTable()
    {
        // Every slot answers "unexpected" until it is given a real function, so a call to a slot
        // the stand-in does not know is counted rather than a jump to address zero.
        var unexpected = (nint)(delegate* unmanaged<int>)&UnexpectedCall;
        for (var slot = 0; slot < OverlaySlots; slot++)
            _overlayTable[slot] = unexpected;

        _overlayTable[OverlaySlot.CreateOverlay] = (nint)(delegate* unmanaged<byte*, byte*, ulong*, int>)&CreateOverlayCall;
        _overlayTable[OverlaySlot.DestroyOverlay] = (nint)(delegate* unmanaged<ulong, int>)&DestroyOverlayCall;
        _overlayTable[OverlaySlot.SetOverlaySortOrder] = (nint)(delegate* unmanaged<ulong, uint, int>)&SetSortOrderCall;
        _overlayTable[OverlaySlot.SetOverlayWidthInMeters] = (nint)(delegate* unmanaged<ulong, float, int>)&SetWidthCall;
        _overlayTable[OverlaySlot.SetOverlayCurvature] = (nint)(delegate* unmanaged<ulong, float, int>)&SetCurveCall;
        _overlayTable[OverlaySlot.SetOverlayTransformAbsolute] =
            (nint)(delegate* unmanaged<ulong, int, HmdMatrix34*, int>)&SetTransformAbsoluteCall;
        _overlayTable[OverlaySlot.SetOverlayTransformTrackedDeviceRelative] =
            (nint)(delegate* unmanaged<ulong, uint, HmdMatrix34*, int>)&SetTransformOnDeviceCall;
        _overlayTable[OverlaySlot.ShowOverlay] = (nint)(delegate* unmanaged<ulong, int>)&ShowCall;
        _overlayTable[OverlaySlot.HideOverlay] = (nint)(delegate* unmanaged<ulong, int>)&HideCall;
        _overlayTable[OverlaySlot.IsOverlayVisible] = (nint)(delegate* unmanaged<ulong, byte>)&IsVisibleCall;
        _overlayTable[OverlaySlot.PollNextOverlayEvent] = (nint)(delegate* unmanaged<ulong, VrEvent*, uint, byte>)&PollEventCall;
        _overlayTable[OverlaySlot.SetOverlayRaw] = (nint)(delegate* unmanaged<ulong, void*, uint, uint, uint, int>)&SetRawCall;
        _overlayTable[OverlaySlot.CreateDashboardOverlay] =
            (nint)(delegate* unmanaged<byte*, byte*, ulong*, ulong*, int>)&CreateDashboardCall;
        _overlayTable[OverlaySlot.SetOverlayInputMethod] = (nint)(delegate* unmanaged<ulong, int, int>)&SetInputMethodCall;
        _overlayTable[OverlaySlot.SetOverlayMouseScale] = (nint)(delegate* unmanaged<ulong, HmdVector2*, int>)&SetMouseScaleCall;
        _overlayTable[OverlaySlot.SetOverlayTexture] = (nint)(delegate* unmanaged<ulong, VrTexture*, int>)&SetTextureCall;
        _overlayTable[OverlaySlot.SetOverlayFromFile] = (nint)(delegate* unmanaged<ulong, byte*, int>)&SetFromFileCall;
    }

    private int CreateOverlay(string key, string name, out ulong handle)
    {
        lock (_gate)
        {
            _calls.Add($"CreateOverlay {key}");
            handle = 0;

            if (RefuseToCreateOverlays)
                return OverlayCreateRefused;

            // SteamVR keeps one overlay to a key. The test panel's own key is how a test knows it
            // never touched a real panel's.
            if (_overlays.Any(overlay => overlay.Key == key && !overlay.Destroyed))
                return OverlayKeyInUse;

            handle = _nextHandle++;
            _overlays.Add(new StandInOverlay(handle, key, name));
            return 0;
        }
    }

    /// <summary>Runs <paramref name="change"/> on the live overlay with this handle, or answers "unknown overlay".</summary>
    private int With(ulong handle, string call, Action<StandInOverlay> change)
    {
        lock (_gate)
        {
            var overlay = _overlays.FirstOrDefault(found => found.Handle == handle && !found.Destroyed);
            _calls.Add(overlay is null ? $"{call} (unknown overlay {handle})" : $"{call} {overlay.Key}");
            if (overlay is null)
                return OverlayUnknown;

            change(overlay);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static int CreateOverlayCall(byte* key, byte* name, ulong* handle)
    {
        if (s_live is not { } stand)
            return OverlayUnknown;

        var error = stand.CreateOverlay(
            Marshal.PtrToStringUTF8((nint)key) ?? string.Empty,
            Marshal.PtrToStringUTF8((nint)name) ?? string.Empty,
            out var made);
        *handle = made;
        return error;
    }

    private int CreateDashboard(string key, string name, out ulong page, out ulong button)
    {
        lock (_gate)
        {
            _calls.Add($"CreateDashboardOverlay {key}");
            page = 0;
            button = 0;

            if (DashboardError != 0)
                return DashboardError;

            page = _nextHandle++;
            button = _nextHandle++;
            _overlays.Add(new StandInOverlay(page, key, name));
            _overlays.Add(new StandInOverlay(button, key + ButtonKeySuffix, name));
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static int CreateDashboardCall(byte* key, byte* name, ulong* page, ulong* button)
    {
        if (s_live is not { } stand)
            return OverlayUnknown;

        var error = stand.CreateDashboard(
            Marshal.PtrToStringUTF8((nint)key) ?? string.Empty,
            Marshal.PtrToStringUTF8((nint)name) ?? string.Empty,
            out var madePage,
            out var madeButton);
        *page = madePage;
        *button = madeButton;
        return error;
    }

    [UnmanagedCallersOnly]
    private static int SetInputMethodCall(ulong handle, int method)
        => s_live?.With(handle, $"SetOverlayInputMethod {method}", _ => { }) ?? OverlayUnknown;

    [UnmanagedCallersOnly]
    private static int SetMouseScaleCall(ulong handle, HmdVector2* scale)
    {
        var received = *scale;
        return s_live?.With(handle, $"SetOverlayMouseScale {received.X:0}x{received.Y:0}", _ => { }) ?? OverlayUnknown;
    }

    [UnmanagedCallersOnly]
    private static int SetTextureCall(ulong handle, VrTexture* texture)
        => s_live?.With(handle, "SetOverlayTexture", overlay => overlay.PictureCount++) ?? OverlayUnknown;

    [UnmanagedCallersOnly]
    private static int SetFromFileCall(ulong handle, byte* path)
    {
        if (s_live is not { } stand)
            return OverlayUnknown;

        var file = Marshal.PtrToStringUTF8((nint)path);
        var error = stand.With(handle, "SetOverlayFromFile", overlay =>
        {
            if (stand.FromFileError == 0)
                overlay.PictureFile = file;
        });
        return error != 0 ? error : stand.FromFileError;
    }

    [UnmanagedCallersOnly]
    private static int DestroyOverlayCall(ulong handle)
        => s_live?.With(handle, "DestroyOverlay", overlay => overlay.Destroyed = true) ?? OverlayUnknown;

    [UnmanagedCallersOnly]
    private static int SetSortOrderCall(ulong handle, uint order)
        => s_live?.With(handle, $"SetOverlaySortOrder {order}", overlay => overlay.SortOrder = order) ?? OverlayUnknown;

    [UnmanagedCallersOnly]
    private static int SetWidthCall(ulong handle, float width)
        => s_live?.With(handle, $"SetOverlayWidthInMeters {width:0.####}", overlay => overlay.Width = width) ?? OverlayUnknown;

    [UnmanagedCallersOnly]
    private static int SetCurveCall(ulong handle, float curve)
        => s_live?.With(handle, $"SetOverlayCurvature {curve:0.####}", overlay => overlay.Curve = curve) ?? OverlayUnknown;

    [UnmanagedCallersOnly]
    private static int SetTransformAbsoluteCall(ulong handle, int origin, HmdMatrix34* matrix)
    {
        var received = *matrix;
        return s_live?.With(handle, "SetOverlayTransformAbsolute", overlay =>
        {
            overlay.Transform = new StandInTransform(StandInAnchor.Room, 0, origin, received);
            overlay.TransformCount++;
        }) ?? OverlayUnknown;
    }

    [UnmanagedCallersOnly]
    private static int SetTransformOnDeviceCall(ulong handle, uint device, HmdMatrix34* matrix)
    {
        var received = *matrix;
        return s_live?.With(handle, $"SetOverlayTransformTrackedDeviceRelative {device}", overlay =>
        {
            overlay.Transform = new StandInTransform(StandInAnchor.Device, device, 0, received);
            overlay.TransformCount++;
        }) ?? OverlayUnknown;
    }

    [UnmanagedCallersOnly]
    private static int ShowCall(ulong handle)
        => s_live?.With(handle, "ShowOverlay", overlay => overlay.Visible = true) ?? OverlayUnknown;

    [UnmanagedCallersOnly]
    private static int HideCall(ulong handle)
        => s_live?.With(handle, "HideOverlay", overlay => overlay.Visible = false) ?? OverlayUnknown;

    [UnmanagedCallersOnly]
    private static byte IsVisibleCall(ulong handle)
    {
        var visible = false;
        s_live?.With(handle, "IsOverlayVisible", overlay => visible = overlay.Visible);
        return visible ? (byte)1 : (byte)0;
    }

    [UnmanagedCallersOnly]
    private static byte PollEventCall(ulong handle, VrEvent* vrEvent, uint size)
    {
        if (s_live is not { } stand)
            return 0;

        lock (stand._gate)
        {
            // SteamVR compares the size it is handed with its own and answers nothing when they
            // differ, which is how a wrong struct size shows up as a quit that is never heard.
            if (size != VrEvent.PlatformSize)
                return 0;

            var overlay = stand._overlays.FirstOrDefault(found => found.Handle == handle && !found.Destroyed);
            if (overlay is null || !overlay.Events.TryDequeue(out var next))
                return 0;

            *vrEvent = next;
            return 1;
        }
    }

    [UnmanagedCallersOnly]
    private static int SetRawCall(ulong handle, void* bytes, uint width, uint height, uint bytesPerPixel)
    {
        var received = new byte[checked((int)(width * height * bytesPerPixel))];
        new ReadOnlySpan<byte>(bytes, received.Length).CopyTo(received);

        return s_live?.With(handle, $"SetOverlayRaw {width}x{height}", overlay =>
        {
            overlay.Picture = received;
            overlay.PictureWidth = width;
            overlay.PictureHeight = height;
            overlay.PictureCount++;
        }) ?? OverlayUnknown;
    }
}
