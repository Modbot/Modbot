using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;

namespace Modbot.Analytics.Facts;

/// <summary>
/// Appends facts to <c>modbot_event</c>, deduplicating client reports at the ingest boundary.
/// </summary>
/// <remarks>
/// <para>
/// Deduplication is a <em>windowed range check</em>, not a unique index (spec 5.7.1). Ranges are
/// not expressible as a unique constraint, and the bucketed alternative -- hashing
/// <c>floor(timestamp / 5s)</c> -- fails at bucket boundaries: two clients reporting the same
/// join at 14:00:04.9 and 14:00:05.1 land in different buckets and both get written. That failure
/// is silent and intermittent, which is the worst kind.
/// </para>
/// <para>
/// A range check alone is not enough either, because it is a check-then-insert: six clients
/// reporting at once all read "no existing fact" before any of them writes. Serialisation comes
/// from a transaction-scoped PostgreSQL advisory lock keyed on the logical event, so only reports
/// of the <em>same</em> event queue behind one another and unrelated ingest runs at full speed.
/// </para>
/// </remarks>
public sealed class FactWriter : IFactWriter
{
    /// <summary>
    /// Used until the settings row exists. Spec 5.7.1: bounded above by the 15-second genuine
    /// leave-and-rejoin, below by residual clock skew after clients synchronise to server time.
    /// </summary>
    public const int DefaultWindowSeconds = 5;

    private readonly ModbotContext _db;
    private readonly IModbotClock _clock;

    /// <summary>
    /// Joins the key parts. A control character rather than ':' because VRChat ids are arbitrary
    /// user-chosen text (spec 3.1.1) and a printable separator could appear inside one, letting
    /// two different events collide on one lock.
    /// </summary>
    private const char KeySeparator = '\u001f';

    private int? _windowSeconds;

    private readonly FactSignal? _signal;

    private readonly ISightingRecorder? _sightings;

    /// <param name="signal">Pulsed after each insert, so live readers look now rather than at their next check.</param>
    /// <param name="sightings">
    /// Told about each inserted fact, so the people it names count as seen now rather than when
    /// the profile sync's next pass reads the fact back. See <see cref="ISightingRecorder"/>.
    /// </param>
    public FactWriter(ModbotContext db, IModbotClock clock, FactSignal? signal = null, ISightingRecorder? sightings = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);

