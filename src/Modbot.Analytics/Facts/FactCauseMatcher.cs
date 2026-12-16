using System.Text.Json;
using Modbot.Core.Data.Entities;

namespace Modbot.Analytics.Facts;

/// <summary>One role change as it is looked up: who, which role, and whether it was given or taken.</summary>
public readonly record struct RoleKey(FactPlatform Platform, string PersonId, string RoleId, bool Give);

/// <summary>
/// Works out which Modbot fact explains a role change that VRChat or Discord reported, so the
/// entry can carry the same cause (see <see cref="FactCauser"/>).
/// </summary>
/// <remarks>
/// <para>
/// A role change Modbot makes comes back as an entry of its own: VRChat's audit log lists the
/// assign, Discord's gateway reports the member update. The entry says nothing about why. The
/// Modbot fact written when the change was made does, so the two are paired by who, which role and
/// whether it was given or taken, and by time.
/// </para>
/// <para>
/// <strong>One for one.</strong> A Modbot fact explains one entry and an entry has one Modbot fact.
/// The pairs are taken nearest in time first, ties broken by the lower id, each fact and entry
/// used once, so the same facts always give the same pairs, whichever arrived first.
/// </para>
/// <para>
/// <strong>What never matches.</strong> A sync diff entry (it only knows a change happened between
/// two polls), an entry whose time is a window, a VRChat entry somebody else made (only the
/// session account's own changes can be Modbot's), and anything with no person or no role.
/// </para>
/// <para>
/// <strong>Window.</strong> Ten minutes. VRChat's group member lane allows a change about every
/// 3.3 seconds, so a run of 50 changes takes about 170 seconds from the first fact to the last
/// entry; ten minutes covers that with room to spare, and is short enough that one person given,
/// then taken, then given a role again does not cross over.
/// </para>
/// </remarks>
public static class FactCauseMatcher
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    /// <summary>VRChat's and Discord's own entries for a role change.</summary>
    public static readonly string[] EntryTypes =
    [
        FactType.RoleGranted,
        FactType.RoleRevoked,
        FactType.DiscordRoleGranted,
        FactType.DiscordRoleRevoked,
    ];

    /// <summary>
    /// The Modbot facts that are a role being given or taken. The group role ones are a person's
    /// change through Modbot, which has no cause, but they still take their entry's place in the pairing.
    /// </summary>
    public static readonly string[] ModbotTypes =
    [
        FactType.AutomaticRoleGiven, FactType.AutomaticRoleTaken,
        FactType.CopiedRoleGiven, FactType.CopiedRoleTaken,
        FactType.ListRoleGiven, FactType.ListRoleTaken,
        FactType.SupporterRoleGiven, FactType.SupporterRoleTaken,
        FactType.RoleMenuRoleGiven, FactType.RoleMenuRoleTaken,
        FactType.DiscordLinkRoleGranted, FactType.DiscordLinkRoleRemoved,
        FactType.GroupRoleGiven, FactType.GroupRoleTaken,
    ];

    public static bool IsEntryType(string type) => Array.IndexOf(EntryTypes, type) >= 0;

    public static bool IsModbotType(string type) => Array.IndexOf(ModbotTypes, type) >= 0;

    /// <summary>
    /// The key of an entry that could be Modbot's own change, or null when it never matches.
    /// </summary>
    /// <param name="sessionUserId">The VRChat account Modbot signs in as; blank means no VRChat entry matches.</param>
    public static RoleKey? KeyOfEntry(ModbotEvent entry, string? sessionUserId)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.OccurredBefore is not null)
            return null;

        bool give;
        FactPlatform platform;

        switch (entry.Type)
        {
            case FactType.RoleGranted or FactType.RoleRevoked:
                // Only what the session account did through VRChat's audit log can be Modbot's.
                if (entry.Source != FactSource.AuditLog
                    || string.IsNullOrWhiteSpace(sessionUserId)
                    || entry.ActorPlatform != FactPlatform.VRChat
                    || !string.Equals(entry.ActorId, sessionUserId, StringComparison.Ordinal))
                    return null;

                platform = FactPlatform.VRChat;
                give = entry.Type == FactType.RoleGranted;
                break;

            case FactType.DiscordRoleGranted or FactType.DiscordRoleRevoked:
                if (entry.Source != FactSource.Discord)
                    return null;

                platform = FactPlatform.Discord;
                give = entry.Type == FactType.DiscordRoleGranted;
                break;

            default:
                return null;
        }

        if (entry.SubjectPlatform != platform || string.IsNullOrEmpty(entry.SubjectId))
            return null;

        using var document = Parse(entry.Data);
        var roleId = Text(document, "roleId");

        return roleId is null ? null : new RoleKey(platform, entry.SubjectId, roleId, give);
    }

    /// <summary>
    /// The key of a Modbot fact that is a role being given or taken, or null for any other fact.
    /// </summary>
    public static RoleKey? KeyOfModbotFact(ModbotEvent fact)
    {
        ArgumentNullException.ThrowIfNull(fact);

        if (fact.Source != FactSource.Modbot || fact.OccurredBefore is not null)
            return null;

        var give = fact.Type switch
        {
            FactType.AutomaticRoleGiven or FactType.CopiedRoleGiven or FactType.ListRoleGiven
                or FactType.SupporterRoleGiven or FactType.RoleMenuRoleGiven
                or FactType.DiscordLinkRoleGranted or FactType.GroupRoleGiven => true,
            FactType.AutomaticRoleTaken or FactType.CopiedRoleTaken or FactType.ListRoleTaken
                or FactType.SupporterRoleTaken or FactType.RoleMenuRoleTaken
                or FactType.DiscordLinkRoleRemoved or FactType.GroupRoleTaken => false,
            _ => (bool?)null,
        };

        if (give is null)
            return null;

        using var document = Parse(fact.Data);

        var platform = Text(document, "platform") is { } named
            ? (string.Equals(named, "VRChat", StringComparison.OrdinalIgnoreCase) ? FactPlatform.VRChat
                : string.Equals(named, "Discord", StringComparison.OrdinalIgnoreCase) ? FactPlatform.Discord
                : (FactPlatform?)null)
            : fact.SubjectPlatform;

        if (platform is not (FactPlatform.VRChat or FactPlatform.Discord))
            return null;

        var personId = fact.SubjectPlatform == platform
            ? fact.SubjectId
            : Text(document, platform == FactPlatform.VRChat ? "vrchatUserId" : "discordUserId");

        var roleId = Text(document, "roleId");

        return string.IsNullOrEmpty(personId) || roleId is null
            ? null
            : new RoleKey(platform.Value, personId, roleId, give.Value);
    }

    /// <summary>
    /// Pairs entries with Modbot facts, one for one, nearest in time first. Both lists may hold
    /// anything: what has no key, or no partner inside the window, is left out.
    /// </summary>
    public static List<(ModbotEvent Entry, ModbotEvent Modbot)> Pair(
        IReadOnlyList<ModbotEvent> entries,
        string? sessionUserId,
        IReadOnlyList<ModbotEvent> modbotFacts)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(modbotFacts);

        var byKey = new Dictionary<RoleKey, List<ModbotEvent>>();

        foreach (var fact in modbotFacts)
        {
            if (KeyOfModbotFact(fact) is not { } key)
                continue;

            if (!byKey.TryGetValue(key, out var list))
                byKey[key] = list = [];

            list.Add(fact);
        }

        var candidates = new List<(TimeSpan Gap, ModbotEvent Entry, ModbotEvent Modbot)>();

        foreach (var entry in entries)
        {
            if (KeyOfEntry(entry, sessionUserId) is not { } key || !byKey.TryGetValue(key, out var facts))
                continue;

            foreach (var fact in facts)
            {
                var gap = (fact.OccurredAt - entry.OccurredAt).Duration();

                if (gap <= Window)
                    candidates.Add((gap, entry, fact));
            }
        }

        var usedEntries = new HashSet<long>();
        var usedFacts = new HashSet<long>();
        var pairs = new List<(ModbotEvent, ModbotEvent)>();

        foreach (var (_, entry, fact) in candidates
            .OrderBy(c => c.Gap)
            .ThenBy(c => c.Entry.Id)
            .ThenBy(c => c.Modbot.Id))
        {
            if (usedEntries.Contains(entry.Id) || usedFacts.Contains(fact.Id))
                continue;

            usedEntries.Add(entry.Id);
            usedFacts.Add(fact.Id);
            pairs.Add((entry, fact));
        }

        return pairs;
    }

    /// <summary>The payload as a document; a payload that is not JSON reads as an empty one.</summary>
    internal static JsonDocument Parse(string? data)
    {
        try
        {
            return JsonDocument.Parse(string.IsNullOrWhiteSpace(data) ? "{}" : data);
        }
        catch (JsonException)
        {
            return JsonDocument.Parse("{}");
        }
    }

    /// <summary>A text property, or null when it is missing, not text or blank.</summary>
    internal static string? Text(JsonDocument document, string name)
        => document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()
                : null;
}
