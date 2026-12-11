using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Audit;

/// <summary>
/// The read side of the cause table: which automatic feature and rule caused each entry on a page,
/// and the lists the filter bar offers.
/// </summary>
/// <remarks>
/// <para>
/// A fixed number of queries for the page, however many rows it has: one for the page's cause rows,
/// then one or two for each feature that appears on it, to learn what its rules are called now. A
/// rule that still exists is shown under its current name, so a rename reaches every old entry; a
/// rule that is gone is shown under the name saved with the entry and marked deleted. The filter
/// works on the rule's id, so a rename never breaks a saved filter.
/// </para>
/// <para>
/// A cause row is readable with the entry it is on: it follows <see cref="AuditVisibility"/>, which
/// has already decided which entries a caller gets, and adds no permission of its own.
/// </para>
/// </remarks>
public static class AuditCauses
{
    /// <summary>
    /// The join gate's rules. A gate step has no row of its own, so its id is a fixed key the gate
    /// writes (<c>RuleCauses</c> in Modbot.Discord) and these are the names it gives them.
    /// </summary>
    private static readonly (string Id, string Name)[] JoinGateRules = [("time-limit", "Time limit"), ("steps-done", "Steps done")];

    private static readonly List<string> FeatureOrder = [.. CauseFeatures.Keys];

    private sealed record CauseRow(long FactId, string Feature, string RuleId, string RuleName);

    /// <summary>
    /// Feature keys from the query string, with the ones this build does not know dropped rather than
    /// refused: a stale bookmark should show the rest of the timeline, not an error page.
    /// </summary>
    public static List<string> ParseFeatures(string[]? values)
        => (values ?? [])
            .SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(v => v.ToLowerInvariant())
            .Where(CauseFeatures.IsKnown)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>Rule ids from the query string. Opaque, so only blanks are dropped.</summary>
    public static List<string> ParseRules(string[]? values)
        => (values ?? [])
            .Select(v => v.Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Fills in <see cref="AuditEntry.CausedBy"/> for every entry given, in the order they came.
    /// </summary>
    public static async Task<IReadOnlyList<AuditEntry>> AttachAsync(
        ModbotContext db, IReadOnlyList<AuditEntry> entries, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(entries);

        if (entries.Count == 0)
            return entries;

        var ids = entries.Select(e => e.Id).Distinct().ToList();
        var earliest = entries.Min(e => e.OccurredAt);
        var latest = entries.Max(e => e.OccurredAt);

        // Bounded by time as well as by id, so the read touches the partitions the page fell in
        // rather than every one the table has (the cause table is partitioned by the fact's time).
        var rows = (await db.FactCauses.AsNoTracking()
                .Where(c => ids.Contains(c.FactId) && c.OccurredAt >= earliest && c.OccurredAt <= latest)
                .Select(c => new CauseRow(c.FactId, c.Feature, c.RuleId, c.RuleName))
                .ToListAsync(ct))
            // A feature this build does not know was written by a newer one; it has no label to show.
            .Where(r => CauseFeatures.IsKnown(r.Feature))
            .ToList();

        if (rows.Count == 0)
            return entries;

        var current = await CurrentNamesAsync(
            db,
            rows.Where(r => r.RuleId.Length > 0).Select(r => (r.Feature, r.RuleId)).Distinct().ToList(),
            ct);

        var byFact = rows
            .GroupBy(r => r.FactId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<AuditCause>)g
                    .OrderBy(r => FeatureOrder.IndexOf(r.Feature))
                    .ThenBy(r => r.RuleName, StringComparer.Ordinal)
                    .ThenBy(r => r.RuleId, StringComparer.Ordinal)
                    .Select(r => Read(r, current))
                    .ToList());

        return entries
            .Select(e => byFact.TryGetValue(e.Id, out var causes) ? e with { CausedBy = causes } : e)
            .ToList();
    }

