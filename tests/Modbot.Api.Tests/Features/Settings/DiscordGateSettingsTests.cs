using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.Settings;
using Modbot.Core.Captcha;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Settings;

/// <summary>
/// Changing the join gate's removal time never puts anybody past the deadline at once (join gate
/// design §6): everybody waiting goes back to no later than halfway and is warned again.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class DiscordGateSettingsTests
{
    private readonly PostgresFixture _db;

    public DiscordGateSettingsTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset At = new(2026, 10, 2, 12, 0, 0, TimeSpan.Zero);

    private async Task<Guid> AddAsync(int minutesCounted, bool warned, bool closed = false)
    {
        await using var context = _db.NewContext();

        var entry = new DiscordGateEntry
        {
            GuildId = "700",
            DiscordUserId = Guid.NewGuid().ToString("n"),
            DiscordUsername = "newcomer",
            JoinedAt = At,
            MinutesCounted = minutesCounted,
            WarnedAt = warned ? At : null,
            ClosedAt = closed ? At : null,
            Outcome = closed ? DiscordGateOutcomes.Passed : null,
        };

        context.DiscordGateEntries.Add(entry);
        await context.SaveChangesAsync(Ct);
        return entry.Id;
    }

    private async Task<DiscordGateEntry> ReadAsync(Guid id)
    {
        await using var context = _db.NewContext();
        return await context.DiscordGateEntries.AsNoTracking().FirstAsync(e => e.Id == id, Ct);
    }

    private const string Path = "/api/settings/discord-gate";

    private static object Update(
        bool? needsCaptcha = null,
        string? turnstileSiteKey = null,
        string? turnstileSecret = null,
        int? removeAfterMinutes = null,
        string mode = "off")
        => new
        {
            mode,
            memberRoleId = mode == "off" ? null : "800",
            needsLink = false,
            needsEighteenPlus = false,
            removeAfterMinutes,
            holdOnSpike = false,
            pauseInvites = false,
            needsCaptcha,
            turnstileSiteKey,
            turnstileSecret,
        };

    private static async Task SetPublicAddressAsync(ApiTestHost host, string? address)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        (await db.GetSettingsAsync(Ct)).PublicAddress = address;
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [InlineData(null, "turnstile-secret", "https://modbot.example.com")]
    [InlineData("site-key", null, "https://modbot.example.com")]
    [InlineData("site-key", "turnstile-secret", null)]
    public async Task TheCaptchaStep_IsRefusedWithoutBothKeysAndThePublicAddress(
        string? siteKey, string? secret, string? publicAddress)
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);
        await ApiTestHost.AcceptOutsideAccessAsync(_db, Ct);
        await using var host = await ApiTestHost.StartAsync(_db);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);
        await SetPublicAddressAsync(host, publicAddress);

        var response = await host.SendJsonAsync(
            HttpMethod.Put, Path, Update(true, siteKey, secret, mode: "watch"), cookie, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct), Ct);
        Assert.False(body.GetProperty("needsCaptcha").GetBoolean());
        Assert.False(body.GetProperty("turnstileSecretStored").GetBoolean());
    }

    [Fact]
    public async Task AGateThatIsOff_SavesTheCaptchaStepWithoutKeys_AndCannotThenBeTurnedOn()
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);
        await ApiTestHost.AcceptOutsideAccessAsync(_db, Ct);
        await using var host = await ApiTestHost.StartAsync(_db);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);
        await SetPublicAddressAsync(host, null);

        var saved = await host.SendJsonAsync(HttpMethod.Put, Path, Update(true), cookie, Ct);

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var watched = await host.SendJsonAsync(HttpMethod.Put, Path, Update(mode: "watch"), cookie, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, watched.StatusCode);
    }

    [Fact]
    public async Task TheTurnstileSecret_IsNeverReturned_AndIsKeptWhenLeftOut()
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);
        await ApiTestHost.AcceptOutsideAccessAsync(_db, Ct);
        await using var host = await ApiTestHost.StartAsync(_db);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);
        await SetPublicAddressAsync(host, "https://modbot.example.com");

        var response = await host.SendJsonAsync(
            HttpMethod.Put, Path, Update(true, "site-key", "turnstile-secret"), cookie, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("turnstile-secret", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // A save that says nothing about the captcha keeps all of it.
        await host.SendJsonAsync(HttpMethod.Put, Path, Update(), cookie, Ct);

        var body = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct), Ct);
        Assert.True(body.GetProperty("needsCaptcha").GetBoolean());
        Assert.Equal("site-key", body.GetProperty("turnstileSiteKey").GetString());
        Assert.True(body.GetProperty("turnstileSecretStored").GetBoolean());

        await using var context = _db.NewContext();
        var stored = await context.Settings.AsNoTracking().SingleAsync(s => s.Id == 1, Ct);
        Assert.NotNull(stored.DiscordGateTurnstileSecretEncrypted);
        Assert.NotEqual("turnstile-secret", stored.DiscordGateTurnstileSecretEncrypted);

        // Clearing the site key while the step is on is refused.
        var cleared = await host.SendJsonAsync(
            HttpMethod.Put, Path, Update(turnstileSiteKey: "", mode: "watch"), cookie, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, cleared.StatusCode);
    }

    [Fact]
    public async Task ARememberedCaptchaFailure_GoesOnlyWhenTheKeysOrTheStepChange()
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);
        await ApiTestHost.AcceptOutsideAccessAsync(_db, Ct);
        await using var host = await ApiTestHost.StartAsync(_db);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);
        await SetPublicAddressAsync(host, "https://modbot.example.com");
        var state = host.Services.GetRequiredService<CaptchaCheckState>();

        async Task SaveAsync(object update)
            => Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(HttpMethod.Put, Path, update, cookie, Ct)).StatusCode);

        void Fail() => state.Report(CaptchaResult.CheckFailed, host.Clock.UtcNow);

        await SaveAsync(Update(true, "site-key", "turnstile-secret"));

        // Saved as they are, with the keys sent again: still failing.
        Fail();
        await SaveAsync(Update(true, "site-key", "turnstile-secret"));
        await SaveAsync(Update(true, "site-key"));
        await SaveAsync(Update());
        await SaveAsync(Update(removeAfterMinutes: 60));
        Assert.True(state.IsFailing(host.Clock.UtcNow));

        await SaveAsync(Update(true, "other-site-key"));
        Assert.False(state.IsFailing(host.Clock.UtcNow));

        Fail();
        await SaveAsync(Update(true, "other-site-key", "other-secret"));
        Assert.False(state.IsFailing(host.Clock.UtcNow));

        Fail();
        await SaveAsync(Update(false));
        Assert.False(state.IsFailing(host.Clock.UtcNow));
    }

    [Fact]
    public async Task TurningTheCaptchaStepOn_PutsEverybodyBackToHalfway_AndWarnsThemAgain()
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);
        await ApiTestHost.AcceptOutsideAccessAsync(_db, Ct);
        await using var host = await ApiTestHost.StartAsync(_db);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);
        await SetPublicAddressAsync(host, "https://modbot.example.com");
        // 60 is one of the choices Remove after may be (120 is not, and is refused); halfway is 30.
        await host.SendJsonAsync(HttpMethod.Put, Path, Update(removeAfterMinutes: 60), cookie, Ct);
        var waiting = await AddAsync(minutesCounted: 100, warned: true);

        var response = await host.SendJsonAsync(
            HttpMethod.Put, Path, Update(true, "site-key", "turnstile-secret", removeAfterMinutes: 60), cookie, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entry = await ReadAsync(waiting);
        Assert.Equal(30, entry.MinutesCounted);
        Assert.Null(entry.WarnedAt);
    }

    [Fact]
    public async Task AShorterRemovalTime_PutsEverybodyBackToHalfway_AndWarnsThemAgain()
    {
        await using (var context = _db.NewContext())
            await context.DiscordGateEntries.ExecuteDeleteAsync(Ct);

        var late = await AddAsync(minutesCounted: 600, warned: true);
        var early = await AddAsync(minutesCounted: 4, warned: false);
        var done = await AddAsync(minutesCounted: 600, warned: true, closed: true);

        await using (var context = _db.NewContext())
            await DiscordGateSettingsEndpoints.RestartClocksAsync(context, 30, Ct);

        var lateNow = await ReadAsync(late);
        Assert.Equal(15, lateNow.MinutesCounted);
        Assert.Null(lateNow.WarnedAt);

        Assert.Equal(4, (await ReadAsync(early)).MinutesCounted);

        // A row that already ended is history and stays as it was.
        var doneNow = await ReadAsync(done);
        Assert.Equal(600, doneNow.MinutesCounted);
        Assert.NotNull(doneNow.WarnedAt);
    }

    [Fact]
    public async Task RemovalTurnedOff_ClearsTheTimeCounted()
    {
        await using (var context = _db.NewContext())
            await context.DiscordGateEntries.ExecuteDeleteAsync(Ct);

        var waiting = await AddAsync(minutesCounted: 20, warned: true);

        await using (var context = _db.NewContext())
            await DiscordGateSettingsEndpoints.RestartClocksAsync(context, null, Ct);

        var now = await ReadAsync(waiting);
        Assert.Equal(0, now.MinutesCounted);
        Assert.Null(now.WarnedAt);
    }

    private static object RoleUpdate(string? memberRoleId, string? lockRoleId, bool? putsOnLockRole = null, string mode = "watch")
        => new
        {
            mode,
            memberRoleId,
            lockRoleId,
            putsOnLockRole,
            needsLink = false,
            needsEighteenPlus = false,
            holdOnSpike = false,
            pauseInvites = false,
        };

    [Fact]
    public async Task ALockRoleAlone_IsEnough_AndComesBackWithTheSwitch()
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);
        await ApiTestHost.AcceptOutsideAccessAsync(_db, Ct);
        await using var host = await ApiTestHost.StartAsync(_db);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        var response = await host.SendJsonAsync(HttpMethod.Put, Path, RoleUpdate(null, "810", true), cookie, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct), Ct);
        Assert.Equal("810", body.GetProperty("lockRoleId").GetString());
        Assert.True(body.GetProperty("putsOnLockRole").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("memberRoleId").ValueKind);
    }

    [Fact]
    public async Task TheSameRoleForBoth_IsRefused()
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);
        await ApiTestHost.AcceptOutsideAccessAsync(_db, Ct);
        await using var host = await ApiTestHost.StartAsync(_db);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        var response = await host.SendJsonAsync(HttpMethod.Put, Path, RoleUpdate("800", "800"), cookie, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AGateThatIsNotOff_NeedsTheMemberRoleOrTheLockRole()
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);
        await ApiTestHost.AcceptOutsideAccessAsync(_db, Ct);
        await using var host = await ApiTestHost.StartAsync(_db);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        var response = await host.SendJsonAsync(HttpMethod.Put, Path, RoleUpdate(null, null), cookie, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task TheSwitch_IsOffWithoutALockRole_AndEmptyClearsTheLockRole()
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);
        await ApiTestHost.AcceptOutsideAccessAsync(_db, Ct);
        await using var host = await ApiTestHost.StartAsync(_db);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        await host.SendJsonAsync(HttpMethod.Put, Path, RoleUpdate("800", null, true), cookie, Ct);
        var without = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct), Ct);
        Assert.False(without.GetProperty("putsOnLockRole").GetBoolean());

        await host.SendJsonAsync(HttpMethod.Put, Path, RoleUpdate("800", "810", true), cookie, Ct);
        await host.SendJsonAsync(HttpMethod.Put, Path, RoleUpdate("800", "", true), cookie, Ct);

        var cleared = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct), Ct);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("lockRoleId").ValueKind);
        Assert.False(cleared.GetProperty("putsOnLockRole").GetBoolean());
    }
}
