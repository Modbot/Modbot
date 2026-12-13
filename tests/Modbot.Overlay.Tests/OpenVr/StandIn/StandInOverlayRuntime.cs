using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.OpenXr;
using Modbot.Overlay.Rendering;

namespace Modbot.Overlay.Tests.OpenVr.StandIn;

/// <summary>
/// A stand-in for the headset runtime, for the tests of the panels' hosts: attached once started,
/// with whatever tracking and controller a test sets, and a record of what it was asked to do.
/// </summary>
/// <remarks>
/// <para><strong>One for every host test.</strong> Each host test class used to carry its own
/// near-copy of this; they differed only in which calls they counted. This one counts them all and
/// answers what a test told it to. It draws nothing and works nothing out.</para>
/// <para><strong>No keyboard.</strong> It does not implement <see cref="IOverlayKeyboard"/>: a host
/// offers typing only on a runtime that does, so a test that wants a keyboard adds one in a small
/// subclass of its own.</para>
/// <para><strong>The controller.</strong> It implements <see cref="IControllerKind"/>, and
/// <see cref="Controller"/> starts null. The hosts ask through <c>as IControllerKind</c> and take
/// null as "not known", the same answer they get from a runtime without it.</para>
/// </remarks>
internal class StandInOverlayRuntime : IOverlayRuntime, IControllerKind
{
    /// <summary>What <see cref="Start"/> answers: attached, unless a test says otherwise.</summary>
    public OverlayRuntimeStatus Answer { get; set; } = new(OverlayRuntimeState.Running, Detail: "Attached to a test.");

    public OverlayRuntimeStatus Status { get; private set; } = new(OverlayRuntimeState.NotStarted);

    public OverlayTracking Tracking { get; set; } = OverlayTracking.None;

    /// <summary>The controller in either hand, or null when it is not known.</summary>
    public ControllerProfile? Controller { get; set; }

    /// <summary>Every placement the runtime was told, oldest first.</summary>
    public List<OverlayPlacement> Placed { get; } = [];

    /// <summary>The last placement the runtime was told, or null before the first.</summary>
    public OverlayPlacement? LastPlaced => Placed.Count > 0 ? Placed[^1] : null;

    public int Shows { get; private set; }

    public int Hides { get; private set; }

    /// <summary>Whether the overlay is up. Starting shows it, as creating an overlay does in SteamVR.</summary>
    public bool IsShowing { get; private set; }

    public int Submissions { get; private set; }

    public int ReadsOfTracking { get; private set; }

    /// <summary>When set, the next poll closes the runtime, as a headset going away does.</summary>
    public bool CloseOnPoll { get; set; }

    public OverlayRuntimeStatus Start()
    {
        IsShowing = true;
        return Status = Answer;
    }

    /// <summary>The VR runtime going away: the next Start creates the overlay afresh.</summary>
    public void Detach() => Status = new(OverlayRuntimeState.NotStarted);

    public void Poll()
    {
        if (CloseOnPoll)
            Status = Answer = new(OverlayRuntimeState.NotStarted, Detail: "Closed.");
    }

    public bool Submit(IOverlaySurface surface)
    {
        Submissions++;
        return true;
    }

    public void Show()
    {
        Shows++;
        IsShowing = true;
    }

    public void Hide()
    {
        Hides++;
        IsShowing = false;
    }

    public OverlayTracking ReadTracking()
    {
        ReadsOfTracking++;
        return Tracking;
    }

    public ControllerProfile? ControllerOf(Hand hand) => Controller;

    public void Place(OverlayPlacement placement) => Placed.Add(placement);

    public void Dispose()
    {
    }
}
