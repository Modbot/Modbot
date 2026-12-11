namespace Modbot.Core.Data.Entities;

/// <summary>
/// When one group of things that answer without a sign-in last answered somebody (outside access).
/// The table is <c>outside_group_use</c>.
/// </summary>
/// <remarks>
/// One row per group. It is written at most once a minute per group, so the owner's page can say
/// when a webhook, the private calendar link or the public feed was last used without Modbot
/// keeping a row per visit.
/// </remarks>
public class OutsideGroupUse
{
    /// <summary>The group's key, as the outside access list names it. Text, never parsed.</summary>
    public string GroupKey { get; set; } = string.Empty;

    public DateTimeOffset LastAnsweredAt { get; set; }
}
