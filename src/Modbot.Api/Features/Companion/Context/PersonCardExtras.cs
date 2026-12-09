using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Reports;
using Modbot.Api.Auth;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;

namespace Modbot.Api.Features.Companion.Context;

/// <summary>
/// The lines the person card has beyond the first few, each from a record the server already holds.
/// Every part is null when there is nothing to say, or when the device's owner may not read it.
/// </summary>
/// <param name="AccountMadeOn">The day VRChat says the account was made (<see cref="VRChatUser.DateJoined"/>).</param>
/// <param name="DiscordLinked">Whether an active Discord link stands on them. Null for an owner without See profiles.</param>
/// <param name="EighteenPlusCheckedAt">When Modbot first saw them as 18+ or a moderator marked them (<see cref="VRChatUser.Is18PlusVerifiedAt"/>).</param>
/// <param name="OlderNames">Names they had before the one stored now, newest first. Null for an owner without See profiles.</param>
/// <param name="OpenReport">True when a member report about them is waiting. Never who made it. Null for an owner without See reports.</param>
internal sealed record PersonCardExtras(
    DateOnly? AccountMadeOn,
    bool? DiscordLinked,
    DateTimeOffset? EighteenPlusCheckedAt,
    IReadOnlyList<string>? OlderNames,
    bool? OpenReport)
{
    /// <summary>The most older names a card carries. A profile that changed name more often shows the newest.</summary>
    public const int MostOlderNames = 3;

    /// <summary>How many profile changes are looked through for older names.</summary>
    private const int MostChangesLooked = 100;

    public static async Task<PersonCardExtras> ReadAsync(
        ModbotContext database,
        string subjectId,
        ModbotPermissions held,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var seesProfiles = ModbotAuth.Allows(held, ModbotPermissions.ViewProfile);
        var seesReports = ModbotAuth.Allows(held, ModbotPermissions.ViewReports);

        var row = await database.VRChatUsers
            .AsNoTracking()
            .Where(u => u.UserId == subjectId)
            .Select(u => new { u.DisplayName, u.DateJoined, u.Is18PlusVerified, u.Is18PlusVerifiedAt })
            .FirstOrDefaultAsync(ct);

        var discordId = seesProfiles || seesReports
            ? await database.ActiveAccountLinks()
                .Where(l => l.VRChatUserId == subjectId)
                .Select(l => l.DiscordUserId)
                .FirstOrDefaultAsync(ct)
            : null;

        bool? openReport = null;
        if (seesReports)
        {
            // The list's own rule, so a report about a staff account is left out for the same people.
            var visible = await MemberReportAccess.VisibleAsync(database, held, now, ct);
            if (await visible.AnyAsync(
                    r => r.State == MemberReportStates.Open
                        && (r.ReportedVRChatUserId == subjectId || (discordId != null && r.ReportedDiscordId == discordId)),
                    ct))
            {
                openReport = true;
            }
        }

        return new PersonCardExtras(
            row?.DateJoined,
            seesProfiles ? discordId is not null : null,
            row is { Is18PlusVerified: true } ? row.Is18PlusVerifiedAt : null,
            seesProfiles ? await OlderNamesAsync(database, subjectId, row?.DisplayName, ct) : null,
            openReport);
    }

    /// <summary>
    /// The names the profile sync wrote down before the current one: the old value of each name change,
    /// and the first sighting's name. There is no table of names; these two facts are where they are kept.
    /// </summary>
    private static async Task<IReadOnlyList<string>?> OlderNamesAsync(
        ModbotContext database, string subjectId, string? current, CancellationToken ct)
    {
        string[] types = [FactType.UserProfileFirstSeen, FactType.UserProfileChanged];

        var facts = await database.Events
            .AsNoTracking()
            .Where(e => e.SubjectPlatform == FactPlatform.VRChat && e.SubjectId == subjectId && types.Contains(e.Type))
            .OrderByDescending(e => e.OccurredAt)
            .ThenByDescending(e => e.Id)
            .Take(MostChangesLooked)
            .Select(e => new { e.Type, e.Data })
            .ToListAsync(ct);

        var names = new List<string>();
        foreach (var fact in facts)
        {
            if (Name(fact.Type, fact.Data) is not { Length: > 0 } name
                || string.Equals(name, current, StringComparison.Ordinal)
                || names.Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            names.Add(name);
            if (names.Count == MostOlderNames)
                break;
        }

        return names.Count == 0 ? null : names;
    }

    /// <summary>The name a profile fact puts behind the current one, or null. An unreadable payload is no name.</summary>
    private static string? Name(string type, string? data)
    {
        if (data is not { Length: > 2 })
            return null;

        try
        {
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;

            if (type == FactType.UserProfileFirstSeen)
                return root.TryGetProperty("baseline", out var baseline) ? Text(baseline, "displayName") : null;

            return root.TryGetProperty("changed", out var changed)
                && changed.ValueKind == JsonValueKind.Object
                && changed.TryGetProperty("displayName", out var pair)
                && pair.ValueKind == JsonValueKind.Object
                    ? Text(pair, "old")
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement owner, string property)
        => owner.ValueKind == JsonValueKind.Object
            && owner.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
}
