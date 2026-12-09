using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.Companion.HealthReports;
using Modbot.Api.Features.Health;
using Modbot.Api.Tests.Features.Audit;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Health;

/// <summary>
/// The Companions card's read: who may see it, which companions it lists, and what can never be in it.
/// Written, not run (Docker needed).
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CompanionHealthReadTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Path = "/api/health/companions";

    private const string TokenHash = "hash-that-must-not-leave-the-server-0123456789";

    /// <summary>The page's read does not run the companion routes, so the shared memory is added here.</summary>
    private async Task<ReadSurfaceTestHost> StartAsync()
    {
        var host = await ReadSurfaceTestHost.StartAsync(
            db, configure: services => services.AddSingleton<CompanionHealthMemory>());

        await host.ResetAsync(Ct);
        return host;
    }

    private async Task<Guid> AddCompanionAsync(
        ReadSurfaceTestHost host, string owner, bool revoked, string tokenHash)
    {
        var user = await host.CreateUserAsync(owner, "hunter2", ModbotPermissions.PairCompanion, Ct);
        var now = host.Clock.UtcNow;
        var id = Guid.NewGuid();

        await using var context = db.NewContext();
        context.CompanionDevices.Add(new CompanionDeviceRecord
        {
            Id = id,
            TokenHash = tokenHash,
            CompanionVersion = "2026.9.0",
            Platform = "windows",
            IssuedToUserId = user.Id,
            IssuedAt = now,
            RevokedAt = revoked ? now : null,
        });

        context.CompanionHealth.Add(new CompanionHealthRecord
        {
            DeviceId = id,
            ReportedAt = now,
            LogReading = "healthy",
            Clips = "recording",
            Microphone = "listening",
            Overlay = "on",
            LiveLink = "live",
            Waiting = 2,
        });

        context.CompanionErrors.Add(new CompanionErrorRecord
        {
            DeviceId = id,
            At = now,
            Level = "warning",
            Area = "clips",
            What = "Could not read the folder",
            Kind = "IOException",
            Times = 1,
        });

        await context.SaveChangesAsync(Ct);
        return id;
    }

    [Fact]
    public async Task WithoutViewOperationalLog_ItIsRefused()
    {
        await using var host = await StartAsync();

        var cookie = await host.SignedInAsync(ModbotPermissions.ViewAuditLog | ModbotPermissions.ViewMembers, Ct);
        using var response = await host.GetAsync(Path, cookie, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ARevokedCompanion_IsNotListed()
    {
        await using var host = await StartAsync();

        var kept = await AddCompanionAsync(host, "keeper_pc", revoked: false, tokenHash: "hash-one");
        await AddCompanionAsync(host, "gone_pc", revoked: true, tokenHash: "hash-two");

        var cookie = await host.SignedInAsync(ModbotPermissions.ViewOperationalLog, Ct);
        var list = await host.GetJsonAsync<CompanionHealthList>(Path, cookie, Ct);

        var item = Assert.Single(list.Companions);
        Assert.Equal(kept, item.DeviceId);
        Assert.Equal("keeper_pc", item.Person);
        Assert.Equal("healthy", item.LogReading);
        Assert.Equal(host.Clock.UtcNow, list.Now);
    }

    [Fact]
    public async Task TheJson_HoldsNoTokenHashOrPath()
    {
        await using var host = await StartAsync();

        await AddCompanionAsync(host, "plain_pc", revoked: false, tokenHash: TokenHash);

        var cookie = await host.SignedInAsync(ModbotPermissions.ViewOperationalLog, Ct);
        using var response = await host.GetAsync(Path, cookie, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("plain_pc", text, StringComparison.Ordinal);
        Assert.DoesNotContain(TokenHash, text, StringComparison.Ordinal);
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hash", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("path", text, StringComparison.OrdinalIgnoreCase);
    }
}
