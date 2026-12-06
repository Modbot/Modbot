using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Captcha;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Discord.Tests.Gate;

/// <summary>
/// The private tickets for the captcha page (captcha-on-join research §3 and §4): one person's,
/// short lived, kept as a hash, and limited.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CaptchaTicketsTests
{
    private const string Guild = "700";

    private readonly PostgresFixture _db;

    public CaptchaTicketsTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Guid> RowAsync(TestServices services, string userId)
    {
        await using var db = services.Database.NewContext();
        var entry = new DiscordGateEntry
        {
            GuildId = Guild,
            DiscordUserId = userId,
            DiscordUsername = "newcomer",
            JoinedAt = services.Clock.UtcNow,
            LastCountedAt = services.Clock.UtcNow,
        };
        db.DiscordGateEntries.Add(entry);
        await db.SaveChangesAsync(Ct);
        return entry.Id;
    }

    private static async Task<DiscordGateEntry> EntryAsync(TestServices services, Guid id)
    {
        await using var db = services.Database.NewContext();
        return await db.DiscordGateEntries.AsNoTracking().SingleAsync(e => e.Id == id, Ct);
    }

    /// <summary>One call in its own scope, as one request would make it.</summary>
    private static async Task<T> TicketsAsync<T>(TestServices services, Func<CaptchaTickets, Task<T>> call)
    {
        using var scope = services.Scope();
        return await call(scope.ServiceProvider.GetRequiredService<CaptchaTickets>());
    }

    private static Task<string?> IssueAsync(TestServices services, Guid entryId)
        => TicketsAsync(services, t => t.IssueAsync(entryId, Ct));

    private static Task<CaptchaTicket> ReadAsync(TestServices services, string? ticket)
        => TicketsAsync(services, t => t.ReadAsync(ticket, Ct));

    private static Task<bool> CountCheckAsync(TestServices services, string? ticket)
        => TicketsAsync(services, t => t.CountCheckAsync(ticket, Ct));

    private static Task<bool> PassAsync(TestServices services, string? ticket)
        => TicketsAsync(services, t => t.PassAsync(ticket, Ct));

    [Fact]
    public async Task ATicketIsKeptOnlyAsItsHash()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var id = await RowAsync(services, "3001");

        var ticket = await IssueAsync(services, id);

        Assert.NotNull(ticket);
        var entry = await EntryAsync(services, id);
        Assert.Equal(CaptchaTickets.Hash(ticket), entry.CaptchaTicketHash);
        Assert.NotEqual(ticket, entry.CaptchaTicketHash);
        Assert.Equal(services.Clock.UtcNow + CaptchaTickets.Lifetime, entry.CaptchaTicketExpiresAt);

        var read = await ReadAsync(services, ticket);
        Assert.Equal(CaptchaTicketState.Open, read.State);
        Assert.Equal(Guild, read.GuildId);
        Assert.Equal("newcomer", read.DiscordUsername);
    }

    [Fact]
    public async Task ATicketWorksForFifteenMinutes()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var id = await RowAsync(services, "3002");
        var ticket = await IssueAsync(services, id);

        services.Clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        Assert.Equal(CaptchaTicketState.Open, (await ReadAsync(services, ticket)).State);

        services.Clock.Advance(TimeSpan.FromSeconds(1));

        var read = await ReadAsync(services, ticket);
        Assert.Equal(CaptchaTicketState.Expired, read.State);
        Assert.Null(read.DiscordUsername);
        Assert.False(await CountCheckAsync(services, ticket));
        Assert.False(await PassAsync(services, ticket));
        Assert.Null((await EntryAsync(services, id)).CaptchaPassedAt);
    }

    [Fact]
    public async Task ANewTicket_EndsTheOneBefore()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var id = await RowAsync(services, "3003");
        var first = await IssueAsync(services, id);

        var second = await IssueAsync(services, id);

        Assert.NotEqual(first, second);
        Assert.Equal(CaptchaTicketState.Unknown, (await ReadAsync(services, first)).State);
        Assert.False(await CountCheckAsync(services, first));
        Assert.False(await PassAsync(services, first));
        Assert.Equal(CaptchaTicketState.Open, (await ReadAsync(services, second)).State);
    }

    [Fact]
    public async Task OneRow_GetsTenTicketsAnHour()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var id = await RowAsync(services, "3004");
        var other = await RowAsync(services, "3005");

        string? last = null;
        for (var n = 0; n < CaptchaTickets.MostTicketsAnHour; n++)
        {
            last = await IssueAsync(services, id);
            Assert.NotNull(last);
        }

        Assert.Equal(10, CaptchaTickets.MostTicketsAnHour);
        Assert.Null(await IssueAsync(services, id));

        // The refusal changes nothing, and another person has their own count.
        Assert.Equal(CaptchaTicketState.Open, (await ReadAsync(services, last)).State);
        Assert.NotNull(await IssueAsync(services, other));

        services.Clock.Advance(TimeSpan.FromHours(1) - TimeSpan.FromSeconds(1));
        Assert.Null(await IssueAsync(services, id));

        services.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.NotNull(await IssueAsync(services, id));
        Assert.Equal(1, (await EntryAsync(services, id)).CaptchaTickets);
    }

    [Fact]
    public async Task OneTicket_IsCheckedFiveTimes()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var id = await RowAsync(services, "3006");
        var ticket = await IssueAsync(services, id);

        Assert.Equal(5, CaptchaTickets.MostChecksPerTicket);
        for (var n = 0; n < CaptchaTickets.MostChecksPerTicket; n++)
            Assert.True(await CountCheckAsync(services, ticket));

        Assert.False(await CountCheckAsync(services, ticket));
        Assert.Equal(CaptchaTicketState.Expired, (await ReadAsync(services, ticket)).State);
        Assert.Equal(5, (await EntryAsync(services, id)).CaptchaTries);

        // A new ticket has its own five; the row's own count keeps going.
        var next = await IssueAsync(services, id);
        Assert.True(await CountCheckAsync(services, next));

        var entry = await EntryAsync(services, id);
        Assert.Equal(1, entry.CaptchaTicketTries);
        Assert.Equal(6, entry.CaptchaTries);
    }

    [Fact]
    public async Task TheFifthCheck_CanStillPass()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var id = await RowAsync(services, "3007");
        var ticket = await IssueAsync(services, id);

        for (var n = 0; n < CaptchaTickets.MostChecksPerTicket; n++)
            Assert.True(await CountCheckAsync(services, ticket));

        Assert.True(await PassAsync(services, ticket));
    }

    [Fact]
    public async Task ATicket_DiesWhenTheRowCloses()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var id = await RowAsync(services, "3008");
        var ticket = await IssueAsync(services, id);

        await using (var db = services.Database.NewContext())
        {
            var row = await db.DiscordGateEntries.SingleAsync(e => e.Id == id, Ct);
            row.ClosedAt = services.Clock.UtcNow;
            row.Outcome = DiscordGateOutcomes.Left;
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(CaptchaTicketState.Unknown, (await ReadAsync(services, ticket)).State);
        Assert.False(await CountCheckAsync(services, ticket));
        Assert.False(await PassAsync(services, ticket));
        Assert.Null(await IssueAsync(services, id));
        Assert.Null((await EntryAsync(services, id)).CaptchaPassedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-ticket")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task AWrongTicket_IsUnknown(string? wrong)
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var id = await RowAsync(services, "3009");
        await IssueAsync(services, id);

        var read = await ReadAsync(services, wrong);

        Assert.Equal(new CaptchaTicket(CaptchaTicketState.Unknown), read);
        Assert.False(await CountCheckAsync(services, wrong));
        Assert.False(await PassAsync(services, wrong));

        var entry = await EntryAsync(services, id);
        Assert.Equal(0, entry.CaptchaTries);
        Assert.Null(entry.CaptchaPassedAt);
    }

    [Fact]
    public async Task APass_IsMarkedOnce()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var id = await RowAsync(services, "3010");
        var ticket = await IssueAsync(services, id);

        // Two requests at once: one of them passes.
        var both = await Task.WhenAll(PassAsync(services, ticket), PassAsync(services, ticket));

        Assert.Single(both, passed => passed);
        var passedAt = services.Clock.UtcNow;

        services.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False(await PassAsync(services, ticket));
        Assert.Equal(passedAt, (await EntryAsync(services, id)).CaptchaPassedAt);

        var read = await ReadAsync(services, ticket);
        Assert.Equal(CaptchaTicketState.Used, read.State);
        Assert.Null(read.DiscordUsername);
        Assert.False(await CountCheckAsync(services, ticket));
        Assert.Null(await IssueAsync(services, id));
    }
}
