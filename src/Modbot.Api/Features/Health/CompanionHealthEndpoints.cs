using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Auth;
using Modbot.Api.Features.Companion.HealthReports;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;

namespace Modbot.Api.Features.Health;

/// <summary>The Companions card on the Health page: every paired companion and how it says it is doing.</summary>
/// <param name="Now">The server's clock. Ages are worked out against it, not the browser's.</param>
/// <param name="Companions">One per companion that is not revoked, by person then newest report.</param>
public sealed record CompanionHealthList(DateTimeOffset Now, IReadOnlyList<CompanionHealthItem> Companions);

/// <summary>
/// One companion's health. Nothing here can hold a token, a hash, a path or an address: the device's
/// own id, its owner's name, the version and platform it reported in its request headers, and the
/// state words and reduced error lines it sent.
/// </summary>
/// <param name="LastHeard">When the server last heard a report. Null when it never has.</param>
/// <param name="QuietSince">When it was found quiet during an event and not heard from since. Null otherwise.</param>
public sealed record CompanionHealthItem(
    Guid DeviceId,
    string? Person,
    string Version,
    string Platform,
    DateTimeOffset? LastHeard,
    bool Paused,
    bool TurnedOff,
    bool Closing,
    string? LogReading,
    string? Clips,
    string? Microphone,
    bool MicrophoneMissing,
    string? Overlay,
    string? LiveLink,
    int Waiting,
    DateTimeOffset? QuietSince,
    IReadOnlyList<CompanionHealthLine> Errors);

/// <summary>One warning or error line, newest first in its list.</summary>
public sealed record CompanionHealthLine(
    DateTimeOffset At, string Level, string Area, string What, string Kind, int Times);

public static class CompanionHealthEndpoints
{
    /// <summary>How many error lines each companion shows.</summary>
    public const int ShownErrors = 20;

    public static IEndpointRouteBuilder MapCompanionHealth(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet("/api/health/companions", async (
                CompanionHealthMemory memory,
                ModbotContext db,
                IModbotClock clock,
                CancellationToken ct) => Results.Ok(await ReadAsync(memory, db, clock.UtcNow, ct)))
            .RequireAuthorization()
            .RequiresFlag(ModbotPermissions.ViewOperationalLog)
            .WithTags("Health")
            .WithName("GetCompanionHealth")
            // The Health page's own read: left out of the public API reference.
            .ExcludeFromDescription()
            .WithSummary("Get companion health")
            .WithDescription(
                "Every paired companion that is not revoked, with the last report it sent and its "
                + "recent warnings and errors. Needs View operational log.")
            .Produces<CompanionHealthList>()
            .Produces(StatusCodes.Status403Forbidden);

        return app;
    }

    public static async Task<CompanionHealthList> ReadAsync(
        CompanionHealthMemory memory, ModbotContext db, DateTimeOffset now, CancellationToken ct)
    {
        var devices = await db.CompanionDevices.AsNoTracking()
            .Where(d => d.RevokedAt == null)
            .Select(d => new { d.Id, d.CompanionVersion, d.Platform, d.IssuedToUserId })
            .ToListAsync(ct);

        var ids = devices.Select(d => d.Id).ToList();
        var ownerIds = devices.Select(d => d.IssuedToUserId).Distinct().ToList();

        var names = await db.Users.AsNoTracking()
            .Where(u => ownerIds.Contains(u.Id))
            .Select(u => new { u.Id, u.Username })
            .ToDictionaryAsync(u => u.Id, u => u.Username, ct);

        var rows = await db.CompanionHealth.AsNoTracking()
            .Where(h => ids.Contains(h.DeviceId))
            .ToDictionaryAsync(h => h.DeviceId, ct);

        var lines = (await db.CompanionErrors.AsNoTracking()
                .Where(e => ids.Contains(e.DeviceId))
                .OrderByDescending(e => e.At)
                .ThenByDescending(e => e.Id)
                .ToListAsync(ct))
            .GroupBy(e => e.DeviceId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<CompanionHealthLine>)g.Take(ShownErrors)
                    .Select(e => new CompanionHealthLine(e.At, e.Level, e.Area, e.What, e.Kind, e.Times))
                    .ToList());

        var items = devices
            .Select(d =>
            {
                var health = rows.TryGetValue(d.Id, out var row) ? memory.Newest(row) : null;
                var errors = lines.GetValueOrDefault(d.Id) ?? [];

                return new CompanionHealthItem(
                    d.Id,
                    names.GetValueOrDefault(d.IssuedToUserId),
                    d.CompanionVersion,
                    d.Platform,
                    health?.ReportedAt,
                    health?.Paused ?? false,
                    health?.TurnedOff ?? false,
                    health?.Closing ?? false,
                    health?.LogReading,
                    health?.Clips,
                    health?.Microphone,
                    health?.MicrophoneMissing ?? false,
                    health?.Overlay,
                    health?.LiveLink,
                    health?.Waiting ?? 0,
                    health?.QuietSince,
                    errors);
            })
            .OrderBy(i => i.Person, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(i => i.LastHeard)
            .ToList();

        return new CompanionHealthList(now, items);
    }
}
