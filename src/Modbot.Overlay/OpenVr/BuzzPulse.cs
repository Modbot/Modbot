namespace Modbot.Overlay.OpenVr;

/// <summary>One buzz as SteamVR is asked for it: how long, how fast and how hard.</summary>
/// <param name="Seconds">How long the controller buzzes.</param>
/// <param name="Frequency">Cycles a second; about the pitch of the buzz.</param>
/// <param name="Amplitude">0 to 1, how hard.</param>
public readonly record struct BuzzPulse(float Seconds, float Frequency, float Amplitude)
{
    /// <summary>Long enough to feel in a hand, short enough to be a tap and not a ring.</summary>
    public const float Length = 0.25f;

    /// <summary>A low, firm buzz; a high one reads as a tick.</summary>
    public const float Pitch = 160f;

    /// <summary>The buzz for a strength from the slider, 0 to 100; a number outside that is held inside it.</summary>
    public static BuzzPulse For(int strength)
        => new(Length, Pitch, Math.Clamp(strength, 0, 100) / 100f);
}
