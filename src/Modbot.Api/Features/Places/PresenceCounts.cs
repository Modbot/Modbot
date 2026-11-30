using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Facts;
using Modbot.Api.Features.Analytics;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Places;

/// <summary>
/// How long people were seen somewhere, how many of them there were, and when.
/// </summary>
/// <remarks>
/// <para>
/// One copy of the session sum, shared by the Worlds page, the world popup, the instance popup
/// and one person's own figures. It used to live inside <c>WorldsAnalyticsQuery</c> as a private
/// method; the popups need the same arithmetic for one world, one instance and one person, and a
/// second copy of it would be a second answer to "how long was this person here" that could
/// disagree with the first.
/// </para>
/// <para>
/// <strong>A person's presence in an instance is the last thing said about them there.</strong> An
/// arrival makes them present, a leave makes them absent, and a repeat of either changes nothing
/// — so each report that changes the state opens a session and the next state change closes it. A
/// session nobody saw the end of closes at the last report from that instance, which is the last
/// moment anything is known. Time nobody was watching is never counted: presence facts exist only
/// while a moderator's companion is in the instance.
/// </para>
/// <para>
/// The world filter is written into the statement rather than passed as an optional parameter,
/// because it is part of the key the sessions are grouped by and narrowing on it cannot change any
/// session's shape. The person filter is applied at the end instead: narrowing
/// to one person first would make "the last report from that instance" mean "the last report about
/// that person", and every session they were not seen to leave would close early.
/// </para>
/// <para>
/// <strong>The instance reads do not use that statement.</strong> They work from the reports
/// themselves (<see cref="CompanionGaps"/>), so that when the moderator reporting an instance crashed
/// and came back, the people missing from their new roster count as having left when the gap began.
/// The world, person and visit figures still use the statement, so in an instance a client crashed in,
/// the instance's figures and its world's can differ.
/// </para>
/// </remarks>
public sealed class PresenceCounts(ModbotContext db)
{
    private readonly AnalyticsSql _sql = new(db);

    /// <summary>
    /// Sessions, from the presence reports, narrowed to a world where asked.
    /// </summary>
    /// <remarks>
    /// The window bounds are always real instants — all of recorded history is expressed as the
    /// widest pair rather than as nulls, so no parameter here is ever typeless.
    /// </remarks>
    /// <param name="bySubjectsInstances">
    /// Only the instances <c>@subject</c> was ever reported in. Every other instance's facts can
    /// change none of that person's sessions, and "the last report from that instance" still counts
    /// everybody's reports there, so this narrows the read without changing any answer about them.
    /// </param>
    private static string Sessions(bool byWorld, bool bySubjectsInstances = false) => $"""
        WITH p AS (
            SELECT e.world_id, e.instance_id, e.subject_id, e.occurred_at, e.id,
                   CASE WHEN e.type = @leave THEN 0 ELSE 1 END AS here
            FROM modbot_event e
            WHERE e.type = ANY(@presence)
              AND e.occurred_at >= @from AND e.occurred_at < @to
              AND e.world_id IS NOT NULL AND e.instance_id IS NOT NULL
              {(byWorld ? "AND e.world_id = @world" : "")}
              {(bySubjectsInstances ? SubjectsInstances : "")}
        ),
        changes AS (
            SELECT p.*,
                   p.here - COALESCE(LAG(p.here) OVER (
                       PARTITION BY p.world_id, p.instance_id, p.subject_id
                       ORDER BY p.occurred_at, p.id), 0) AS change,
                   MAX(p.occurred_at) OVER (PARTITION BY p.world_id, p.instance_id) AS last_report
            FROM p
        ),
        sessions AS (
            SELECT world_id, instance_id, subject_id, change,
                   occurred_at AS started,
                   COALESCE(LEAD(occurred_at) OVER (
                       PARTITION BY world_id, instance_id, subject_id
                       ORDER BY occurred_at, id), last_report) AS ended
            FROM changes
            WHERE change <> 0
        )
        """;

    /// <summary>
    /// The instances <c>@subject</c> was ever reported in, read off the subject index: the
    /// platform is part of that index, so without it every presence fact there is would be scanned.
    /// </summary>
    private const string SubjectsInstancesList = """
        SELECT DISTINCT s.world_id, s.instance_id FROM modbot_event s
        WHERE s.subject_platform = @vrchat AND s.subject_id = @subject
          AND s.type = ANY(@presence)
          AND s.world_id IS NOT NULL AND s.instance_id IS NOT NULL
        """;

