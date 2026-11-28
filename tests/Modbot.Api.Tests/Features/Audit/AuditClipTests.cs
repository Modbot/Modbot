using Microsoft.Extensions.DependencyInjection;
using Modbot.Analytics.Facts;
using Modbot.Api.Features.Audit;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Audit;

/// <summary>How an action's clip went, on the log that shows the action.</summary>
[Collection(nameof(PostgresCollection))]
public class AuditClipTests
{
    private readonly PostgresFixture _db;

    public AuditClipTests(PostgresFixture db) => _db = db;

    private static async Task<AuditEntry> OnlyEntryAsync(ReadSurfaceTestHost host, string cookie, CancellationToken ct)
    {
        var page = await host.GetJsonAsync<AuditPage>("/api/audit?limit=10", cookie, ct);
        return Assert.Single(page.Entries);
    }

    [Fact]
    public async Task ABanWithAClipRequestCarriesItsResult_AndOneWithoutCarriesNone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(ct);

        var at = host.Clock.UtcNow.AddMinutes(-5);
        await host.WriteFactAsync(
            new FactRecord
            {
                Type = FactType.MemberBanned,
                OccurredAt = at,
                SubjectPlatform = FactPlatform.VRChat,
                SubjectId = "usr_cid",
                Source = FactSource.AuditLog,
            },
            ct);

        var cookie = await host.SignedInAsync(ModbotPermissions.ViewAuditLog, ct);
        var before = await OnlyEntryAsync(host, cookie, ct);
        Assert.Null(before.Clip);

        using (var scope = host.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            context.ClipRequests.Add(new ClipRequest
            {
                FactId = before.Id,
                Action = ClipAction.Ban,
                SubjectId = "usr_cid",
                ModeratorUserId = Guid.NewGuid(),
                ActionAt = at,
                Status = ClipStatus.ClipsOff,
                CreatedAt = at,
            });

            await context.SaveChangesAsync(ct);
        }

        var after = await OnlyEntryAsync(host, cookie, ct);
        Assert.Equal(new AuditClip("ClipsOff", "Clips was off"), after.Clip);
    }
}
