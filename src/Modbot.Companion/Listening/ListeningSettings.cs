namespace Modbot.Companion.Listening;

/// <summary>
/// Whether the client listens for its own name, so a moderator wearing a headset can save a clip
/// or move the panel in front of them without reaching a keyboard.
/// </summary>
/// <remarks>
/// <para><strong>Off is the default and stays the default.</strong> A microphone that opened
/// itself the first time somebody installed an update would be the single worst surprise this
/// client could spring, and it is the one the whole "bounded and checkable" argument exists to
/// prevent. Nothing is opened, and no listener is built at all, until somebody turns this on
/// themselves.</para>
/// <para><strong>Listening for the name records, keeps and sends nothing.</strong> When it is on,
/// sound from the microphone is examined for the client's own name and thrown away as it goes; what
/// it can be asked to do is only listened for in the few seconds after that name was heard
/// (<see cref="NameHeard"/>). Nothing is written to disk,
/// nothing is held for longer than the fraction of a second it takes to look at it, and no server
/// is told that this exists or that it fired.</para>
/// <para>One thing it can be asked to do hears more: "start listening" begins a
/// <see cref="ListeningSession"/>, which writes both sides out as words and sends the words, never
/// the sound, to the paired server.</para>
/// <para>Kept in the <c>listenForPhrase</c> object of <c>settings.json</c>
/// (<see cref="Presentation.CompanionSettings"/>) and nowhere else. No server is told any of it,
/// and no server can change it.</para>
/// </remarks>
/// <param name="On">
/// Whether the microphone is opened at all while VRChat is running. False unless a person turned
/// it on.
/// </param>
/// <param name="MicrophoneId">
/// Which microphone is opened, by the id the operating system gives it, or null for whichever
/// Windows calls the default — which is then followed wherever Windows moves it. A moderator with
/// a headset microphone and a desk microphone picks whichever matches how they are playing; one
/// that is not plugged in falls back to the default rather than to silence
/// (<see cref="MicrophoneChoice"/>).
/// </param>
public sealed record ListeningSettings(bool On = false, string? MicrophoneId = null)
{
    /// <summary>Off.</summary>
    public static ListeningSettings Default { get; } = new();
}
