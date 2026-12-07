using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Auth;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;
using Modbot.Core.Twitch;

namespace Modbot.Api.Features.Settings;

/// <summary>
/// The address Twitch's sign-in sends the browser back to on this Modbot (Twitch schedule design,
/// 4.2): <see cref="TwitchUserSignIn.CallbackPath"/>.
/// </summary>
/// <remarks>
/// <para>
/// The callback leaves the waiting sign-in alone unless the state and the person match (anyone can
/// call it), then takes it once, atomically, and finishes it only for the same signed-in person,
/// still holding Change settings, and only for Twitch's user who owns the channel Check found
/// (<see cref="TwitchUserSignIn.FinishAsync"/>). The session cookie is <c>SameSite=Lax</c>, so it
/// comes along on Twitch's top-level redirect. It answers by sending the browser to Settings → Twitch
/// with <c>?twitch=</c> saying how it went.
/// </para>
/// <para>
/// A browser flow driven by Twitch, shaped by the OAuth specs: left out of the API reference, like
/// Bluesky's.
/// </para>
/// </remarks>
public static class TwitchOAuthEndpoints
{
    public const string SettingsPage = "/settings";

    /// <summary>The query value Settings → Twitch reads after Twitch sends the browser back.</summary>
    public const string ResultParameter = "twitch";

    public static IEndpointRouteBuilder MapTwitchOAuth(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet(TwitchUserSignIn.CallbackPath, async (
                [FromQuery] string? code,
                [FromQuery] string? state,
                [FromQuery] string? error,
                HttpContext http,
                [FromServices] ModbotContext db,
                [FromServices] TwitchUserSignIn userSignIn,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                // Only a person who may change settings finishes a sign-in; anyone else is not the
                // person who started it.
                var person = ModbotAuth.UserIdOf(http.User);
                var held = ModbotAuth.PermissionsOf(http.User);
                var may = person is not null
                    && (held.HasFlag(ModbotPermissions.Administrator) || held.HasFlag(ModbotPermissions.ManageSettings));

                var finish = await userSignIn.FinishAsync(db, code, state, error, may ? person : null, ct);

                switch (finish.End)
                {
                    case TwitchSignInEnd.SignedIn:
                        break;
                    case TwitchSignInEnd.Limited:
                        // Twitch limits Modbot: every call stops until its reset (never retried).
                        var until = TwitchErrors.StopUntil(finish.Failure!, clock.UtcNow);
                        await db.Settings
                            .Where(s => s.Id == 1)
                            .ExecuteUpdateAsync(u => u.SetProperty(s => s.TwitchStoppedUntil, until), ct);
                        return Results.Redirect(Back("limited"));
                    default:
                        return Results.Redirect(Back(Word(finish.End)));
                }

                var change = new SettingsChange("twitch")
                    .Field("twitchSignedInLogin", (string?)null, finish.Login)
                    .Secret("twitchSignIn", true);

                await change.RecordAsync(http, ct);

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
        TwitchSignInEnd.WrongUser => "wrong-user",
        TwitchSignInEnd.Unreachable => "unreachable",
        TwitchSignInEnd.Limited => "limited",
        _ => "refused",
    };
}
