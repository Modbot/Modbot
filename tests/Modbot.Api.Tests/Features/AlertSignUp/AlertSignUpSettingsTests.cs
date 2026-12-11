using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.AlertSignUp;
using Modbot.Api.Tests.Features.Audit;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.AlertSignUp;

/// <summary>
/// The alert sign-up in settings: saved only by somebody who can change settings, refusing roles an
/// alert may not give (dangerous, bot-owned, @everyone, unread, missing), duplicates, bad names and
/// more than 25 alerts, and keeping a saved alert's row when the list is saved again.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class AlertSignUpSettingsTests
{
    private const string Guild = "700";
    private const string Red = "811";
    private const string Admin = "812";
    private const string Bot = "813";
    private const string Unread = "814";
    private const string Blue = "815";

    private const string Path = "/api/settings/alert-sign-up";

    private const long Community = (1L << 10) | (1L << 11);
    private const long Administrator = 1L << 3;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly PostgresFixture _db;

    public AlertSignUpSettingsTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(ReadSurfaceTestHost Host, string Cookie)> StartAsync(PostgresFixture db)
    {
        var host = await ReadSurfaceTestHost.StartAsync(db);
        await host.ResetAsync(Ct);

        using (var scope = host.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            var settings = await context.GetSettingsAsync(Ct);
            settings.DiscordGuildId = Guild;

            var at = host.Clock.UtcNow;

            context.DiscordRoles.AddRange(
                Role(Red, "Red", Community, at),
                Role(Blue, "Blue", Community, at),
                Role(Admin, "Boss", Community | Administrator, at),
                Role(Bot, "Some bot", Community, at, managed: true),
                Role(Unread, "New", null, at),
                Role(Guild, "@everyone", 0, at, everyone: true));

            for (var i = 0; i < 26; i++)
                context.DiscordRoles.Add(Role((2000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), $"Colour {i}", Community, at));

            await context.SaveChangesAsync(Ct);
        }

        var cookie = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);
        return (host, cookie);
    }

    private static DiscordRole Role(string id, string name, long? permissions, DateTimeOffset at, bool managed = false, bool everyone = false) => new()
    {
        RoleId = id,
        GuildId = Guild,
        Name = name,
        Permissions = permissions,
        Managed = managed,
        Everyone = everyone,
        BotCanAssign = !managed && !everyone,
        FirstSeenAt = at,
        UpdatedAt = at,
    };

    private static object Body(params (string Name, string RoleId)[] alerts)
        => new { alerts = alerts.Select(a => new { name = a.Name, roleId = a.RoleId }).ToArray() };

    private static async Task<AlertSignUpSettings> ReadAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<AlertSignUpSettings>(Json, Ct))!;
    }

    private static async Task<string> ErrorAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Json, Ct)).GetProperty("error").GetString() ?? string.Empty;
    }

    [Fact]
    public async Task TheAlerts_AreSavedAndListedInTheOrderGiven()
    {
        var (host, cookie) = await StartAsync(_db);
        await using var _ = host;

        var saved = await ReadAsync(await host.PutJsonAsync(Path, Body(("Movie night", Blue), ("Game night", Red)), cookie, Ct));

        Assert.Equal(["Movie night", "Game night"], saved.Alerts.Select(a => a.Name));
        Assert.Equal([Blue, Red], saved.Alerts.Select(a => a.RoleId));
        Assert.Equal(25, saved.MostAlerts);
        Assert.Equal(80, saved.MostNameLength);

        var list = await host.GetJsonAsync<AlertSignUpSettings>(Path, cookie, Ct);
        Assert.Equal([Blue, Red], list.Alerts.Select(a => a.RoleId));
    }

    [Fact]
    public async Task ARole_WithADangerousPermission_ABotOwnedRole_Everyone_AnUnreadRole_AndAMissingRole_AreRefused()
    {
        var (host, cookie) = await StartAsync(_db);
        await using var _ = host;

        foreach (var role in new[] { Admin, Bot, Guild, Unread, "99999" })
            Assert.False(string.IsNullOrWhiteSpace(await ErrorAsync(await host.PutJsonAsync(Path, Body(("Alert", role)), cookie, Ct))), role);

        Assert.Contains("Boss", await ErrorAsync(await host.PutJsonAsync(Path, Body(("Alert", Admin)), cookie, Ct)));

        Assert.Empty((await host.GetJsonAsync<AlertSignUpSettings>(Path, cookie, Ct)).Alerts);
    }

    [Fact]
    public async Task ARoleTwice_IsRefused()
    {
        var (host, cookie) = await StartAsync(_db);
        await using var _ = host;

        await ErrorAsync(await host.PutJsonAsync(Path, Body(("One", Red), ("Two", Red)), cookie, Ct));

        Assert.Empty((await host.GetJsonAsync<AlertSignUpSettings>(Path, cookie, Ct)).Alerts);
    }

    [Fact]
    public async Task MoreThanTwentyFiveAlerts_AreRefused_AndTwentyFiveAreSaved()
    {
        var (host, cookie) = await StartAsync(_db);
        await using var _ = host;

        var alerts = Enumerable.Range(0, 26)
            .Select(i => ($"Colour {i}", (2000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .ToArray();

        Assert.Contains("25", await ErrorAsync(await host.PutJsonAsync(Path, Body(alerts), cookie, Ct)));

        var saved = await ReadAsync(await host.PutJsonAsync(Path, Body(alerts.Take(25).ToArray()), cookie, Ct));
        Assert.Equal(25, saved.Alerts.Count);
    }

    [Fact]
    public async Task AnEmptyName_AndANameOverEightyCharacters_AreRefused()
    {
        var (host, cookie) = await StartAsync(_db);
        await using var _ = host;

        await ErrorAsync(await host.PutJsonAsync(Path, Body(("   ", Red)), cookie, Ct));
        await ErrorAsync(await host.PutJsonAsync(Path, Body((new string('a', 81), Red)), cookie, Ct));

        var ok = await host.PutJsonAsync(Path, Body((new string('a', 80), Red)), cookie, Ct);
        Assert.True(ok.IsSuccessStatusCode);
    }

    [Fact]
    public async Task SavingAgain_KeepsTheRowOfAnAlertWithTheSameRole()
    {
        var (host, cookie) = await StartAsync(_db);
        await using var _ = host;

        await ReadAsync(await host.PutJsonAsync(Path, Body(("Game night", Red), ("Movie night", Blue)), cookie, Ct));
        var before = await IdsByRoleAsync(host);

        var saved = await ReadAsync(await host.PutJsonAsync(Path, Body(("Movies", Blue), ("Game night", Red)), cookie, Ct));
        var after = await IdsByRoleAsync(host);

        Assert.Equal([Blue, Red], saved.Alerts.Select(a => a.RoleId));
        Assert.Equal("Movies", saved.Alerts[0].Name);
        Assert.Equal(before[Red], after[Red]);
        Assert.Equal(before[Blue], after[Blue]);

        await ReadAsync(await host.PutJsonAsync(Path, Body(("Movies", Blue)), cookie, Ct));
        Assert.Equal([Blue], (await IdsByRoleAsync(host)).Keys);
    }

    [Fact]
    public async Task SomebodyWithoutTheSettingsPermission_IsTurnedAway()
    {
        var (host, _) = await StartAsync(_db);
        await using var _ = host;
        var viewer = await host.SignedInAsync(ModbotPermissions.ViewAuditLog | ModbotPermissions.ViewMembers, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, (await host.GetAsync(Path, viewer, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.PutJsonAsync(Path, Body(("Alert", Red)), viewer, Ct)).StatusCode);
    }

    private static async Task<Dictionary<string, Guid>> IdsByRoleAsync(ReadSurfaceTestHost host)
    {
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        return await context.EventAlertOptions.AsNoTracking().ToDictionaryAsync(o => o.RoleId, o => o.Id, Ct);
    }
}
