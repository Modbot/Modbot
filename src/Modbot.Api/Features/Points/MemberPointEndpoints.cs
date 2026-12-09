using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Auth;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Points;

/// <summary>One award on the ledger.</summary>
/// <param name="OccurrenceStartsAt">The date of the event the award is for.</param>
/// <param name="Points">How many points it gave.</param>
/// <param name="Reason">Why, in plain words.</param>
public sealed record PointAward(DateTimeOffset OccurrenceStartsAt, int Points, string Reason);

/// <summary>One person's points, for the profile.</summary>
/// <param name="Total">All the points they have earned.</param>
/// <param name="Awards">How many awards that is.</param>
/// <param name="Latest">The latest awards, newest first.</param>
public sealed record PersonPointsResponse(int Total, int Awards, IReadOnlyList<PointAward> Latest);

/// <summary>One person's row on the list of totals.</summary>
/// <param name="UserId">Their VRChat user id.</param>
/// <param name="Name">Their name, or null when Modbot has none.</param>
/// <param name="Total">All the points they have earned.</param>
/// <param name="Awards">How many awards that is.</param>
/// <param name="LastAt">The date of the latest event they earned points for.</param>
public sealed record PointsRow(string UserId, string? Name, int Total, int Awards, DateTimeOffset LastAt);

/// <summary>The list of totals.</summary>
/// <param name="People">Everyone with points, most points first.</param>
/// <param name="Count">How many people have points, which can be more than the rows.</param>
public sealed record PointsList(IReadOnlyList<PointsRow> People, int Count);

/// <summary>
/// The points people earn for coming to events, for staff: one person's total with the awards behind it,
/// and a list of everybody's totals. Both need See profiles, and there is no member-facing read.
/// </summary>
public static class MemberPointEndpoints
{
    /// <summary>The most awards one person's read carries.</summary>
    public const int LatestAwards = 10;

    /// <summary>The most people the list carries.</summary>
    public const int MostPeople = 500;

    public static IEndpointRouteBuilder MapMemberPoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/points").WithTags("Points").RequireAuthorization();

        group.MapGet("/", async ([FromServices] ModbotContext db, CancellationToken ct)
                => Results.Ok(await ListAsync(db, ct)))
            .RequiresFlag(ModbotPermissions.ViewProfile)
            .WithName("ListMemberPoints")
            .WithSummary("List everybody's points")
            .WithDescription(
                "Each VRChat user's total points for coming to calendar events, most first, with how many "
                + "awards that is and the date of the latest. Carries at most 500 people; `count` is how many "
                + "have points. Staff only: needs See profiles.")
            .Produces<PointsList>()
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/person", async (
                [FromQuery] string? person,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                if (string.IsNullOrWhiteSpace(person))
                    return Results.BadRequest(new { error = "person is required." });

                return Results.Ok(await ReadAsync(db, person.Trim(), ct));
            })
            .RequiresFlag(ModbotPermissions.ViewProfile)
            .WithName("GetPersonPoints")
            .WithSummary("Get a person's points")
            .WithDescription(
                "One VRChat user's total points for coming to calendar events, how many awards that is, and "
                + "the latest ten with the date of the event and the reason. Staff only: needs See profiles.")
            .Produces<PersonPointsResponse>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        return app;
    }

    public static async Task<PersonPointsResponse> ReadAsync(ModbotContext db, string userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        var mine = db.MemberPoints.AsNoTracking().Where(p => p.UserId == userId);

        var total = await mine.SumAsync(p => p.Points, ct);
        var awards = await mine.CountAsync(ct);

        var latest = awards == 0
            ? []
            : await mine
                .OrderByDescending(p => p.OccurrenceStartsAt)
                .ThenBy(p => p.EventId)
                .Take(LatestAwards)
                .Select(p => new PointAward(p.OccurrenceStartsAt, p.Points, p.Reason))
                .ToListAsync(ct);

        return new PersonPointsResponse(total, awards, latest);
    }

    public static async Task<PointsList> ListAsync(ModbotContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        var totals = await db.MemberPoints.AsNoTracking()
            .GroupBy(p => p.UserId)
            .Select(g => new
            {
                UserId = g.Key,
                Total = g.Sum(p => p.Points),
                Awards = g.Count(),
                LastAt = g.Max(p => p.OccurrenceStartsAt),
            })
            .OrderByDescending(t => t.Total)
            .ThenByDescending(t => t.LastAt)
            .ThenBy(t => t.UserId)
            .Take(MostPeople)
            .ToListAsync(ct);

        var ids = totals.Select(t => t.UserId).ToList();

        var names = ids.Count == 0
            ? new Dictionary<string, string>()
            : (await db.VRChatUsers.AsNoTracking()
                .Where(u => ids.Contains(u.UserId) && u.DisplayName != null)
                .Select(u => new { u.UserId, u.DisplayName })
                .ToListAsync(ct))
                .ToDictionary(u => u.UserId, u => u.DisplayName!, StringComparer.Ordinal);

        var count = await db.MemberPoints.AsNoTracking().Select(p => p.UserId).Distinct().CountAsync(ct);

        return new PointsList(
            totals.Select(t => new PointsRow(t.UserId, names.GetValueOrDefault(t.UserId), t.Total, t.Awards, t.LastAt)).ToList(),
            count);
    }
}
