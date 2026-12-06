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

    [Fact]
    public async Task ACompanionThatDidNotAnswerSaysWhetherTheRequestReachedThePC()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(ct);

        var at = host.Clock.UtcNow.AddMinutes(-30);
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
        var entry = await OnlyEntryAsync(host, cookie, ct);

        using (var scope = host.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            context.ClipRequests.Add(new ClipRequest
            {
                FactId = entry.Id,
                Action = ClipAction.Ban,
                SubjectId = "usr_cid",
                ModeratorUserId = Guid.NewGuid(),
                ActionAt = at,
                Status = ClipStatus.DidNotAnswer,
                CreatedAt = at,
                RequestedAt = ClipStatusLabels.DeliveryRecordedFrom,
            });

            await context.SaveChangesAsync(ct);
        }

        var never = await OnlyEntryAsync(host, cookie, ct);
        Assert.Equal(new AuditClip("DidNotAnswer", "Companion didn't answer", "Never reached the PC"), never.Clip);

        using (var scope = host.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            var row = context.ClipRequests.Single(r => r.FactId == entry.Id);
            row.DeliveredAt = ClipStatusLabels.DeliveryRecordedFrom.AddMinutes(1);
            await context.SaveChangesAsync(ct);
        }

        var reached = await OnlyEntryAsync(host, cookie, ct);
        Assert.Equal(new AuditClip("DidNotAnswer", "Companion didn't answer", "Reached the PC, no answer"), reached.Clip);

        // A request made before delivery was recorded has no delivery time to read.
        using (var scope = host.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            var row = context.ClipRequests.Single(r => r.FactId == entry.Id);
            row.DeliveredAt = null;
            row.RequestedAt = ClipStatusLabels.DeliveryRecordedFrom.AddMinutes(-1);
            await context.SaveChangesAsync(ct);
        }

        var old = await OnlyEntryAsync(host, cookie, ct);
        Assert.Equal(new AuditClip("DidNotAnswer", "Companion didn't answer"), old.Clip);
    }

    [Fact]
    public async Task ABanPressedInModbotCarriesItsResultOnTheLinkedEntry()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(ct);

        var at = host.Clock.UtcNow.AddMinutes(-5);
        var moderator = Guid.NewGuid();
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
        await host.WriteFactAsync(
            new FactRecord
            {
                Type = FactType.ActionBan,
                OccurredAt = at.AddSeconds(1),
                SubjectPlatform = FactPlatform.VRChat,
                SubjectId = "usr_cid",
                ActorPlatform = FactPlatform.Modbot,
                ActorId = moderator.ToString(),
                Source = FactSource.Manual,
            },
            ct);

        var cookie = await host.SignedInAsync(ModbotPermissions.ViewAuditLog, ct);
        var before = await OnlyEntryAsync(host, cookie, ct);
        var pressed = Assert.Single(before.Linked ?? []);
        Assert.Equal(FactType.ActionBan, pressed.Type);
        Assert.Null(pressed.Clip);

        using (var scope = host.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            context.ClipRequests.Add(new ClipRequest
            {
                FactId = pressed.Id,
                Action = ClipAction.Ban,
                SubjectId = "usr_cid",
                ModeratorUserId = moderator,
                ActionAt = at.AddSeconds(1),
                Status = ClipStatus.Attached,
                CreatedAt = at.AddSeconds(1),
            });

            await context.SaveChangesAsync(ct);
        }

        var after = await OnlyEntryAsync(host, cookie, ct);
        Assert.Null(after.Clip);
        var linked = Assert.Single(after.Linked ?? []);
        Assert.Equal(new AuditClip("Attached", "Clip attached"), linked.Clip);
    }
}
