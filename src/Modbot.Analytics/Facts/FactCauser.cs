using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;

namespace Modbot.Analytics.Facts;

/// <summary>
/// Gives VRChat's and Discord's own entries the cause of the Modbot fact behind them, and gives
/// older Modbot facts the cause rows their writers did not write yet.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Two kinds of row.</strong> A Modbot fact's own rows say which feature and rule did it, and
/// are written with the fact (<see cref="FactRecord.CausedBy"/>). An entry has none of its own: its
/// rows are copies of the Modbot fact's, found by <see cref="FactCauseMatcher"/>, and each copy
/// names its source in <c>source_fact_id</c>. A ban or kick that VRChat's audit log lists copies
/// the rows of the fact it is linked to (<see cref="FactLinker"/>) the same way.
/// </para>
/// <para>
/// <strong>Order of arrival does not matter,</strong> as with links: whichever side lands second looks
/// for the first. Nothing is ever updated or deleted here, so the same facts always give the same
/// rows and a rebuild that runs twice changes nothing the second time.
/// </para>
/// </remarks>
public static class FactCauser
{
    /// <summary>
    /// Which version of the matching the stored rows were found under.
    /// </summary>
    /// <remarks>
    /// <strong>Raise this whenever the matching or the payload reading changes.</strong> A deployment
    /// whose <c>modbot_review_run_state.cause_version</c> is behind goes through the whole log on
    /// its next run, which is also how the facts recorded before causes existed get theirs.
    /// </remarks>
    public const int Version = 1;

    private const int PageSize = 500;

    private static readonly string[] AutoModActionTypes =
    [
        FactType.AutoModMessageDeleted, FactType.AutoModTimeout,
        FactType.AutoModGroupBan, FactType.AutoModGroupRemove,
    ];

    /// <summary>The Modbot facts whose own cause rows can be worked out from their payload.</summary>
    private static readonly string[] OwnCauseTypes =
    [
        FactType.AutoModFlag, FactType.AutoModRulePaused,
        .. AutoModActionTypes,
        FactType.AutomaticRoleGiven, FactType.AutomaticRoleTaken,
        FactType.CopiedRoleGiven, FactType.CopiedRoleTaken, FactType.CopyFailed,
        FactType.ListRoleGiven, FactType.ListRoleTaken,
        FactType.RoleMenuRoleGiven, FactType.RoleMenuRoleTaken,
        FactType.SupporterRoleGiven, FactType.SupporterRoleTaken,
        FactType.DiscordLinkRoleGranted, FactType.DiscordLinkRoleRemoved,
    ];

    /// <summary>
    /// Looks both ways for one freshly written fact: a role change pairs with its partner, and a
    /// ban or kick picks up the cause of the fact it is linked to. Returns the rows written.
    /// </summary>
    /// <remarks>
    /// Cheap to call on every fact: a type that is neither returns before touching the database.
    /// Run it after the fact's own rows and its links are written.
    /// </remarks>
    public static async Task<int> CauseAsync(
        ModbotContext db,
        ModbotEvent fact,
        DateTimeOffset now,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(fact);

        var written = 0;

        if (FactCauseMatcher.IsEntryType(fact.Type) || FactCauseMatcher.IsModbotType(fact.Type))
            written += await MatchAroundAsync(db, fact, await SessionUserIdAsync(db, ct), now, ct);

        if (LinkedActions.MainsOf(fact.Type).Length > 0 || LinkedActions.FollowersOf(fact.Type).Length > 0)
        {
            var links = await db.LinkedFacts.AsNoTracking()
                .Where(l => l.FactId == fact.Id || l.MainFactId == fact.Id)
                .ToListAsync(ct);

            written += await CopyToMainsAsync(db, links, now, ct);
        }

        return written;
    }

    /// <summary>
    /// Goes over everything learned since <paramref name="observedSince"/> and gives what it can its
    /// cause. The safety net under <see cref="CauseAsync"/>, run on the schedule the links are.
    /// </summary>
    public static async Task<int> RelinkAsync(
        ModbotContext db,
        DateTimeOffset? observedSince,
        DateTimeOffset now,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        var session = await SessionUserIdAsync(db, ct);
        var types = FactCauseMatcher.EntryTypes.Concat(FactCauseMatcher.ModbotTypes).ToArray();

        var query = db.Events.AsNoTracking()
            .Where(e => types.Contains(e.Type) && e.OccurredBefore == null);

        if (observedSince is { } since)
            query = query.Where(e => e.ObservedAt > since);

        var anchors = await query.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).ToListAsync(ct);

