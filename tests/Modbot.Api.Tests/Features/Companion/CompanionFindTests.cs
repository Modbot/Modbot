using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Companion;

/// <summary>
/// Find on the companion's panel: people by a piece of their name, for a device whose owner may see
/// members. Written, not run (Docker needed).
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CompanionFindTests(PostgresFixture db)
{
    private const string Group = "grp_cats";

    private static readonly DateTimeOffset Noon = new(2026, 9, 12, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<CompanionApiTestHost> StartAsync()
    {
        await CompanionApiTestHost.ResetAsync(db, Ct);
        var host = await CompanionApiTestHost.StartAsync(db);
        await host.ConfigureGroupAsync(db, Group, Ct);

        await using var context = db.NewContext();
        foreach (var (id, name, seen) in new[]
        {
            ("usr_1", "Nightfox", Noon.AddMinutes(-10)),
            ("usr_2", "Little Fox", Noon.AddMinutes(-1)),
            ("usr_3", "Foxglove", Noon.AddMinutes(-30)),
            ("usr_4", "Rin", Noon),
        })
        {
            context.VRChatUsers.Add(new VRChatUser
            {
                UserId = id,
                DisplayName = name,
                RawProfile = "{}",
                FirstSeenAt = Noon.AddDays(-1),
                LastSeenAt = seen,
            });
        }

        await context.SaveChangesAsync(Ct);

        return host;
    }

    private static async Task<HttpResponseMessage> FindAsync(CompanionApiTestHost host, string? token, string query)
    {
        using var request = host.WithToken(HttpMethod.Get, $"/api/v1/companion/find?q={Uri.EscapeDataString(query)}", token);

        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<List<string>> IdsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        return [.. body.GetProperty("people").EnumerateArray().Select(p => p.GetProperty("subjectId").GetString()!)];
    }

    [Fact]
    public async Task APieceOfAName_FindsEveryoneWhoseNameHoldsIt_NamesBeginningWithItFirst()
    {
        await using var host = await StartAsync();
        var owner = await host.CreateOwnerAsync(ModbotPermissions.PairCompanion | ModbotPermissions.ViewMembers, Ct);
        var (token, _) = await host.PairDeviceToAsync(owner.Id, Ct);

        var ids = await IdsAsync(await FindAsync(host, token, "fox"));

        // Foxglove begins with it; Little Fox was seen more recently than Nightfox.
        Assert.Equal(["usr_3", "usr_2", "usr_1"], ids);
    }

    [Fact]
    public async Task AnOwnerWithoutSeeMembers_GetsAnEmptyList()
    {
        await using var host = await StartAsync();
        var owner = await host.CreateOwnerAsync(ModbotPermissions.PairCompanion, Ct);
        var (token, _) = await host.PairDeviceToAsync(owner.Id, Ct);

        Assert.Empty(await IdsAsync(await FindAsync(host, token, "fox")));
    }

    [Fact]
    public async Task AnEmptyQuery_GetsAnEmptyList()
    {
        await using var host = await StartAsync();
        var owner = await host.CreateOwnerAsync(ModbotPermissions.PairCompanion | ModbotPermissions.ViewMembers, Ct);
        var (token, _) = await host.PairDeviceToAsync(owner.Id, Ct);

        Assert.Empty(await IdsAsync(await FindAsync(host, token, "  ")));
    }

    [Fact]
    public async Task ALimit_CutsTheList()
    {
        await using var host = await StartAsync();
        var owner = await host.CreateOwnerAsync(ModbotPermissions.PairCompanion | ModbotPermissions.ViewMembers, Ct);
        var (token, _) = await host.PairDeviceToAsync(owner.Id, Ct);

        using var request = host.WithToken(HttpMethod.Get, "/api/v1/companion/find?q=fox&limit=2", token);

        Assert.Equal(2, (await IdsAsync(await host.Client.SendAsync(request, Ct))).Count);
    }

    [Fact]
    public async Task NoToken_IsRefused()
    {
        await using var host = await StartAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await FindAsync(host, null, "fox")).StatusCode);
    }

    [Fact]
    public async Task TextLongerThanAHundredCharacters_IsCutNotRefused()
    {
        await using var host = await StartAsync();
        var owner = await host.CreateOwnerAsync(ModbotPermissions.PairCompanion | ModbotPermissions.ViewMembers, Ct);
        var (token, _) = await host.PairDeviceToAsync(owner.Id, Ct);

        var name = new string('a', 100);

        await using (var context = db.NewContext())
        {
            context.VRChatUsers.Add(new VRChatUser
            {
                UserId = "usr_long",
                DisplayName = name,
                RawProfile = "{}",
                FirstSeenAt = Noon.AddDays(-1),
                LastSeenAt = Noon,
            });
            await context.SaveChangesAsync(Ct);
        }

        var ids = await IdsAsync(await FindAsync(host, token, name + new string('b', 50)));

        Assert.Equal(["usr_long"], ids);
    }
}
