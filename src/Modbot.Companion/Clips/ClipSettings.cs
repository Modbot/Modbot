namespace Modbot.Companion.Clips;

/// <summary>
/// Whether the client keeps the last few minutes of VRChat's window and its sound, how many
/// minutes, whether Discord's sound goes in too, where saved clips go, and how much room they may
/// take.
/// </summary>
/// <remarks>
/// <para><strong>Off is the default and stays the default.</strong> A client that started recording
/// on first run would be exactly the surprise the old "it never captures the screen" promise existed
/// to prevent (see the clips design spec, §2). Nothing is captured, and no recorder is built at all,
/// until somebody turns this on themselves.</para>
/// <para><strong>VRChat's sound has no switch, and Discord's is off.</strong> A clip has carried
/// VRChat's own sound since 2026-09-19 — what people said in the instance is most of what a clip is
/// for, and a silent picture of somebody talking shows nothing. That is why there is one switch
/// rather than two: turning Clips on is turning VRChat's sound on, and the settings screen says so
/// on the switch itself.</para>
/// <para>Discord is a second program and a second set of people, some of whom are not in the
/// instance at all, so it is its own switch and it is off. Nothing else on the PC is ever recorded:
/// there is no setting for the machine's own sound, for music or for any other program, and the
/// recorder has no way to ask for one (clips design spec §14).</para>
/// <para>Nothing here leaves the machine. These six values decide what the client does on this PC;
/// no server is told any of them, and no server can change them.</para>
/// <para><strong>Telling the server a clip was saved is its own box, and it is off.</strong> Ticked,
/// saving a clip in a group's instance tells that group's paired server when and where, with the
/// file's fingerprint, so the clip can be attached to a case later and recognised as this PC's
/// (clips design spec §16). This box never sends the clip itself. Since 2026-10-24 the clip can
/// leave the PC only through <see cref="SendForActions"/>, as the answer to a clip request.</para>
/// </remarks>
/// <param name="On">
/// Whether to keep the last few minutes while VRChat is running. False unless a person turned it on.
/// </param>
/// <param name="Minutes">
/// How many minutes to keep, between <see cref="MinMinutes"/> and <see cref="MaxMinutes"/>. Always
/// read through <see cref="ClampMinutes"/>: a hand-edited file saying 90 must not become an hour and
/// a half of video on somebody's disk.
/// </param>
/// <param name="Folder">
/// Where saved clips are written, or null for the usual place — the machine's own Videos folder plus
/// <c>Modbot Clips</c> (<see cref="ClipsFolder"/>).
/// </param>
/// <param name="KeepGigabytes">
/// How much room saved clips may take before the oldest are deleted to make space. No control on the
/// settings screen; it is in <c>settings.json</c> for somebody with a small disk.
/// </param>
/// <param name="DiscordSound">
/// Whether Discord's own sound goes into a clip beside VRChat's. False unless a person turned it on.
/// </param>
/// <param name="VRChatVolume">
/// How loud VRChat's sound is in a clip, as a percent of the volume it was playing at, between
/// <see cref="MinVolume"/> and <see cref="MaxVolume"/>. Always read through <see cref="ClampVolume"/>.
/// </param>
/// <param name="DiscordVolume">The same for Discord's sound.</param>
/// <param name="TellServer">
/// Whether saving a clip in a group's instance tells that group's paired server, with the file's
/// fingerprint and never the file. False unless a person turned it on.
/// </param>
/// <param name="SendForActions">
/// Whether this PC answers the server's request for a clip of a ban, kick or warning this moderator
/// made (2026-10-24; this narrows the old promise that a clip never leaves the PC). False unless a
/// person turned it on; without it every request is answered "Clips was off".
/// </param>
/// <param name="SaveOnCrash">
/// Whether a possible-crash card saves the last few minutes without a press (2026-12-05). False
/// unless a person turned it on, and it does nothing while <paramref name="On"/> is false. The clip
/// stays on this PC, as one saved by a press does.
/// </param>
/// <param name="SaveOnHelp">
/// Whether the moderator's own Ask for help saves the last few minutes without a press
/// (2026-12-05). A teammate's does not count. False unless a person turned it on, and it does
/// nothing while <paramref name="On"/> is false.
/// </param>
public sealed record ClipSettings(
    bool On = false,
    int Minutes = ClipSettings.DefaultMinutes,
    string? Folder = null,
    int KeepGigabytes = ClipSettings.DefaultKeepGigabytes,
    bool DiscordSound = false,
    bool TellServer = false,
    bool SendForActions = false,
    bool SaveOnCrash = false,
    bool SaveOnHelp = false,
    int VRChatVolume = ClipSettings.DefaultVolume,
    int DiscordVolume = ClipSettings.DefaultVolume)
{
    /// <summary>The quietest a program can be turned down to in a clip: silent.</summary>
    public const int MinVolume = 0;

    /// <summary>
    /// The loudest, and the usual: a program goes into the clip at the volume it was playing at.
    /// A slider can only turn a program down, never up.
    /// </summary>
    public const int MaxVolume = 100;

    public const int DefaultVolume = 100;

    /// <summary>The shortest length on offer. Below this a clip rarely holds what happened.</summary>
    public const int MinMinutes = 2;

    /// <summary>The longest length on offer.</summary>
    public const int MaxMinutes = 10;

    public const int DefaultMinutes = 3;

    /// <summary>The smallest and largest the folder may be allowed to grow.</summary>
    public const int MinKeepGigabytes = 1;

    public const int MaxKeepGigabytes = 200;

    public const int DefaultKeepGigabytes = 5;

    /// <summary>Off, three minutes, the usual folder, five gigabytes.</summary>
    public static ClipSettings Default { get; } = new();

    public static int ClampMinutes(int minutes) => Math.Clamp(minutes, MinMinutes, MaxMinutes);

    public static int ClampKeepGigabytes(int gigabytes)
        => Math.Clamp(gigabytes, MinKeepGigabytes, MaxKeepGigabytes);

    public static int ClampVolume(int percent) => Math.Clamp(percent, MinVolume, MaxVolume);

    /// <summary>The chosen length, clamped, as a span.</summary>
    public TimeSpan Length => TimeSpan.FromMinutes(ClampMinutes(Minutes));

    /// <summary>How much room saved clips may take, clamped, in bytes.</summary>
    public long KeepBytes => (long)ClampKeepGigabytes(KeepGigabytes) * 1024 * 1024 * 1024;

    /// <summary>The same settings with every number brought inside its range.</summary>
    public ClipSettings Clamped() => this with
    {
        Minutes = ClampMinutes(Minutes),
        Folder = string.IsNullOrWhiteSpace(Folder) ? null : Folder.Trim(),
        KeepGigabytes = ClampKeepGigabytes(KeepGigabytes),
        VRChatVolume = ClampVolume(VRChatVolume),
        DiscordVolume = ClampVolume(DiscordVolume),
    };
}
