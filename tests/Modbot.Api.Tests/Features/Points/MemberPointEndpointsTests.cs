using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.Points;
using Modbot.Api.Tests.Features.Audit;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Points;

/// <summary>
/// The points staff see: a person's total with the awards behind it, the list of everybody's totals, and
/// that both need See profiles and nothing else opens them.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class MemberPointEndpointsTests
{
    private const string List = "/api/points";
    private const string Person = "/api/points/person?person=";

    private static readonly DateTimeOffset Day = new(2026, 11, 20, 20, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture _db;

    public MemberPointEndpointsTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SeedAsync(ReadSurfaceTestHost host)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();

        await db.MemberPoints.ExecuteDeleteAsync(Ct);

        var friday = Guid.CreateVersion7();
        var sunday = Guid.CreateVersion7();

        db.VRChatUsers.Add(new VRChatUser { UserId = "usr_ada", DisplayName = "Ada", FirstSeenAt = Day, LastSeenAt = Day });

        db.MemberPoints.AddRange(
            Award("usr_ada", friday, Day, 2, "Came to Friday games night"),
            Award("usr_ada", sunday, Day.AddDays(2), 2, "Came to Sunday movies"),
            Award("usr_ben", friday, Day, 2, "Came to Friday games night"));

        await db.SaveChangesAsync(Ct);
    }

    private static MemberPoint Award(string userId, Guid eventId, DateTimeOffset at, int points, string reason)
        => new()
        {
            UserId = userId,
            EventId = eventId,
            OccurrenceStartsAt = at,
            Points = points,
            Reason = reason,
            AwardedAt = at.AddHours(3),
        };

    [Fact]
    public async Task APersonsPoints_AreTheirTotalAndTheAwardsBehindIt_NewestFirst()
    {
        await using var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(Ct);
        await SeedAsync(host);
        var cookie = await host.SignedInAsync(ModbotPermissions.ViewProfile, Ct);

        var points = await host.GetJsonAsync<PersonPointsResponse>(Person + "usr_ada", cookie, Ct);

        Assert.Equal(4, points.Total);
        Assert.Equal(2, points.Awards);
        Assert.Equal(["Came to Sunday movies", "Came to Friday games night"], points.Latest.Select(a => a.Reason));
        Assert.Equal(Day.AddDays(2), points.Latest[0].OccurrenceStartsAt);
    }

    [Fact]
    public async Task APersonWithNoAwards_HasNoPoints()
    {
        await using var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(Ct);
        await SeedAsync(host);
        var cookie = await host.SignedInAsync(ModbotPermissions.ViewProfile, Ct);

        var points = await host.GetJsonAsync<PersonPointsResponse>(Person + "usr_nobody", cookie, Ct);

        Assert.Equal(0, points.Total);
        Assert.Equal(0, points.Awards);
        Assert.Empty(points.Latest);
    }

    [Fact]
    public async Task TheList_HasEveryoneWithPoints_MostFirst_WithTheNameModbotHolds()
    {
        await using var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(Ct);
        await SeedAsync(host);
        var cookie = await host.SignedInAsync(ModbotPermissions.ViewProfile, Ct);

        var list = await host.GetJsonAsync<PointsList>(List, cookie, Ct);

        Assert.Equal(2, list.Count);
        Assert.Equal(["usr_ada", "usr_ben"], list.People.Select(p => p.UserId));

        var ada = list.People[0];
        Assert.Equal("Ada", ada.Name);
        Assert.Equal(4, ada.Total);
        Assert.Equal(2, ada.Awards);
        Assert.Equal(Day.AddDays(2), ada.LastAt);

        Assert.Null(list.People[1].Name);
        Assert.Equal(2, list.People[1].Total);
    }

    [Fact]
    public async Task NoOneWithPoints_GivesAnEmptyList()
    {
        await using var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(Ct);

        using (var scope = host.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ModbotContext>().MemberPoints.ExecuteDeleteAsync(Ct);

        var cookie = await host.SignedInAsync(ModbotPermissions.ViewProfile, Ct);

        var list = await host.GetJsonAsync<PointsList>(List, cookie, Ct);

        Assert.Equal(0, list.Count);
        Assert.Empty(list.People);
    }

    [Fact]
    public async Task APersonIsRequired()
    {
        await using var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(Ct);
        var cookie = await host.SignedInAsync(ModbotPermissions.ViewProfile, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, (await host.GetAsync("/api/points/person", cookie, Ct)).StatusCode);
    }

    [Fact]
    public async Task SomebodyWithoutSeeProfiles_IsTurnedAway_OnBothReads()
    {
        await using var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(Ct);
        await SeedAsync(host);

        var others = await host.SignedInAsync(
            ModbotPermissions.ViewMembers | ModbotPermissions.ViewAuditLog | ModbotPermissions.ViewAnalytics, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, (await host.GetAsync(List, others, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.GetAsync(Person + "usr_ada", others, Ct)).StatusCode);
    }
}
