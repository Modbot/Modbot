using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;

namespace Modbot.Overlay.Tests.OpenVr.StandIn;

/// <summary>
/// The tracking side: <c>IVRSystem_026</c>, answering from a script the test sets. The head, the
/// left controller and the right one are devices 0, 1 and 2, as they usually are.
/// </summary>
/// <remarks>
/// The numbers go out through the same byte layouts the real code reads (<see cref="OpenVrLayouts"/>),
/// so a wrong offset in either direction shows up as a wrong reading. <c>IVRInput</c> is not
/// answered, so the legacy controller read is the one that runs; SteamVR Input stays a check on a
/// headset PC.
/// </remarks>
internal sealed unsafe partial class StandInSteamVr
{
    internal const int GetOutputDeviceSlot = 9;
    internal const int GetDeviceToAbsoluteTrackingPoseSlot = 12;
    internal const int GetTrackedDeviceIndexForControllerRoleSlot = 18;
    internal const int GetControllerStateSlot = 37;

    private const uint HeadDevice = 0;
    private const uint NoDevice = 0xFFFFFFFF;

    private Pose? _head;
    private readonly StandInController _left = new();
    private readonly StandInController _right = new();

    /// <summary>The device index SteamVR gives a hand's controller.</summary>
    internal static uint DeviceOf(Hand hand) => hand == Hand.Left ? 1u : 2u;

    /// <summary>
    /// When true, <c>GetControllerState</c> answers "could not read", as it does for a controller
    /// that has just gone.
    /// </summary>
    internal bool ControllerStateUnreadable { get; set; }

    /// <summary>Where the headset is, or null for a headset SteamVR cannot see.</summary>
    internal void Head(Pose? pose)
    {
        lock (_gate)
            _head = pose;
    }

    /// <summary>
    /// A tracked controller in a hand.
    /// </summary>
    /// <param name="side">Which hand.</param>
    /// <param name="pose">Where the controller is, along its own body (the device pose).</param>
    /// <param name="squeeze">How hard the grip is squeezed, 0 to 1. Zero on a controller with no analogue grip.</param>
    /// <param name="trigger">How far the trigger is pulled, 0 to 1; over a half is the trigger button.</param>
    /// <param name="stick">The thumbstick or touchpad.</param>
    /// <param name="gripButton">SteamVR's own grip button, which a Vive wand sets and an Index sets only on a hard squeeze.</param>
    internal void HandAt(Hand side, Pose pose, float squeeze = 0f, float trigger = 0f, Vector2 stick = default, bool gripButton = false)
    {
        lock (_gate)
            Controller(side).Set(true, pose, squeeze, trigger, stick, gripButton);
    }

    /// <summary>A controller that has the role but no position, like a Quest controller put down.</summary>
    internal void HandUntracked(Hand side)
    {
        lock (_gate)
            Controller(side).Set(true, null, 0f, 0f, default, false);
    }

    /// <summary>No controller has this hand's role at all.</summary>
    internal void HandGone(Hand side)
    {
        lock (_gate)
            Controller(side).Set(false, null, 0f, 0f, default, false);
    }

    private StandInController Controller(Hand side) => side == Hand.Left ? _left : _right;

    private void FillSystemTable()
    {
        var unexpected = (nint)(delegate* unmanaged<int>)&UnexpectedCall;
        for (var slot = 0; slot < SystemSlots; slot++)
            _systemTable[slot] = unexpected;

        _systemTable[GetOutputDeviceSlot] = (nint)(delegate* unmanaged<ulong*, int, void*, void>)&GetOutputDeviceCall;
        _systemTable[GetDeviceToAbsoluteTrackingPoseSlot] =
            (nint)(delegate* unmanaged<int, float, void*, uint, void>)&GetPosesCall;
        _systemTable[GetTrackedDeviceIndexForControllerRoleSlot] =
            (nint)(delegate* unmanaged<int, uint>)&GetDeviceForRoleCall;
        _systemTable[GetControllerStateSlot] = (nint)(delegate* unmanaged<uint, void*, uint, byte>)&GetControllerStateCall;
    }

    [UnmanagedCallersOnly]
    private static void GetOutputDeviceCall(ulong* card, int textureType, void* instance)
    {
        // No card to name: the panel's texture is made on the default one.
        *card = 0;
    }

