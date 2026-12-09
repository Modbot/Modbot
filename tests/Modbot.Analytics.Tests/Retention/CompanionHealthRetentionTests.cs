using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Facts;
using Modbot.Analytics.Retention;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Analytics.Tests.Retention;

/// <summary>
/// Companion health in the retention pass: error lines are kept thirty days, and a revoked
/// companion's health row goes thirty days after it was revoked. Written, not run (Docker needed).
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CompanionHealthRetentionTests : AnalyticsTestBase
{
    public CompanionHealthRetentionTests(PostgresFixture fixture) : base(fixture) { }

    private RetentionPruner NewPruner(ModbotContext context) => new(
        context,
        Clock,
        new FactWriter(context, Clock),
        new EventPartitionMaintainer(context, Clock));

    private async Task<Guid> AddDeviceAsync(DateTimeOffset? revokedAt)
    {
        var id = Guid.NewGuid();

        await using var context = Database.NewContext();
        context.CompanionDevices.Add(new CompanionDeviceRecord
        {
            Id = id,
            TokenHash = Guid.NewGuid().ToString("N"),
            CompanionVersion = "2026.9.0",
            Platform = "windows",
            IssuedToUserId = Guid.NewGuid(),
            IssuedAt = Start.AddDays(-90),
            RevokedAt = revokedAt,
        });

        context.CompanionHealth.Add(new CompanionHealthRecord
        {
            DeviceId = id,
            ReportedAt = Start.AddDays(-45),
            LogReading = "healthy",
        });

        await context.SaveChangesAsync(Ct);
        return id;
    }

    private async Task AddLineAsync(Guid deviceId, DateTimeOffset at, string what)
    {
        await using var context = Database.NewContext();
        context.CompanionErrors.Add(new CompanionErrorRecord
        {
            DeviceId = deviceId,
            At = at,
            Level = "warning",
            Area = "clips",
            What = what,
            Kind = string.Empty,
            Times = 1,
        });

        await context.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task ErrorLinesOlderThanThirtyDays_Go_AndNewerOnesStay()
    {
        var device = await AddDeviceAsync(revokedAt: null);

        await AddLineAsync(device, Start.AddDays(-31), "old");
        await AddLineAsync(device, Start.AddDays(-60), "older");
        await AddLineAsync(device, Start.AddDays(-29), "recent");

        await using var context = Database.NewContext();
        var result = await NewPruner(context).PruneAsync(Ct);

        Assert.Equal(2, result.CompanionRowsDeleted);

        await using var check = Database.NewContext();
        var kept = await check.CompanionErrors.AsNoTracking().Select(e => e.What).ToListAsync(Ct);
        Assert.Equal(["recent"], kept);

        // The companion's own row is not touched by a line going.
        Assert.True(await check.CompanionHealth.AnyAsync(h => h.DeviceId == device, Ct));
    }

    [Fact]
    public async Task TheHealthRowOfACompanionRevokedOverThirtyDaysAgo_Goes()
    {
        var longGone = await AddDeviceAsync(revokedAt: Start.AddDays(-31));
        var justRevoked = await AddDeviceAsync(revokedAt: Start.AddDays(-29));
        var inUse = await AddDeviceAsync(revokedAt: null);

        await using var context = Database.NewContext();
        var result = await NewPruner(context).PruneAsync(Ct);

        Assert.Equal(1, result.CompanionRowsDeleted);

        await using var check = Database.NewContext();
        var kept = await check.CompanionHealth.AsNoTracking().Select(h => h.DeviceId).ToListAsync(Ct);

        Assert.DoesNotContain(longGone, kept);
        Assert.Contains(justRevoked, kept);
        Assert.Contains(inUse, kept);

        // The device itself stays: the facts it reported still point at it.
        Assert.True(await check.CompanionDevices.AnyAsync(d => d.Id == longGone, Ct));
    }
}