    private static AuditCause Read(CauseRow row, IReadOnlyDictionary<(string Feature, string RuleId), string?> current)
    {
        var label = CauseFeatures.LabelOf(row.Feature)!;

        // A feature with no rule has nothing to be deleted.
        if (row.RuleId.Length == 0)
            return new AuditCause(row.Feature, label, string.Empty, string.Empty, false);

        return current.TryGetValue((row.Feature, row.RuleId), out var name)
            ? new AuditCause(row.Feature, label, row.RuleId, string.IsNullOrWhiteSpace(name) ? row.RuleName : name, false)
            : new AuditCause(row.Feature, label, row.RuleId, row.RuleName, true);
    }

    /// <summary>
    /// The features that have caused something, each with its rules as they stand now, for the
    /// filter bar. Empty for a caller who may not read the moderation log.
    /// </summary>
    public static async Task<IReadOnlyList<AuditCauseOption>> OptionsAsync(
        ModbotContext db, ModbotPermissions held, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        // Every automatic fact is a moderation entry, so a caller who cannot read that half has no
        // feature to filter by.
        if (!AuditVisibility.CanSee(held, AuditCategory.Moderation))
            return [];

        var used = await db.FactCauses.AsNoTracking()
            .Select(c => c.Feature)
            .Distinct()
            .ToListAsync(ct);

        var options = new List<AuditCauseOption>();

        foreach (var feature in CauseFeatures.Keys.Where(used.Contains))
        {
            var rules = await RulesOfAsync(db, feature, null, ct);
            var named = new List<AuditCauseRule>();

            // A rule with no name of its own (an unnamed automatic role) is listed under the name it
            // was last written with, and not at all if it has never caused anything.
            var unnamed = rules.Where(r => string.IsNullOrWhiteSpace(r.Value)).Select(r => r.Key).ToList();
            var saved = unnamed.Count == 0
                ? []
                : (await db.FactCauses.AsNoTracking()
                        .Where(c => c.Feature == feature && unnamed.Contains(c.RuleId))
                        .Select(c => new { c.RuleId, c.RuleName })
                        .Distinct()
                        .ToListAsync(ct))
                    .Where(c => c.RuleName.Length > 0)
                    .GroupBy(c => c.RuleId)
                    .ToDictionary(g => g.Key, g => g.Min(c => c.RuleName)!, StringComparer.Ordinal);

            foreach (var (id, name) in rules)
            {
                var shown = !string.IsNullOrWhiteSpace(name) ? name : saved.GetValueOrDefault(id);
                if (shown is not null)
                    named.Add(new AuditCauseRule(id, shown));
            }

            options.Add(new AuditCauseOption(
                feature,
                CauseFeatures.LabelOf(feature)!,
                named.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Id, StringComparer.Ordinal).ToList()));
        }

