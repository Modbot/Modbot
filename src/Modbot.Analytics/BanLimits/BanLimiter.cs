using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modbot.Analytics.Facts;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Time;
using Npgsql;

namespace Modbot.Analytics.BanLimits;

/// <summary>What the limiter decided about one ban.</summary>
/// <param name="Allowed">False when the person is at the limit and the ban must not go ahead.</param>
/// <param name="PersonKey">Who the ban counted against. Null when ban limits are off.</param>
/// <param name="InHour">Their bans in the last hour, counting this one when it was allowed.</param>
/// <param name="InDay">Their bans in the last day, counting this one when it was allowed.</param>
/// <param name="PassedNow">This ban is the one that put them over: the lock, the audit entry and the alert were made now.</param>
/// <param name="FreeAt">When the lock ends by itself. Null when they are not at a limit.</param>
/// <param name="AlreadyCounted">The same ban was counted before, so nothing was added.</param>
public sealed record BanLimitDecision(
    bool Allowed,
    string? PersonKey,
    int InHour,
    int InDay,
    int PerHour,
    int PerDay,
    bool PassedNow,
    DateTimeOffset? FreeAt,
    bool AlreadyCounted)
{
    /// <summary>What to tell the person whose ban was refused.</summary>
    public string RefusalText()
    {
        var hour = InHour >= PerHour;
        var text = hour
            ? $"You have banned {InHour} people in the last hour, which is the limit of {PerHour}. Your bans are refused"
            : $"You have banned {InDay} people in the last day, which is the limit of {PerDay}. Your bans are refused";

        return FreeAt is { } free
            ? $"{text} until {free.UtcDateTime:yyyy-MM-dd HH:mm} UTC, or until someone else with settings access unlocks you."
            : $"{text} until someone else with settings access unlocks you.";
    }
}

/// <summary>Somebody who cannot ban right now.</summary>
public sealed record BanLimitLockedPerson(
    string PersonKey,
    string DisplayName,
    DateTimeOffset LockedAt,
    string Window,
    int Count,
    DateTimeOffset? FreeAt);

public enum BanLimitUnlockResult
{
    Unlocked,

    /// <summary>They are not at a limit, so there is nothing to lift.</summary>
    NotLocked,

    /// <summary>The account lifting it is the person who is locked.</summary>
    Yourself,
}

