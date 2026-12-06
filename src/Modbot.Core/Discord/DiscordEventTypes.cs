using Modbot.Core.Data.Entities;

namespace Modbot.Core.Discord;

/// <summary>One heading in the event picker and the types under it, in display order.</summary>
public sealed record DiscordEventGroup(string Name, IReadOnlyList<string> Types);

/// <summary>
/// Which fact types a Discord channel may be sent, and the groups the settings page shows them in
/// (Discord event routes design §4).
/// </summary>
/// <remarks>
/// <para>
/// <strong>Every type in <see cref="FactType"/> except a short list</strong>, so a type added
/// later is offered without anybody remembering to add it here. Its group comes from the start
/// of its name.
/// </para>
/// <para>
/// <strong>The never-sent list is by name prefix</strong> and is checked again when a post goes
/// out, not only when a route is saved. A channel is a place many people can usually read, and the
/// fact log also holds sign-ins -- a failed one carries the caller's address -- reset links and
/// contact changes. The accounts design says a reset link never goes anywhere but to the person it
/// is for, and this is what keeps that true whatever a route row says.
/// </para>
/// <para>
/// In Core so the settings API can check what it saves without referencing the Discord library.
/// </para>
/// </remarks>
public static class DiscordEventTypes
{
    public const string Moderation = "Moderation";
    public const string Members = "Members";
    public const string Instances = "Instances";
    public const string Group = "Group";
    public const string Discord = "Discord";
    public const string AccessAndSettings = "Access and settings";
    public const string Other = "Other";

    private static readonly string[] GroupOrder =
        [Moderation, Members, Instances, Group, Discord, AccessAndSettings, Other];

    /// <summary>
    /// Types, or starts of type names followed by a dot or a dash, that are never sent. Plumbing is
    /// here as well as secrets: <see cref="FactType.DiscordLogPosted"/> would post about posting.
    /// </summary>
    private static readonly string[] NeverSent =
    [
        "modbot.user.login",
        "modbot.user.password",
        "modbot.user.sign-out-everywhere",
        "modbot.user.contact",
        FactType.DiscordLogPosted,
        FactType.MigrationApplied,
        FactType.PartitionCreated,
        FactType.RetentionPruned,

        // One of a PC's several VRChat clients saying it is in the instance too. Not news: it
        // says nothing about anybody arriving.
        FactType.InstanceClientHere,

        // A moderator's headset coming off or going back on. Not news either: the Live page shows it.
        FactType.InstanceAway,
        FactType.InstanceBack,

        // Somebody looking at, or downloading, a piece of evidence. The lines name the file, and
        // reading them in the audit log needs View evidence; a Discord channel has no such gate,
        // so anybody in it would read what people without that permission may not. Attached, taken
        // off and destroyed stay routable.
        FactType.EvidenceViewed,
        FactType.EvidenceDownloaded,
    ];

    /// <summary>The moderation actions themselves, which lead the picker.</summary>
    private static readonly HashSet<string> ModerationActions = new(StringComparer.Ordinal)
    {
        FactType.MemberBanned,
        FactType.MemberUnbanned,
        FactType.MemberKicked,
        FactType.GroupInstanceKick,
        FactType.GroupInstanceWarn,
        FactType.JoinRequestRejected,
        FactType.JoinRequestBlocked,
    };

