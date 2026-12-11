namespace Modbot.Companion.Clips;

/// <summary>
/// The saved clips still waiting to have their speech written out, and the rule for when one may be
/// taken: one at a time, and never while the last few minutes are being recorded.
/// </summary>
/// <remarks>
/// <para><strong>What this reads and writes: nothing.</strong> It holds the paths it was given in
/// memory, in the order they were saved, and hands them back one at a time. It opens nothing and
/// reaches nothing; what leaves the machine from here is nothing. A clip that is waiting when the
/// client quits is not written out, because the list is not kept anywhere.</para>
/// <para><strong>Why not while recording.</strong> The speech engine works the processor hard for
/// as long as it takes to read a clip, and the recorder is keeping up with a game, often a headset's.
/// A clip is a file already saved, so it can wait: it is taken once the recorder is not keeping the
/// last few minutes (<see cref="ClipRecordingRule.ShouldRecord"/>), which is when VRChat has been
/// closed or Clips switched off.</para>
/// </remarks>
public sealed class ClipTranscriptQueue
{
    private readonly Lock _gate = new();
    private readonly Queue<string> _waiting = new();
    private bool _busy;

    /// <summary>How many saved clips are waiting, not counting the one being written out.</summary>
    public int Waiting
    {
        get
        {
            lock (_gate)
                return _waiting.Count;
        }
    }

    /// <summary>A clip was saved: its speech is written out when its turn comes.</summary>
    public void Add(string clipPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clipPath);

        lock (_gate)
            _waiting.Enqueue(clipPath);
    }

    /// <summary>
    /// The next clip to write out, or null when none is waiting, one is being written out already,
    /// or the recorder is keeping the last few minutes. A clip handed over stays "being written out"
    /// until <see cref="Finish"/>.
    /// </summary>
    public string? TakeNext(ClipRecordingState recorder)
    {
        if (ClipRecordingRule.ShouldRecord(recorder))
            return null;

        lock (_gate)
        {
            if (_busy || _waiting.Count == 0)
                return null;

            _busy = true;
            return _waiting.Dequeue();
        }
    }

    /// <summary>The clip handed over by <see cref="TakeNext"/> is done, whether or not it was written.</summary>
    public void Finish()
    {
        lock (_gate)
            _busy = false;
    }
}
