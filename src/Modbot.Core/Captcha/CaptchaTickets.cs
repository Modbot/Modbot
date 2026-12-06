using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data;
using Modbot.Core.Time;

namespace Modbot.Core.Captcha;

/// <summary>What a ticket is good for now.</summary>
public enum CaptchaTicketState
{
    /// <summary>
    /// No such ticket, a newer one replaced it, or its time at the gate ended without the captcha.
    /// All of these read alike.
    /// </summary>
    Unknown,

    /// <summary>The captcha can be solved with it.</summary>
    Open,

    /// <summary>Too old, or checked as often as one ticket allows.</summary>
    Expired,

    /// <summary>The captcha it was for is already passed.</summary>
    Used,
}

/// <summary>A looked-up ticket. The server, the name and the gate row are set only while it is open.</summary>
public sealed record CaptchaTicket(
    CaptchaTicketState State,
    string? GuildId = null,
    string? DiscordUsername = null,
    Guid? EntryId = null);

/// <summary>
/// The private tickets that open the captcha page for one person at the join gate
/// (captcha-on-join research §3 and §4).
/// </summary>
/// <remarks>
/// <para>
/// A ticket is 32 random bytes, kept only as a hash on the person's gate row. It lives
/// <see cref="Lifetime"/>, a new one ends the old one, and it dies when the row closes.
/// </para>
/// <para>
/// Every change is one conditional update in the database, so two requests at once cannot both get
/// past a limit or both pass. Neither the member's address nor the provider's token is kept.
/// </para>
/// </remarks>
public sealed class CaptchaTickets(ModbotContext db, IModbotClock clock)
{
    /// <summary>How long a ticket works.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    /// <summary>The most answers checked on one ticket.</summary>
    public const int MostChecksPerTicket = 5;

    /// <summary>The most tickets one gate row is given in an hour.</summary>
    public const int MostTicketsAnHour = 10;

    /// <summary>Longer than any ticket; anything past it is not looked up.</summary>
    private const int MaxLength = 64;

    /// <summary>
    /// A new ticket for this gate row, ending the one before it. Null when the row is closed, its
    /// captcha is already passed, or it has had its tickets for this hour.
    /// </summary>
    public async Task<string?> IssueAsync(Guid entryId, CancellationToken ct)
    {
        var ticket = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var hash = Hash(ticket);
        var now = clock.UtcNow;
        var expires = now + Lifetime;
        var hourAgo = now - TimeSpan.FromHours(1);

        var changed = await db.DiscordGateEntries
            .Where(e => e.Id == entryId && e.ClosedAt == null && e.CaptchaPassedAt == null
                        && (e.CaptchaTicketsSince == null || e.CaptchaTicketsSince <= hourAgo
                            || e.CaptchaTickets < MostTicketsAnHour))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(e => e.CaptchaTicketHash, hash)
                    .SetProperty(e => e.CaptchaTicketExpiresAt, (DateTimeOffset?)expires)
                    .SetProperty(e => e.CaptchaTicketTries, 0)
                    .SetProperty(
                        e => e.CaptchaTickets,
                        e => e.CaptchaTicketsSince == null || e.CaptchaTicketsSince <= hourAgo ? 1 : e.CaptchaTickets + 1)
                    .SetProperty(
                        e => e.CaptchaTicketsSince,
                        e => e.CaptchaTicketsSince == null || e.CaptchaTicketsSince <= hourAgo
                            ? (DateTimeOffset?)now
                            : e.CaptchaTicketsSince),
                ct)
            .ConfigureAwait(false);

        return changed == 1 ? ticket : null;
    }

    /// <summary>What this ticket is good for. Reading it changes nothing.</summary>
    public async Task<CaptchaTicket> ReadAsync(string? ticket, CancellationToken ct)
    {
        if (!CouldBeATicket(ticket))
            return new CaptchaTicket(CaptchaTicketState.Unknown);

        var hash = Hash(ticket!);

        var row = await db.DiscordGateEntries.AsNoTracking()
            .Where(e => e.CaptchaTicketHash == hash)
            .Select(e => new
            {
                e.Id,
                e.GuildId,
                e.DiscordUsername,
                e.ClosedAt,
                e.CaptchaPassedAt,
                e.CaptchaTicketExpiresAt,
                e.CaptchaTicketTries,
            })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (row is null)
            return new CaptchaTicket(CaptchaTicketState.Unknown);

        if (row.CaptchaPassedAt is not null)
            return new CaptchaTicket(CaptchaTicketState.Used);

        if (row.ClosedAt is not null)
            return new CaptchaTicket(CaptchaTicketState.Unknown);

        if (row.CaptchaTicketExpiresAt is not { } expires || expires <= clock.UtcNow
            || row.CaptchaTicketTries >= MostChecksPerTicket)
        {
            return new CaptchaTicket(CaptchaTicketState.Expired);
        }

        return new CaptchaTicket(CaptchaTicketState.Open, row.GuildId, row.DiscordUsername, row.Id);
    }

    /// <summary>
    /// Counts one check against the ticket, before the provider is asked. False when the ticket is
    /// not open or has no checks left: the provider is then not asked.
    /// </summary>
    public async Task<bool> CountCheckAsync(string? ticket, CancellationToken ct)
    {
        if (!CouldBeATicket(ticket))
            return false;

        var hash = Hash(ticket!);
        var now = clock.UtcNow;

        var changed = await db.DiscordGateEntries
            .Where(e => e.CaptchaTicketHash == hash && e.ClosedAt == null && e.CaptchaPassedAt == null
                        && e.CaptchaTicketExpiresAt > now && e.CaptchaTicketTries < MostChecksPerTicket)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(e => e.CaptchaTicketTries, e => e.CaptchaTicketTries + 1)
                    .SetProperty(e => e.CaptchaTries, e => e.CaptchaTries + 1),
                ct)
            .ConfigureAwait(false);

        return changed == 1;
    }

    /// <summary>
    /// Marks the captcha passed. True for one caller only: the ticket has to be the row's current
    /// one, in time, on an open row not passed yet.
    /// </summary>
    public async Task<bool> PassAsync(string? ticket, CancellationToken ct)
    {
        if (!CouldBeATicket(ticket))
            return false;

        var hash = Hash(ticket!);
        var now = clock.UtcNow;

        var changed = await db.DiscordGateEntries
            .Where(e => e.CaptchaTicketHash == hash && e.ClosedAt == null && e.CaptchaPassedAt == null
                        && e.CaptchaTicketExpiresAt > now)
            .ExecuteUpdateAsync(set => set.SetProperty(e => e.CaptchaPassedAt, (DateTimeOffset?)now), ct)
            .ConfigureAwait(false);

        return changed == 1;
    }

    /// <summary>
    /// The captcha page's address for a ticket, built from the public address only; null without
    /// one. The ticket goes after the <c>#</c>, which a browser never sends to a server.
    /// </summary>
    public static string? PageFor(string? publicAddress, string ticket)
        => string.IsNullOrWhiteSpace(publicAddress)
            ? null
            : publicAddress.Trim().TrimEnd('/') + "/verify#" + ticket;

    /// <summary>What is stored for a ticket: its SHA-256 as lower-case hex.</summary>
    public static string Hash(string ticket)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ticket)));

    private static bool CouldBeATicket(string? ticket)
        => !string.IsNullOrEmpty(ticket) && ticket.Length <= MaxLength;
}
