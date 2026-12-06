using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.Core.Captcha;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Security;
using Modbot.Core.Time;

namespace Modbot.Api.Features.DiscordGate;

/// <summary>What the captcha page shows.</summary>
public static class CaptchaPageStates
{
    /// <summary>The captcha can be solved.</summary>
    public const string Open = "open";

    /// <summary>This answer passed.</summary>
    public const string Done = "done";

    /// <summary>The captcha this link was for is already passed.</summary>
    public const string Used = "used";

    /// <summary>The link is too old, or was checked as often as one link allows.</summary>
    public const string Expired = "expired";

    /// <summary>
    /// No such link, a newer one replaced it, the person is no longer at the gate, or the gate does
    /// not ask for the captcha. All of these read alike.
    /// </summary>
    public const string WrongLink = "wrong-link";

    /// <summary>The answer was not good. The same link can be tried again.</summary>
    public const string TryAgain = "try-again";

    /// <summary>The check itself did not work. Not the person's fault.</summary>
    public const string CheckNotWorking = "check-not-working";
}

/// <param name="Ticket">The private part of the person's link.</param>
public sealed record CaptchaTicketRequest(string? Ticket);

/// <param name="Ticket">The private part of the person's link.</param>
/// <param name="Token">What the captcha widget handed out.</param>
public sealed record CaptchaAnswerRequest(string? Ticket, string? Token);

/// <param name="State">One of <see cref="CaptchaPageStates"/>.</param>
/// <param name="ServerName">The Discord server's name. Set only when open.</param>
/// <param name="DiscordUsername">Who the link is for. Set only when open.</param>
/// <param name="SiteKey">The captcha widget's public key. Set only when open.</param>
public sealed record CaptchaPageView(
    string State,
    string? ServerName = null,
    string? DiscordUsername = null,
    string? SiteKey = null);

/// <summary>
/// The two endpoints behind the join gate's captcha page: read a ticket, and send the widget's token
/// (captcha-on-join research §3 and §5).
/// </summary>
/// <remarks>
/// <para>
/// Anybody may call them; the ticket is what says who they are for. It travels in the body, never in
/// the address. Neither the ticket nor the token is logged, and the caller's address is not kept or
/// passed on.
/// </para>
/// <para>
/// A wrong answer never removes anybody: the gate's own warning and Remove after are the only things
/// that do.
/// </para>
/// </remarks>
public static class CaptchaPageEndpoints
{
    private const string TooMany = "Too many captcha requests. Try again in a minute.";

