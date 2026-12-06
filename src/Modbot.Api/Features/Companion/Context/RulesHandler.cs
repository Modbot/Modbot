using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Features.Companion.Devices;
using Modbot.Api.Features.TermsAndRules;
using Modbot.Core.Data;

namespace Modbot.Api.Features.Companion.Context;

/// <summary>
/// The group's rules for the panel's Rules page: the same list the web page shows, in the same
/// order and numbering, read with a device token.
/// </summary>
public static class RulesHandler
{
    public static async Task<IResult> RulesAsync(
        int apiVersion,
        HttpContext context,
        DeviceAuthenticator authenticator,
        ModbotContext database,
        CancellationToken ct)
    {
        if (!CompanionApiVersion.IsSupported(apiVersion))
            return CompanionApiErrors.VersionUnsupported(apiVersion);

        var authentication = await authenticator.AuthenticateAsync(context, ct);
        if (!authentication.Succeeded)
            return authentication.Failure!;

        var rules = await TermsAndRulesEndpoints.InOrderAsync(database.ServerRules.AsNoTracking(), ct);

        return Results.Ok(TermsAndRulesEndpoints.Numbered(rules));
    }
}
