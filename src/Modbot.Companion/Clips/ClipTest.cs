using Modbot.Core.Time;

namespace Modbot.Companion.Clips;

/// <summary>Plays a clip file back the way Windows would, to prove it can be played.</summary>
/// <remarks>
/// The Windows one lives in the app, beside the cutter, because it needs the same video library.
/// This library only knows the shape, so the test clip's steps can be tested without a screen.
/// </remarks>
public interface IClipPlayback
{
    /// <summary>
    /// Opens the file and plays it through, picture and sound. Fails when it does not open, has no
    /// picture or stops before the end.
    /// </summary>
    Task<ClipPlay> PlayAsync(string path, CancellationToken ct);
}

/// <summary>What playing a clip back came to.</summary>
/// <param name="Played">The clip opened and played through.</param>
/// <param name="Failure">Why it did not, in a few plain words. Null when it played.</param>
public sealed record ClipPlay(bool Played, string? Failure);

/// <summary>Where the test clip stands.</summary>
public enum ClipTestState
{
    /// <summary>No test has run yet, or the last one has not finished.</summary>
    NotRun,

    /// <summary>A test is running now.</summary>
    Running,

    /// <summary>The last test clip was recorded and played back.</summary>
    Passed,

    /// <summary>The last test did not pass; <see cref="ClipTest.Failure"/> says why.</summary>
    Failed,
}

/// <summary>
/// Records and plays back a short test clip, so "Clips ready" means the recorder really makes a clip
/// that plays and not only that the boxes are ticked (issue #44, 2026-12-06).
/// </summary>
/// <remarks>
/// <para><strong>The same steps a clip request takes.</strong> It takes the recording being written
/// out of the recorder, cuts the first few seconds, and plays the cut back. It passes only when the
/// recording came out, the cut opened and the playback ran through. Both files are deleted at the
/// end; nothing is sent anywhere.</para>
/// <para><strong>When it runs.</strong> By itself once the recorder is keeping and no test has
/// passed (<see cref="RunIfDueAsync"/>), again every five minutes after a failure, and when the
/// moderator presses Test clip (<see cref="RunAsync"/>). A pass is saved and lasts across restarts until a later test fails.</para>
/// <para>Taking the recording out closes it and the recorder starts a fresh one, so the first test
/// waits for a few seconds of recording rather than cutting a recording that is still empty.</para>
/// </remarks>
public sealed class ClipTest
{
    /// <summary>How long the cut is.</summary>
    public static readonly TimeSpan CutLength = TimeSpan.FromSeconds(3);

    /// <summary>How much has to be recorded before a test is worth running.</summary>
    public static readonly TimeSpan NeedsRecorded = TimeSpan.FromSeconds(5);

    /// <summary>How long to wait after a failed test before the next one runs by itself.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    private readonly IClipSource _source;
    private readonly IClipCutter _cutter;
    private readonly IClipPlayback _playback;
    private readonly IModbotClock _clock;
    private readonly string _folder;
    private readonly long _maxBytes;
    private readonly Lock _gate = new();

    private readonly Action<DateTimeOffset?>? _remember;
    private readonly Func<bool> _realClipBusy;

    private Task<bool>? _running;
    private DateTimeOffset? _failedAt;

    /// <param name="folder">Where the copy and the cut are made.</param>
    /// <param name="passedAt">
    /// When a test last passed, read back from where it was saved. A companion that starts again with
    /// VRChat closed still reports that pass, so closing VRChat does not take the automatic role.
    /// </param>
    /// <param name="remember">Saves the time of a pass, or null after a failure.</param>
    /// <param name="realClipBusy">
    /// Whether a real clip request is being answered. A test takes the recording out of the recorder,
    /// so it never starts while this is true and stops before taking it when a request arrives.
    /// </param>
    public ClipTest(
        IClipSource source,
        IClipCutter cutter,
        IClipPlayback playback,
        IModbotClock clock,
        string folder,
        long maxBytes = ClipSendRules.MaxBytes,
        DateTimeOffset? passedAt = null,
        Action<DateTimeOffset?>? remember = null,
        Func<bool>? realClipBusy = null)
    {
        _remember = remember;
        _realClipBusy = realClipBusy ?? (() => false);
        if (passedAt is not null)
            State = ClipTestState.Passed;

        _source = source;
        _cutter = cutter;
        _playback = playback;
        _clock = clock;
        _folder = folder;
        _maxBytes = maxBytes;

        DeleteLeftovers();
    }

    public ClipTestState State { get; private set; } = ClipTestState.NotRun;

    /// <summary>Why the last test did not pass. Null otherwise.</summary>
    public string? Failure { get; private set; }

    /// <summary>The last test clip was recorded and played back.</summary>
    public bool Passed => State == ClipTestState.Passed;

