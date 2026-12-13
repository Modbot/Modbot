namespace Modbot.Companion.Listening;

/// <summary>Whose voice a line of a listening session is.</summary>
public enum SessionSpeaker
{
    /// <summary>The moderator, heard by their microphone.</summary>
    You,

    /// <summary>Everybody else, heard in VRChat's own sound.</summary>
    Game,
}

/// <summary>
/// One side of a listening session: the microphone, or VRChat's own sound. A listening session has
/// one of each and asks them for sound only between <see cref="Start"/> and <see cref="Stop"/>.
/// </summary>
public interface ISessionSound
{
    /// <summary>
    /// Starts, and hands the sound over as it arrives: 16 kHz, one channel, from any thread.
    /// Silence is handed over as zeros rather than left out, because how much has arrived is how a
    /// line's moment is worked out, and the two sides are put in order by it.
    /// </summary>
    /// <returns>Null when it started, otherwise one sentence saying why not.</returns>
    string? Start(Action<float[]> heard);

    /// <summary>Stops. No sound is handed over once this has returned.</summary>
    void Stop();
}
