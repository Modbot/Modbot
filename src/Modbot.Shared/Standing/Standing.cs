using System.Text.Json.Serialization;

namespace Modbot.Shared.Standing;

/// <summary>
/// Where a moderator stands on the automatic roles, as the server tells a paired companion
/// (2026-12-06): the same ticks and crosses the website's "Where you stand" shows, so the companion
/// window and the headset can show them to someone who is not on the website.
/// </summary>
/// <param name="Rules">The rules that apply to the device's owner, in the website's order. Empty when none does.</param>
/// <param name="Taken">The roles Modbot took from the owner in the last few minutes, newest first.</param>
public sealed record Standing(
    [property: JsonPropertyName("rules")] IReadOnlyList<StandingRule> Rules,
    [property: JsonPropertyName("taken")] IReadOnlyList<StandingTaken> Taken)
{
    /// <summary>Nothing to show: no rule applies and nothing was taken.</summary>
    public static Standing None { get; } = new([], []);
}

/// <summary>One rule that applies to the owner.</summary>
/// <param name="Name">The rule's name, or the name of the role it gives when it has none.</param>
/// <param name="Met">Every condition is met.</param>
/// <param name="Conditions">One line per condition the rule switches on, in the order the role giver checks them.</param>
public sealed record StandingRule(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("met")] bool Met,
    [property: JsonPropertyName("conditions")] IReadOnlyList<StandingCondition> Conditions);

/// <summary>One condition of a rule and where the owner stands on it.</summary>
/// <param name="Label">The condition's name in plain words.</param>
/// <param name="Met">The owner meets it: a tick. Not met is a cross.</param>
/// <param name="Reason">When it is not met, the plain words the audit log and the pop-up use.</param>
/// <param name="Fix">When it is not met and a press fixes it, what to press, in plain words. Null when nothing to press fixes it (a count that has to come down by itself).</param>
/// <param name="FixKey">A word the companion window turns into the press itself (<see cref="FixKeys"/>). Null when there is none.</param>
/// <param name="Count">For a condition that counts: how many there are now.</param>
/// <param name="Max">For a condition that counts: the most the rule allows.</param>
/// <param name="Days">For a condition that counts over days: the look-back.</param>
public sealed record StandingCondition(
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("met")] bool Met,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("fix")] string? Fix,
    [property: JsonPropertyName("fixKey")] string? FixKey,
    [property: JsonPropertyName("count")] int? Count,
    [property: JsonPropertyName("max")] int? Max,
    [property: JsonPropertyName("days")] int? Days);

/// <summary>A role Modbot took from the owner.</summary>
/// <param name="Id">What makes two of these the same take: the grant's id.</param>
/// <param name="Role">The role's name, or the rule's name when the role's is not known.</param>
/// <param name="Reason">Which condition failed, in the plain words of <see cref="StandingCondition.Reason"/>.</param>
/// <param name="TakenAt">When it was taken, by the server's clock.</param>
public sealed record StandingTaken(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("takenAt")] DateTimeOffset TakenAt);

/// <summary>The presses the companion window knows how to make for a cross.</summary>
public static class FixKeys
{
    /// <summary>Open the Clips page.</summary>
    public const string Clips = "clips";

    /// <summary>Record and play back a test clip now.</summary>
    public const string TestClip = "test-clip";
}
