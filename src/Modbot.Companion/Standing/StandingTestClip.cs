using Modbot.Shared.Standing;
using StandingReport = Modbot.Shared.Standing.Standing;

namespace Modbot.Companion.Standing;

/// <summary>
/// Puts why the test clip failed into a standing read from a server (issue #44, 2026-12-06).
/// </summary>
/// <remarks>
/// The server only knows the test clip did not pass; this PC knows why. The cross that asks for a
/// test clip gets the failure as its reason (the companion window shows it under the cross) and as
/// its fix (the headset tab shows that), in the few plain words the test gave. Nothing else changes.
/// </remarks>
public static class StandingTestClip
{
    /// <summary>
    /// The same standing with the failure on the test clip cross. Unchanged when there is no
    /// failure, no standing, or no such cross.
    /// </summary>
    public static StandingReport? WithFailure(StandingReport? standing, string? failure)
    {
        if (standing is null || string.IsNullOrWhiteSpace(failure))
            return standing;

        var changed = false;
        var rules = standing.Rules.Select(rule =>
        {
            var conditions = rule.Conditions.Select(condition =>
            {
                if (condition.Met || condition.FixKey != FixKeys.TestClip)
                    return condition;

                changed = true;
                return condition with { Reason = failure, Fix = failure };
            }).ToList();

            return rule with { Conditions = conditions };
        }).ToList();

        return changed ? standing with { Rules = rules } : standing;
    }
}
