namespace Modbot.Companion.Sounds;

/// <summary>
/// What the moderator has chosen about being told things on this PC: whether the bleep sounds, how
/// loud it is, and how many times the tray notice has already been shown.
/// </summary>
/// <remarks>
/// <para>On by default, where the voice is off by default. A PC that starts talking is a surprise
/// nobody asked for; a fifth of a second of tone when somebody flagged walks in is the shortest
/// possible form of the thing the client exists to say, and one switch turns it off.</para>
/// <para>Which device it plays through is not here: it is the voice's chosen output device, read at
/// the moment of playing, so moving the voice to a headset moves the bleep with it.</para>
/// <para>Kept in the <c>notifications</c> object of <c>settings.json</c>
/// (<see cref="Presentation.CompanionSettings"/>) and nowhere else. No server is told any of it.</para>
/// </remarks>
/// <param name="Bleep">Whether the short sound is played at all.</param>
/// <param name="Volume">0 to 100, its own, not the voice's.</param>
/// <param name="TrayNoticesShown">
/// How many times the moderator has been told that closing the window leaves Modbot running in the
/// tray. Counted rather than switched off by hand, so nobody has to find a control for it.
/// </param>
/// <param name="Sound">
/// A <c>.wav</c> file on this PC to play instead of the one the client makes, or null for the one
/// the client makes. Nobody's taste in notification sounds is everybody's, and a sound somebody
/// cannot change is a sound they end up switching off; this is the way out (<see cref="SoundFile"/>).
/// A file that has gone missing or cannot be read plays the built-in sound and says so on the
/// Alerts page.
/// </param>
/// <param name="BuzzStrength">
/// 0 to 100, how hard the controller buzzes for the kinds ticked in the Buzz column. Medium by
/// default; one strength for all kinds.
/// </param>
public sealed record NotificationSettings(
    bool Bleep = true,
    int Volume = NotificationSettings.DefaultVolume,
    int TrayNoticesShown = 0,
    string? Sound = null,
    int BuzzStrength = NotificationSettings.DefaultBuzzStrength)
{
    public const int DefaultVolume = 70;

    public const int MaxVolume = 100;

    /// <summary>A medium buzz.</summary>
    public const int DefaultBuzzStrength = 50;

    public const int MaxBuzzStrength = 100;

    /// <summary>
    /// How many times the tray notice is shown before it stops for good.
    /// </summary>
    /// <remarks>
    /// Three: enough that somebody who closes the window on their first evening and comes back a
    /// week later is told again, few enough that it is never the thing they learn to dismiss.
    /// </remarks>
    public const int TrayNoticesToShow = 3;

    public static NotificationSettings Default { get; } = new();

    /// <summary>Keeps a volume from the file, or from a slider, inside 0 to 100.</summary>
    public static int ClampVolume(int volume) => Math.Clamp(volume, 0, MaxVolume);

    /// <summary>Keeps a buzz strength from the file, or from a slider, inside 0 to 100.</summary>
    public static int ClampBuzzStrength(int strength) => Math.Clamp(strength, 0, MaxBuzzStrength);

    /// <summary>The volume as the gain applied to the sound: 0.0 to 1.0.</summary>
    public float Gain => ClampVolume(Volume) / (float)MaxVolume;

    /// <summary>Whether closing the window to the tray should say so this time.</summary>
    public bool ShowTrayNotice => TrayNoticesShown < TrayNoticesToShow;

    /// <summary>The same settings with one more tray notice counted.</summary>
    public NotificationSettings WithTrayNoticeShown()
        => this with { TrayNoticesShown = Math.Min(TrayNoticesShown + 1, TrayNoticesToShow) };

    /// <summary>
    /// The moderator's own sound file with the spaces taken off, or null when there is none. Blank
    /// and "not set" are the same answer everywhere, so they are made the same answer here.
    /// </summary>
    public string? SoundOrNone => string.IsNullOrWhiteSpace(Sound) ? null : Sound.Trim();
}