    private const string SubjectsInstances = $"""
        AND (e.world_id, e.instance_id) IN ({SubjectsInstancesList})
        """;

    /// <summary>
    /// How long a stretch with no report at all from an instance Modbot has no row for may be before
    /// what comes after it is taken as another instance under the same number.
    /// </summary>
    /// <remarks>
    /// VRChat hands a number out again once an instance closes. For an instance Modbot has a row for,
    /// the row's own open and close times tell two instances under one number apart; for one it has
    /// no row for (somewhere a moderator's companion was that the group's list never showed), nothing
    /// does, and without a bound a visit nobody saw end would run to the last report under that
    /// number in all of history. Cutting at a long silence can only make a visit shorter than it
    /// was, never longer, which is the side a moderator reading "how long were they there" should
    /// be wrong on.
    /// </remarks>
    private const string QuietGap = "3 hours";

    /// <summary>
    /// One person's sessions, each kept inside the life of the instance it happened in, with the
    /// facts that began and ended it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The same rule as <see cref="Sessions"/> -- an arrival makes them present, a leave absent, and a
    /// session nobody saw end closes at the last report from that instance -- with "that instance"
    /// meaning one life of it rather than every instance VRChat ever gave the number to. Each report
    /// is matched to Modbot's row for the instance it was made in (its world and number, between its
    /// opening and its close or last sighting), the way <see cref="ForInstanceAsync"/> bounds an
    /// instance; a report with no such row is grouped by <see cref="QuietGap"/> instead.
    /// </para>
    /// <para>
    /// Only the instances the person was ever reported in are read, off the subject index, so the
    /// popup's cost follows the person's history rather than everybody's.
    /// </para>
    /// </remarks>
    private const string VisitSessions = $"""
        WITH mine AS (
            {SubjectsInstancesList}
        ),
        matched AS (
            SELECT e.world_id, e.instance_id, e.subject_id, e.occurred_at, e.id,
                   CASE WHEN e.type = @leave THEN 0 ELSE 1 END AS here,
                   r.id AS run_id
            FROM modbot_event e
            JOIN mine m ON m.world_id = e.world_id AND m.instance_id = e.instance_id
            LEFT JOIN LATERAL (
                SELECT i.id FROM vrchat_instance i
                WHERE i.world_id = e.world_id AND i.vr_chat_instance_id = e.instance_id
                  AND i.opened_at <= e.occurred_at
                  AND e.occurred_at <= COALESCE(i.closed_at, i.last_seen_at)
                ORDER BY i.opened_at DESC
                LIMIT 1
            ) r ON true
            WHERE e.type = ANY(@presence)
        ),
        breaks AS (
            SELECT matched.*,
                   CASE WHEN run_id IS NULL
                         AND occurred_at - LAG(occurred_at) OVER (
                             PARTITION BY world_id, instance_id, run_id
                             ORDER BY occurred_at, id) > interval '{QuietGap}'
                        THEN 1 ELSE 0 END AS starts_again
            FROM matched
        ),
        p AS (
            SELECT breaks.*,
                   SUM(starts_again) OVER (
                       PARTITION BY world_id, instance_id, run_id
                       ORDER BY occurred_at, id) AS stretch
            FROM breaks
        ),
        changes AS (
            SELECT p.*,
                   p.here - COALESCE(LAG(p.here) OVER (
                       PARTITION BY p.world_id, p.instance_id, p.run_id, p.stretch, p.subject_id
                       ORDER BY p.occurred_at, p.id), 0) AS change,
                   MAX(p.occurred_at) OVER (
                       PARTITION BY p.world_id, p.instance_id, p.run_id, p.stretch) AS last_report
            FROM p
        ),
        sessions AS (
            SELECT world_id, instance_id, subject_id, change,
                   occurred_at AS started,
                   COALESCE(LEAD(occurred_at) OVER (
                       PARTITION BY world_id, instance_id, run_id, stretch, subject_id
                       ORDER BY occurred_at, id), last_report) AS ended,
                   id AS started_id,
                   LEAD(id) OVER (
                       PARTITION BY world_id, instance_id, run_id, stretch, subject_id
                       ORDER BY occurred_at, id) AS ended_id
            FROM changes
            WHERE change <> 0
        )
        """;

