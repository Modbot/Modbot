namespace Modbot.Backups;

/// <summary>
/// Whether this process is making a backup right now. One per process; the advisory lock is what
/// stops two processes (a Railway deploy overlapping two containers for a moment).
/// </summary>
public sealed class BackupRunState
{
    private int _running;

    public bool Running => Volatile.Read(ref _running) == 1;

    /// <summary>Claims the run. False when one is already going.</summary>
    public bool TryStart() => Interlocked.CompareExchange(ref _running, 1, 0) == 0;

    public void Finish() => Volatile.Write(ref _running, 0);
}
