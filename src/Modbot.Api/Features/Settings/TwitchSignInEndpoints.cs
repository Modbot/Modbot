using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modbot.Api.Auth;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;
using Modbot.Core.Twitch;

namespace Modbot.Api.Features.Settings;

/// <summary>Where Sign in to Twitch sends the browser: the address of Twitch's own page.</summary>
/// <param name="Url">Twitch's authorize page, with the state the callback checks.</param>
public sealed record TwitchSignInStart(string Url);

/// <summary>
/// Sign in to Twitch as the channel's owner (calendar on the Twitch schedule, step 1): the button that
/// starts it, the callback Twitch sends the browser back to, and Sign out.
/// </summary>
/// <remarks>
/// <para>
/// <strong>The callback</strong> leaves the waiting sign-in alone unless the state and the person match
/// (anyone can call it), takes it once, and finishes it only for the same signed-in person, still holding
/// Change settings, and only for the channel Check found
/// (<see cref="TwitchUserSignIn.FinishAsync"/>). The session cookie is <c>SameSite=Lax</c>, so it comes
/// along on Twitch's top-level redirect. It answers by sending the browser to Settings → Twitch with
/// <c>?twitch=</c> saying how it went. A browser flow driven by Twitch: left out of the API reference.
/// </para>
/// </remarks>
public static class TwitchSignInEndpoints
{
    public const string SettingsPage = "/settings";

    /// <summary>The query value Settings → Twitch reads after Twitch sends the browser back.</summary>
    public const string ResultParameter = "twitch";

    public const string NeedsPublicAddress = "Sign in to Twitch needs a public address.";

    public const string CheckFirst = "Check Twitch first.";

    public static IEndpointRouteBuilder MapTwitchSignIn(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/settings/twitch")
            .WithTags("Settings")
            .RequiresFlag(ModbotPermissions.ManageSettings);

        group.MapPost("/sign-in", async (
                HttpContext http,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                [FromServices] TwitchUserSignIn signIn,
                CancellationToken ct) =>
            {
                var settings = await db.GetSettingsAsync(ct);

                if (TwitchUserSignIn.RedirectFor(settings.PublicAddress) is not { } redirect)
                    return Results.BadRequest(new { error = NeedsPublicAddress });

                if (string.IsNullOrWhiteSpace(settings.TwitchClientId) || settings.TwitchClientSecretEncrypted is null)
                    return Results.BadRequest(new { error = "Enter the client id and secret first." });

                if (string.IsNullOrEmpty(settings.TwitchChannelId))
                    return Results.BadRequest(new { error = CheckFirst });

                // The browser that comes back must be this person's: the callback checks it.
                if (ModbotAuth.UserIdOf(http.User) is not { } person)
                    return Results.BadRequest(new { error = "Sign in to Modbot first." });

                // Cold stop: nothing goes to Twitch while Twitch limits Modbot.
                if (TwitchRules.Stopped(settings, clock.UtcNow))
                    return Results.BadRequest(new { error = TwitchErrors.Limiting });

                var url = await signIn.StartAsync(db, settings.TwitchClientId, redirect, person, ct);

                return Results.Ok(new TwitchSignInStart(url.ToString()));
            })
            .WithName("StartTwitchSignIn")
            .WithSummary("Start signing in to Twitch")
            .WithDescription(
                "Only with a public address, a saved client id and secret and a Check that passed. "
                + "Answers the address of Twitch's sign-in page, asking for the schedule permission only. "
                + "Twitch sends the browser back to /api/twitch/callback, which only the person who "
                + "started may finish, and only for the checked channel. Nothing is saved but the waiting "
                + "sign-in, good for ten minutes.")
            .Produces<TwitchSignInStart>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapDelete("/sign-in", async (
                HttpContext http,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                var settings = await db.GetSettingsAsync(ct);

                var change = new SettingsChange("twitch")
                    .Secret("twitchSignIn", settings.TwitchUserTokenEncrypted is not null);

                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                TwitchUserSignIn.Clear(settings);

                await db.SaveChangesAsync(ct);
                await change.RecordAsync(http, ct);
                await transaction.CommitAsync(ct);

                return Results.Ok(TwitchSettingsEndpoints.View(settings, clock.UtcNow));
            })
            .WithName("SignOutOfTwitch")
            .WithSummary("Sign out of Twitch")
            .WithDescription("Forgets the owner's sign-in: both tokens and who signed in. The client id, secret and channel are kept.")
            .Produces<TwitchSettingsView>()
            .Produces(StatusCodes.Status403Forbidden);

        app.MapGet(TwitchUserSignIn.CallbackPath, async (
                [FromQuery] string? code,
                [FromQuery] string? state,
                [FromQuery] string? error,
                HttpContext http,
                [FromServices] ModbotContext db,
                [FromServices] TwitchUserSignIn signIn,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                // Only a person who may change settings finishes a sign-in; anyone else is not the
                // person who started it.
                var person = ModbotAuth.UserIdOf(http.User);
                var held = ModbotAuth.PermissionsOf(http.User);
                var may = person is not null
                    && (held.HasFlag(ModbotPermissions.Administrator) || held.HasFlag(ModbotPermissions.ManageSettings));

                var now = clock.UtcNow;

                // Cold stop: nothing goes to Twitch, the code is not traded, while Twitch limits Modbot.
                if (TwitchRules.Stopped(await db.GetSettingsAsync(ct), now))
                    return Results.Redirect(Back("limited"));

                var finish = await signIn.FinishAsync(db, code, state, error, may ? person : null, ct);

                switch (finish.End)
                {
                    case TwitchSignInEnd.SignedIn:
                        break;
                    case TwitchSignInEnd.Limited:
                    {
                        var settings = await db.GetSettingsAsync(ct);
                        settings.TwitchStoppedUntil = TwitchErrors.StopUntil(finish.Failure!, now);
                        await db.SaveChangesAsync(ct);
                        return Results.Redirect(Back("limited"));
                    }

                    default:
                        return Results.Redirect(Back(Word(finish.End)));
                }

                var token = finish.Token!;
                var channel = finish.Channel!;

                await signIn.StoreAsync(db, token, channel, ct);

                var current = await db.GetSettingsAsync(ct);
                await db.Entry(current).ReloadAsync(ct);

                var kindBefore = current.TwitchChannelKind;
                var change = new SettingsChange("twitch")
                    .Field("twitchChannelKind", kindBefore, channel.Kind)
                    .Secret("twitchSignIn", true);

                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                current.TwitchChannelKind = channel.Kind;

                await db.SaveChangesAsync(ct);
                await change.RecordAsync(http, ct);
                await transaction.CommitAsync(ct);

                return Results.Redirect(Back("signed-in"));
            })
            .AllowAnonymous()
            .ExcludeFromDescription();

        return app;
    }

    /// <summary>Settings → Twitch, with what happened for it to say.</summary>
    public static string Back(string result) =>
        $"{SettingsPage}?{ResultParameter}={Uri.EscapeDataString(result)}#twitch";

    /// <summary>The word the page reads for how a sign-in ended.</summary>
    public static string Word(TwitchSignInEnd end) => end switch
    {
        TwitchSignInEnd.SignedIn => "signed-in",
        TwitchSignInEnd.Cancelled => "cancelled",
        TwitchSignInEnd.Expired => "expired",
        TwitchSignInEnd.OtherPerson => "signed-out",
        TwitchSignInEnd.AlreadyUsed => "used",
        TwitchSignInEnd.WrongChannel => "wrong-channel",
        TwitchSignInEnd.Unreachable => "unreachable",
        TwitchSignInEnd.Limited => "limited",
        _ => "refused",
    };
}
