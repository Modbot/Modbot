using Modbot.Companion.Ingest;
using Modbot.Companion.Presentation;
using Modbot.Core.Time;
using Modbot.Shared.Companion;

namespace Modbot.Companion.Health;

/// <summary>
/// Tells each paired server how this companion is doing: one small report of words, about once a
/// minute (companion health, issue #5).
/// </summary>
/// <remarks>
/// <para><strong>When.</strong> A report goes every sixty seconds, and sooner when a state changes or
/// a warning or error line comes up, but never closer than fifteen seconds to the last one. A failed
/// send waits out the same backoff the events use, and the lines it carried are kept for the next try.</para>
/// <para><strong>Pause.</strong> Nothing is sent for a paused server, apart from one last note with
/// <c>paused</c> set so the site shows "Paused" rather than "quiet".</para>
/// <para><strong>The switch.</strong> While the moderator has <c>Send health to the server</c> off,
/// nothing is sent. Turning it off sends one last note with <c>turnedOff</c> set to each server that
/// was being told; after that, nothing until it is turned on again.</para>
/// <para><strong>Closing.</strong> <see cref="CloseAsync"/> sends one last note with <c>closing</c> set, so
/// a PC that was shut down is told apart from one that vanished.</para>
/// <para><strong>A token the server refuses, or a server too old to have the route,</strong> ends it for
/// that server until the companion restarts. The second is not an error and says nothing.</para>
/// </remarks>
public sealed class CompanionHealthSender
{
    /// <summary>How often a report goes when nothing has changed.</summary>
    public static readonly TimeSpan RegularInterval = TimeSpan.FromSeconds(60);

    /// <summary>The closest two reports to one server may be, apart from the last notes.</summary>
    public static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(15);

    private readonly ICompanionHealthClient _client;
    private readonly IModbotClock _clock;
    private readonly Func<CompanionAppSnapshot> _snapshot;
    private readonly Func<IReadOnlyList<ServerConnection>> _connections;
    private readonly Func<bool> _enabled;
    private readonly IHealthErrorSource _errors;
    private readonly BackoffPolicy _backoff;
    private readonly Dictionary<ServerConnection, ServerState> _states = new(ReferenceEqualityComparer.Instance);
    private readonly SemaphoreSlim _busy = new(1, 1);
    private bool? _wasEnabled;

    public CompanionHealthSender(
        ICompanionHealthClient client,
        IModbotClock clock,
        Func<CompanionAppSnapshot> snapshot,
        Func<IReadOnlyList<ServerConnection>> connections,
        Func<bool> enabled,
        IHealthErrorSource errors,
        BackoffPolicy? backoff = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(enabled);
        ArgumentNullException.ThrowIfNull(errors);

        _client = client;
        _clock = clock;
        _snapshot = snapshot;
        _connections = connections;
        _enabled = enabled;
        _errors = errors;
        _backoff = backoff ?? new BackoffPolicy();
    }

    /// <summary>Looks at every server and sends what is due. Safe to call often; a call while another is running does nothing.</summary>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        if (!await _busy.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return;