        return options;
    }

    /// <summary>
    /// What each of these rules is called now. A rule that is not in the answer no longer exists; one
    /// whose value is null exists but has no name to show of its own, so the saved one stands.
    /// </summary>
    private static async Task<Dictionary<(string Feature, string RuleId), string?>> CurrentNamesAsync(
        ModbotContext db, IReadOnlyList<(string Feature, string RuleId)> wanted, CancellationToken ct)
    {
        var result = new Dictionary<(string Feature, string RuleId), string?>();

        foreach (var group in wanted.GroupBy(w => w.Feature))
        {
            var found = await RulesOfAsync(db, group.Key, [.. group.Select(w => w.RuleId)], ct);

            foreach (var (id, name) in found)
                result[(group.Key, id)] = name;
        }

        return result;
    }

    /// <summary>
    /// A feature's rules as they stand now, by id: all of them, or only those named in
    /// <paramref name="only"/>. The name is the one the writer would give the rule today, null where
    /// the rule has none of its own.
    /// </summary>
    private static async Task<Dictionary<string, string?>> RulesOfAsync(
        ModbotContext db, string feature, IReadOnlyList<string>? only, CancellationToken ct)
    {
        var ids = only?
            .Select(i => Guid.TryParse(i, out var parsed) ? parsed : (Guid?)null)
            .OfType<Guid>()
            .ToList();

        var rules = new Dictionary<string, string?>(StringComparer.Ordinal);

        switch (feature)
        {
            case CauseFeatures.AutoMod:
            {
                var lists = db.ModerationTermLists.AsNoTracking();
                var topics = db.ModerationTopics.AsNoTracking();
                if (ids is not null)
                {
                    lists = lists.Where(l => ids.Contains(l.Id));
                    topics = topics.Where(t => ids.Contains(t.Id));
                }

                foreach (var l in await lists.Select(l => new { l.Id, l.Name }).ToListAsync(ct))
                    rules[l.Id.ToString()] = l.Name;
                foreach (var t in await topics.Select(t => new { t.Id, t.Name }).ToListAsync(ct))
                    rules[t.Id.ToString()] = t.Name;
                break;
            }

            case CauseFeatures.AutomaticRoles:
            {
                var query = db.AutomaticRoles.AsNoTracking();
                if (ids is not null)
                    query = query.Where(r => ids.Contains(r.Id));

                foreach (var r in await query.Select(r => new { r.Id, r.Name }).ToListAsync(ct))
                    rules[r.Id.ToString()] = r.Name;
                break;
            }

            case CauseFeatures.RoleSync:
            {
                var query = db.DiscordRolePairs.AsNoTracking();
                if (ids is not null)
                    query = query.Where(p => ids.Contains(p.Id));

                foreach (var p in await query
                             .Select(p => new { p.Id, p.VRChatRoleName, p.VRChatRoleId, p.DiscordRoleName, p.DiscordRoleId })
                             .ToListAsync(ct))
                    rules[p.Id.ToString()] = $"{Named(p.VRChatRoleName, p.VRChatRoleId)} and {Named(p.DiscordRoleName, p.DiscordRoleId)}";
                break;
            }

            case CauseFeatures.StaffRoles:
            {
                var query = db.DiscordStaffRoles.AsNoTracking();
                if (ids is not null)
                    query = query.Where(m => ids.Contains(m.Id));

                foreach (var m in await query
                             .Select(m => new { m.Id, m.DiscordRoleName, m.DiscordRoleId, ModbotRole = m.Role.Name })
                             .ToListAsync(ct))
                    rules[m.Id.ToString()] = $"{Named(m.DiscordRoleName, m.DiscordRoleId)} gives {m.ModbotRole}";
                break;
            }

            case CauseFeatures.ListRoles:
            {
                var query = db.DiscordListRoles.AsNoTracking();
                if (ids is not null)
                    query = query.Where(p => ids.Contains(p.Id));

                var pairings = await query
                    .Select(p => new { p.Id, p.ListId, p.DiscordRoleName, p.DiscordRoleId })
                    .ToListAsync(ct);

                var listIds = pairings.Select(p => p.ListId).Distinct().ToList();
                var lists = await db.SavedLists.AsNoTracking()
                    .Where(l => listIds.Contains(l.Id))
                    .Select(l => new { l.Id, l.Name })
                    .ToDictionaryAsync(l => l.Id, l => l.Name, ct);

                foreach (var p in pairings)
                {
                    // A list that is gone leaves the pairing with no name to give; the saved one stands.
                    rules[p.Id.ToString()] = lists.TryGetValue(p.ListId, out var listName)
                        ? $"{listName} gives {Named(p.DiscordRoleName, p.DiscordRoleId)}"
                        : null;
                }

                break;
            }

            case CauseFeatures.Supporters:
            {
                var query = db.SupporterTiers.AsNoTracking();
                if (ids is not null)
                    query = query.Where(t => ids.Contains(t.Id));

                foreach (var t in await query.Select(t => new { t.Id, t.Name }).ToListAsync(ct))
                    rules[t.Id.ToString()] = t.Name;
                break;
            }

            case CauseFeatures.RoleMenus:
            {
                var query = db.DiscordRoleMenus.AsNoTracking();
                if (ids is not null)
                    query = query.Where(m => ids.Contains(m.Id));

                foreach (var m in await query.Select(m => new { m.Id, m.Name }).ToListAsync(ct))
                    rules[m.Id.ToString()] = m.Name;
                break;
            }

            case CauseFeatures.JoinGate:
                foreach (var (id, name) in JoinGateRules)
                    rules[id] = name;
                break;

            // Linked accounts and copied bans are a setting, not a rule: they have none.
        }

        return rules;
    }

    private static string Named(string? name, string id) => !string.IsNullOrWhiteSpace(name) ? name : id;
}
