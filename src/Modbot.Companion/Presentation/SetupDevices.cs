using Modbot.Companion.Ingest;
using Modbot.Companion.Listening;

namespace Modbot.Companion.Presentation;

/// <summary>
/// The live things Check my setup tries: the microphone, the panel, a test clip and the site.
/// </summary>
/// <remarks>
/// The app answers for the real PC. Tests answer for it with whatever they want to have happened, so
/// the rules in <see cref="SetupCheck"/> are tested without a microphone, a headset or a network.
/// </remarks>
public interface ISetupDevices
{
    /// <summary>The microphones this PC has right now. Asked only while listening is switched on.</summary>
    IReadOnlyList<Microphone> Microphones();

    /// <summary>
    /// Opens a microphone for a moment and answers true when sound arrives from it. Null is the
    /// Windows default. Throws when it cannot be opened.
    /// </summary>
    Task<bool> MicrophoneHearsAsync(string? microphoneId, CancellationToken ct);

    /// <summary>The headset panel as it is at this moment.</summary>
    OverlayStatus Overlay();

    /// <summary>Whether enough has been recorded for a test clip to be cut from it.</summary>
    bool ClipRecorded { get; }

    /// <summary>Whether a real clip is being taken, which a test must not get in the way of.</summary>
    bool RealClipBusy { get; }

    /// <summary>Records, cuts and plays back a test clip.</summary>
    Task<SetupClipAnswer> TestClipAsync();

    /// <summary>The paired servers.</summary>
    IReadOnlyList<SetupServer> Servers();

    /// <summary>Calls one paired site now.</summary>
    Task<SetupSiteAnswer> AskSiteAsync(ServerPairing pairing, CancellationToken ct);
}

/// <summary>One paired server, as the check needs it.</summary>
/// <param name="Name">What the page calls it.</param>
/// <param name="Paused">Whether the moderator paused reporting to it.</param>
public sealed record SetupServer(ServerPairing Pairing, string Name, bool Paused);

/// <summary>How a test clip went.</summary>
/// <param name="Failure">Why it did not pass, in a few plain words. Null when it passed.</param>
public sealed record SetupClipAnswer(bool Passed, string? Failure);

/// <summary>How long each live check may take, so the page never hangs.</summary>
/// <param name="Quick">The microphone and the site.</param>
/// <param name="Clip">
/// The whole of the clips check: the wait for something recorded, then the test clip, which has to be
/// cut and played back.
/// </param>
public sealed record SetupTimeouts(TimeSpan Quick, TimeSpan Clip)
{
    public static SetupTimeouts Default { get; } = new(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15));
}

/// <summary>What one call to a paired site came back with.</summary>
public enum SetupSiteAnswer
{
    /// <summary>The site answered and took this device.</summary>
    Reached,

    /// <summary>Nothing answered.</summary>
    NoNetwork,

    /// <summary>The site rejected this device.</summary>
    SignedOut,

    /// <summary>The site has been upgraded past what this client speaks.</summary>
    TooOld,

    /// <summary>The site answered with an error.</summary>
    SiteError,
}
