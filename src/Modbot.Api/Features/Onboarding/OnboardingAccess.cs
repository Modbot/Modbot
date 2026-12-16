using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Auth;
using Modbot.Core.Data.Entities;
using Modbot.Core.Net;
using Modbot.Core.Users;
using Modbot.VRChat.RateLimiting;

namespace Modbot.Api.Features.Onboarding;

/// <summary>
/// Who may run the setup wizard.
/// </summary>
/// <remarks>
/// <para>
/// Spec 7.1 states the rule in one sentence and it has two halves, both of which matter:
/// <strong>until a <see cref="ModbotUser"/> exists every route leads to the wizard, and once one
/// exists the wizard requires authentication.</strong> The first half is what makes a fresh
/// deployment usable at all — there is nobody to authenticate as. The second half is what stops
/// the wizard being a permanent unauthenticated door onto "point this deployment at a different
/// VRChat account and a different group".
/// </para>
/// <para>
/// The first half is narrowed by the first-run setup code design: before any account exists the
/// wizard asks for the <see cref="SetupCode"/> printed to the console instead of a session, so
/// whoever reaches a fresh deployment first does not own it by being first.
/// </para>
/// <para>
/// It is a filter rather than an authorisation policy because the answer depends on a database
/// row, not on the caller's ticket, and because a policy returning "allow" for anonymous callers
/// on a fresh install and "deny" a second later is not something the authorisation system models
/// well. The endpoints are therefore mapped <c>AllowAnonymous</c> and this decides.
/// </para>
/// <para>
/// The permission required afterwards is <see cref="ModbotPermissions.ManageSettings"/>: every
/// wizard step writes to <c>Settings</c>, so anyone allowed to re-run one is, by definition,
/// changing settings. <see cref="ModbotPermissions.Administrator"/> satisfies it the same way it
/// does everywhere else (spec 7.3).
/// </para>
/// <para>
/// Steps after "link your VRChat account" also require that link (accounts and access design
/// §4.3). The steps before it cannot: the link is proved through the gate, and the gate is not
/// usable until the VRChat account step is done.
/// </para>
/// </remarks>
public sealed class OnboardingAccessFilter : IEndpointFilter
{
    /// <summary>What a missing or wrong setup code is answered with.</summary>
    public const string WrongCode = "Wrong setup code.";

    private readonly bool _requireVRChatLink;

    public OnboardingAccessFilter(bool requireVRChatLink) => _requireVRChatLink = requireVRChatLink;

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var http = context.HttpContext;
        var accounts = http.RequestServices.GetRequiredService<UserAccountService>();

        if (!await accounts.AnyUsersAsync(http.RequestAborted).ConfigureAwait(false))
        {
            // Nobody to authenticate as yet, so the setup code printed to the console stands in for
            // a session (first-run setup code design §3). Every wizard endpoint asks for it, not
            // only the first step's, so nothing is saved before the account exists.
            var code = http.RequestServices.GetRequiredService<SetupCode>();
            var slowdown = http.RequestServices.GetRequiredService<SetupCodeSlowdown>();
            var address = VisitorAddress.From(http)?.ToString();

            // A visitor that has typed wrong codes waits before the next one is looked at, the way
            // a wrong password does; the right code after the wait still gets in.
            var wait = slowdown.WaitFor(address);
            if (wait > TimeSpan.Zero)
                await http.RequestServices.GetRequiredService<IDelayScheduler>().DelayAsync(wait, http.RequestAborted).ConfigureAwait(false);

            if (!code.Matches(http.Request.Headers[SetupCode.Header].ToString()))
            {
                slowdown.RecordFailure(address);
                return Results.Json(new { error = WrongCode }, statusCode: StatusCodes.Status401Unauthorized);
            }

            slowdown.RecordSuccess(address);

            return await next(context).ConfigureAwait(false);
        }

        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();

        if (!ModbotAuth.Allows(ModbotAuth.PermissionsOf(http.User), ModbotPermissions.ManageSettings))
            return Results.Forbid();

        if (_requireVRChatLink && !ModbotAuth.IsVRChatLinked(http.User))
            return Results.Forbid();

        return await next(context).ConfigureAwait(false);
    }
}

public static class OnboardingAccess
{
    /// <summary>
    /// The sentence every onboarding endpoint's OpenAPI description ends with, written once so
    /// the rule reads identically on all of them.
    /// </summary>
    public const string Rule =
        "While no staff account exists there is nobody to authenticate as, so it asks for the setup "
        + "code Modbot prints to its console at startup, in the X-Setup-Code header, and answers 401 "
        + "without it. From the moment an account exists, it requires a signed-in account holding ManageSettings — "
        + "otherwise the wizard stays an unauthenticated way to re-point a running deployment.";

    /// <param name="requireVRChatLink">
    /// True for the steps after "link your VRChat account". False for the steps before it, which
    /// an unlinked administrator has to be able to run to get the gate working.
    /// </param>
    public static TBuilder RequiresOnboardingAccess<TBuilder>(this TBuilder builder, bool requireVRChatLink = true)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddEndpointFilter(new OnboardingAccessFilter(requireVRChatLink));
        builder.AllowAnonymous();

        return builder;
    }
}
