namespace Modbot.Overlay.OpenVr;

/// <summary>
/// The four entry points of <c>openvr_api</c> that Modbot calls directly: everything below them
/// is a function table the library hands back.
/// </summary>
/// <remarks>
/// This is the seam under <see cref="OpenVrSession"/>. The real one forwards to
/// <see cref="OpenVrInterop"/>; a test hands in a stand-in for SteamVR that answers with function
/// tables of its own, so the real overlay code runs against it with no headset.
/// </remarks>
internal interface IOpenVrApi
{
    bool IsRuntimeInstalled();

    nint Init(out VrInitError error, int applicationType);

    void Shutdown();

    nint GetGenericInterface(string interfaceVersion, out VrInitError error);
}

/// <summary>The real <c>openvr_api</c>.</summary>
internal sealed class NativeOpenVrApi : IOpenVrApi
{
    internal static NativeOpenVrApi Instance { get; } = new();

    public bool IsRuntimeInstalled() => OpenVrInterop.IsRuntimeInstalled();

    public nint Init(out VrInitError error, int applicationType) => OpenVrInterop.InitInternal(out error, applicationType);

    public void Shutdown() => OpenVrInterop.ShutdownInternal();

    public nint GetGenericInterface(string interfaceVersion, out VrInitError error) =>
        OpenVrInterop.GetGenericInterface(interfaceVersion, out error);
}
