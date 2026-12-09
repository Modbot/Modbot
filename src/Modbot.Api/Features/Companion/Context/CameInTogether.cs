using System.Text.Json.Serialization;
using Modbot.Api.Features.Analytics;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Companion.Context;

/// <summary>One person named on a card as having come in with, or often being here with, somebody.</summary>
/// <param name="Flag">Their own flag reasons in plain words, or null when they have none.</param>
/// <param name="Visits">For "often here with": how many separate visits the two shared. Null for "came in with".</param>
public sealed record TogetherPersonDto(
    [property: JsonPropertyName("subjectId")] string SubjectId,
    [property: JsonPropertyName("displayName")] string? DisplayName,
    [property: JsonPropertyName("flag")] string? Flag = null,
    [property: JsonPropertyName("visits")] int? Visits = null);

/// <summary>
/// Who arrived at about the same time as somebody, worked out from the group's own join records.
/// Nothing is stored: VRChat says neither who invited whom nor who is friends with whom, so this is only
/// "these people joined within <see cref="Window"/> of each other", shown as a fact and never as a verdict.
/// </summary>
internal static class CameInTogether
{
    /// <summary>Joined this close together in one instance: together.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    /// <summary>How far back "often here with" looks, from the server's clock.</summary>
    public static readonly TimeSpan OftenLookBack = TimeSpan.FromDays(90);

    /// <summary>Separate visits two people must have shared to be called often here together. Two can be chance.</summary>
    public const int OftenSmallest = 3;

    /// <summary>The most names either line on a card carries.</summary>
    public const int MostListed = 5;

    /// <summary>One of the person's own joins, and one other join within <see cref="Window"/> of it, if any.</summary>
    internal readonly record struct JoinNear(
        long VisitId,
        DateTimeOffset VisitAt,
        string? OtherId,
        string? OtherName,
        DateTimeOffset? OtherAt);

    /// <summary>A person on a card, before flags are put to them.</summary>
    internal readonly record struct Near(string SubjectId, string? DisplayName, int Visits);

    /// <summary>
    /// The group number of everybody who arrived within <see cref="Window"/> of the person before them,
    /// walking the arrivals in order. Groups of two or more are numbered from 1 in order of arrival;
    /// somebody who came in alone is left out.
    /// </summary>
    public static IReadOnlyDictionary<string, int> Marks(IEnumerable<(string UserId, DateTimeOffset At)> arrivals)
    {
        var marks = new Dictionary<string, int>(StringComparer.Ordinal);
        var ordered = arrivals.OrderBy(a => a.At).ToList();

        var number = 0;
        var start = 0;
        for (var i = 1; i <= ordered.Count; i++)
        {
            if (i < ordered.Count && ordered[i].At - ordered[i - 1].At <= Window)
                continue;

            // The stretch from start to i - 1 is one group.
            if (i - start >= 2)
            {
                number++;
                for (var j = start; j < i; j++)
                    marks.TryAdd(ordered[j].UserId, number);
            }

            start = i;
        }

        return marks;
    }

    /// <summary>
    /// The two lists a card shows, from one person's joins and the joins near each of them. Pure: no database.
    /// </summary>
    /// <param name="since">Joins before this are not counted (<see cref="OftenLookBack"/> before now).</param>
    public static (IReadOnlyList<Near> CameInWith, IReadOnlyList<Near> Often) Count(
        IReadOnlyList<JoinNear> rows,
        DateTimeOffset since)
    {
        var inRange = rows.Where(r => r.VisitAt >= since).ToList();
        if (inRange.Count == 0)
            return ([], []);

        var latest = inRange.MaxBy(r => (r.VisitAt, r.VisitId));

        var cameInWith = inRange
            .Where(r => r.VisitId == latest.VisitId && r.OtherId is not null)
            .OrderBy(r => r.OtherAt)
            .ThenBy(r => r.OtherId, StringComparer.Ordinal)
            .GroupBy(r => r.OtherId!, StringComparer.Ordinal)
            .Select(g => new Near(g.Key, g.Select(r => r.OtherName).FirstOrDefault(n => n is { Length: > 0 }), 1))
            .Take(MostListed)
            .ToList();

        var often = inRange
            .Where(r => r.OtherId is not null)
            .GroupBy(r => r.OtherId!, StringComparer.Ordinal)
            .Select(g => new Near(
                g.Key,
                g.OrderByDescending(r => r.OtherAt).Select(r => r.OtherName).FirstOrDefault(n => n is { Length: > 0 }),
                g.Select(r => r.VisitId).Distinct().Count()))
            .Where(n => n.Visits >= OftenSmallest)
            .OrderByDescending(n => n.Visits)
            .ThenBy(n => n.SubjectId, StringComparer.Ordinal)
            .Take(MostListed)
            .ToList();

        return (cameInWith, often);
    }

    /// <summary>
    /// One read of this person's joins in the look-back, each with the joins of other people in the same
    /// instance within <see cref="Window"/> of it. A visit with nobody near it still comes back, as one row.
    /// </summary>
    public static async Task<IReadOnlyList<JoinNear>> ReadAsync(
        ModbotContext database,
        string subjectId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        const string Sql = """
            SELECT m.id, m.occurred_at, o.subject_id, o.data->>'displayName', o.occurred_at
            FROM modbot_event m
            LEFT JOIN modbot_event o
              ON o.world_id = m.world_id AND o.instance_id = m.instance_id
             AND o.type = @join
             AND o.subject_platform = @vrchat
             AND o.subject_id <> m.subject_id
             AND o.occurred_at >= @outerFrom AND o.occurred_at < @outerTo
             AND o.occurred_at BETWEEN m.occurred_at - @seconds * interval '1 second'
                                   AND m.occurred_at + @seconds * interval '1 second'
            WHERE m.type = @join
              AND m.subject_platform = @vrchat
              AND m.subject_id = @subject
              AND m.world_id IS NOT NULL AND m.instance_id IS NOT NULL
              AND m.occurred_at >= @from AND m.occurred_at < @to
            ORDER BY m.occurred_at DESC, m.id DESC, o.occurred_at, o.id
            """;

        var from = now - OftenLookBack;
        var to = now.AddDays(1);

        return await new AnalyticsSql(database).ReadAsync(
            Sql,
            r => new JoinNear(
                r.GetInt64(0),
                AnalyticsSql.InstantOf(r, 1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                AnalyticsSql.InstantOrNull(r, 4)),
            ct,
            ("join", FactType.InstanceJoined),
            ("vrchat", (short)FactPlatform.VRChat),
            ("subject", subjectId),
            ("seconds", Window.TotalSeconds),
            ("from", from.ToUniversalTime()),
            ("to", to.ToUniversalTime()),
            ("outerFrom", (from - Window).ToUniversalTime()),
            ("outerTo", (to + Window).ToUniversalTime()));
    }
}