    [UnmanagedCallersOnly]
    private static void GetPosesCall(int origin, float secondsToPhotons, void* poses, uint count)
    {
        if (s_live is not { } stand)
            return;

        lock (stand._gate)
        {
            stand._calls.Add($"GetDeviceToAbsoluteTrackingPose {origin}");

            var bytes = new Span<byte>(poses, checked((int)count * OpenVrLayouts.PoseSize));
            bytes.Clear();

            WritePose(bytes, HeadDevice, stand._head);
            WritePose(bytes, DeviceOf(Hand.Left), stand._left.Pose);
            WritePose(bytes, DeviceOf(Hand.Right), stand._right.Pose);
        }
    }

    /// <summary>One device's <c>TrackedDevicePose_t</c>: the matrix first, then the valid flag at 76; none at all when the pose is null.</summary>
    private static void WritePose(Span<byte> poses, uint device, Pose? pose)
    {
        var start = (int)device * OpenVrLayouts.PoseSize;
        if (pose is not { } at || start + OpenVrLayouts.PoseSize > poses.Length)
            return;

        var m = HmdPoses.ToMatrix(at);
        float[] values = [m.M00, m.M01, m.M02, m.M03, m.M10, m.M11, m.M12, m.M13, m.M20, m.M21, m.M22, m.M23];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(poses[(start + (i * 4))..], values[i]);

        poses[start + 76] = 1;
        poses[start + 77] = 1;
    }

    [UnmanagedCallersOnly]
    private static uint GetDeviceForRoleCall(int role)
    {
        if (s_live is not { } stand)
            return NoDevice;

        lock (stand._gate)
        {
            stand._calls.Add($"GetTrackedDeviceIndexForControllerRole {role}");

            // Roles: 1 is the left hand, 2 is the right.
            var controller = role switch
            {
                1 => stand._left,
                2 => stand._right,
                _ => null,
            };

            return controller is { HasRole: true } ? DeviceOf(role == 1 ? Hand.Left : Hand.Right) : NoDevice;
        }
    }

    [UnmanagedCallersOnly]
    private static byte GetControllerStateCall(uint device, void* state, uint size)
    {
        if (s_live is not { } stand)
            return 0;

        lock (stand._gate)
        {
            stand._calls.Add($"GetControllerState {device}");

            // As SteamVR does: a state of the wrong size is not filled in.
            if (stand.ControllerStateUnreadable || size != (uint)OpenVrLayouts.ControllerStateSize)
                return 0;

            var controller = device == DeviceOf(Hand.Left) ? stand._left
                : device == DeviceOf(Hand.Right) ? stand._right
                : null;
            if (controller is not { HasRole: true })
                return 0;

            var bytes = new Span<byte>(state, (int)size);
            bytes.Clear();

            // The layout the real code reads: the button words, then five axes of two floats.
            var buttons = OperatingSystem.IsWindows() ? 8 : 4;
            var axes = buttons + 16;

            var pressed = 0UL;
            if (controller.GripButton)
                pressed |= 1UL << OpenVrLayouts.GripButton;

            if (controller.Trigger > 0.5f)
                pressed |= 1UL << OpenVrLayouts.TriggerButton;

            BinaryPrimitives.WriteUInt64LittleEndian(bytes[buttons..], pressed);
            BinaryPrimitives.WriteSingleLittleEndian(bytes[axes..], controller.Stick.X);
            BinaryPrimitives.WriteSingleLittleEndian(bytes[(axes + 4)..], controller.Stick.Y);
            BinaryPrimitives.WriteSingleLittleEndian(bytes[(axes + 8)..], controller.Trigger);
            BinaryPrimitives.WriteSingleLittleEndian(bytes[(axes + (OpenVrLayouts.GripAxis * 8))..], controller.Squeeze);
            return 1;
        }
    }
}

/// <summary>What a test scripted one controller to be doing.</summary>
internal sealed class StandInController
{
    internal bool HasRole { get; private set; }

    /// <summary>Where it is, or null when SteamVR has the role but cannot see the controller.</summary>
    internal Pose? Pose { get; private set; }

    internal float Squeeze { get; private set; }

    internal float Trigger { get; private set; }

    internal Vector2 Stick { get; private set; }

    internal bool GripButton { get; private set; }

    internal void Set(bool hasRole, Pose? pose, float squeeze, float trigger, Vector2 stick, bool gripButton)
    {
        HasRole = hasRole;
        Pose = pose;
        Squeeze = squeeze;
        Trigger = trigger;
        Stick = stick;
        GripButton = gripButton;
    }
}
