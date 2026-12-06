using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.DiscordGate;
using Modbot.Core.Captcha;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Security;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.DiscordGate;

/// <summary>
/// The two open endpoints behind the join gate's captcha page, and the Health item for a check that
/// is not working (captcha-on-join research §3 to §5).
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CaptchaPageEndpointsTests
{
    private const string Guild = "700";
    private const string TicketPath = "/api/captcha/ticket";
    private const string AnswerPath = "/api/captcha/answer";

    private readonly PostgresFixture _db;

    public CaptchaPageEndpointsTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Stands in for Cloudflare.</summary>
    private sealed class FakeCheck : ICaptchaCheck
    {
        private int _asked;

        public CaptchaResult Result { get; set; } = CaptchaResult.Passed;

        /// <summary>Awaited before answering, to hold two requests at the same point.</summary>
        public Func<CancellationToken, Task>? Before { get; set; }

        public int Asked => _asked;

        public async Task<CaptchaResult> CheckAsync(string secret, string token, CancellationToken ct)
        {
            Interlocked.Increment(ref _asked);

            if (Before is not null)
                await Before(ct);

            return Result;
        }
    }

    /// <summary>A gate that is on and asks for the captcha, unless the test says otherwise.</summary>
    private async Task<ApiTestHost> StartAsync(
        FakeCheck check, string mode = DiscordGateModes.On, bool needsCaptcha = true)
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);

        var host = await ApiTestHost.StartAsync(
            _db, configure: services => services.AddSingleton<ICaptchaCheck>(check));

        using var scope = host.Services.CreateScope();
        var secret = scope.ServiceProvider.GetRequiredService<ISecretProtector>().Protect("turnstile-secret");
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();

        var settings = await db.GetSettingsAsync(Ct);
        settings.DiscordGateMode = mode;
        settings.DiscordGateNeedsCaptcha = needsCaptcha;
        settings.DiscordGateTurnstileSiteKey = "site-key";
        settings.DiscordGateTurnstileSecretEncrypted = secret;
        settings.PublicAddress = "https://modbot.example.com";

        db.DiscordServers.Add(new DiscordServer
        {
            GuildId = Guild,
            Name = "The Black Cat",
            RefreshedAt = host.Clock.UtcNow,
            UpdatedAt = host.Clock.UtcNow,
        });

        await db.SaveChangesAsync(Ct);
        return host;
    }

    /// <summary>A new person at the gate with a ticket of their own.</summary>
    private async Task<(Guid EntryId, string Ticket)> TicketAsync(ApiTestHost host)
    {
        var entry = new DiscordGateEntry
        {
            GuildId = Guild,
            DiscordUserId = Guid.NewGuid().ToString("n"),
            DiscordUsername = "newcomer",
            JoinedAt = host.Clock.UtcNow,
            LastCountedAt = host.Clock.UtcNow,
        };

        await using (var db = _db.NewContext())
        {
            db.DiscordGateEntries.Add(entry);
            await db.SaveChangesAsync(Ct);
        }

        return (entry.Id, await IssueAsync(host, entry.Id));
    }

    private static async Task<string> IssueAsync(ApiTestHost host, Guid entryId)
    {
        using var scope = host.Services.CreateScope();
        var ticket = await scope.ServiceProvider.GetRequiredService<CaptchaTickets>().IssueAsync(entryId, Ct);

        Assert.NotNull(ticket);
        return ticket;
    }

    private async Task<DiscordGateEntry> EntryAsync(Guid id)
    {
        await using var db = _db.NewContext();
        return await db.DiscordGateEntries.AsNoTracking().SingleAsync(e => e.Id == id, Ct);
    }

    private static Task<HttpResponseMessage> ReadAsync(ApiTestHost host, string? ticket)
        => host.SendJsonAsync(HttpMethod.Post, TicketPath, new { ticket }, cookie: null, Ct);

    private static Task<HttpResponseMessage> AnswerAsync(ApiTestHost host, string? ticket, string? token = "token")
        => host.SendJsonAsync(HttpMethod.Post, AnswerPath, new { ticket, token }, cookie: null, Ct);

    private static async Task<string?> StateAsync(Task<HttpResponseMessage> sent)
    {
        var response = await sent;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiTestHost.BodyOf(response, Ct)).GetProperty("state").GetString();
    }

    /// <summary>Health's captcha item, or null when there is none.</summary>
    private static async Task<JsonElement?> HealthCaptchaAsync(ApiTestHost host)
    {
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ViewOperationalLog, Ct);
        var response = await host.Client.SendAsync(
            host.Authenticated(HttpMethod.Get, "/api/health/sync", cookie), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ApiTestHost.BodyOf(response, Ct);

        return body.TryGetProperty("captcha", out var captcha) && captcha.ValueKind == JsonValueKind.Object
            ? captcha
            : null;
    }

    [Fact]
    public async Task AnOpenTicketShowsWhoItIsForAndTheSiteKey()
    {
        var check = new FakeCheck();
        await using var host = await StartAsync(check);
        var (_, ticket) = await TicketAsync(host);

        var body = await ApiTestHost.BodyOf(await ReadAsync(host, ticket), Ct);

        Assert.Equal(CaptchaPageStates.Open, body.GetProperty("state").GetString());
        Assert.Equal("The Black Cat", body.GetProperty("serverName").GetString());
        Assert.Equal("newcomer", body.GetProperty("discordUsername").GetString());
        Assert.Equal("site-key", body.GetProperty("siteKey").GetString());
        Assert.Equal(0, check.Asked);
    }

    [Fact]
    public async Task AWrongAnswerCanBeTriedAgainAndAGoodOneIsDoneOnce()
    {
        var check = new FakeCheck { Result = CaptchaResult.BadToken };
        await using var host = await StartAsync(check);
        var (id, ticket) = await TicketAsync(host);

        Assert.Equal(CaptchaPageStates.TryAgain, await StateAsync(AnswerAsync(host, ticket)));
        Assert.Null((await EntryAsync(id)).CaptchaPassedAt);

        check.Result = CaptchaResult.Passed;

        Assert.Equal(CaptchaPageStates.Done, await StateAsync(AnswerAsync(host, ticket)));
        Assert.Equal(host.Clock.UtcNow, (await EntryAsync(id)).CaptchaPassedAt);

        Assert.Equal(CaptchaPageStates.Used, await StateAsync(AnswerAsync(host, ticket)));
        Assert.Equal(CaptchaPageStates.Used, await StateAsync(ReadAsync(host, ticket)));
        Assert.Equal(2, check.Asked);
    }

    [Fact]
    public async Task AnOldTicketIsExpired()
    {
        var check = new FakeCheck();
        await using var host = await StartAsync(check);
        var (_, ticket) = await TicketAsync(host);

        host.Clock.Advance(CaptchaTickets.Lifetime);

        Assert.Equal(CaptchaPageStates.Expired, await StateAsync(ReadAsync(host, ticket)));
        Assert.Equal(CaptchaPageStates.Expired, await StateAsync(AnswerAsync(host, ticket)));
        Assert.Equal(0, check.Asked);
    }

    [Fact]
    public async Task UnknownReplacedAndClosedTicketsReadAlike()
    {
        var check = new FakeCheck();
        await using var host = await StartAsync(check);

        var (replacedId, replaced) = await TicketAsync(host);
        await IssueAsync(host, replacedId);

        var (closedId, closed) = await TicketAsync(host);
        await using (var db = _db.NewContext())
        {
            await db.DiscordGateEntries
                .Where(e => e.Id == closedId)
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.ClosedAt, (DateTimeOffset?)host.Clock.UtcNow), Ct);
        }

        string?[] tickets = [null, "", "made-up", new string('a', 500), replaced, closed];
        var answers = new List<string>();

        foreach (var ticket in tickets)
        {
            foreach (var sent in new[] { await ReadAsync(host, ticket), await AnswerAsync(host, ticket) })
            {
                Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
                answers.Add(await sent.Content.ReadAsStringAsync(Ct));
            }
        }

        var only = Assert.Single(answers.Distinct());
        Assert.Contains(CaptchaPageStates.WrongLink, only, StringComparison.Ordinal);
        Assert.Equal(0, check.Asked);
    }

    [Fact]
    public async Task TwoAnswersAtOnceCannotBothPass()
    {
        var arrived = 0;
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = new FakeCheck
        {
            Before = async ct =>
            {
                if (Interlocked.Increment(ref arrived) == 2)
                    both.SetResult();

                await both.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            },
        };
        await using var host = await StartAsync(check);
        var (_, ticket) = await TicketAsync(host);

        var states = await Task.WhenAll(
            StateAsync(AnswerAsync(host, ticket)),
            StateAsync(AnswerAsync(host, ticket)));

        Assert.Single(states, CaptchaPageStates.Done);
        Assert.Single(states, CaptchaPageStates.Used);
    }

    [Theory]
    [InlineData(DiscordGateModes.Off, true)]
    [InlineData(DiscordGateModes.Watch, true)]
    [InlineData(DiscordGateModes.On, false)]
    public async Task AGateThatDoesNotAskForTheCaptchaAnswersWrongLink(string mode, bool needsCaptcha)
    {
        var check = new FakeCheck();
        await using var host = await StartAsync(check, mode, needsCaptcha);
        var (id, ticket) = await TicketAsync(host);

        Assert.Equal(CaptchaPageStates.WrongLink, await StateAsync(ReadAsync(host, ticket)));
        Assert.Equal(CaptchaPageStates.WrongLink, await StateAsync(AnswerAsync(host, ticket)));
        Assert.Equal(0, check.Asked);
        Assert.Null((await EntryAsync(id)).CaptchaPassedAt);

        // And Health says nothing about a check the gate does not use.
        host.Services.GetRequiredService<CaptchaCheckState>().Report(CaptchaResult.CheckFailed, host.Clock.UtcNow);

        Assert.Null(await HealthCaptchaAsync(host));
    }

    [Fact]
    public async Task ACheckThatDoesNotWorkReachesHealthUntilOneWorks()
    {
        var check = new FakeCheck { Result = CaptchaResult.CheckFailed };
        await using var host = await StartAsync(check);
        var (id, ticket) = await TicketAsync(host);

        Assert.Null(await HealthCaptchaAsync(host));

        Assert.Equal(CaptchaPageStates.CheckNotWorking, await StateAsync(AnswerAsync(host, ticket)));
        Assert.Null((await EntryAsync(id)).CaptchaPassedAt);

        var failing = await HealthCaptchaAsync(host);
        Assert.NotNull(failing);
        Assert.Equal(host.Clock.UtcNow, failing.Value.GetProperty("failedAt").GetDateTimeOffset());
        Assert.False(failing.Value.GetProperty("notSetUp").GetBoolean());

        check.Result = CaptchaResult.BadToken;
        await StateAsync(AnswerAsync(host, ticket));

        Assert.Null(await HealthCaptchaAsync(host));
    }

    [Theory]
    [InlineData("siteKey")]
    [InlineData("secret")]
    [InlineData("publicAddress")]
    public async Task AMissingKeyOrPublicAddressReachesHealthAsNotSetUp(string missing)
    {
        await using var host = await StartAsync(new FakeCheck());

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            var settings = await db.GetSettingsAsync(Ct);

            if (missing == "siteKey")
                settings.DiscordGateTurnstileSiteKey = null;
            if (missing == "secret")
                settings.DiscordGateTurnstileSecretEncrypted = null;
            if (missing == "publicAddress")
                settings.PublicAddress = null;

            await db.SaveChangesAsync(Ct);
        }

        var captcha = await HealthCaptchaAsync(host);

        Assert.NotNull(captcha);
        Assert.True(captcha.Value.GetProperty("notSetUp").GetBoolean());
        Assert.False(captcha.Value.TryGetProperty("failedAt", out var failedAt) && failedAt.ValueKind != JsonValueKind.Null);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AnEmptyAnswerDoesNotClearAFailureOrCount(string? token)
    {
        var check = new FakeCheck { Result = CaptchaResult.CheckFailed };
        await using var host = await StartAsync(check);
        var (id, ticket) = await TicketAsync(host);
        await StateAsync(AnswerAsync(host, ticket));

        Assert.Equal(CaptchaPageStates.TryAgain, await StateAsync(AnswerAsync(host, ticket, token)));

        Assert.NotNull(await HealthCaptchaAsync(host));
        Assert.Equal(1, check.Asked);
        Assert.Equal(1, (await EntryAsync(id)).CaptchaTicketTries);
    }

    [Fact]
    public async Task AFullMinuteAnswersTooManyRequests()
    {
        var check = new FakeCheck();
        await using var host = await StartAsync(check);
        var (_, ticket) = await TicketAsync(host);
        var limit = host.Services.GetRequiredService<CaptchaPageLimit>();

        for (var i = 0; i < CaptchaPageLimit.PerMinute; i++)
        {
            Assert.True(limit.TryTake(answer: false, Guid.NewGuid(), host.Clock.UtcNow));
            Assert.True(limit.TryTake(answer: true, Guid.NewGuid(), host.Clock.UtcNow));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await ReadAsync(host, ticket)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await AnswerAsync(host, ticket)).StatusCode);
        Assert.Equal(0, check.Asked);

        host.Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(CaptchaPageStates.Open, await StateAsync(ReadAsync(host, ticket)));
    }

    [Fact]
    public async Task AFullMinuteOfMadeUpTicketsLeavesRealOnesTheirOwnAllowance()
    {
        var check = new FakeCheck();
        await using var host = await StartAsync(check);
        var (id, ticket) = await TicketAsync(host);
        var limit = host.Services.GetRequiredService<CaptchaPageLimit>();

        for (var i = 0; i < CaptchaPageLimit.PerMinute; i++)
        {
            Assert.True(limit.TryTake(answer: false, openRow: null, host.Clock.UtcNow));
            Assert.True(limit.TryTake(answer: true, openRow: null, host.Clock.UtcNow));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await ReadAsync(host, "made-up")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await AnswerAsync(host, "made-up")).StatusCode);

        Assert.Equal(CaptchaPageStates.Open, await StateAsync(ReadAsync(host, ticket)));
        Assert.Equal(CaptchaPageStates.Done, await StateAsync(AnswerAsync(host, ticket)));
        Assert.NotNull((await EntryAsync(id)).CaptchaPassedAt);
    }

    [Fact]
    public async Task OneTicketUsesOnlyItsOwnAllowanceOfTheSharedOnes()
    {
        var check = new FakeCheck();
        await using var host = await StartAsync(check);
        var (id, ticket) = await TicketAsync(host);
        var (_, other) = await TicketAsync(host);
        var limit = host.Services.GetRequiredService<CaptchaPageLimit>();

        for (var i = 0; i < CaptchaPageLimit.PerTicket; i++)
            Assert.Equal(CaptchaPageStates.Open, await StateAsync(ReadAsync(host, ticket)));

        Assert.Equal(HttpStatusCode.TooManyRequests, (await ReadAsync(host, ticket)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await AnswerAsync(host, ticket)).StatusCode);

        // A new link for the same person gives no new allowance.
        var newer = await IssueAsync(host, id);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ReadAsync(host, newer)).StatusCode);

        // The refused requests took nothing from the shared allowance.
        for (var i = CaptchaPageLimit.PerTicket; i < CaptchaPageLimit.PerMinute; i++)
            Assert.True(limit.TryTake(answer: false, Guid.NewGuid(), host.Clock.UtcNow));

        Assert.False(limit.TryTake(answer: false, Guid.NewGuid(), host.Clock.UtcNow));

        // Full of reads, and somebody else's answer still goes through.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ReadAsync(host, other)).StatusCode);
        Assert.Equal(CaptchaPageStates.Done, await StateAsync(AnswerAsync(host, other)));

        host.Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(CaptchaPageStates.Open, await StateAsync(ReadAsync(host, newer)));
    }

    [Fact]
    public void RowsAreForgottenAfterTheirMinute()
    {
        var limit = new CaptchaPageLimit();
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        for (var i = 0; i < 5; i++)
            Assert.True(limit.TryTake(answer: false, Guid.NewGuid(), start));

        Assert.Equal(5, limit.Rows);

        Assert.True(limit.TryTake(answer: false, Guid.NewGuid(), start.AddMinutes(1)));

        Assert.Equal(1, limit.Rows);
    }

    [Fact]
    public async Task AtTheGateSaysWhoPassedTheCaptchaAndHowManyAnswersWereChecked()
    {
        var check = new FakeCheck { Result = CaptchaResult.BadToken };
        await using var host = await StartAsync(check);
        var (entryId, ticket) = await TicketAsync(host);
        string userId;

        await using (var db = _db.NewContext())
        {
            var settings = await db.GetSettingsAsync(Ct);
            settings.DiscordGuildId = Guild;
            await db.SaveChangesAsync(Ct);
            userId = (await db.DiscordGateEntries.AsNoTracking().SingleAsync(e => e.Id == entryId, Ct)).DiscordUserId;
        }

        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ViewMembers, Ct);

        async Task<(bool Needs, bool Passed, int Tries)> GateAsync()
        {
            var response = await host.SendJsonAsync(HttpMethod.Get, "/api/discord/gate", null, cookie, Ct);
            var body = await ApiTestHost.BodyOf(response, Ct);

            // The tests of this class share one database, so the list holds the people the others added too.
            var row = Assert.Single(
                body.GetProperty("waiting").EnumerateArray(),
                r => r.GetProperty("discordUserId").GetString() == userId);

            return (body.GetProperty("needsCaptcha").GetBoolean(),
                row.GetProperty("captchaPassed").GetBoolean(),
                row.GetProperty("captchaTries").GetInt32());
        }

        await StateAsync(AnswerAsync(host, ticket));
        Assert.Equal((true, false, 1), await GateAsync());

        check.Result = CaptchaResult.Passed;
        await StateAsync(AnswerAsync(host, ticket, "another-token"));
        Assert.Equal((true, true, 2), await GateAsync());
    }
}