        try
        {
            await TickCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _busy.Release();
        }
    }

    /// <summary>
    /// Sends the closing note to every server that is not paused, when the switch is on. Waits for the
    /// answers only as long as <paramref name="cancellationToken"/> allows.
    /// </summary>
    public async Task CloseAsync(CancellationToken cancellationToken)
    {
        if (!_enabled())
            return;

        // Read now, on the caller's thread, before anything waits.
        var snapshot = _snapshot();
        var now = _clock.UtcNow;
        var connections = _connections().ToArray();

        try
        {
            await _busy.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            var sends = new List<Task>();
            foreach (var connection in connections)
            {
                var state = StateFor(connection);
                if (state.Stopped || connection.IsPaused || connection.State == ConnectionState.Stopped)
                    continue;

                sends.Add(SendNoteAsync(connection, state, snapshot, now, cancellationToken, closing: true));
            }

            await Task.WhenAll(sends).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Closing does not wait longer than it was given.
        }
        finally
        {
            _busy.Release();
        }
    }
    private async Task TickCoreAsync(CancellationToken cancellationToken)
    {
        var enabled = _enabled();
        var snapshot = _snapshot();
        var now = _clock.UtcNow;
        var connections = _connections().ToArray();
        var wasEnabled = _wasEnabled ?? enabled;
        _wasEnabled = enabled;

        if (!enabled)
        {
            if (wasEnabled)
            {
                // The one last note, to each server that was being told.
                foreach (var connection in connections)
                {
                    var state = StateFor(connection);
                    if (state.Stopped || connection.IsPaused || connection.State == ConnectionState.Stopped)
                        continue;

                    await SendNoteAsync(connection, state, snapshot, now, cancellationToken, turnedOff: true)
                        .ConfigureAwait(false);
                }
            }

            return;
        }

        if (!wasEnabled)
        {
            // Back on: a report goes at once, not after the rest of a minute.
            foreach (var state in _states.Values)
                state.LastAttempt = null;
        }

        // A server that was paired again is a new connection, with a clean slate.
        foreach (var gone in _states.Keys.Where(c => !connections.Contains(c)).ToList())
            _states.Remove(gone);

        var fresh = _errors.TakeNew();
        foreach (var connection in connections)
        {
            var state = StateFor(connection);
            foreach (var line in fresh)
                state.AddError(line);
        }

        foreach (var connection in connections)
        {
            var state = StateFor(connection);
            if (state.Stopped || connection.State == ConnectionState.Stopped)
                continue;

            if (connection.IsPaused)
            {
                if (!state.PausedNoteSent && (state.NotBefore is not { } wait || now >= wait))
                    await SendNoteAsync(connection, state, snapshot, now, cancellationToken, paused: true)
                        .ConfigureAwait(false);

                continue;
            }

            if (state.PausedNoteSent)
            {
                // Resumed: a report goes at once.
                state.PausedNoteSent = false;
                state.LastAttempt = null;
            }

            await SendRegularAsync(connection, state, snapshot, now, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendRegularAsync(
        ServerConnection connection, ServerState state, CompanionAppSnapshot snapshot, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (state.NotBefore is { } wait && now < wait)
            return;

        var report = BuildReport(connection, snapshot, now, state.Pending);
        if (state.LastAttempt is { } last)
        {
            var since = now - last;
            var changed = Signature(report) != state.LastSignature || state.Pending.Count > 0;
            if (since < MinimumGap || (since < RegularInterval && !changed))
                return;
        }

        var outcome = await _client.SendAsync(connection.Pairing, report, cancellationToken).ConfigureAwait(false);
        state.LastAttempt = now;
        switch (outcome)
        {
            case CompanionHealthOutcome.Sent:
                state.Failures = 0;
                state.NotBefore = null;
                state.LastSignature = Signature(report);
                state.Pending.Clear();
                break;
            case CompanionHealthOutcome.Refused:
            case CompanionHealthOutcome.NotSupported:
                state.Stopped = true;
                break;
            case CompanionHealthOutcome.TooSoon:
                break;
            case CompanionHealthOutcome.Failed:
                state.Failures++;
                state.NotBefore = now + _backoff.Delay(state.Failures);
                break;
        }
    }

    private async Task SendNoteAsync(
        ServerConnection connection, ServerState state, CompanionAppSnapshot snapshot, DateTimeOffset now,
        CancellationToken cancellationToken, bool paused = false, bool turnedOff = false, bool closing = false)
    {
        var report = BuildReport(connection, snapshot, now, state.Pending, paused, turnedOff, closing);
        var outcome = await _client.SendAsync(connection.Pairing, report, cancellationToken).ConfigureAwait(false);
        switch (outcome)
        {
            case CompanionHealthOutcome.Sent:
                state.Failures = 0;
                state.NotBefore = null;
                state.Pending.Clear();
                state.PausedNoteSent = paused;
                break;
            case CompanionHealthOutcome.Refused:
            case CompanionHealthOutcome.NotSupported:
                state.Stopped = true;
                break;
            case CompanionHealthOutcome.TooSoon:
                break;
            case CompanionHealthOutcome.Failed:
                if (paused)
                {
                    state.Failures++;
                    state.NotBefore = now + _backoff.Delay(state.Failures);
                }

                break;
        }
    }

    private static CompanionHealthReport BuildReport(
        ServerConnection connection, CompanionAppSnapshot snapshot, DateTimeOffset now,
        IReadOnlyList<CompanionHealthError> errors, bool paused = false, bool turnedOff = false, bool closing = false)
    {
        var row = snapshot.Servers.FirstOrDefault(s => string.Equals(s.ServerId, connection.ServerId, StringComparison.Ordinal));
        return CompanionHealthReportBuilder.Build(
            snapshot, row?.Live, connection.Pending, errors, now, paused, turnedOff, closing);
    }

    /// <summary>What a report says about the state, without the time, the waiting count or the lines.</summary>
    private static string Signature(CompanionHealthReport report)
        => string.Join(
            '|',
            report.Paused,
            report.LogReading,
            report.Clips,
            report.Microphone,
            report.MicrophoneMissing,
            report.Overlay,
            report.LiveLink);

    private ServerState StateFor(ServerConnection connection)
    {
        if (!_states.TryGetValue(connection, out var state))
        {
            state = new ServerState();
            _states[connection] = state;
        }

        return state;
    }

    /// <summary>What the sender remembers about one server.</summary>
    private sealed class ServerState
    {
        public DateTimeOffset? LastAttempt { get; set; }

        public DateTimeOffset? NotBefore { get; set; }

        public int Failures { get; set; }

        public string? LastSignature { get; set; }

        public bool Stopped { get; set; }

        public bool PausedNoteSent { get; set; }

        /// <summary>Lines not yet taken by this server, oldest first. A failed send keeps them.</summary>
        public List<CompanionHealthError> Pending { get; } = [];

        public void AddError(CompanionHealthError line)
        {
            Pending.Add(line);
            if (Pending.Count > CompanionHealthWords.MaxErrorsPerReport)
                Pending.RemoveAt(0);
        }
    }
}
