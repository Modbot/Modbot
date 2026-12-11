namespace Modbot.Core.Data.Entities;

/// <summary>
/// Which automatic feature, and which of its rules, caused a fact.
/// </summary>
/// <remarks>
/// <para>
/// <strong>This is a derived table, not part of the fact</strong>, for the reason
/// <see cref="LinkedFact"/> gives: facts are never mutated (see <see cref="ModbotEvent"/>), and a
/// cause is often learned after the fact landed -- VRChat's own entry for a role change arrives
/// after the Modbot fact that explains it -- so it is written beside the facts and can be thrown
/// away and rebuilt from them. Payloads keep their own <c>ruleId</c> and <c>ruleName</c>.
/// </para>
/// <para>
/// One row per fact, feature and rule, so an AutoMod action asked for by two rules has two rows.
/// </para>
/// </remarks>
public class FactCause
{
    /// <summary>The fact that was caused.</summary>
    public long FactId { get; set; }

    /// <summary>
    /// The fact's own <c>occurred_at</c>. Kept here because <c>modbot_event</c> is partitioned by
    /// it, and a join that does not name it reads every partition.
    /// </summary>
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>The feature's key, one of <see cref="CauseFeatures"/>. Never renamed.</summary>
    public string Feature { get; set; } = string.Empty;

    /// <summary>
    /// The rule's id, as text because ids are opaque and a gate step or a setting has no Guid.
    /// Empty when the feature has no rule.
    /// </summary>
    public string RuleId { get; set; } = string.Empty;

    /// <summary>The rule's name when the cause was written, so a deleted rule can still be named.</summary>
    public string RuleName { get; set; } = string.Empty;

    /// <summary>When Modbot worked the cause out, from <c>IModbotClock</c>.</summary>
    public DateTimeOffset FoundAt { get; set; }

    /// <summary>
    /// The Modbot fact, or the follower of a ban, whose cause this row copies. Null for a fact's own
    /// rows. A Modbot fact some row names here has been paired with one entry, so it is never paired
    /// with a second.
    /// </summary>
    public long? SourceFactId { get; set; }
}
