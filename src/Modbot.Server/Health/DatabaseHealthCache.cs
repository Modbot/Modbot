using Microsoft.Extensions.Diagnostics.HealthChecks;
using Modbot.Core.Time;

namespace Modbot.Server.Health;

/// <summary>
/// Remembers the answer of the database check for a few seconds, so that a visitor asking
/// <c>/health/ready</c> over and over costs the database one check, not one per ask.
/// </summary>
/// <remarks>
/// The address answers without a sign-in, so anyone can call it as often as they like. A platform's
/// own probe asks every few seconds at most, so a five second answer is as fresh as it ever needs to
/// be. Callers that arrive while a check is running wait for it and share its answer rather than
/// starting their own.
/// </remarks>
public sealed class DatabaseHealthCache
{
    /// <summary>How long one answer is reused.</summary>
    public static readonly TimeSpan Life = TimeSpan.FromSeconds(5);

    private readonly IModbotClock _clock;
    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private readonly object _gate = new();

    private HealthCheckResult _last;
    private DateTimeOffset _checkedAt;
    private bool _hasLast;

    public DatabaseHealthCache(IModbotClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    /// <summary>The last answer if it is younger than <see cref="Life"/>, else the answer of a new check.</summary>
    /// <param name="check">Runs the real check. Called at most once per <see cref="Life"/>.</param>
    public async Task<HealthCheckResult> GetAsync(
        Func<CancellationToken, Task<HealthCheckResult>> check,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(check);

        if (TryFresh(out var fresh))
            return fresh;

        await _refreshing.WaitAsync(cancellationToken);
        try
        {
            // Somebody else may have refreshed while this caller waited.
            if (TryFresh(out fresh))
                return fresh;

            var result = await check(cancellationToken);

            lock (_gate)
            {
                _last = result;
                _checkedAt = _clock.UtcNow;
                _hasLast = true;
            }

            return result;
        }
        finally
        {
            _refreshing.Release();
        }
    }

    private bool TryFresh(out HealthCheckResult result)
    {
        lock (_gate)
        {
            if (_hasLast && _clock.UtcNow - _checkedAt < Life)
            {
                result = _last;
                return true;
            }
        }

        result = default;
        return false;
    }
}