    /// <summary>
    /// Types a route does not name of their own, because they go wherever another type goes.
    /// Modbot's entry that an instance ended on its own follows "Instance closed": a channel that
    /// takes one hears about the other, so nobody has to tick a second box for what reads to them
    /// as the same event -- an instance is over.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> FollowedTypes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [FactType.InstanceEndedOnItsOwn] = FactType.GroupInstanceClosed,
    };

    /// <summary>
    /// The type a route lists to take this one: the type itself, or the one it follows. What a
    /// route's event types are checked against, wherever a fact is matched to a route.
    /// </summary>
    public static string RouteTypeOf(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return FollowedTypes.GetValueOrDefault(type, type);
    }

    /// <summary>
    /// Changes to one thing that keep coming: the group's details, a person's profile, a role's
    /// settings. A repeat of one of these -- same type, same subject, same person who did it -- is
    /// written into the post before it rather than posted again (Discord event repeats design §2).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only types whose subject is the thing that changed. Modbot's own group role and group post
    /// edits are left out because their subject is the group, so two different roles would read as
    /// one. Bans, kicks, joins, notes and every other action stay one post each: each of those is
    /// something a moderator reads a channel for, and a count would hide it.
    /// </para>
    /// <para>
    /// Modbot's own accounts, roles and settings are left out too. Who changed what in Modbot is a
    /// record people may need to read line by line.
    /// </para>
    /// </remarks>
    private static readonly HashSet<string> RepeatsFolded = new(StringComparer.Ordinal)
    {
        FactType.GroupInfoChanged,
        FactType.GroupProfileChanged,
        FactType.RoleUpdated,
        FactType.GroupInstanceUpdated,
        FactType.CalendarEventSeriesUpdated,
        FactType.UserProfileChanged,
        FactType.AvatarChanged,
        FactType.DiscordMemberNicknameChanged,
        FactType.DiscordChannelChanged,
        FactType.DiscordRoleChanged,
    };

    /// <summary>Whether a repeat of this type goes into the post before it instead of a new one.</summary>
    public static bool FoldsRepeats(string? type) => type is not null && RepeatsFolded.Contains(type);

    /// <summary>Every type a route may name, in <see cref="FactType"/>'s declaration order.</summary>
    public static IReadOnlyList<string> Sendable { get; } = FactType.All
        .Where(t => CanSend(t) && !FollowedTypes.ContainsKey(t))
        .ToArray();

    /// <summary>The picker's groups, each in declaration order, empty groups left out.</summary>
    public static IReadOnlyList<DiscordEventGroup> Groups { get; } = GroupOrder
        .Select(name => new DiscordEventGroup(name, Sendable.Where(t => GroupOf(t) == name).ToArray()))
        .Where(g => g.Types.Count > 0)
        .ToArray();

    /// <summary>Whether a fact of this type may go to Discord at all.</summary>
    public static bool CanSend(string? type)
    {
        if (string.IsNullOrWhiteSpace(type))
            return false;

        foreach (var blocked in NeverSent)
        {
            if (type.Length == blocked.Length && string.Equals(type, blocked, StringComparison.Ordinal))
                return false;

            if (type.Length > blocked.Length
                && type.StartsWith(blocked, StringComparison.Ordinal)
                && type[blocked.Length] is '.' or '-')
                return false;
        }

        return true;
    }

    /// <summary>The heading a type is listed under. First rule that fits, as design §4 lists them.</summary>
    public static string GroupOf(string type)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (ModerationActions.Contains(type)
            || Starts(type, "modbot.action", "modbot.report", "modbot.evidence", "modbot.review", "modbot.user-profile", "modbot.ai-moderation", "modbot.note", "modbot.watch", "modbot.appeal"))
            return Moderation;

        if (Starts(type,
                "vrchat.group.member", "vrchat.group.role", "vrchat.group.request", "vrchat.group.invite",
                "vrchat.group.members", "vrchat.group.bans", "vrchat.user"))
            return Members;

        if (Starts(type, "vrchat.group.instance", "vrchat.instance", "vrchat.avatar"))
            return Instances;

        if (Starts(type, "vrchat.group"))
            return Group;

        if (Starts(type, "discord"))
            return Discord;

        if (Starts(type, "modbot.user", "modbot.role", "modbot.apikey", "modbot.settings", "modbot.ban-reasons"))
            return AccessAndSettings;

        return Other;
    }

    /// <summary>
    /// The types to keep from a request: sendable ones only, each once, in <see cref="Sendable"/>'s
    /// order so a saved route reads back the same whatever order the boxes were ticked in.
    /// </summary>
    public static IReadOnlyList<string> Clean(IEnumerable<string>? types)
    {
        if (types is null)
            return [];

        var chosen = types
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .ToHashSet(StringComparer.Ordinal);

        return Sendable.Where(chosen.Contains).ToArray();
    }

    /// <summary>Whether the type is one of the prefixes, or starts with one followed by a dot.</summary>
    private static bool Starts(string type, params string[] prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (string.Equals(type, prefix, StringComparison.Ordinal))
                return true;

            if (type.Length > prefix.Length
                && type.StartsWith(prefix, StringComparison.Ordinal)
                && type[prefix.Length] == '.')
                return true;
        }

        return false;
    }
}