    public static IEndpointRouteBuilder MapCaptchaPage(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/captcha").WithTags("Discord").AllowAnonymous();

        group.MapPost("/ticket", async (
                [FromBody] CaptchaTicketRequest body,
                [FromServices] ModbotContext db,
                [FromServices] CaptchaTickets tickets,
                [FromServices] CaptchaPageLimit limit,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                var (gate, found) = await LookUpAsync(db, tickets, body.Ticket, ct);

                if (!limit.TryTake(found.State == CaptchaTicketState.Open, clock.UtcNow))
                    return Results.Json(new { error = TooMany }, statusCode: StatusCodes.Status429TooManyRequests);

                if (gate is null)
                    return View(CaptchaPageStates.WrongLink);

                if (found.State != CaptchaTicketState.Open)
                    return View(StateOf(found.State));

                if (string.IsNullOrWhiteSpace(gate.SiteKey) || gate.SecretEncrypted is null)
                    return View(CaptchaPageStates.CheckNotWorking);

                var serverName = await db.DiscordServers.AsNoTracking()
                    .Where(s => s.GuildId == found.GuildId)
                    .Select(s => s.Name)
                    .FirstOrDefaultAsync(ct);

                return Results.Ok(new CaptchaPageView(CaptchaPageStates.Open, serverName, found.DiscordUsername, gate.SiteKey));
            })
            .WithName("ReadCaptchaTicket")
            .WithSummary("Read a captcha ticket")
            .WithDescription("What the captcha page shows for one person's link.")
            .Produces<CaptchaPageView>()
            .Produces(StatusCodes.Status429TooManyRequests);

        group.MapPost("/answer", async (
                [FromBody] CaptchaAnswerRequest body,
                [FromServices] ModbotContext db,
                [FromServices] CaptchaTickets tickets,
                [FromServices] CaptchaPageLimit limit,
                [FromServices] ICaptchaCheck check,
                [FromServices] CaptchaCheckState checkState,
                [FromServices] ISecretProtector protector,
                [FromServices] IJoinGateActions joinGate,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                var (gate, found) = await LookUpAsync(db, tickets, body.Ticket, ct);

                if (!limit.TryTake(found.State == CaptchaTicketState.Open, clock.UtcNow))
                    return Results.Json(new { error = TooMany }, statusCode: StatusCodes.Status429TooManyRequests);

                if (gate is null)
                    return View(CaptchaPageStates.WrongLink);

                // Refused here: the check would call it a wrong answer without asking the provider,
                // and so wrongly say the check is working again.
                if (string.IsNullOrWhiteSpace(body.Token) || body.Token.Length > TurnstileCheck.MaxTokenLength)
                    return View(CaptchaPageStates.TryAgain);

                // Counted before the provider is asked, so one link cannot ask it without end.
                if (!await tickets.CountCheckAsync(body.Ticket, ct))
                    return View(await WhyNotAsync(tickets, body.Ticket, ct));

                var secret = Unprotect(protector, gate.SecretEncrypted);
                var result = secret is null
                    ? CaptchaResult.KeysRefused
                    : await check.CheckAsync(secret, body.Token, ct);

                checkState.Report(result, clock.UtcNow);

                if (result is CaptchaResult.CheckFailed or CaptchaResult.KeysRefused)
                    return View(CaptchaPageStates.CheckNotWorking);

                // One caller only gets a true here, however many send the same ticket at once.
                if (result == CaptchaResult.Passed && await tickets.PassAsync(body.Ticket, ct))
                {
                    joinGate.Wake();
                    return View(CaptchaPageStates.Done);
                }

                return View(await WhyNotAsync(tickets, body.Ticket, ct));
            })
            .WithName("AnswerCaptcha")
            .WithSummary("Answer a captcha")
            .WithDescription("Check the captcha widget's token for one person's link.")
            .Produces<CaptchaPageView>()
            .Produces(StatusCodes.Status429TooManyRequests);

        return app;
    }

    private sealed record CaptchaGate(string? SiteKey, string? SecretEncrypted);

    /// <summary>
    /// The gate and the ticket, looked up before the request is counted: which allowance it comes out
    /// of depends on the ticket. Without a gate asking for the captcha, no ticket is any good.
    /// </summary>
    private static async Task<(CaptchaGate? Gate, CaptchaTicket Ticket)> LookUpAsync(
        ModbotContext db, CaptchaTickets tickets, string? ticket, CancellationToken ct)
        => await GateAsync(db, ct) is { } gate
            ? (gate, await tickets.ReadAsync(ticket, ct))
            : (null, new CaptchaTicket(CaptchaTicketState.Unknown));

    /// <summary>The captcha's keys, or null when the gate is not on or does not ask for the captcha.</summary>
    private static async Task<CaptchaGate?> GateAsync(ModbotContext db, CancellationToken ct)
        => await db.Settings.AsNoTracking()
            .Where(s => s.Id == 1 && s.DiscordGateMode == DiscordGateModes.On && s.DiscordGateNeedsCaptcha)
            .Select(s => new CaptchaGate(s.DiscordGateTurnstileSiteKey, s.DiscordGateTurnstileSecretEncrypted))
            .FirstOrDefaultAsync(ct);

    /// <summary>The saved secret, or null when there is none or it cannot be read.</summary>
    private static string? Unprotect(ISecretProtector protector, string? encrypted)
    {
        try
        {
            return protector.Unprotect(encrypted);
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Why an answer did not pass, as the ticket stands now.</summary>
    private static async Task<string> WhyNotAsync(CaptchaTickets tickets, string? ticket, CancellationToken ct)
        => StateOf((await tickets.ReadAsync(ticket, ct)).State);

    /// <summary>A ticket still open after an answer that did not pass can be tried again.</summary>
    private static string StateOf(CaptchaTicketState state) => state switch
    {
        CaptchaTicketState.Open => CaptchaPageStates.TryAgain,
        CaptchaTicketState.Used => CaptchaPageStates.Used,
        CaptchaTicketState.Expired => CaptchaPageStates.Expired,
        _ => CaptchaPageStates.WrongLink,
    };

    private static IResult View(string state) => Results.Ok(new CaptchaPageView(state));
}
