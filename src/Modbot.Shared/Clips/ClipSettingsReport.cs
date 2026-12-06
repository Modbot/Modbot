namespace Modbot.Shared.Clips;

/// <summary>
/// What a companion tells its server about its Clips settings, kept where both read it
/// (automatic roles, 2026-10-24).
/// </summary>
/// <remarks>
/// <para>
/// Sent over the live connection the companion already holds: once when it opens, and again
/// whenever one of the six values changes, as <c>{"op":"clips","on":...}</c> on the WebSocket and
/// as the <c>clipsOn</c>, <c>clipsRecording</c>, <c>clipsMinutes</c>, <c>clipsSendForActions</c>,
/// <c>clipsDiscordSound</c> and <c>clipsTestClip</c> query values on a long poll (the last only
/// when it is true). A companion older than the fifth or sixth value leaves it out, and the server
/// counts it as off. Nothing else about the clips is told: not a
/// file, not a name, not a folder.
/// </para>
/// <para>
/// The server keeps the latest report per device in memory and asks one question of it,
/// <see cref="IsReady"/>.
/// </para>
/// </remarks>
/// <param name="On">Clips is switched on.</param>
/// <param name="Recording">The recorder is running right now and has a picture.</param>
/// <param name="Minutes">The length setting, in minutes.</param>
/// <param name="SendForActions">"Send clips for my actions automatically" is ticked.</param>
/// <param name="DiscordSound">"Discord's sound too" is ticked. The box alone counts; Discord need not be running.</param>
/// <param name="TestClip">
/// The companion recorded a short test clip and played it back. Ticked boxes say what was asked for;
/// this says the recorder really made a clip that plays (2026-12-06).
/// </param>
public sealed record ClipSettingsReport(
    bool On, bool Recording, int Minutes, bool SendForActions, bool DiscordSound, bool TestClip = false)
{
    /// <summary>
    /// The length a rule's clip condition needs. A clip cut from it holds at least five minutes
    /// before the action.
    /// </summary>
    public const int ReadyMinutes = 10;

    /// <summary>The <c>op</c> of the WebSocket message that carries a report.</summary>
    public const string Op = "clips";

    /// <summary>
    /// Whether this device is set up to send a clip for its owner's actions: Clips on, the
    /// ten-minute setting, the switch ticked, Discord's sound ticked, and a test clip that played.
    /// </summary>
    /// <remarks>
    /// <see cref="Recording"/> does not count: it is false whenever VRChat is closed. A companion
    /// that is set up and not recording when a clip is asked for answers
    /// <see cref="ClipRequestWire.NotRecording"/>, which counts as a missed clip.
    /// </remarks>
    public bool IsReady => On && Minutes >= ReadyMinutes && SendForActions && DiscordSound && TestClip;
}
