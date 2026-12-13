using System.Runtime.InteropServices;
using Modbot.Overlay.OpenVr;

namespace Modbot.Overlay.Tests.OpenVr.StandIn;

/// <summary>SteamVR's app list, <c>IVRApplications</c>: the three functions Modbot calls.</summary>
internal sealed unsafe partial class StandInSteamVr
{
    /// <summary>How long the stand-in's app list table is.</summary>
    internal const int ApplicationSlots = 32;

    private readonly nint* _applicationTable;

    /// <summary>False for a SteamVR that has not got the app list version this build speaks.</summary>
    internal bool HasApplicationList { get; set; } = true;

    /// <summary>What <c>IsApplicationInstalled</c> answers. A taken app file turns it on.</summary>
    internal bool ApplicationInstalled { get; set; }

    /// <summary>What <c>AddApplicationManifest</c> answers; anything but zero adds nothing.</summary>
    internal int AddManifestError { get; set; }

    /// <summary>What <c>IdentifyApplication</c> answers.</summary>
    internal int IdentifyError { get; set; }

    /// <summary>Run as <c>AddApplicationManifest</c> is called, to see what is on disk by then.</summary>
    internal Action? AddingManifest { get; set; }

    private void FillApplicationTable()
    {
        var unexpected = (nint)(delegate* unmanaged<int>)&UnexpectedCall;
        for (var slot = 0; slot < ApplicationSlots; slot++)
            _applicationTable[slot] = unexpected;

        _applicationTable[ApplicationSlot.AddApplicationManifest] = (nint)(delegate* unmanaged<byte*, byte, int>)&AddManifestCall;
        _applicationTable[ApplicationSlot.IsApplicationInstalled] = (nint)(delegate* unmanaged<byte*, byte>)&IsInstalledCall;
        _applicationTable[ApplicationSlot.IdentifyApplication] = (nint)(delegate* unmanaged<uint, byte*, int>)&IdentifyCall;
    }

    [UnmanagedCallersOnly]
    private static int AddManifestCall(byte* path, byte temporary)
    {
        if (s_live is not { } stand)
            return 0;

        stand.Record($"AddApplicationManifest {Marshal.PtrToStringUTF8((nint)path)} temporary {temporary}");
        stand.AddingManifest?.Invoke();
        if (stand.AddManifestError == 0)
            stand.ApplicationInstalled = true;

        return stand.AddManifestError;
    }

    [UnmanagedCallersOnly]
    private static byte IsInstalledCall(byte* key)
    {
        if (s_live is not { } stand)
            return 0;

        stand.Record($"IsApplicationInstalled {Marshal.PtrToStringUTF8((nint)key)}");
        return stand.ApplicationInstalled ? (byte)1 : (byte)0;
    }

    [UnmanagedCallersOnly]
    private static int IdentifyCall(uint process, byte* key)
    {
        if (s_live is not { } stand)
            return 0;

        stand.Record($"IdentifyApplication {process} {Marshal.PtrToStringUTF8((nint)key)}");
        return stand.IdentifyError;
    }
}