/// <summary>
/// How many people one person may ban in an hour and in a day, counted across group and Discord bans.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Reserve, then ban.</strong> <see cref="ReserveAsync"/> checks the limit and counts the ban
/// in one step, under a lock for that person, so two bans made at the same moment cannot both pass
/// the last free place. The ban that would be the 11th of ten is refused.
/// </para>
/// <para>
/// <strong>Record what already happened.</strong> A ban made in VRChat itself cannot be refused.
/// <see cref="RecordAsync"/> counts it at the time VRChat gives, once: the source key names the
/// ban, and a ban that was reserved when the moderator pressed the button and is read back later
/// from VRChat's audit log shares it.
/// </para>
/// <para>
/// <strong>The lock is the count.</strong> Somebody is locked while they are at either limit, so it
/// ends by itself as old bans age out. Lifting it sets a moment before which nothing counts. The
/// lock row only remembers that this stretch has already been alerted, so each one alerts once.
/// </para>
/// </remarks>
public sealed class BanLimiter
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>How far back a ban can still count: a ban older than this lifts nobody into a limit.</summary>
    public static TimeSpan LongestWindow => Day;

    private readonly ModbotContext _db;
    private readonly IFactWriter _facts;
    private readonly EventPartitionMaintainer _partitions;
    private readonly IModbotClock _clock;
    private readonly IDiscordChannelPoster _poster;
    private readonly IEnumerable<IBanLimitHook> _hooks;
    private readonly ILogger<BanLimiter> _log;

    public BanLimiter(
        ModbotContext db,
        IFactWriter facts,
        EventPartitionMaintainer partitions,
        IModbotClock clock,
        IDiscordChannelPoster poster,
        IEnumerable<IBanLimitHook> hooks,
        ILogger<BanLimiter> log)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(partitions);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(poster);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(log);

        _db = db;
        _facts = facts;
        _partitions = partitions;
        _clock = clock;
        _poster = poster;
        _hooks = hooks;
        _log = log;
    }

    /// <summary>
    /// Checks the limit and counts the ban, now, in one step. When it says not allowed, nothing was
    /// counted and the ban must not be made.
    /// </summary>
    /// <param name="sourceKey">Names this ban; asking twice with the same key counts once.</param>
    /// <param name="source">Where the ban is being made, such as <c>modbot</c> or <c>discord</c>.</param>
    public Task<BanLimitDecision> ReserveAsync(BanLimitWho who, string sourceKey, string source, CancellationToken ct)
        => RunAsync(who, sourceKey, source, madeAt: null, ct);

    /// <summary>
    /// Counts a ban that has already been made, at the time it was made. Never refuses; when it puts
    /// the person over, <see cref="BanLimitDecision.PassedNow"/> is true.
    /// </summary>
    public Task<BanLimitDecision> RecordAsync(BanLimitWho who, DateTimeOffset madeAt, string sourceKey, string source, CancellationToken ct)
        => RunAsync(who, sourceKey, source, madeAt, ct);

    /// <summary>
    /// Whether this person could ban right now, without counting a ban. The refusal is the one
    /// <see cref="ReserveAsync"/> gives: reaching the limit locks the person and alerts staff, once.
    /// </summary>
    public async Task<BanLimitDecision> CheckAsync(BanLimitWho who, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(who);

        var settings = await _db.GetSettingsAsync(ct).ConfigureAwait(false);
        if (!settings.BanLimitsOn)
            return new BanLimitDecision(true, null, 0, 0, settings.BanLimitsPerHour, settings.BanLimitsPerDay, false, null, false);

        var now = _clock.UtcNow;
        var key = await BanLimitPeople.KeyOfAsync(_db, who, now, ct).ConfigureAwait(false);

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        await using var transaction = ownsTransaction ? await _db.Database.BeginTransactionAsync(ct).ConfigureAwait(false) : null;
        await LockAsync(key, ct).ConfigureAwait(false);

        var person = await _db.BanLimitPeople.FirstOrDefaultAsync(p => p.PersonKey == key, ct).ConfigureAwait(false);
        var counts = await CountAsync(key, person?.ClearedAt, now, settings, ct).ConfigureAwait(false);

        if (person?.LockedAt is not null && counts.FullWindow is null)
            ClearLock(person);

        BanLimitPassed? passed = null;
        if (counts.FullWindow is { } full && person?.LockedAt is null)
            passed = await LockPersonAsync(who, key, person, full, counts, settings, now, refused: true, ct).ConfigureAwait(false);

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        if (transaction is not null)
            await transaction.CommitAsync(ct).ConfigureAwait(false);

        await TellAsync(passed, settings, ct).ConfigureAwait(false);
        return Decision(counts.FullWindow is null, key, counts, settings, passed is not null, alreadyCounted: false);
    }

    /// <summary>
    /// Takes back a ban that <see cref="ReserveAsync"/> counted but that was never made (VRChat or
    /// Discord refused it), so a failed ban does not use up a place.
    /// </summary>
    public Task ReleaseAsync(string sourceKey, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourceKey);

        return _db.BanLimitBans.Where(b => b.SourceKey == sourceKey).ExecuteDeleteAsync(ct);
    }

    /// <summary>Everyone who cannot ban right now. Nobody, while the limits are off.</summary>
    public async Task<IReadOnlyList<BanLimitLockedPerson>> LockedAsync(CancellationToken ct)
    {
        var settings = await _db.GetSettingsAsync(ct).ConfigureAwait(false);
        if (!settings.BanLimitsOn)
            return [];

        var now = _clock.UtcNow;

        var people = await _db.BanLimitPeople.AsNoTracking()
            .Where(p => p.LockedAt != null)
            .OrderBy(p => p.LockedAt)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var locked = new List<BanLimitLockedPerson>();
        foreach (var person in people)
        {
            var counts = await CountAsync(person.PersonKey, person.ClearedAt, now, settings, ct).ConfigureAwait(false);
            if (counts.FullWindow is not { } window)
                continue;

            locked.Add(new BanLimitLockedPerson(
                person.PersonKey, person.DisplayName, person.LockedAt!.Value, window, counts.CountOf(window), counts.FreeAt));
        }

        return locked;
    }

    /// <summary>
    /// Whether this person cannot ban right now, under any key they could be counted under. Counts
    /// nothing and alerts nobody. Nobody is locked while the limits are off.
    /// </summary>
    public async Task<bool> IsLockedAsync(BanLimitWho who, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(who);

        if (!(await _db.GetSettingsAsync(ct).ConfigureAwait(false)).BanLimitsOn)
            return false;

        var locked = await LockedAsync(ct).ConfigureAwait(false);
        if (locked.Count == 0)
            return false;

        var now = _clock.UtcNow;
        var key = await BanLimitPeople.KeyOfAsync(_db, who, now, ct).ConfigureAwait(false);

        IReadOnlySet<string> keys = key.StartsWith("modbot:", StringComparison.Ordinal) && Guid.TryParse(key.AsSpan("modbot:".Length), out var account)
            ? await BanLimitPeople.KeysOfAccountAsync(_db, account, now, ct).ConfigureAwait(false)
            : new HashSet<string>(StringComparer.Ordinal) { key };

        return locked.Any(p => keys.Contains(p.PersonKey));
    }

    /// <summary>
    /// Lifts a lock: from now on the person starts again from nothing. Refused when the account
    /// lifting it is the person who is locked, whichever of their ids the ban was counted under.
    /// </summary>
    public async Task<BanLimitUnlockResult> UnlockAsync(string personKey, Guid unlockedBy, string unlockedByName, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(personKey);

        var now = _clock.UtcNow;
        var own = await BanLimitPeople.KeysOfAccountAsync(_db, unlockedBy, now, ct).ConfigureAwait(false);
        if (own.Contains(personKey))
            return BanLimitUnlockResult.Yourself;

        var settings = await _db.GetSettingsAsync(ct).ConfigureAwait(false);

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        await using var transaction = ownsTransaction ? await _db.Database.BeginTransactionAsync(ct).ConfigureAwait(false) : null;
        await LockAsync(personKey, ct).ConfigureAwait(false);

        var person = await _db.BanLimitPeople.FirstOrDefaultAsync(p => p.PersonKey == personKey, ct).ConfigureAwait(false);
        if (person is null)
            return BanLimitUnlockResult.NotLocked;

        var counts = await CountAsync(personKey, person.ClearedAt, now, settings, ct).ConfigureAwait(false);
        if (counts.FullWindow is not { } window)
            return BanLimitUnlockResult.NotLocked;

        person.ClearedAt = now;
        person.LockedAt = null;
        person.LockedWhy = null;
        person.LockedCount = null;
        person.MadeInVRChatAt = null;
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        await WriteFactAsync(
            FactType.BanLimitUnlocked,
            personKey,
            now,
            unlockedBy,
            new JsonObject
            {
                ["name"] = person.DisplayName,
                ["count"] = counts.CountOf(window),
                ["window"] = window,
                ["actorDisplayName"] = unlockedByName,
            },
            ct).ConfigureAwait(false);

        if (transaction is not null)
            await transaction.CommitAsync(ct).ConfigureAwait(false);

        return BanLimitUnlockResult.Unlocked;
    }

    private async Task<BanLimitDecision> RunAsync(
        BanLimitWho who, string sourceKey, string source, DateTimeOffset? madeAt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(who);
        ArgumentException.ThrowIfNullOrEmpty(sourceKey);
        ArgumentException.ThrowIfNullOrEmpty(source);

        var settings = await _db.GetSettingsAsync(ct).ConfigureAwait(false);
        if (!settings.BanLimitsOn)
            return new BanLimitDecision(true, null, 0, 0, settings.BanLimitsPerHour, settings.BanLimitsPerDay, false, null, false);

        var now = _clock.UtcNow;
        var key = await BanLimitPeople.KeyOfAsync(_db, who, now, ct).ConfigureAwait(false);

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        await using var transaction = ownsTransaction ? await _db.Database.BeginTransactionAsync(ct).ConfigureAwait(false) : null;

        // Everything below is one person's, one at a time: a second ban for the same person waits
        // here until the first has counted, so it sees the first.
        await LockAsync(key, ct).ConfigureAwait(false);

        var person = await _db.BanLimitPeople.FirstOrDefaultAsync(p => p.PersonKey == key, ct).ConfigureAwait(false);
        var counts = await CountAsync(key, person?.ClearedAt, now, settings, ct).ConfigureAwait(false);

        // A stretch that has run out: the next time they reach a limit is a new one, and alerts again.
        if (person?.LockedAt is not null && counts.FullWindow is null)
            ClearLock(person);

        if (await _db.BanLimitBans.AnyAsync(b => b.SourceKey == sourceKey, ct).ConfigureAwait(false))
        {
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            if (transaction is not null)
                await transaction.CommitAsync(ct).ConfigureAwait(false);

            return Decision(true, key, counts, settings, passedNow: false, alreadyCounted: true);
        }

        BanLimitPassed? passed = null;

        if (madeAt is null)
        {
            if (counts.FullWindow is { } full)
            {
                if (person?.LockedAt is null)
                    passed = await LockPersonAsync(who, key, person, full, counts, settings, now, refused: true, ct).ConfigureAwait(false);

                await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                if (transaction is not null)
                    await transaction.CommitAsync(ct).ConfigureAwait(false);

                await TellAsync(passed, settings, ct).ConfigureAwait(false);
                return Decision(false, key, counts, settings, passed is not null, alreadyCounted: false);
            }

            if (!await TryAddBanAsync(
                    new BanLimitBan { PersonKey = key, At = now, SourceKey = sourceKey, Source = source }, transaction is not null, ct).ConfigureAwait(false))
                return await AlreadyCountedAsync(transaction, key, counts, settings, ct).ConfigureAwait(false);

            counts = await CountAsync(key, person?.ClearedAt, now, settings, ct).ConfigureAwait(false);
        }
        else
        {
            if (!await TryAddBanAsync(
                    new BanLimitBan { PersonKey = key, At = madeAt.Value, SourceKey = sourceKey, Source = source }, transaction is not null, ct).ConfigureAwait(false))
                return await AlreadyCountedAsync(transaction, key, counts, settings, ct).ConfigureAwait(false);

            counts = await CountAsync(key, person?.ClearedAt, now, settings, ct).ConfigureAwait(false);

            // Over, not just at: the ban that reaches the limit exactly is still a ban they were allowed.
            if (counts.OverWindow is { } over)
            {
                if (person?.LockedAt is null)
                    passed = await LockPersonAsync(who, key, person, over, counts, settings, now, refused: false, ct).ConfigureAwait(false);
                else if (person.MadeInVRChatAt is null && CountedIn(madeAt.Value, over, person.ClearedAt, now))
                    passed = await MarkMadeInVRChatAsync(who, key, person, over, counts, settings, now, ct).ConfigureAwait(false);
            }
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        if (transaction is not null)
            await transaction.CommitAsync(ct).ConfigureAwait(false);

        await TellAsync(passed, settings, ct).ConfigureAwait(false);
        return Decision(true, key, counts, settings, passed is not null, alreadyCounted: false);
    }

    /// <summary>
    /// Adds the ban. False when the same ban was counted a moment ago by a call for another person
    /// (the person's lock does not cover the source key's unique index), so it counts once.
    /// </summary>
    private async Task<bool> TryAddBanAsync(BanLimitBan ban, bool canRecover, CancellationToken ct)
    {
        _db.BanLimitBans.Add(ban);
        try
        {
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException e) when (canRecover && e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            _db.Entry(ban).State = EntityState.Detached;
            return false;
        }
    }

    private async Task<BanLimitDecision> AlreadyCountedAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction,
        string key, Counts counts, Settings settings, CancellationToken ct)
    {
        if (transaction is not null)
            await transaction.RollbackAsync(ct).ConfigureAwait(false);

        return Decision(true, key, counts, settings, passedNow: false, alreadyCounted: true);
    }

    private async Task<BanLimitPassed> LockPersonAsync(
        BanLimitWho who,
        string key,
        BanLimitPerson? person,
        string window,
        Counts counts,
        Settings settings,
        DateTimeOffset now,
        bool refused,
        CancellationToken ct)
    {
        if (person is null)
        {
            person = new BanLimitPerson { PersonKey = key };
            _db.BanLimitPeople.Add(person);
        }

        if (!string.IsNullOrWhiteSpace(who.DisplayName))
            person.DisplayName = who.DisplayName.Trim();

        var count = counts.CountOf(window);
        person.LockedAt = now;
        person.LockedWhy = window;
        person.LockedCount = count;
        person.MadeInVRChatAt = refused ? null : now;
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        var limit = window == "hour" ? settings.BanLimitsPerHour : settings.BanLimitsPerDay;

        await WriteFactAsync(
            FactType.BanLimitLocked,
            key,
            now,
            actorId: null,
            new JsonObject
            {
                ["name"] = person.DisplayName,
                ["count"] = count,
                ["window"] = window,
                ["limit"] = limit,
                ["refused"] = refused,
                ["freeAt"] = counts.FreeAt?.ToString("O"),
            },
            ct).ConfigureAwait(false);

        return new BanLimitPassed(who, key, refused, count, window, limit, counts.FreeAt);
    }

    /// <summary>
    /// Whether a ban made at this time is one of the bans in that window, after the last unlock.
    /// </summary>
    private static bool CountedIn(DateTimeOffset madeAt, string window, DateTimeOffset? clearedAt, DateTimeOffset now)
        => madeAt > now - (window == "hour" ? Hour : Day) && (clearedAt is null || madeAt > clearedAt);

    /// <summary>
    /// A ban made in VRChat while the person was already locked by a refusal here: the lock stays as
    /// it is, and staff are told once for the stretch, so the hooks can act on what VRChat allowed.
    /// </summary>
    private async Task<BanLimitPassed> MarkMadeInVRChatAsync(
        BanLimitWho who,
        string key,
        BanLimitPerson person,
        string window,
        Counts counts,
        Settings settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        person.MadeInVRChatAt = now;
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        var count = counts.CountOf(window);
        var limit = window == "hour" ? settings.BanLimitsPerHour : settings.BanLimitsPerDay;

        await WriteFactAsync(
            FactType.BanLimitLocked,
            key,
            now,
            actorId: null,
            new JsonObject
            {
                ["name"] = person.DisplayName,
                ["count"] = count,
                ["window"] = window,
                ["limit"] = limit,
                ["refused"] = false,
                ["freeAt"] = counts.FreeAt?.ToString("O"),
            },
            ct).ConfigureAwait(false);

        return new BanLimitPassed(who, key, false, count, window, limit, counts.FreeAt);
    }

    /// <summary>The staff alert, then the hooks. After the lock is saved, and never able to undo it.</summary>
    private async Task TellAsync(BanLimitPassed? passed, Settings settings, CancellationToken ct)
    {
        if (passed is null)
            return;

        if (settings.BanLimitsChannelId is { Length: > 0 } channel)
        {
            try
            {
                if (!await _poster.PostAsync(channel, AlertText(passed), ct).ConfigureAwait(false))
                    _log.LogWarning("The ban limit alert for {Person} was not posted: Discord did not take it.", passed.PersonKey);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "The ban limit alert for {Person} was not posted.", passed.PersonKey);
            }
        }

        foreach (var hook in _hooks)
        {
            try
            {
                await hook.PassedAsync(passed, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "A ban limit hook failed for {Person}.", passed.PersonKey);
            }
        }
    }

    private static string AlertText(BanLimitPassed passed)
    {
        var name = string.IsNullOrWhiteSpace(passed.Who.DisplayName) ? passed.PersonKey : passed.Who.DisplayName;
        var span = passed.Window == "hour" ? "the last hour" : "the last day";

        var text = passed.Refused
            ? $"{name} banned {passed.Count} people in {span} and has reached the ban limit of {passed.Limit}. Their bans are refused"
            : $"{name} banned {passed.Count} people in {span}, over the ban limit of {passed.Limit}. Those bans were made in VRChat, where Modbot cannot refuse them";

        return passed.FreeAt is { } free
            ? $"{text}, until <t:{free.ToUnixTimeSeconds()}:t> or until someone else with settings access unlocks them."
            : $"{text}, until someone else with settings access unlocks them.";
    }

    private async Task WriteFactAsync(
        string type, string personKey, DateTimeOffset now, Guid? actorId, JsonObject data, CancellationToken ct)
    {
        await _partitions.EnsureForAsync(now, ct).ConfigureAwait(false);

        await _facts.WriteAsync(
            new FactRecord
            {
                Type = type,
                OccurredAt = now,
                SubjectPlatform = FactPlatform.Modbot,
                SubjectId = personKey,
                ActorPlatform = actorId is null ? null : FactPlatform.Modbot,
                ActorId = actorId?.ToString(),
                Source = FactSource.Modbot,
                Data = data,
            },
            ct).ConfigureAwait(false);
    }

    private Task LockAsync(string personKey, CancellationToken ct)
        => _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({"ban_limit:" + personKey}, 0))", ct);

    private static void ClearLock(BanLimitPerson person)
    {
        person.LockedAt = null;
        person.LockedWhy = null;
        person.LockedCount = null;
        person.MadeInVRChatAt = null;
    }

    private static BanLimitDecision Decision(
        bool allowed, string key, Counts counts, Settings settings, bool passedNow, bool alreadyCounted)
        => new(allowed, key, counts.InHour, counts.InDay, settings.BanLimitsPerHour, settings.BanLimitsPerDay, passedNow, counts.FreeAt, alreadyCounted);

    private async Task<Counts> CountAsync(
        string key, DateTimeOffset? clearedAt, DateTimeOffset now, Settings settings, CancellationToken ct)
    {
        var dayFrom = now - Day;

        var ats = await _db.BanLimitBans.AsNoTracking()
            .Where(b => b.PersonKey == key && b.At > dayFrom && (clearedAt == null || b.At > clearedAt))
            .Select(b => b.At)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return Counts.Of(ats, now, settings.BanLimitsPerHour, settings.BanLimitsPerDay);
    }

    /// <summary>One person's bans in the two windows, and what that means for the limits.</summary>
    private sealed record Counts(
        int InHour, int InDay, string? FullWindow, string? OverWindow, DateTimeOffset? FreeAt)
    {
        public int CountOf(string window) => window == "hour" ? InHour : InDay;

        public static Counts Of(IReadOnlyList<DateTimeOffset> ats, DateTimeOffset now, int perHour, int perDay)
        {
            var inDay = ats.OrderBy(a => a).ToList();
            var inHour = inDay.Where(a => a > now - Hour).ToList();

            var hourFull = inHour.Count >= perHour;
            var dayFull = inDay.Count >= perDay;

            // The ban that must age out for one more to fit: the (count - limit)th, counting from the oldest.
            DateTimeOffset? freeAt = null;
            if (hourFull)
                freeAt = inHour[inHour.Count - perHour] + Hour;
            if (dayFull && inDay[inDay.Count - perDay] + Day is var dayFree && (freeAt is null || dayFree > freeAt))
                freeAt = dayFree;

            return new Counts(
                inHour.Count,
                inDay.Count,
                hourFull ? "hour" : dayFull ? "day" : null,
                inHour.Count > perHour ? "hour" : inDay.Count > perDay ? "day" : null,
                freeAt);
        }
    }
}
