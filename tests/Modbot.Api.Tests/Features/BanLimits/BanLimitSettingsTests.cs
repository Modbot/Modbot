using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Analytics.BanLimits;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.BanLimits;

/// <summary>
/// Settings → Ban limits through the API: who may read and change it, that a change is written in
/// the audit log, and that a locked person can be unlocked by somebody else but never by themselves.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class BanLimitSettingsTests
{
    private const string Route = "/api/settings/ban-limits";

    private readonly PostgresFixture _db;

    public BanLimitSettingsTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ApiTestHost> StartAsync()
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);

        await using (var context = _db.NewContext())
        {
            await context.BanLimitBans.ExecuteDeleteAsync(Ct);
            await context.BanLimitPeople.ExecuteDeleteAsync(Ct);
        }

        return await ApiTestHost.StartAsync(_db, configure: services => services.AddScoped<BanLimiter>());
    }

    /// <summary>Puts a person at the hourly limit and has the 11th ban refused, so they are locked.</summary>
    private static async Task LockAsync(ApiTestHost host, ModbotUser person)
    {
        using var scope = host.Services.CreateScope();
        var limiter = scope.ServiceProvider.GetRequiredService<BanLimiter>();
        var who = new BanLimitWho(person.Id, null, null, person.Username);

        for (var i = 0; i < 10; i++)
            Assert.True((await limiter.ReserveAsync(who, $"ban-{person.Id}-{i}", "modbot", Ct)).Allowed);

        Assert.False((await limiter.ReserveAsync(who, $"ban-{person.Id}-refused", "modbot", Ct)).Allowed);
    }

    private static Task<HttpResponseMessage> UnlockAsync(ApiTestHost host, string cookie, string personKey)
        => host.SendJsonAsync(HttpMethod.Post, $"{Route}/unlock", new { personKey }, cookie, Ct);

    [Fact]
    public async Task TheDefaultsAreTenAnHourAndThirtyADay_OnAndWithTheRoleSwitchOff()
    {
        await using var host = await StartAsync();
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        var response = await host.SendJsonAsync(HttpMethod.Get, Route, null, cookie, Ct);
        var body = await ApiTestHost.BodyOf(response, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(body.GetProperty("on").GetBoolean());
        Assert.Equal(10, body.GetProperty("perHour").GetInt32());
        Assert.Equal(30, body.GetProperty("perDay").GetInt32());
        Assert.False(body.GetProperty("removesRoles").GetBoolean());
        Assert.Equal(0, body.GetProperty("locked").GetArrayLength());
    }

    [Fact]
    public async Task WithoutManageSettings_EveryBanLimitRouteIs403()
    {
        await using var host = await StartAsync();
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.Ban | ModbotPermissions.ViewAuditLog, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendJsonAsync(HttpMethod.Get, Route, null, cookie, Ct)).StatusCode);

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await host.SendJsonAsync(
                HttpMethod.Put, Route, new { on = true, perHour = 5, perDay = 20, channelId = (string?)null, removesRoles = false }, cookie, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await UnlockAsync(host, cookie, "modbot:x")).StatusCode);
    }

    [Fact]
    public async Task ChangingTheLimitsIsSavedAndWrittenInTheAuditLogWithTheOldAndNewValue()
    {
        await using var host = await StartAsync();
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        var response = await host.SendJsonAsync(
            HttpMethod.Put, Route, new { on = true, perHour = 5, perDay = 20, channelId = "chan_staff", removesRoles = true }, cookie, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var context = _db.NewContext();
        var settings = await context.Settings.AsNoTracking().SingleAsync(s => s.Id == 1, Ct);
        Assert.Equal(5, settings.BanLimitsPerHour);
        Assert.Equal(20, settings.BanLimitsPerDay);
        Assert.Equal("chan_staff", settings.BanLimitsChannelId);
        Assert.True(settings.BanLimitsRemovesRoles);

        var entry = (await context.Events.AsNoTracking()
                .Where(e => e.Type == FactType.SettingsChanged)
                .ToListAsync(Ct))
            .Select(ApiTestHost.DataOf)
            .Single(data => data.GetProperty("setting").GetString() == "banLimits");

        var changed = entry.GetProperty("changed");
        Assert.Equal(10, changed.GetProperty("perHour").GetProperty("old").GetInt32());
        Assert.Equal(5, changed.GetProperty("perHour").GetProperty("new").GetInt32());
        Assert.Equal(30, changed.GetProperty("perDay").GetProperty("old").GetInt32());
        Assert.Equal(20, changed.GetProperty("perDay").GetProperty("new").GetInt32());
        Assert.True(changed.GetProperty("removesRoles").GetProperty("new").GetBoolean());
        Assert.False(changed.TryGetProperty("on", out _));
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(10, 0)]
    [InlineData(1001, 30)]
    public async Task ALimitOutsideOneToAThousandIsRefused(int perHour, int perDay)
    {
        await using var host = await StartAsync();
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        var response = await host.SendJsonAsync(
            HttpMethod.Put, Route, new { on = true, perHour, perDay, channelId = (string?)null, removesRoles = false }, cookie, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        await using var context = _db.NewContext();
        Assert.Equal(10, (await context.GetSettingsAsync(Ct)).BanLimitsPerHour);
    }

    [Fact]
    public async Task ALockedPersonCannotUnlockThemselves_ButAnotherPersonWithSettingsAccessCan()
    {
        await using var host = await StartAsync();
        var (alice, aliceCookie) = await host.SignedInAsync(ModbotPermissions.Ban | ModbotPermissions.ManageSettings, Ct);
        var (_, bobCookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);
        await LockAsync(host, alice);

        var key = BanLimitPeople.ModbotKey(alice.Id);

        var listed = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, Route, null, bobCookie, Ct), Ct);
        Assert.Equal(key, Assert.Single(listed.GetProperty("locked").EnumerateArray()).GetProperty("personKey").GetString());

        var self = await UnlockAsync(host, aliceCookie, key);
        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        Assert.Empty(await host.FactsAsync(FactType.BanLimitUnlocked, key, Ct));

        var other = await UnlockAsync(host, bobCookie, key);
        Assert.Equal(HttpStatusCode.NoContent, other.StatusCode);
        Assert.Single(await host.FactsAsync(FactType.BanLimitUnlocked, key, Ct));

        var after = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, Route, null, bobCookie, Ct), Ct);
        Assert.Equal(0, after.GetProperty("locked").GetArrayLength());
    }

    [Fact]
    public async Task UnlockingSomebodyWhoIsNotLocked_Is409_AndNoPersonIsA400()
    {
        await using var host = await StartAsync();
        var (alice, _) = await host.SignedInAsync(ModbotPermissions.Ban, Ct);
        var (_, bobCookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        Assert.Equal(HttpStatusCode.Conflict, (await UnlockAsync(host, bobCookie, BanLimitPeople.ModbotKey(alice.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UnlockAsync(host, bobCookie, " ")).StatusCode);
    }

    [Fact]
    public async Task RaisingTheLimitAbovePeopleCountEndsTheirLockAtOnce()
    {
        await using var host = await StartAsync();
        var (alice, _) = await host.SignedInAsync(ModbotPermissions.Ban, Ct);
        var (_, bobCookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);
        await LockAsync(host, alice);

        var raised = await host.SendJsonAsync(
            HttpMethod.Put, Route, new { on = true, perHour = 11, perDay = 30, channelId = (string?)null, removesRoles = false }, bobCookie, Ct);

        var body = await ApiTestHost.BodyOf(raised, Ct);
        Assert.Equal(0, body.GetProperty("locked").GetArrayLength());
    }
}