    private const string Totals = """
        SELECT (SUM(EXTRACT(EPOCH FROM (ended - started))) / 60.0)::numeric AS minutes,
               COUNT(DISTINCT subject_id)::int AS visitors,
               COUNT(*)::int AS arrivals,
               MAX(ended) AS last_seen_at
        FROM sessions
        WHERE change = 1
        """;

    /// <summary>Minutes seen, distinct people and arrivals for every world in the window.</summary>
    public async Task<IReadOnlyDictionary<string, PlaceCounts>> PerWorldAsync(
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        var sql = $"""
            {Sessions(byWorld: false)}
            SELECT world_id,
                   (SUM(EXTRACT(EPOCH FROM (ended - started))) / 60.0)::numeric AS minutes,
                   COUNT(DISTINCT subject_id)::int AS visitors,
                   COUNT(*)::int AS arrivals,
                   MAX(ended) AS last_seen_at
            FROM sessions
            WHERE change = 1
            GROUP BY world_id
            """;

        var rows = await _sql.ReadAsync(
            sql,
            r => (WorldId: r.GetString(0), Counts: ReadCounts(r, 1)),
            ct,
            Window(AnalyticsSql.DayStart(from), AnalyticsSql.DayEnd(to)));

        return rows.ToDictionary(r => r.WorldId, r => r.Counts, StringComparer.Ordinal);
    }

    /// <summary>Everything recorded about one world, over all of recorded history.</summary>
    public async Task<PlaceCounts> ForWorldAsync(string worldId, CancellationToken ct)
    {
        var sql = $"{Sessions(byWorld: true)}\n{Totals}";

        var rows = await _sql.ReadAsync(
            sql, r => ReadCounts(r, 0), ct, [.. Everything(), ("world", worldId)]);

        return rows.Count > 0 ? rows[0] : PlaceCounts.Nothing;
    }

    /// <summary>
    /// Everything recorded about one instance, bounded to the stretch that instance was open.
    /// </summary>
    /// <remarks>
    /// The bounds matter more here than anywhere else: VRChat hands the same instance number out
    /// again after an instance closes, so presence facts keyed on world and number alone would blend
    /// last Tuesday's evening into tonight's. The instance's own open and close times tell them apart
    /// (<see cref="VRChatInstance"/>).
    /// </remarks>
    public async Task<PlaceCounts> ForInstanceAsync(InstanceLife instance, CancellationToken ct)
        => CountsOf(await StaysInInstanceAsync(instance, ct));

    /// <summary>The instance's figures from stays already read (<see cref="StaysInInstanceAsync"/>).</summary>
    public static PlaceCounts CountsOf(IReadOnlyList<PresenceStay> stays)
    {
        if (stays.Count == 0)
            return PlaceCounts.Nothing;

        return new PlaceCounts(
            MinutesOf(stays),
            stays.Select(s => s.UserId).Distinct(StringComparer.Ordinal).Count(),
            stays.Count,
            stays.Max(s => s.Ended));
    }

    /// <summary>Who was seen in one instance, longest first.</summary>
    public async Task<IReadOnlyList<PersonSeen>> PeopleInInstanceAsync(InstanceLife instance, CancellationToken ct)
        => PeopleOf(await StaysInInstanceAsync(instance, ct));

