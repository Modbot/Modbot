using Microsoft.Extensions.Diagnostics.HealthChecks;
using Modbot.Core.Time;
using Modbot.Server.Health;

namespace Modbot.Server.Tests;

/// <summary>
/// <c>/health/ready</c> answers without a sign-in, so the database is asked once every five seconds,
/// however often the address is asked.
/// </summary>
public sealed class DatabaseHealthCacheTests
{
    [Fact]
    public async Task AskedManyTimesInFiveSeconds_TheDatabaseIsCheckedOnce()
    {
        var clock = new MovableClock();
        var cache = new DatabaseHealthCache(clock);
        var checks = 0;

        Task<HealthCheckResult> Check(CancellationToken _)
        {
            checks++;
            return Task.FromResult(HealthCheckResult.Healthy());
        }

        for (var i = 0; i < 50; i++)
        {
            await cache.GetAsync(Check, TestContext.Current.CancellationToken);
            clock.Advance(TimeSpan.FromMilliseconds(50));
        }

        Assert.Equal(1, checks);
    }

    [Fact]
    public async Task AfterFiveSeconds_TheDatabaseIsCheckedAgain()
    {
        var clock = new MovableClock();
        var cache = new DatabaseHealthCache(clock);
        var checks = 0;

        Task<HealthCheckResult> Check(CancellationToken _)
        {
            checks++;
            return Task.FromResult(HealthCheckResult.Healthy());
        }

        await cache.GetAsync(Check, TestContext.Current.CancellationToken);
        clock.Advance(DatabaseHealthCache.Life - TimeSpan.FromMilliseconds(1));
        await cache.GetAsync(Check, TestContext.Current.CancellationToken);
        Assert.Equal(1, checks);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        await cache.GetAsync(Check, TestContext.Current.CancellationToken);
        Assert.Equal(2, checks);
    }

    [Fact]
    public async Task ADownAnswerIsKeptToo_AndThenReplacedByTheNextCheck()
    {
        var clock = new MovableClock();
        var cache = new DatabaseHealthCache(clock);
        var up = false;

        Task<HealthCheckResult> Check(CancellationToken _)
            => Task.FromResult(up ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy());

        var first = await cache.GetAsync(Check, TestContext.Current.CancellationToken);
        up = true;
        var second = await cache.GetAsync(Check, TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Unhealthy, first.Status);
        Assert.Equal(HealthStatus.Unhealthy, second.Status);

        clock.Advance(DatabaseHealthCache.Life);
        var third = await cache.GetAsync(Check, TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Healthy, third.Status);
    }

    [Fact]
    public async Task CallersThatArriveTogether_ShareOneCheck()
    {
        var clock = new MovableClock();
        var cache = new DatabaseHealthCache(clock);
        var release = new TaskCompletionSource();
        var checks = 0;

        async Task<HealthCheckResult> Check(CancellationToken _)
        {
            Interlocked.Increment(ref checks);
            await release.Task;
            return HealthCheckResult.Healthy();
        }

        var callers = Enumerable.Range(0, 10)
            .Select(_ => cache.GetAsync(Check, TestContext.Current.CancellationToken))
            .ToArray();

        release.SetResult();
        var results = await Task.WhenAll(callers);

        Assert.Equal(1, checks);
        Assert.All(results, result => Assert.Equal(HealthStatus.Healthy, result.Status));
    }

    private sealed class MovableClock : IModbotClock
    {
        public DateTimeOffset UtcNow { get; private set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => UtcNow += by;
    }
}
