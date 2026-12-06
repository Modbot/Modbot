using System.Text.Json.Serialization;

namespace Modbot.Companion.Overlay;

/// <summary>One person the Find box found.</summary>
/// <param name="SubjectId">Their VRChat id.</param>
/// <param name="DisplayName">Their name; null when Modbot has none on record.</param>
public sealed record FoundPerson(
    [property: JsonPropertyName("subjectId")] string SubjectId,
    [property: JsonPropertyName("displayName")] string? DisplayName);

/// <summary>The server's answer to a find.</summary>
public sealed record FindResults(
    [property: JsonPropertyName("people")] IReadOnlyList<FoundPerson> People);

/// <summary>
/// What the Find box shows: up to five people, the ones seen tonight first.
/// </summary>
/// <remarks>
/// <para>"Seen tonight" is whoever this client already knows from the instance it is in (the roster,
/// those who left a moment ago, the audit log's events and the people here), matched here by a
/// case-insensitive piece of the name; the rest come from the server's own records, which hold anyone
/// Modbot has ever seen, including someone a member named a minute ago.</para>
/// <para>Inside each of the two groups, the better the name matches the higher it sits: the whole name,
/// then the start of the name, then the start of any word in it, then anywhere in it. Ties keep the order
/// they arrived in. Nobody is listed twice; a person seen tonight stays in the first group.</para>
/// </remarks>
public static class FindMatches
{
    public const int Limit = 5;

    public static IReadOnlyList<FoundPerson> Combine(
        string query,
        IEnumerable<FoundPerson> seenTonight,
        IEnumerable<FoundPerson> fromServer)
    {
        var term = query.Trim();
        if (term.Length == 0)
            return [];

        var taken = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<FoundPerson>(Limit);

        foreach (var person in Ranked(term, seenTonight, mustMatch: true).Concat(Ranked(term, fromServer, mustMatch: false)))
        {
            if (result.Count == Limit)
                break;

            if (taken.Add(person.SubjectId))
                result.Add(person);
        }

        return result;
    }

    private static IEnumerable<FoundPerson> Ranked(string term, IEnumerable<FoundPerson> people, bool mustMatch)
        => people
            .Select((person, index) => (person, index, rank: Rank(term, person.DisplayName)))
            .Where(item => !mustMatch || item.rank < NoMatch)
            .OrderBy(item => item.rank)
            .ThenBy(item => item.index)
            .Select(item => item.person);

    private const int NoMatch = 4;

    /// <summary>0 the whole name, 1 the start of it, 2 the start of a word in it, 3 anywhere, 4 none.</summary>
    private static int Rank(string term, string? name)
    {
        if (string.IsNullOrEmpty(name))
            return NoMatch;

        if (name.Equals(term, StringComparison.OrdinalIgnoreCase))
            return 0;

        if (name.StartsWith(term, StringComparison.OrdinalIgnoreCase))
            return 1;

        for (var at = name.IndexOf(term, StringComparison.OrdinalIgnoreCase); at >= 0;
            at = name.IndexOf(term, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (at > 0 && !char.IsLetterOrDigit(name[at - 1]))
                return 2;
        }

        return name.Contains(term, StringComparison.OrdinalIgnoreCase) ? 3 : NoMatch;
    }
}
