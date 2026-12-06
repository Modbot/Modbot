namespace Modbot.Companion.Clips;

/// <summary>What made the client save a clip without a press.</summary>
public enum ClipAutomaticReason
{
    /// <summary>The possible-crash card came up on the panel.</summary>
    PossibleCrash,

    /// <summary>The moderator pressed Place on their own Ask for help.</summary>
    AskedForHelp,
}

/// <summary>What the client does with an automatic save, once it has looked at the switches.</summary>
public enum ClipAutomaticAnswer
{
    /// <summary>Nothing: Clips is off, or this reason's switch is.</summary>
    Nothing,

    /// <summary>Save the last few minutes, the same cut a press makes.</summary>
    Save,

    /// <summary>The switch is on but nothing is being kept, so there is nothing to save.</summary>
    CannotSave,
}

/// <summary>
/// Decides whether a possible-crash card or the moderator's own Ask for help saves a clip by
/// itself.
/// </summary>
/// <remarks>
/// <para><strong>The moment before a crash is the evidence</strong>, and nobody thinks to press Clip
/// while it happens. Both switches are off until somebody turns them on, and both do nothing while
/// Clips itself is off: they only decide when to press, never whether to record.</para>
/// <para><strong>The clip stays on this PC</strong>, exactly as one saved by a press does. Nothing
/// here asks a server anything or tells one anything.</para>
/// <para><strong>When nothing is being kept</strong> — most often because the moderator's own VRChat
/// is the thing that went down, so the recorder has stopped — there is no clip to save and the
/// answer is <see cref="ClipAutomaticAnswer.CannotSave"/>, with <see cref="WhyNot"/> saying why in
/// the journal.</para>
/// </remarks>
public static class ClipAutomaticRule
{
    /// <summary>Whether this reason's switch is on, with Clips on as well.</summary>
    public static bool IsWanted(ClipSettings settings, ClipAutomaticReason reason)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return settings.On && reason switch
        {
            ClipAutomaticReason.PossibleCrash => settings.SaveOnCrash,
            ClipAutomaticReason.AskedForHelp => settings.SaveOnHelp,
            _ => false,
        };
    }

    /// <summary>What to do for <paramref name="reason"/> given the Clips card as the client last worked it out.</summary>
    public static ClipAutomaticAnswer Decide(ClipsStatus clips, ClipAutomaticReason reason)
    {
        ArgumentNullException.ThrowIfNull(clips);

        if (!IsWanted(clips.Settings, reason))
            return ClipAutomaticAnswer.Nothing;

        return clips.CanSave ? ClipAutomaticAnswer.Save : ClipAutomaticAnswer.CannotSave;
    }

    /// <summary>The line for the journal when an automatic save was wanted and did not happen.</summary>
    public static string WhyNot(ClipAutomaticReason reason, ClipRecordingState state)
    {
        var what = reason is ClipAutomaticReason.PossibleCrash ? "A possible crash came up" : "You asked for help";

        var why = state switch
        {
            ClipRecordingState.Waiting => "VRChat is not running, so nothing was being kept",
            ClipRecordingState.NoWindow => "Modbot had not found VRChat's window, so nothing was being kept",
            ClipRecordingState.NothingRecordedYet => "nothing had been recorded from VRChat's window yet",
            ClipRecordingState.MinimisedNothingRecordedYet => "VRChat is minimised and nothing had been recorded yet",
            ClipRecordingState.FolderUnusable => "the clips folder cannot be used",
            ClipRecordingState.NotOnThisMachine => "this PC cannot record",
            _ => "recording had stopped",
        };

        return $"{what}, but no clip was saved: {why}.";
    }
}
