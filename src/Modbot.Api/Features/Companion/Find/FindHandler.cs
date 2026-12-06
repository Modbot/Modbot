using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Modbot.Api.Auth;
using Modbot.Api.Features.Companion.Devices;
using Modbot.Api.Features.Members;
using Modbot.Api.Features.Search;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Names;

namespace Modbot.Api.Features.Companion.Find;

/// <param name="SubjectId">The person's VRChat id.</param>
/// <param name="DisplayName">Their name as Modbot last saw it; null when it never has.</param>
public sealed record FoundPersonDto(
    [property: JsonPropertyName("subjectId")] string SubjectId,
    [property: JsonPropertyName("displayName")] string? DisplayName);

public sealed record FindResultsDto(
    [property: JsonPropertyName("people")] IReadOnlyList<FoundPersonDto> People);

/// <summary>
/// Find on the companion's panel: the people Modbot has on record whose name holds what was typed.
/// </summary>
/// <remarks>
/// <para><strong>The third place a device token reads beyond the roster</strong>, after Dictate and Mark
/// avatar. The answer is the palette's own people search (<see cref="SearchEndpoints.PeopleAsync"/>),
/// so someone who left ten minutes ago or whom a member just named is found like anyone else. It asks
/// of the device's owner what the palette asks of a signed-in moderator, See members, and answers an
/// empty list without it. Names that begin with the typed text come first. The panel puts the people
/// seen tonight ahead of this list itself, because only it knows who they are.</para>
/// </remarks>
public static class FindHandler
{
    public const int DefaultLimit = 5;

    public const int MaxLimit = 25;

    public static async Task<IResult> FindAsync(
        int apiVersion,
        string? q,
        int? limit,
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

        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        if (term is null || !ModbotAuth.Allows(authentication.OwnerPermissions, ModbotPermissions.ViewMembers))
            return Results.Ok(new FindResultsDto([]));

        var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);

        var found = await SearchEndpoints.PeopleAsync(
            database, MemberEndpoints.Pattern(term), take, ct, startsWithPattern: NameSearch.Escape(term) + "%");

        return Results.Ok(new FindResultsDto(
            found.Select(p => new FoundPersonDto(p.UserId, p.DisplayName)).ToList()));
    }
}
