using Modbot.Shared.Names;

namespace Modbot.Api.Features.Companion.Context;

/// <summary>
/// Finds the staff member whose name somebody else's name nearly is: an added dot, a swapped
/// letter, a letter changed.
/// </summary>
/// <remarks>
/// <para>Names are compared the way search reads them (lower case, look-alike letters made plain,
/// ASCII punctuation kept), so an added dot or symbol counts as one letter.</para>
/// <para>Up to two letters off, but never more than a third of the shorter name: a name under three
/// letters must match exactly, and one of three to five letters may be one letter off. Without that
/// guard every two-letter name would be "like" half the team.</para>
/// </remarks>
public static class NameLikeStaff
{
    /// <summary>The most letters a name may be off by.</summary>
    public const int MostLettersOff = 2;

    /// <summary>
    /// The staff member the name is like, or null. The closest wins; two equally close are settled
    /// alphabetically so the answer never depends on the order of the list.
    /// </summary>
    /// <param name="name">The name of the person who joined.</param>
    /// <param name="subjectId">Their VRChat id: their own account never matches itself.</param>
    /// <param name="staff">The team: id and display name.</param>
    public static string? Find(string? name, string subjectId, IEnumerable<KeyValuePair<string, string>> staff)
    {
        ArgumentNullException.ThrowIfNull(staff);

        var wanted = NameNormalizer.Searchable(name);
        if (wanted.Length == 0)
            return null;

        string? best = null;
        var bestDistance = int.MaxValue;

        foreach (var (id, displayName) in staff)
        {
            if (string.Equals(id, subjectId, StringComparison.Ordinal))
                continue;

            var other = NameNormalizer.Searchable(displayName);
            if (other.Length == 0)
                continue;

            var allowed = Math.Min(MostLettersOff, Math.Min(wanted.Length, other.Length) / 3);
            var distance = Distance(wanted, other, allowed);

            if (distance > allowed)
                continue;

            if (distance < bestDistance
                || (distance == bestDistance && string.CompareOrdinal(displayName, best) < 0))
            {
                best = displayName;
                bestDistance = distance;
            }
        }

        return best;
    }

    /// <summary>
    /// Changes needed to turn one name into the other: a letter changed, added or taken away, or two
    /// letters next to each other swapped, each counting one. Returns <paramref name="limit"/> plus
    /// one once it is past the limit.
    /// </summary>
    internal static int Distance(string a, string b, int limit)
    {
        if (Math.Abs(a.Length - b.Length) > limit)
            return limit + 1;

        var steps = new int[a.Length + 1, b.Length + 1];

        for (var i = 0; i <= a.Length; i++)
            steps[i, 0] = i;

        for (var j = 0; j <= b.Length; j++)
            steps[0, j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var best = Math.Min(Math.Min(steps[i - 1, j] + 1, steps[i, j - 1] + 1), steps[i - 1, j - 1] + cost);

                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    best = Math.Min(best, steps[i - 2, j - 2] + 1);

                steps[i, j] = best;
            }
        }

        return steps[a.Length, b.Length];
    }
}