    /// <summary>Who was seen, longest first, from stays already read (<see cref="StaysInInstanceAsync"/>).</summary>
    public static IReadOnlyList<PersonSeen> PeopleOf(IReadOnlyList<PresenceStay> stays)
        => stays
            .GroupBy(s => s.UserId, StringComparer.Ordinal)
            .Select(g => new PersonSeen(
                g.Key,
                null,
                MinutesOf(g),
                g.Count(),
                g.Min(s => s.Started),
                g.Max(s => s.Ended)))
            .OrderByDescending(p => p.MinutesSeen)
            .ThenBy(p => p.UserId, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Every session in one instance -- who, from when, until when -- oldest first, for counting who
    /// was present at each moment (<see cref="PeoplePresentSeries"/>).
    /// </summary>
    public async Task<IReadOnlyList<PresenceSession>> SessionsInInstanceAsync(InstanceLife instance, CancellationToken ct)
        => SessionsOf(await StaysInInstanceAsync(instance, ct));

    /// <summary>Sessions from stays already read (<see cref="StaysInInstanceAsync"/>).</summary>
    public static IReadOnlyList<PresenceSession> SessionsOf(IReadOnlyList<PresenceStay> stays)
        => stays
            .Select(s => new PresenceSession(s.UserId, s.Started, s.Ended))
            .ToList();

    /// <summary>
    /// Every stay in one instance -- who, from when, until when, and whether their arrival and leave
    /// were seen -- oldest first, with the stretches a moderator's client was gone mended
    /// (<see cref="CompanionGaps"/>).
    /// </summary>
    /// <remarks>
    /// The one place the instance reads get their sessions from. The SQL above cannot tell a
    /// moderator's client that crashed from one that is simply quiet, so the instance reads work from
    /// the reports themselves. The world and person figures still use <see cref="Sessions"/>; in an
    /// instance a client crashed in, the instance's figures and its world's can therefore differ.
    /// </remarks>
    public async Task<IReadOnlyList<PresenceStay>> StaysInInstanceAsync(InstanceLife instance, CancellationToken ct)
    {
        const string Sql = """
            SELECT e.id, e.type, e.subject_id, e.occurred_at, e.data->>'deviceId',
                   COALESCE(e.data->>'otherClientHere' = 'true', false)
            FROM modbot_event e
            WHERE e.type = ANY(@types)
              AND e.occurred_at >= @from AND e.occurred_at < @to
              AND e.world_id = @world AND e.instance_id = @instance
            ORDER BY e.occurred_at, e.id
            """;

        var reports = await _sql.ReadAsync(
            Sql,
            r => new PresenceReport(
                r.GetInt64(0),
                r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                AnalyticsSql.InstantOf(r, 3),
                r.IsDBNull(4) ? null : r.GetString(4),
                r.GetBoolean(5)),
            ct,
            ("types", (string[])[.. AnalyticsSql.PresenceTypes, FactType.InstanceLogStopped]),
            // Inclusive of the moment the instance opened and of the moment it was last known to exist:
            // a presence report stamped on either boundary belongs to this instance.
            ("from", instance.OpenedAt),
            ("to", instance.EndsAt.AddSeconds(1)),
            ("world", instance.WorldId),
            ("instance", instance.Number));

        // Read, never created: the fact writer's own window, which the stays rule needs to know
        // (CompanionGaps).
        var window = await db.Settings.AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => (int?)s.DedupWindowSeconds)
            .FirstOrDefaultAsync(ct) ?? FactWriter.DefaultWindowSeconds;

        return CompanionGaps.Stays(reports, TimeSpan.FromSeconds(window));
    }

    /// <summary>Minutes of people-time in some stays, to a tenth.</summary>
    private static decimal MinutesOf(IEnumerable<PresenceStay> stays)
        => Math.Round(stays.Sum(s => (decimal)(s.Ended - s.Started).Ticks) / TimeSpan.TicksPerSecond / 60m, 1);

    /// <summary>
    /// One person's own figures, over all of recorded history: time seen, where, and how often.
    /// </summary>
    public async Task<PersonCounts> ForPersonAsync(string userId, CancellationToken ct)
    {
        var sql = $"""
            {Sessions(byWorld: false, bySubjectsInstances: true)}
            SELECT (SUM(EXTRACT(EPOCH FROM (ended - started))) / 60.0)::numeric AS minutes,
                   COUNT(DISTINCT world_id)::int AS worlds,
                   COUNT(DISTINCT (world_id, instance_id))::int AS instances,
                   COUNT(*)::int AS arrivals,
                   MIN(started) AS first_seen_at,
                   MAX(ended) AS last_seen_at
            FROM sessions
            WHERE change = 1 AND subject_id = @subject
            """;

        var rows = await _sql.ReadAsync(
            sql,
            r => r.IsDBNull(0)
                ? PersonCounts.Nothing
                : new PersonCounts(
                    Math.Round(r.GetDecimal(0), 1),
                    r.GetInt32(1),
                    r.GetInt32(2),
                    r.GetInt32(3),
                    AnalyticsSql.InstantOrNull(r, 4),
                    AnalyticsSql.InstantOrNull(r, 5)),
            ct,
            [.. Everything(), ("subject", userId), ("vrchat", (short)FactPlatform.VRChat)]);

        return rows.Count > 0 ? rows[0] : PersonCounts.Nothing;
    }