        _db = db;
        _clock = clock;
        _signal = signal;
        _sightings = sightings;
    }

    public async Task<FactWriteResult> WriteAsync(FactRecord fact, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fact);

        // The one place a fact type is checked. It is checked for shape, never against a list:
        // a type Modbot has never seen is legitimate and must be storable, but "Banned",
        // "vrchat..ban" and "VRChat.Ban" are bugs in a producer, and letting them into a log that
        // is queried by prefix for years would cost far more than refusing them here.
        if (!FactType.IsWellFormed(fact.Type))
        {
            throw new ArgumentException(
                $"'{fact.Type}' is not a well-formed fact type. Expected lowercase dot-separated "
                + "segments such as 'vrchat.group.member.ban'; see FactType.",
                nameof(fact));
        }

        ArgumentNullException.ThrowIfNull(fact);

        if (!FactDeduplication.AppliesTo(fact.Source))
        {
            var inserted = await InsertAsync(fact, ct);
            await RecordSeenAsync(fact);

            return new FactWriteResult(inserted, WasDeduplicated: false);
        }

        var window = TimeSpan.FromSeconds(await WindowSecondsAsync(ct));

        // Transaction-scoped, so the lock is released by the commit that makes the new fact
        // visible -- the next holder therefore always sees it.
        // The instant, not the clock reading: the client sends VRChat's local time, and the
        // window arithmetic below and the row both want UTC. The context converts on the way to
        // the database as well; this keeps the value the caller gets back consistent with it.
        fact = fact with { OccurredAt = fact.OccurredAt.ToUniversalTime() };

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        var transaction = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(ct)
            : null;

        FactWriteResult result;

        try
        {
            var key = LockKey(fact);
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext({key})::bigint)", ct);

            var existing = await FindRecordedAsync(fact, window, ct);
            if (existing is { } already)
            {
                await RecordSupportingReportAsync(fact, already, ct);
                result = new FactWriteResult(already.Id, WasDeduplicated: true);
            }
            else
            {
                result = new FactWriteResult(await InsertAsync(fact, ct), WasDeduplicated: false);
            }

            if (transaction is not null)
                await transaction.CommitAsync(ct);
        }
        finally
        {
            if (transaction is not null)
                await transaction.DisposeAsync();
        }

        // Once the writer's own transaction is committed and gone, so the person's row is not
        // held locked for as long as the advisory lock is. A report that turned out to be a
        // duplicate never gets here: the first report counted. Inside a caller's transaction the
        // helper skips itself, for the reason given on it.
        if (!result.WasDeduplicated)
            await RecordSeenAsync(fact);

        return result;
    }

    /// <summary>
    /// Marks the people the fact names as seen, the moment the fact is in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Until 2026-09-29 <c>last_seen_at</c> moved only when the profile sync's next pass read the
    /// fact back out of the log, so the People page and the audit log could disagree about when
    /// somebody was last seen. The fact comes first and this is a convenience on top of it, so
    /// nothing here may cost the fact: a failure is swallowed the way the linker's is, and the
    /// profile sync's pass records the same sighting from the log as the catch-up.
    /// </para>
    /// <para>
    /// <strong>Skipped inside a caller's transaction.</strong> An import batches thousands of
    /// records in one, and a moderation action commits its fact with its own rows. In PostgreSQL a
    /// failed statement aborts the whole transaction, so a failure here, however well swallowed,
    /// would make the caller's next statement fail and roll back their facts. And a row it did
    /// write would stay locked until the caller commits, holding up every companion report about
    /// that person for as long as an import runs. Those facts are recorded by the pass instead.
    /// </para>
    /// <para>
    /// Not the caller's token: the fact is committed by the time this runs, and a cancellation
    /// arriving now would turn a written fact into an error that makes a sync think it was not
    /// written and write it again. One small statement runs to its end.
    /// </para>
    /// </remarks>
    private async Task RecordSeenAsync(FactRecord fact)
    {
        if (_sightings is null || _db.Database.CurrentTransaction is not null)
            return;

        try
        {
            await _sightings.RecordAsync(fact, CancellationToken.None);
        }
        catch (Exception)
        {
        }
    }

    public async Task<IReadOnlyList<FactWriteResult>> WriteManyAsync(
        IEnumerable<FactRecord> facts,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var results = new List<FactWriteResult>();

        // One at a time: each deduplicated fact takes its own lock, and holding several at once
        // across a batch is how you turn independent ingest into a deadlock.
        foreach (var fact in facts)
            results.Add(await WriteAsync(fact, ct));

        return results;
    }

    /// <summary>
    /// Identifies the logical event: the same person having the same thing happen to them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The timestamp is deliberately absent. Including it would put reports of one event under
    /// different locks, which is exactly the serialisation the lock exists to provide.
    /// </para>
    /// <para>
    /// So are the world and the instance, and that is the point of them being absent. A lock has
    /// to cover everything <see cref="FindRecordedAsync"/> can match, and since a report that
    /// does not know where it happened now matches one that does (import design §6.1), two such
    /// reports keyed on their instances would take two different locks and both pass the
    /// check-then-insert. The cost is that one person having the same thing happen in two
    /// instances at once queues, which is not a thing that happens.
    /// </para>
    /// </remarks>
    private static string LockKey(FactRecord fact) => string.Join(
        KeySeparator,
        (short)fact.SubjectPlatform,
        fact.SubjectId,
        fact.Type);

    public async Task<long?> AlreadyRecordedAsync(
        FactRecord fact,
        TimeSpan within,
        CancellationToken ct = default)
        => (await FindRecordedAsync(fact, within, ct))?.Id;

    /// <summary>The fact already recording this event, with what a second report needs to know about it.</summary>
    /// <param name="OccurredAt">
    /// The stored fact's own time, not the arriving report's. They are within the window of each
    /// other and can fall either side of a month boundary, and this is the one retention prunes by.
    /// </param>
    private readonly record struct RecordedFact(long Id, DateTimeOffset OccurredAt, string? Data);

    /// <remarks>
    /// Where the event happened is compared only when both sides know it. A report that names an
    /// instance and one that does not are the same kick of the same person at the same moment,
    /// and calling them two events writes the kick down twice -- which is what an import did to
    /// every in-instance action it met, because an imported record never carries an instance
    /// (import design §6.1). Two *known* and different instances stay two events, because they
    /// are two.
    /// </remarks>
    private async Task<RecordedFact?> FindRecordedAsync(
        FactRecord fact,
        TimeSpan within,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fact);

        var at = fact.OccurredAt.ToUniversalTime();

        // Clamped rather than subtracted outright: a record dated to the year 1 is junk, but a
        // window that ran off the end of the calendar would throw and take a whole import with it.
        var from = within < at - DateTimeOffset.MinValue ? at - within : DateTimeOffset.MinValue;
        var to = within < DateTimeOffset.MaxValue - at ? at + within : DateTimeOffset.MaxValue;

        var candidates = _db.Events
            .AsNoTracking()
            .Where(e => e.SubjectPlatform == fact.SubjectPlatform
                     && e.SubjectId == fact.SubjectId
                     && e.Type == fact.Type
                     && e.OccurredAt >= from
                     && e.OccurredAt <= to);

        // Built as separate clauses rather than one expression so that the query says nothing
        // about a column neither side can speak for: when the arriving fact has no world, every
        // world is a match, and there is no filter to write.
        if (fact.WorldId is { } world)
            candidates = candidates.Where(e => e.WorldId == null || e.WorldId == world);

        if (fact.InstanceId is { } instance)
            candidates = candidates.Where(e => e.InstanceId == null || e.InstanceId == instance);

        var ordered = candidates
            // Earliest wins: spec 5.7 says whichever report arrives first sets the window, and
            // ordering by time rather than id keeps that stable if ids are ever filled in later.
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Id)
            .Select(e => new { e.Id, e.OccurredAt, e.Data });

        // A saved clip is one file, not one moment: two clips saved by one moderator within the
        // window are two clips, and only the same file reported again (a retried batch) is the
        // same one. The file's fingerprint is its identity, so it is compared too. Few rows: one
        // moderator's clips inside a few seconds.
        if (fact.Type == FactType.InstanceClipSaved)
        {
            var hash = Text(fact.Data?[ClipKeys.Hash]);
            var same = (await ordered.ToListAsync(ct))
                .FirstOrDefault(e => hash is not null && StoredClipHash(e.Data) == hash);

            return same is null ? null : new RecordedFact(same.Id, same.OccurredAt, same.Data);
        }

        var match = await ordered.FirstOrDefaultAsync(ct);

        return match is null ? null : new RecordedFact(match.Id, match.OccurredAt, match.Data);
    }

    private static string? Text(System.Text.Json.Nodes.JsonNode? node)
        => node is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>The fingerprint a stored clip-saved fact carries, or null.</summary>
    private static string? StoredClipHash(string? data)
    {
        if (string.IsNullOrWhiteSpace(data))
            return null;

        try
        {
            return Text(System.Text.Json.Nodes.JsonNode.Parse(data)?[ClipKeys.Hash]);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes down that another client saw the same thing, beside the fact rather than as one.
    /// </summary>
    /// <remarks>
    /// <para>Two clients independently reporting one arrival is better evidence than one, and until
    /// this row existed the second report was counted in the ingest response and then thrown away.
    /// It goes in its own table because facts are immutable and because a second fact would turn
    /// one arrival into two everywhere anything is added up.</para>
    /// <para>The client already named on the fact is skipped. A client that retries a batch resends
    /// reports the server has seen, and recording those would make one client saying a thing twice
    /// look like two clients agreeing -- which is the whole value of the row.</para>
    /// </remarks>
    private async Task RecordSupportingReportAsync(FactRecord report, RecordedFact existing, CancellationToken ct)
    {
        if (ClientReport.DeviceIdOf(report.Data) is not { } device)
            return;

        if (ClientReport.DeviceIdOf(existing.Data) == device)
            return;

        // The advisory lock already serialises reports of this event; the conflict clause covers
        // the same client reporting it again in a later batch.
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"""
             INSERT INTO modbot_event_report (fact_id, occurred_at, device_id, reported_at)
             VALUES ({existing.Id}, {existing.OccurredAt}, {device}, {_clock.UtcNow})
             ON CONFLICT DO NOTHING
             """,
            ct);
    }

    private async Task<long> InsertAsync(FactRecord fact, CancellationToken ct)
    {
        var data = await WithHeldRolesAsync(fact, ct);

        var entity = new ModbotEvent
        {
            OccurredAt = fact.OccurredAt,
            OccurredBefore = fact.OccurredBefore,
            ObservedAt = _clock.UtcNow,
            Type = fact.Type,
            TypeRaw = fact.TypeRaw,
            SubjectPlatform = fact.SubjectPlatform,
            SubjectId = fact.SubjectId,
            ActorPlatform = fact.ActorPlatform,
            ActorId = fact.ActorId,
            WorldId = fact.WorldId,
            InstanceId = fact.InstanceId,
            Source = fact.Source,
            Data = data?.ToJsonString() ?? "{}",
        };

        _db.Events.Add(entity);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch
        {
            // A failed insert -- most often no partition covers occurred_at -- must not leave the
            // fact queued to be retried by the next unrelated SaveChanges on this context.
            _db.Entry(entity).State = EntityState.Detached;
            throw;
        }

        // Which decision this fact belongs to, before it is let out of sight. A ban and the
        // instance kick that threw the person out of the instance are one decision and have to
        // count as one (spec 5.3.2). A type that is in no pair -- which is nearly every fact --
        // costs a dictionary lookup here and nothing else.
        //
        // A failure links nothing and loses nothing: the fact is already written, and the review
        // run relinks what it finds unlinked. A link that cost a fact would be the wrong trade.
        try
        {
            await FactLinker.LinkAsync(_db, entity, _clock.UtcNow, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Only the link rows are dropped. Clearing the whole change tracker would throw away
            // whatever the caller had pending around this write.
            foreach (var entry in _db.ChangeTracker.Entries<LinkedFact>().ToList())
                entry.State = EntityState.Detached;
        }

        // Which automatic feature and rule caused it, for a writer that says so. Same trade as the
        // link: the fact is already written, so a failure here loses only the cause rows.
        if (fact.CausedBy is { Count: > 0 })
        {
            try
            {
                await WriteCausesAsync(entity, fact.CausedBy, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                foreach (var entry in _db.ChangeTracker.Entries<FactCause>().ToList())
                    entry.State = EntityState.Detached;
            }
        }

        // VRChat's or Discord's own entry for a role change takes the cause of the Modbot fact behind
        // it, in whichever order the two arrive, and a ban takes the cause of its follower. Same
        // trade as above: only the copied rows are lost on a failure, and the review run finds them.
        try
        {
            await FactCauser.CauseAsync(_db, entity, _clock.UtcNow, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            foreach (var entry in _db.ChangeTracker.Entries<FactCause>().ToList())
                entry.State = EntityState.Detached;
        }

        _db.Entry(entity).State = EntityState.Detached;
        _signal?.Pulse();

        return entity.Id;
    }

    /// <summary>One row per distinct feature and rule; asking for the same one twice writes it once.</summary>
    private async Task WriteCausesAsync(ModbotEvent entity, IReadOnlyList<CauseRef> causes, CancellationToken ct)
    {
        var now = _clock.UtcNow;

        foreach (var cause in causes.DistinctBy(c => (c.Feature, c.RuleId)))
        {
            _db.FactCauses.Add(new FactCause
            {
                FactId = entity.Id,
                OccurredAt = entity.OccurredAt,
                Feature = cause.Feature,
                RuleId = cause.RuleId ?? string.Empty,
                RuleName = cause.RuleName ?? string.Empty,
                FoundAt = now,
            });
        }

        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The payload with the roles its people held when it happened saved alongside (see
    /// <see cref="HeldRoles"/>), so a Discord route decides on the roles of the moment rather than
    /// the roles when it posts.
    /// </summary>
    /// <remarks>
    /// Skipped for client presence reports: they are the busiest ingest there is, and a route that
    /// meets one works the roles out from the recorded role changes instead. Skipped too when the
    /// producer already supplied roles, and when nobody in the fact is a person.
    /// </remarks>
    private async Task<System.Text.Json.Nodes.JsonObject?> WithHeldRolesAsync(FactRecord fact, CancellationToken ct)
    {
        // Skipped for imports too, recognised by the import id an imported fact carries rather
        // than by its source, which is now the source the record really came from: roles at a
        // date years back are not something the recorded role changes can answer, and it would be
        // a query per record on a path that runs for thousands (import design §5).
        if (fact.Source is FactSource.Companion
            || fact.Data?.ContainsKey(ImportedFact.ImportIdKey) == true
            || fact.Data?.ContainsKey(HeldRoles.Key) == true)
        {
            return fact.Data;
        }

        var people = await PeopleDirectory.LoadAsync(
            _db, [(fact.SubjectPlatform, fact.SubjectId), (fact.ActorPlatform, fact.ActorId)], _clock.UtcNow, ct);

        _groupId ??= await _db.Settings
            .AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => s.ManagedGroupId)
            .FirstOrDefaultAsync(ct) ?? string.Empty;

        var roles = await RoleHistory.ForFactAsync(
            _db, people, _groupId, fact.SubjectPlatform, fact.SubjectId, fact.ActorPlatform, fact.ActorId, fact.OccurredAt, ct);

        if (roles is null)
            return fact.Data;

        // A copy: the caller's object may be reused for the next fact.
        var data = fact.Data is null
            ? new System.Text.Json.Nodes.JsonObject()
            : (System.Text.Json.Nodes.JsonObject)fact.Data.DeepClone();

        data[HeldRoles.Key] = roles.ToJson();
        return data;
    }

    private string? _groupId;

    private async Task<int> WindowSecondsAsync(CancellationToken ct)
    {
        // Read, never created: ingest can legitimately run before onboarding writes the row, and
        // a read path that writes is a surprise nobody wants in the hot loop.
        _windowSeconds ??= await _db.Settings
            .AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => (int?)s.DedupWindowSeconds)
            .FirstOrDefaultAsync(ct) ?? DefaultWindowSeconds;

        return _windowSeconds.Value;
    }
}