    /// <summary>Told when <see cref="State"/> changes.</summary>
    public event Action? Changed;

    /// <summary>
    /// Runs a test now, or joins the one running. The press on Test clip. Never throws; a failure is
    /// the <see cref="State"/>. False when none ran, or one stopped, because a real clip was being
    /// taken, in which case <see cref="State"/> may still be an earlier pass.
    /// </summary>
    public Task<bool> RunAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_running is not null)
                return _running;

            if (_realClipBusy())
            {
                // A real clip wins. A pass already earned stays; otherwise the press says why nothing ran.
                if (!Passed)
                    Set(ClipTestState.Failed, StoppedForRealClip);
                return Task.FromResult(false);
            }

            return _running = RunOnceAsync(ct);
        }
    }

    /// <summary>Why a test did not run or stopped: a real clip was being taken.</summary>
    public const string StoppedForRealClip = "Stopped for a real clip";

    /// <summary>
    /// Runs a test when one is due: the recorder is keeping, no test has passed, none is running and
    /// the last failure was at least <see cref="RetryAfter"/> ago. Otherwise does nothing.
    /// </summary>
    public Task RunIfDueAsync(bool keeping, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_running is not null)
                return _running;

            var waiting = _failedAt is { } failedAt && _clock.UtcNow - failedAt < RetryAfter;
            if (!keeping || Passed || waiting || _realClipBusy() || !HasEnoughRecorded())
                return Task.CompletedTask;

            return _running = RunOnceAsync(ct);
        }
    }

    private bool HasEnoughRecorded() => _source.Spans().Any(s => s.Length >= NeedsRecorded);

    private async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        // The caller stores this task under the gate; yielding first means it is stored before
        // this can finish and clear it.
        await Task.Yield();

        var passedBefore = Passed;
        Set(ClipTestState.Running, null);

        var failure = await TryAsync(ct).ConfigureAwait(false);

        // Stopping for a real clip finds nothing broken, so a pass already earned stays.
        var stopped = failure == StoppedForRealClip;
        var keepPass = stopped && passedBefore;

        lock (_gate)
        {
            _failedAt = failure is null || keepPass ? null : _clock.UtcNow;
            _running = null;
        }

        if (keepPass)
        {
            Set(ClipTestState.Passed, null);
        }
        else
        {
            Set(failure is null ? ClipTestState.Passed : ClipTestState.Failed, failure);
            _remember?.Invoke(failure is null ? _clock.UtcNow : null);
        }

        return !stopped;
    }

    /// <summary>The steps. Returns why the test failed, or null when it passed.</summary>
    private async Task<string?> TryAsync(CancellationToken ct)
    {
        var copyPath = Path.Combine(_folder, $"test-recording-{Guid.NewGuid():N}.mp4");
        var cutPath = Path.Combine(_folder, $"test-clip-{Guid.NewGuid():N}.mp4");

        try
        {
            var span = _source.Spans().Where(s => s.Length >= NeedsRecorded).OrderByDescending(s => s.Length).FirstOrDefault();
            if (span is null)
                return "Nothing has been recorded yet";

            // A real request is answered from the same recording, and a test takes it out of the
            // recorder, so the real one goes first.
            if (_realClipBusy())
                return StoppedForRealClip;

            Directory.CreateDirectory(_folder);

            var saved = await _source.CopyAsync(span.Path, copyPath, ct).ConfigureAwait(false);
            if (saved is null)
                return "The recording could not be taken out of the recorder";

            var end = saved.Length < CutLength ? saved.Length : CutLength;
            var cut = await _cutter.CutAsync(saved.Path, TimeSpan.Zero, end, _maxBytes, cutPath, ct).ConfigureAwait(false);
            if (!cut.Succeeded)
                return cut.Failure ?? "The recording could not be cut";

            var play = await _playback.PlayAsync(cutPath, ct).ConfigureAwait(false);
            return play.Played ? null : play.Failure ?? "The clip did not play";
        }
        catch (OperationCanceledException)
        {
            return "The test was stopped";
        }
        catch (Exception)
        {
            return "The test stopped with an error";
        }
        finally
        {
            Delete(copyPath);
            Delete(cutPath);
        }
    }

    private void Set(ClipTestState state, string? failure)
    {
        State = state;
        Failure = failure;
        Changed?.Invoke();
    }

    /// <summary>A crash in the middle of a test leaves its files; they are cleared when the companion starts.</summary>
    private void DeleteLeftovers()
    {
        if (!Directory.Exists(_folder))
            return;

        foreach (var file in Directory.EnumerateFiles(_folder))
            Delete(file);
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover is cleared with the folder the next time the companion starts.
        }
    }
}