    /// <summary>
    /// One person's visits, newest first, a page at a time: each stretch they were in one instance,
    /// from the report that made them present to the one that made them absent.
    /// </summary>
    /// <remarks>
    /// The same rule everything above adds up by, kept inside each instance's own life (see
    /// <see cref="VisitSessions"/>). Paged by the visit's start and the id of the fact that started
    /// it, which is unique, so two visits starting in the same second are not skipped at a page edge.
    /// </remarks>
    /// <param name="before">The start and first fact of the last visit already shown, or null.</param>
    public async Task<IReadOnlyList<PresenceVisit>> VisitsOfPersonAsync(
        string userId,
        (DateTimeOffset At, long Id)? before,
        int limit,
        CancellationToken ct)
    {
        var sql = $"""
            {VisitSessions}
            SELECT world_id, instance_id, started, ended, started_id, ended_id
            FROM sessions
            WHERE change = 1 AND subject_id = @subject
              {(before is null ? "" : "AND (started, started_id) < (@beforeAt, @beforeId)")}
            ORDER BY started DESC, started_id DESC
            LIMIT @limit
            """;

        (string, object?)[] parameters =
        [
            ("leave", FactType.InstanceLeft),
            ("presence", AnalyticsSql.PresenceTypes),
            ("vrchat", (short)FactPlatform.VRChat),
            ("subject", userId),
            ("limit", limit),
            .. before is { } cursor
                ? new (string, object?)[] { ("beforeAt", cursor.At.ToUniversalTime()), ("beforeId", cursor.Id) }
                : [],
        ];

        return await _sql.ReadAsync(
            sql,
            r => new PresenceVisit(
                r.GetString(0),
                r.GetString(1),
                AnalyticsSql.InstantOf(r, 2),
                AnalyticsSql.InstantOf(r, 3),
                r.GetInt64(4),
                r.IsDBNull(5) ? null : r.GetInt64(5)),
            ct,
            parameters);
    }

    /// <summary>How many presence reports the window holds — below a handful, the figures are thin.</summary>
    public async Task<long> ReportsAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        const string Sql = """
            SELECT COUNT(*) FROM modbot_event e
            WHERE e.type = ANY(@presence) AND e.occurred_at >= @from AND e.occurred_at < @to
            """;

        var rows = await _sql.ReadAsync(Sql, r => r.GetInt64(0), ct,
            ("presence", AnalyticsSql.PresenceTypes),
            ("from", AnalyticsSql.DayStart(from)),
            ("to", AnalyticsSql.DayEnd(to)));

        return rows.Count > 0 ? rows[0] : 0;
    }

    private static PlaceCounts ReadCounts(DbDataReader r, int first)
        => r.IsDBNull(first)
            ? PlaceCounts.Nothing
            : new PlaceCounts(
                Math.Round(r.GetDecimal(first), 1),
                r.GetInt32(first + 1),
                r.GetInt32(first + 2),
                AnalyticsSql.InstantOrNull(r, first + 3));

    /// <summary>All of recorded history, expressed as instants rather than as an absent bound.</summary>
    private static (string Name, object? Value)[] Everything()
        => Window(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);

    private static (string Name, object? Value)[] Window(DateTimeOffset from, DateTimeOffset to) =>
    [
        ("leave", FactType.InstanceLeft),
        ("presence", AnalyticsSql.PresenceTypes),
        ("from", from),
        ("to", to),
    ];

}

/// <summary>
/// Which instance, and over what stretch of time — the three things that tell one evening in an instance
/// from another evening under the same number.
/// </summary>
/// <param name="Number">VRChat's own number for the instance, which is what the fact log carries.</param>
/// <param name="EndsAt">When it closed, or the last moment it was known to exist.</param>
public readonly record struct InstanceLife(string WorldId, string Number, DateTimeOffset OpenedAt, DateTimeOffset EndsAt);

/// <summary>One stretch of one person in one instance, with the facts that began and ended it.</summary>
/// <param name="Ended">When they were seen to leave, or the last report from the instance.</param>
/// <param name="StartedBy">The arrival, or the "already here" report, that made them present.</param>
/// <param name="EndedBy">The leave that made them absent. Null when nobody saw them go.</param>
public readonly record struct PresenceVisit(
    string WorldId,
    string InstanceId,
    DateTimeOffset Started,
    DateTimeOffset Ended,
    long StartedBy,
    long? EndedBy);

/// <summary>One person present in an instance from <paramref name="Started"/> until <paramref name="Ended"/>.</summary>
/// <param name="Ended">When they were seen to leave, or the companion's last report from the instance.</param>
public readonly record struct PresenceSession(string UserId, DateTimeOffset Started, DateTimeOffset Ended);
