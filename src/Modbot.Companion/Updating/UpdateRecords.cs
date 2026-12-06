namespace Modbot.Companion.Updating;

/// <summary>Builds the record the client saves when an update is asked for and when it is installed.</summary>
public static class UpdateRecords
{
    /// <summary>
    /// The record saved just before an install is started: one more try at <paramref name="target"/>.
    /// </summary>
    /// <param name="old">The saved record, or null.</param>
    /// <param name="running">The version that is running, which the install starts from.</param>
    /// <param name="target">The version being installed.</param>
    /// <param name="back">True when <paramref name="target"/> is an older version the moderator chose.</param>
    public static UpdateRecord Installing(UpdateRecord? old, string running, string target, bool back)
    {
        var again = old is not null
            && old.Back == back
            && UpdateVersion.Same(old.To, target)
            && UpdateVersion.Same(old.From, running);

        return Start(old, running, target, back, again ? old!.Tries + 1 : 1);
    }

    /// <summary>
    /// The record saved when the moderator presses Try again or Go back, before the client restarts
    /// to install: it has been asked for and not tried yet, so <see cref="UpdateRecord.Tries"/> is zero.
    /// </summary>
    public static UpdateRecord Asked(UpdateRecord? old, string running, string target, bool back)
        => Start(old, running, target, back, 0);

    private static UpdateRecord Start(UpdateRecord? old, string running, string target, bool back, int tries)
    {
        // What the record says about the version now running, kept for the one after it.
        var aboutRunning = old is not null
            && (UpdateVersion.Same(old.From, running) && !old.Confirmed
                || UpdateVersion.Same(old.To, running) && old.Confirmed);

        return new UpdateRecord
        {
            From = running,
            To = target,
            Tries = tries,
            Back = back,
            // Going back remembers the version it went back from; any other install clears that.
            Skip = back ? running : null,
            Previous = aboutRunning ? old!.Previous : null,
            At = aboutRunning ? old!.At : null,
        };
    }
}