        var written = 0;

        foreach (var anchor in anchors)
            written += await MatchAroundAsync(db, anchor, session, now, ct);

        var links = db.LinkedFacts.AsNoTracking().AsQueryable();

        if (observedSince is { } linkedSince)
            links = links.Where(l => l.LinkedAt > linkedSince);

        written += await CopyToMainsAsync(db, await links.ToListAsync(ct), now, ct);

        return written;
    }

    /// <summary>
    /// Works out the cause of the whole log: the own rows older Modbot facts lack, the rows of every
    /// linked ban, and the entries of every role change that can be paired.
    /// </summary>
    /// <param name="lockKey">
    /// When set, each page runs in its own short transaction holding this advisory lock, so a long
    /// log does not hold the run's lock for the whole of it. When null the caller's transaction is used.
    /// </param>
    public static async Task<int> RebuildAsync(
        ModbotContext db,
        DateTimeOffset now,
        long? lockKey,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        var written = 0;

        // 1. Own rows first: the pairing copies them.
        long last = 0;
        while (await InPageAsync(db, lockKey, () => BackfillPageAsync(db, last, now, ct), ct) is { } page)
        {
            written += page.Written;
            last = page.LastId;
        }

        // 2. Bans and kicks.
        long lastLink = 0;
        while (await InPageAsync(db, lockKey, () => LinkPageAsync(db, lastLink, now, ct), ct) is { } page)
        {
            written += page.Written;
            lastLink = page.LastId;
        }

        // 3. Role changes.
        var session = await SessionUserIdAsync(db, ct);
        long lastEntry = 0;
        while (await InPageAsync(db, lockKey, () => EntryPageAsync(db, lastEntry, session, now, ct), ct) is { } page)
        {
            written += page.Written;
            lastEntry = page.LastId;
        }

        return written;
    }

    // ── Matching ───────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Pairs the entries and Modbot facts around one fact. The anchor can be either side; what is
    /// loaded reaches wider than the window, because a pair next door can decide who is left over.
    /// </summary>
    private static async Task<int> MatchAroundAsync(
        ModbotContext db,
        ModbotEvent anchor,
        string? session,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var key = FactCauseMatcher.IsEntryType(anchor.Type)
            ? FactCauseMatcher.KeyOfEntry(anchor, session)
            : FactCauseMatcher.KeyOfModbotFact(anchor);

        if (key is not { } wanted)
            return 0;

        var entryFrom = anchor.OccurredAt - 2 * FactCauseMatcher.Window;
        var entryTo = anchor.OccurredAt + 2 * FactCauseMatcher.Window;
        var factFrom = anchor.OccurredAt - 3 * FactCauseMatcher.Window;
        var factTo = anchor.OccurredAt + 3 * FactCauseMatcher.Window;
        var entryTypes = FactCauseMatcher.EntryTypes;
        var modbotTypes = FactCauseMatcher.ModbotTypes;
        var platform = wanted.Platform;
        var person = wanted.PersonId;

        var entries = await db.Events.AsNoTracking()
            .Where(e => entryTypes.Contains(e.Type)
                     && e.SubjectPlatform == platform
                     && e.SubjectId == person
                     && e.OccurredBefore == null
                     && e.OccurredAt >= entryFrom
                     && e.OccurredAt <= entryTo)
            .ToListAsync(ct);

        // A Modbot fact about somebody on the other platform names this person in its payload, so
        // those are read and filtered here; the ones about this person the database narrows down.
        var facts = await db.Events.AsNoTracking()
            .Where(e => modbotTypes.Contains(e.Type)
                     && e.Source == FactSource.Modbot
                     && e.OccurredBefore == null
                     && e.OccurredAt >= factFrom
                     && e.OccurredAt <= factTo
                     && (e.SubjectPlatform != platform || e.SubjectId == person))
            .ToListAsync(ct);

        return await PairAsync(db, entries, facts, session, now, ct);
    }

    /// <summary>One page of entries without a cause, with the Modbot facts around them.</summary>
    private static async Task<Page?> EntryPageAsync(
        ModbotContext db,
        long afterId,
        string? session,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var entryTypes = FactCauseMatcher.EntryTypes;
        var modbotTypes = FactCauseMatcher.ModbotTypes;

        var entries = await db.Events.AsNoTracking()
            .Where(e => e.Id > afterId
                     && entryTypes.Contains(e.Type)
                     && e.OccurredBefore == null
                     && !db.FactCauses.Any(c => c.FactId == e.Id && c.OccurredAt == e.OccurredAt))
            .OrderBy(e => e.Id)
            .Take(PageSize)
            .ToListAsync(ct);

        if (entries.Count == 0)
            return null;

        var written = 0;

        // Entries that are a long way apart do not share Modbot facts, so each stretch reads only its own.
        var ordered = entries.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).ToList();
        var from = 0;

        for (var i = 1; i <= ordered.Count; i++)
        {
            if (i < ordered.Count && ordered[i].OccurredAt - ordered[i - 1].OccurredAt <= 2 * FactCauseMatcher.Window)
                continue;

            var stretch = ordered.GetRange(from, i - from);
            from = i;

            var low = stretch[0].OccurredAt - FactCauseMatcher.Window;
            var high = stretch[^1].OccurredAt + FactCauseMatcher.Window;

            var facts = await db.Events.AsNoTracking()
                .Where(e => modbotTypes.Contains(e.Type)
                         && e.Source == FactSource.Modbot
                         && e.OccurredBefore == null
                         && e.OccurredAt >= low
                         && e.OccurredAt <= high)
                .ToListAsync(ct);

            written += await PairAsync(db, stretch, facts, session, now, ct);
        }

        return new Page(written, entries[^1].Id);
    }

    /// <summary>
    /// Pairs the entries that have no cause with the Modbot facts that explain nothing else yet, and
    /// copies each fact's own rows to its entry.
    /// </summary>
    private static async Task<int> PairAsync(
        ModbotContext db,
        IReadOnlyList<ModbotEvent> entries,
        IReadOnlyList<ModbotEvent> facts,
        string? session,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (entries.Count == 0 || facts.Count == 0)
            return 0;

        var entryIds = entries.Select(e => e.Id).ToList();
        var factIds = facts.Select(f => f.Id).ToList();

        var caused = (await db.FactCauses.AsNoTracking()
                .Where(c => entryIds.Contains(c.FactId))
                .Select(c => c.FactId)
                .Distinct()
                .ToListAsync(ct))
            .ToHashSet();

        var taken = (await db.FactCauses.AsNoTracking()
                .Where(c => c.SourceFactId != null && factIds.Contains(c.SourceFactId.Value))
                .Select(c => c.SourceFactId!.Value)
                .Distinct()
                .ToListAsync(ct))
            .ToHashSet();

        var pairs = FactCauseMatcher.Pair(
            [.. entries.Where(e => !caused.Contains(e.Id))],
            session,
            [.. facts.Where(f => !taken.Contains(f.Id))]);

        if (pairs.Count == 0)
            return 0;

        var pairedFactIds = pairs.Select(p => p.Modbot.Id).ToList();

        var own = (await db.FactCauses.AsNoTracking()
                .Where(c => c.SourceFactId == null && pairedFactIds.Contains(c.FactId))
                .ToListAsync(ct))
            .ToLookup(c => c.FactId);

        var written = 0;

        // A fact with no rows of its own -- a person's change through Modbot -- takes its entry's
        // place and gives it nothing.
        foreach (var (entry, fact) in pairs)
        {
            foreach (var row in own[fact.Id])
            {
                db.FactCauses.Add(Copy(row, entry.Id, entry.OccurredAt, fact.Id, now));
                written++;
            }
        }

        if (written > 0)
            await db.SaveChangesAsync(ct);

        return written;
    }

    // ── Bans and kicks ─────────────────────────────────────────────────────────────────────

    private static async Task<Page?> LinkPageAsync(ModbotContext db, long afterId, DateTimeOffset now, CancellationToken ct)
    {
        var links = await db.LinkedFacts.AsNoTracking()
            .Where(l => l.FactId > afterId)
            .OrderBy(l => l.FactId)
            .Take(PageSize)
            .ToListAsync(ct);

        return links.Count == 0
            ? null
            : new Page(await CopyToMainsAsync(db, links, now, ct), links[^1].FactId);
    }

    /// <summary>
    /// A main fact with no cause takes the rows of its follower: the ban VRChat lists copies the
    /// cause of the Modbot fact that asked for it. One follower is copied per main.
    /// </summary>
    private static async Task<int> CopyToMainsAsync(
        ModbotContext db,
        IReadOnlyList<LinkedFact> links,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (links.Count == 0)
            return 0;

        var followerIds = links.Select(l => l.FactId).Distinct().ToList();
        var mainIds = links.Select(l => l.MainFactId).Distinct().ToList();

        var followerRows = (await db.FactCauses.AsNoTracking()
                .Where(c => followerIds.Contains(c.FactId))
                .ToListAsync(ct))
            .ToLookup(c => c.FactId);

        var caused = (await db.FactCauses.AsNoTracking()
                .Where(c => mainIds.Contains(c.FactId))
                .Select(c => c.FactId)
                .Distinct()
                .ToListAsync(ct))
            .ToHashSet();

        var written = 0;

        foreach (var link in links.OrderBy(l => l.FactId))
        {
            if (caused.Contains(link.MainFactId) || !followerRows[link.FactId].Any())
                continue;

            foreach (var row in followerRows[link.FactId])
            {
                db.FactCauses.Add(Copy(row, link.MainFactId, link.MainOccurredAt, link.FactId, now));
                written++;
            }

            caused.Add(link.MainFactId);
        }

        if (written > 0)
            await db.SaveChangesAsync(ct);

        return written;
    }

    private static FactCause Copy(FactCause row, long factId, DateTimeOffset occurredAt, long sourceFactId, DateTimeOffset now)
        => new()
        {
            FactId = factId,
            OccurredAt = occurredAt,
            Feature = row.Feature,
            RuleId = row.RuleId,
            RuleName = row.RuleName,
            FoundAt = now,
            SourceFactId = sourceFactId,
        };

    // ── Own rows from the payload ──────────────────────────────────────────────────────────

    /// <summary>One page of Modbot facts that have no cause rows of their own, given what their payload says.</summary>
    private static async Task<Page?> BackfillPageAsync(ModbotContext db, long afterId, DateTimeOffset now, CancellationToken ct)
    {
        var page = await db.Events.AsNoTracking()
            .Where(e => e.Id > afterId && e.Source == FactSource.Modbot && OwnCauseTypes.Contains(e.Type))
            .OrderBy(e => e.Id)
            .Take(PageSize)
            .ToListAsync(ct);

        if (page.Count == 0)
            return null;

        var ids = page.Select(e => e.Id).ToList();

        var has = (await db.FactCauses.AsNoTracking()
                .Where(c => c.SourceFactId == null && ids.Contains(c.FactId))
                .Select(c => c.FactId)
                .Distinct()
                .ToListAsync(ct))
            .ToHashSet();

        var pairNames = await PairNamesAsync(db, page, ct);
        var written = 0;

        foreach (var fact in page.Where(f => !has.Contains(f.Id)))
        {
            foreach (var cause in OwnCauses(fact, pairNames).DistinctBy(c => (c.Feature, c.RuleId)))
            {
                db.FactCauses.Add(new FactCause
                {
                    FactId = fact.Id,
                    OccurredAt = fact.OccurredAt,
                    Feature = cause.Feature,
                    RuleId = cause.RuleId,
                    RuleName = cause.RuleName,
                    FoundAt = now,
                });
                written++;
            }
        }

        if (written > 0)
            await db.SaveChangesAsync(ct);

        return new Page(written, page[^1].Id);
    }

    /// <summary>The role sync pairs a page of facts name, by id, as "VRChat role and Discord role".</summary>
    private static async Task<Dictionary<string, string>> PairNamesAsync(
        ModbotContext db, IReadOnlyList<ModbotEvent> facts, CancellationToken ct)
    {
        var wanted = new HashSet<Guid>();

        foreach (var fact in facts.Where(f => f.Type is FactType.CopiedRoleGiven or FactType.CopiedRoleTaken or FactType.CopyFailed))
        {
            using var document = FactCauseMatcher.Parse(fact.Data);

            if (FactCauseMatcher.Text(document, "pairId") is { } text && Guid.TryParse(text, out var id))
                wanted.Add(id);
        }

        if (wanted.Count == 0)
            return [];

        var pairs = await db.DiscordRolePairs.AsNoTracking()
            .Where(p => wanted.Contains(p.Id))
            .ToListAsync(ct);

        return pairs.ToDictionary(
            p => p.Id.ToString(),
            p => $"{Named(p.VRChatRoleName, p.VRChatRoleId)} and {Named(p.DiscordRoleName, p.DiscordRoleId)}",
            StringComparer.Ordinal);
    }

    /// <summary>
    /// The cause rows a Modbot fact's payload names. Nothing is made up: a payload with no id for
    /// its rule gives no row, and a missing name falls back to the id. The words are the ones the
    /// writers use (<c>RuleCauses</c> in Modbot.Discord, which this project cannot reach).
    /// </summary>
    private static IEnumerable<CauseRef> OwnCauses(ModbotEvent fact, IReadOnlyDictionary<string, string> pairNames)
    {
        using var document = FactCauseMatcher.Parse(fact.Data);
        string? Text(string name) => FactCauseMatcher.Text(document, name);

        switch (fact.Type)
        {
            case FactType.AutoModFlag or FactType.AutoModRulePaused:
                if (Text("ruleId") is { } flagRule)
                    yield return new CauseRef(CauseFeatures.AutoMod, flagRule, Text("ruleName") ?? string.Empty);
                break;

            case var type when Array.IndexOf(AutoModActionTypes, type) >= 0:
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("rules", out var rules)
                    && rules.ValueKind == JsonValueKind.Array)
                {
                    foreach (var rule in rules.EnumerateArray())
                    {
                        if (rule.ValueKind == JsonValueKind.Object
                            && rule.TryGetProperty("ruleId", out var id) && id.ValueKind == JsonValueKind.String
                            && !string.IsNullOrWhiteSpace(id.GetString()))
                        {
                            var name = rule.TryGetProperty("ruleName", out var n) && n.ValueKind == JsonValueKind.String
                                ? n.GetString() : null;

                            yield return new CauseRef(CauseFeatures.AutoMod, id.GetString()!, name ?? string.Empty);
                        }
                    }
                }
                break;

            case FactType.AutomaticRoleGiven or FactType.AutomaticRoleTaken:
                if (Text("ruleId") is { } autoRule)
                    yield return new CauseRef(
                        CauseFeatures.AutomaticRoles,
                        autoRule,
                        Text("ruleName") ?? $"Rule for {Text("roleName") ?? Text("roleId")}");
                break;

            case FactType.CopiedRoleGiven or FactType.CopiedRoleTaken or FactType.CopyFailed:
                if (Text("pairId") is { } pairId)
                    yield return new CauseRef(CauseFeatures.RoleSync, pairId, pairNames.GetValueOrDefault(pairId) ?? pairId);
                else if (Text("mappingId") is { } mappingId)
                {
                    var discordRole = Text("roleName") ?? Text("roleId") ?? string.Empty;

                    yield return new CauseRef(
                        CauseFeatures.StaffRoles,
                        mappingId,
                        Text("modbotRoleName") is { } modbotRole ? $"{discordRole} gives {modbotRole}" : discordRole);
                }
                break;

            case FactType.ListRoleGiven or FactType.ListRoleTaken:
                if (Text("listRoleId") is { } listRole)
                    yield return new CauseRef(
                        CauseFeatures.ListRoles,
                        listRole,
                        $"{Text("listName") ?? Text("listId")} gives {Text("roleName") ?? Text("roleId")}");
                break;

            case FactType.RoleMenuRoleGiven or FactType.RoleMenuRoleTaken:
                if (Text("menuId") is { } menu)
                    yield return new CauseRef(CauseFeatures.RoleMenus, menu, Text("menuName") ?? menu);
                break;

            case FactType.SupporterRoleGiven or FactType.SupporterRoleTaken:
                yield return new CauseRef(CauseFeatures.Supporters, Text("tierId") ?? string.Empty, string.Empty);
                break;

            case FactType.DiscordLinkRoleGranted or FactType.DiscordLinkRoleRemoved:
                yield return new CauseRef(CauseFeatures.LinkedRoles, string.Empty, string.Empty);
                break;
        }
    }

    private static string Named(string? name, string id) => !string.IsNullOrWhiteSpace(name) ? name : id;

    // ── Pieces ─────────────────────────────────────────────────────────────────────────────

    private sealed record Page(int Written, long LastId);

    private static async Task<string?> SessionUserIdAsync(ModbotContext db, CancellationToken ct)
        => await db.Settings.AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => s.VRChatSessionUserId)
            .FirstOrDefaultAsync(ct);

    /// <summary>Runs one page, in a short transaction of its own under the run's advisory lock when a key is given.</summary>
    private static async Task<Page?> InPageAsync(
        ModbotContext db, long? lockKey, Func<Task<Page?>> work, CancellationToken ct)
    {
        if (lockKey is not { } key)
            return await work();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})", ct);

        var result = await work();
        await transaction.CommitAsync(ct);

        return result;
    }
}
