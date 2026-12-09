using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modbot.Core.Calendar;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Logging;
using Modbot.Core.Security;
using Modbot.Core.Time;
using Modbot.Core.Twitch;
using Modbot.VRChat.Calendar;
using Serilog;

namespace Modbot.Api.Features.Calendar;

public enum CalendarTwitchOutcome
{
    /// <summary>Twitch is not set up, or Keep Twitch schedule updated is off and nothing is being removed.</summary>
    Off = 1,

    /// <summary>Everything is as it should be, or waiting for edits to settle.</summary>
    NothingToDo = 2,

    /// <summary>At least one write went through.</summary>
    Written = 3,

    /// <summary>Twitch is limiting Modbot, or the lane stopped this pass. Nothing was retried.</summary>
    Stopped = 4,

    /// <summary>Twitch refused something, and nothing went through.</summary>
    Failed = 5,
}

/// <param name="Calls">How many requests went to Twitch in the pass.</param>
public sealed record CalendarTwitchResult(CalendarTwitchOutcome Outcome, int Calls = 0);

/// <summary>
/// Keeps the channel's Twitch schedule in line with the events planned in Modbot (Twitch schedule plan §4.4
/// to §4.6). One pass every twenty seconds, from <see cref="CalendarTwitchService"/>. Modelled on
/// <see cref="CalendarGooglePublisher"/>.
/// </summary>
/// <remarks>
/// <para>
/// An event has many entries (<see cref="CalendarTwitchEntryRow"/>): a weekly entry for each day of the week
/// it repeats on, or a single entry for each date in the next 28 days. What each should say comes from
/// <see cref="CalendarTwitchPlanner"/>; an entry is written only when its marker
/// (<see cref="CalendarTwitchBody.Fingerprint"/>) differs from the one on its row. The pass makes the
/// plan true in this order: delete what is no longer wanted, change what differs, make what is missing,
/// then cancel the dates of weekly entries.
/// </para>
/// <para>
/// <strong>A rate limit is never retried</strong> (CLAUDE.md). A 429 stops every call until
/// <see cref="Settings.TwitchStoppedUntil"/>; the pass after that makes one call as a probe. Every write
/// is made with the owner's token and never an app token. Writes are at least
/// <see cref="TwitchScheduleLimit.WriteGap"/> apart, at most <see cref="TwitchScheduleLimit.MostCallsAPass"/>
/// calls a pass.
/// </para>
/// <para>
/// <strong>A create that got no answer</strong> may have been made. The row has no Twitch id then, and a
/// minute later the schedule is read around the start: exactly one entry that says what was sent, and that no
/// other row holds, is taken as ours; none means the entry is made again. An entry with no id is never changed
/// or deleted.
/// </para>
/// <para>
/// <strong>One date of a weekly entry</strong> can only be cancelled while it is the next one, and Twitch
/// cancels the next date whatever is asked. The cancel is sent, the entry read back, and a cancel that
/// landed on another date is held as a failure; it is not undone.
/// </para>
/// </remarks>
public sealed class CalendarTwitchPublisher
{
    public static readonly TimeSpan SettleFor = TimeSpan.FromSeconds(20);

    /// <summary>How long after a call with no answer the entry is tried again: a create is then read back first.</summary>
    public static readonly TimeSpan NoAnswerWait = TimeSpan.FromMinutes(1);

    /// <summary>A cancelled date of a weekly entry must end within this long after the planned start.</summary>
    public static readonly TimeSpan CancelWindow = TimeSpan.FromDays(8);

    /// <summary>The slot of a weekly entry's date starts with this, then the weekly slot, then the date.</summary>
    public const string DatePrefix = "date:";

    /// <summary>The marker of an entry found on Twitch as Modbot's own after a create with no answer: what it says is not known, so it is written once more.</summary>
    public const string AdoptedMarker = "adopted";

    /// <summary>A date row whose cancel is done.</summary>
    public const string CancelledMarker = "cancelled";

    /// <summary>A date row whose cancel Twitch accepted; the entry is read back next.</summary>
    public const string PatchedMarker = "patched";

    /// <summary>A date row whose cancel got no answer; the entry is read to see whether it went through.</summary>
    public const string PatchUnknownMarker = "patch-unknown";

    /// <summary>The marker of a place that is on Twitch.</summary>
    public const string PlaceMarker = "twitch";

    public const string WrongDateError = "Twitch cancelled a different date than planned.";

    public const string MaybeThereError = "Twitch may already have this entry.";

    private readonly ModbotContext _db;
    private readonly IModbotClock _clock;
    private readonly ISecretProtector _protector;
    private readonly TwitchClient _twitch;
    private readonly TwitchUserSignIn _signIn;
    private readonly CalendarFacts _facts;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly ILogger _log;

    // ── One pass ─────────────────────────────────────────────────────────────────────────
    private Modbot.Core.Data.Entities.Settings _settings = null!;
    private CalendarTwitchSettings _tw = null!;
    private bool _removing;
    private DateTimeOffset _now;
    private string? _token;
    private bool _refreshedToken;
    private int _calls;
    private int _budget;
    private int _writes;
    private bool _stopped;
    private bool _wrote;
    private Dictionary<Guid, List<CalendarTwitchEntryRow>> _rows = [];
    private readonly List<(CalendarEvent Event, JsonObject Data)> _failures = [];

    public CalendarTwitchPublisher(
        ModbotContext db,
        IModbotClock clock,
        ISecretProtector protector,
        TwitchClient twitch,
        TwitchUserSignIn signIn,
        CalendarFacts facts,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        ILogger? log = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(twitch);
        ArgumentNullException.ThrowIfNull(signIn);
        ArgumentNullException.ThrowIfNull(facts);

        _db = db;
        _clock = clock;
        _protector = protector;
        _twitch = twitch;
        _signIn = signIn;
        _facts = facts;
        _delay = delay ?? Task.Delay;
        _log = (log ?? Log.Logger).ForContext(LogArea.Name, LogArea.Sync);
    }

    private string ClientId => _settings.TwitchClientId!;

    private string ChannelId => _settings.TwitchChannelId!;

    private bool OutOfCalls => _stopped || _calls >= _budget;

    public async Task<CalendarTwitchResult> RunOnceAsync(CancellationToken ct = default)
    {
        _settings = await _db.GetSettingsAsync(ct).ConfigureAwait(false);
        _tw = CalendarTwitchSettings.Of(_settings);

        var sending = CalendarTwitch.Ready(_tw);
        _removing = _settings.TwitchScheduleRemoving && CalendarTwitch.SetUp(_tw);

        if ((!sending && !_removing)
            || string.IsNullOrWhiteSpace(_settings.TwitchChannelId)
            || string.IsNullOrWhiteSpace(_settings.TwitchClientId))
        {
            return new CalendarTwitchResult(CalendarTwitchOutcome.Off);
        }

        _now = _clock.UtcNow;

        // Cold stop: nothing of any kind goes to Twitch before then.
        if (_settings.TwitchStoppedUntil is { } until && _now < until)
            return new CalendarTwitchResult(CalendarTwitchOutcome.Stopped);

        // The first pass after a stop is one call, as a probe.
        _budget = _settings.TwitchStoppedUntil is null ? TwitchScheduleLimit.MostCallsAPass : 1;
        _token = null;
        _refreshedToken = false;
        _calls = 0;
        _writes = 0;
        _stopped = false;
        _wrote = false;
        _failures.Clear();

        var activeIds = await _db.CalendarTwitchEntries
            .Where(r => r.RemovedAt == null)
            .Select(r => r.EventId)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);

        var removing = _removing;

        var events = await _db.CalendarEvents
            .Where(e => activeIds.Contains(e.Id)
                || (!removing
                    && e.PublishToTwitch
                    && e.DeletedAt == null
                    && (e.State == CalendarEventStates.Scheduled || e.State == CalendarEventStates.Open)))
            .OrderBy(e => e.UpdatedAt)
            .ToListAsync(ct).ConfigureAwait(false);

        var eventIds = events.Select(e => e.Id).ToList();

        _rows = (await _db.CalendarTwitchEntries
                .Where(r => eventIds.Contains(r.EventId))
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(r => r.EventId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var places = await _db.CalendarEventPlaces
            .Where(p => p.Place == CalendarPlaces.TwitchSchedule && eventIds.Contains(p.EventId))
            .ToDictionaryAsync(p => p.EventId, ct).ConfigureAwait(false);

        // What each place said before this pass, so a change of state writes its fact.
        var was = places.ToDictionary(p => p.Key, p => (p.Value.State, OnTwitch: p.Value.SentFingerprint is not null));

        foreach (var calendarEvent in events)
        {
            var rows = RowsOf(calendarEvent.Id);

            var plan = _removing
                ? CalendarTwitchPlan.Remove
                : CalendarTwitchPlanner.Plan(calendarEvent, calendarEvent.PublishToTwitch, _tw, _now);

            switch (plan.Mode)
            {
                case CalendarTwitchMode.Remove:
                    await RemoveAsync(calendarEvent, rows, ct).ConfigureAwait(false);
                    break;

                case CalendarTwitchMode.Sync:
                    await SyncAsync(calendarEvent, plan, rows, ct).ConfigureAwait(false);
                    break;
            }

            Summarise(calendarEvent, plan, rows, places);
        }

        // Delete Modbot's entries from Twitch is done once nothing of Modbot's is left on Twitch.
        if (_removing && _rows.Values.All(rows => rows.All(r => r.RemovedAt is not null)))
        {
            _settings.TwitchScheduleRemoving = false;
            _log.Information("Every entry Modbot put on the Twitch schedule is removed");
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        await RecordFactsAsync(events, places, was, ct).ConfigureAwait(false);

        var outcome = _wrote ? CalendarTwitchOutcome.Written
            : _stopped ? CalendarTwitchOutcome.Stopped
            : _failures.Count > 0 ? CalendarTwitchOutcome.Failed
            : CalendarTwitchOutcome.NothingToDo;

        return new CalendarTwitchResult(outcome, _calls);
    }

    private List<CalendarTwitchEntryRow> RowsOf(Guid eventId)
    {
        if (!_rows.TryGetValue(eventId, out var rows))
            _rows[eventId] = rows = [];

        return rows;
    }

    private static CalendarTwitchEntryRow? Find(List<CalendarTwitchEntryRow> rows, string slot) =>
        rows.FirstOrDefault(r => r.Slot == slot);

    private static bool IsDate(CalendarTwitchEntryRow row) => row.Slot.StartsWith(DatePrefix, StringComparison.Ordinal);

    private static string DateSlot(CalendarTwitchDate date) =>
        DatePrefix + date.Slot + ":" + date.PlannedStartsAt.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    // ── Take entries off ─────────────────────────────────────────────────────────────────

    private async Task RemoveAsync(CalendarEvent calendarEvent, List<CalendarTwitchEntryRow> rows, CancellationToken ct)
    {
        foreach (var row in rows.Where(r => r.RemovedAt is null && IsDate(r)).ToList())
            MarkRemoved(row);

        foreach (var row in rows.Where(r => r.RemovedAt is null).ToList())
            await DeleteAsync(calendarEvent, row, ct).ConfigureAwait(false);
    }

    private static string DeleteMarker(CalendarEvent calendarEvent) =>
        "delete:" + calendarEvent.UpdatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture);

    private async Task DeleteAsync(CalendarEvent calendarEvent, CalendarTwitchEntryRow row, CancellationToken ct)
    {
        // An entry with no id is never deleted or changed: Twitch has not told us it exists.
        if (row.TwitchId is not { } id)
        {
            MarkRemoved(row);
            return;
        }

        var marker = DeleteMarker(calendarEvent);

        if (Held(row, marker))
            return;

        if (await CallAsync(t => _twitch.DeleteEntryAsync(t, ClientId, ChannelId, id, ct), write: true, ct).ConfigureAwait(false)
            is not { } result)
        {
            return;
        }

        if (result.Failure is null || result.Failure.Problem == TwitchProblem.NotFound)
        {
            MarkRemoved(row);
            _wrote = true;
        }
        else if (result.Failure.Problem == TwitchProblem.Unavailable)
        {
            NoAnswer(row);
        }
        else
        {
            Refused(calendarEvent, row, "delete", result.Failure, marker);
        }
    }

    private void MarkRemoved(CalendarTwitchEntryRow row)
    {
        row.TwitchId = null;
        row.State = CalendarPlaceStates.Removed;
        row.SentMarker = null;
        row.FailedMarker = null;
        row.Error = null;
        row.ErrorAt = null;
        row.RemovedAt = _now;
        row.UpdatedAt = _now;
    }

    private void ForgetDates(List<CalendarTwitchEntryRow> rows, string weeklySlot)
    {
        var prefix = DatePrefix + weeklySlot + ":";

        foreach (var row in rows.Where(r => r.RemovedAt is null && r.Slot.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            MarkRemoved(row);
    }

    // ── Make the entries match the plan ──────────────────────────────────────────────────

    private async Task SyncAsync(CalendarEvent calendarEvent, CalendarTwitchPlan plan, List<CalendarTwitchEntryRow> rows, CancellationToken ct)
    {
        var wanted = new HashSet<string>(plan.Entries.Select(e => e.Slot), StringComparer.Ordinal);

        // 1. What is no longer wanted. A date row is not an entry: it is looked after with the dates.
        foreach (var row in rows.Where(r => r.RemovedAt is null && !IsDate(r) && !wanted.Contains(r.Slot)).ToList())
        {
            await DeleteAsync(calendarEvent, row, ct).ConfigureAwait(false);

            if (row.RemovedAt is not null)
                ForgetDates(rows, row.Slot);
        }

        // 2. What differs.
        foreach (var entry in plan.Entries)
        {
            if (Find(rows, entry.Slot) is { RemovedAt: null, TwitchId: not null } row)
                await UpdateAsync(calendarEvent, entry, row, ct).ConfigureAwait(false);
        }

        // 3. What is missing.
        foreach (var entry in plan.Entries)
            await CreateAsync(calendarEvent, entry, rows, ct).ConfigureAwait(false);

        // 4. The dates of weekly entries.
        await DatesAsync(calendarEvent, plan, rows, ct).ConfigureAwait(false);
    }

    private async Task UpdateAsync(CalendarEvent calendarEvent, CalendarTwitchEntry entry, CalendarTwitchEntryRow row, CancellationToken ct)
    {
        var body = entry.Body;
        var marker = body.Fingerprint();

        if (row.SentMarker == marker || Held(row, marker) || Settling(calendarEvent) || row.TwitchId is not { } id)
            return;

        var single = body.Kind == CalendarTwitchEntryKind.Single;

        // A start is moved only on a single entry that has not started; a weekly entry is never sent a cancel,
        // as that would cancel its next date.
        var change = new TwitchEntryChange(
            StartsAt: single && !entry.Started ? body.StartsAt : null,
            Minutes: body.Minutes,
            CategoryId: body.CategoryId ?? string.Empty,
            Title: body.Title,
            TimeZone: body.TimeZone,
            IsCanceled: single ? body.Cancelled : null);

        if (await CallAsync(t => _twitch.ChangeEntryAsync(t, ClientId, ChannelId, id, change, ct), write: true, ct).ConfigureAwait(false)
            is not { } result)
        {
            return;
        }

        if (result.Failure is null)
            Sent(row, null, marker);
        else if (result.Failure.Problem == TwitchProblem.NotFound)
            GoneOnTwitch(row);
        else if (result.Failure.Problem == TwitchProblem.Unavailable)
            NoAnswer(row);
        else
            Refused(calendarEvent, row, "update", result.Failure, marker);
    }

    private async Task CreateAsync(CalendarEvent calendarEvent, CalendarTwitchEntry entry, List<CalendarTwitchEntryRow> rows, CancellationToken ct)
    {
        var body = entry.Body;

        // Twitch refuses a start in the past, and a cancelled entry is nothing to make.
        if (entry.Started || body.Cancelled || Settling(calendarEvent) || OutOfCalls)
            return;

        var row = Find(rows, entry.Slot);

        if (row is { RemovedAt: null, TwitchId: not null })
            return;

        var marker = body.Fingerprint();

        if (row is { RemovedAt: null })
        {
            if (Held(row, marker))
                return;

            // A create that got no answer: it may have been made, so look before making it again.
            if (row.ErrorAt is not null && row.FailedMarker is null)
            {
                if (!await ReadBackAsync(calendarEvent, row, body, ct).ConfigureAwait(false))
                    return;
            }
        }
        else if (row is not null)
        {
            // Wanted again after it was taken off: the same row starts over.
            row.RemovedAt = null;
            row.TwitchId = null;
            row.State = CalendarPlaceStates.Waiting;
            row.SentMarker = null;
            row.FailedMarker = null;
            row.Error = null;
            row.ErrorAt = null;
            row.PlannedStartsAt = body.Kind == CalendarTwitchEntryKind.Single ? body.StartsAt : null;
            row.Kind = body.Kind;
            row.UpdatedAt = _now;
        }
        else
        {
            row = new CalendarTwitchEntryRow
            {
                EventId = calendarEvent.Id,
                Slot = entry.Slot,
                PlannedStartsAt = body.Kind == CalendarTwitchEntryKind.Single ? body.StartsAt : null,
                Kind = body.Kind,
                State = CalendarPlaceStates.Waiting,
                UpdatedAt = _now,
            };

            _db.CalendarTwitchEntries.Add(row);
            rows.Add(row);
        }

        var send = new TwitchEntryToSend(
            body.StartsAt, body.TimeZone, body.Minutes, body.Kind == CalendarTwitchEntryKind.Weekly, body.CategoryId, body.Title);

        if (await CallAsync(t => _twitch.CreateEntryAsync(t, ClientId, ChannelId, send, ct), write: true, ct).ConfigureAwait(false)
            is not { } result)
        {
            return;
        }

        if (result.Failure is null)
            Sent(row, result.Value!.Id, marker);
        else if (result.Failure.Problem == TwitchProblem.Unavailable)
            NoAnswer(row);
        else
            Refused(calendarEvent, row, "create", result.Failure, marker);
    }

    /// <summary>
    /// Looks on Twitch for an entry a create with no answer may have made. True when none is there and the
    /// entry is to be made again; false when it was found (and taken), refused, or could not be read now.
    /// </summary>
    private async Task<bool> ReadBackAsync(CalendarEvent calendarEvent, CalendarTwitchEntryRow row, CalendarTwitchBody body, CancellationToken ct)
    {
        if (row.ErrorAt is not { } at || _now - at < NoAnswerWait)
            return false;

        var from = body.StartsAt - TimeSpan.FromMinutes(1);
        var until = body.StartsAt + TimeSpan.FromMinutes(1);

        if (await CallAsync(
                t => _twitch.ScheduleWindowAsync(t, ClientId, ChannelId, from, until, ownerToken: true, ct), write: false, ct).ConfigureAwait(false)
            is not { } read || read.Failure is not null)
        {
            return false;
        }

        var held = _rows.Values.SelectMany(r => r)
            .Where(r => r.RemovedAt is null && r.TwitchId is not null)
            .Select(r => r.TwitchId!)
            .ToHashSet(StringComparer.Ordinal);

        var weekly = body.Kind == CalendarTwitchEntryKind.Weekly;

        var matches = read.Value!
            .Where(e => e.StartsAt == body.StartsAt
                && string.Equals(e.Title, body.Title, StringComparison.Ordinal)
                && e.EndsAt - e.StartsAt == TimeSpan.FromMinutes(body.Minutes)
                && e.IsRecurring == weekly
                && !held.Contains(e.Id))
            .ToList();

        if (matches.Count == 0)
        {
            row.ErrorAt = null;
            return true;
        }

        if (matches.Count > 1)
        {
            Failed(calendarEvent, row, "create", MaybeThereError, body.Fingerprint());
            return false;
        }

        // Ours, but what it says is not known: written once more.
        row.TwitchId = matches[0].Id;
        row.SentMarker = AdoptedMarker;
        row.State = CalendarPlaceStates.Waiting;
        row.FailedMarker = null;
        row.Error = null;
        row.ErrorAt = null;
        row.UpdatedAt = _now;
        return false;
    }

    // ── The dates of weekly entries (§4.5) ───────────────────────────────────────────────

    private async Task DatesAsync(CalendarEvent calendarEvent, CalendarTwitchPlan plan, List<CalendarTwitchEntryRow> rows, CancellationToken ct)
    {
        var current = new HashSet<string>(StringComparer.Ordinal);

        foreach (var date in plan.Dates)
        {
            var slot = DateSlot(date);
            current.Add(slot);

            // Waiting and Held dates make no call: the first is not the next date yet, the second cannot be done.
            if (date.Action == CalendarTwitchDateAction.CancelNow)
                await CancelDateAsync(calendarEvent, date, slot, rows, ct).ConfigureAwait(false);
        }

        // A date that left the plan (it started, or was put back) is done with.
        foreach (var row in rows.Where(r => r.RemovedAt is null && IsDate(r) && !current.Contains(r.Slot)).ToList())
            MarkRemoved(row);
    }

    private async Task CancelDateAsync(
        CalendarEvent calendarEvent, CalendarTwitchDate date, string slot, List<CalendarTwitchEntryRow> rows, CancellationToken ct)
    {
        var dateRow = Find(rows, slot);

        if (dateRow is { RemovedAt: null, SentMarker: CancelledMarker })
            return;

        var held = "date:" + calendarEvent.UpdatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture);

        if (dateRow is { RemovedAt: null } && Held(dateRow, held))
            return;

        // The weekly entry has to be on Twitch to be cancelled.
        if (Find(rows, date.Slot) is not { RemovedAt: null, TwitchId: { } id } weekly || OutOfCalls)
            return;

        if (dateRow is null)
        {
            dateRow = new CalendarTwitchEntryRow
            {
                EventId = calendarEvent.Id,
                Slot = slot,
                PlannedStartsAt = date.PlannedStartsAt,
                Kind = CalendarTwitchEntryKind.Single,
                State = CalendarPlaceStates.Waiting,
                UpdatedAt = _now,
            };

            _db.CalendarTwitchEntries.Add(dateRow);
            rows.Add(dateRow);
        }
        else if (dateRow.RemovedAt is not null)
        {
            dateRow.RemovedAt = null;
            dateRow.TwitchId = null;
            dateRow.State = CalendarPlaceStates.Waiting;
            dateRow.SentMarker = null;
            dateRow.FailedMarker = null;
            dateRow.Error = null;
            dateRow.ErrorAt = null;
            dateRow.PlannedStartsAt = date.PlannedStartsAt;
            dateRow.UpdatedAt = _now;
        }

        // The cancel itself: once. What a second one would hit is not known, so a cancel that got no answer is
        // looked at before it is sent again.
        if (dateRow.SentMarker is not (PatchedMarker or PatchUnknownMarker))
        {
            var change = new TwitchEntryChange(IsCanceled: true);

            if (await CallAsync(t => _twitch.ChangeEntryAsync(t, ClientId, ChannelId, id, change, ct), write: true, ct).ConfigureAwait(false)
                is not { } sent)
            {
                return;
            }

            if (sent.Failure is null)
            {
                dateRow.SentMarker = PatchedMarker;
            }
            else if (sent.Failure.Problem == TwitchProblem.NotFound)
            {
                GoneOnTwitch(weekly);
                return;
            }
            else if (sent.Failure.Problem == TwitchProblem.Unavailable)
            {
                dateRow.SentMarker = PatchUnknownMarker;
                NoAnswer(dateRow);
                return;
            }
            else
            {
                Refused(calendarEvent, dateRow, "cancel", sent.Failure, held);
                return;
            }
        }

        if (await CallAsync(
                t => _twitch.ScheduleByIdsAsync(t, ClientId, ChannelId, [id], ownerToken: true, ct), write: false, ct).ConfigureAwait(false)
            is not { } read || read.Failure is not null)
        {
            return;
        }

        var cancelledUntil = read.Value!.FirstOrDefault(e => e.Id == id)?.CanceledUntil;

        if (cancelledUntil is { } until && until > date.PlannedStartsAt && until <= date.PlannedStartsAt + CancelWindow)
        {
            dateRow.State = CalendarPlaceStates.Published;
            dateRow.SentMarker = CancelledMarker;
            dateRow.FailedMarker = null;
            dateRow.Error = null;
            dateRow.ErrorAt = null;
            dateRow.UpdatedAt = _now;
        }
        else if (cancelledUntil is null && dateRow.SentMarker == PatchUnknownMarker)
        {
            // It did not go through: the next pass sends it.
            dateRow.SentMarker = null;
            dateRow.ErrorAt = null;
        }
        else
        {
            // Never undone by Modbot: which date to bring back is the owner's to say.
            Failed(calendarEvent, dateRow, "cancel", WrongDateError, held);
        }
    }

    // ── States ───────────────────────────────────────────────────────────────────────────

    private void Sent(CalendarTwitchEntryRow row, string? twitchId, string marker)
    {
        if (twitchId is not null)
            row.TwitchId = twitchId;

        row.State = CalendarPlaceStates.Published;
        row.SentMarker = marker;
        row.FailedMarker = null;
        row.Error = null;
        row.ErrorAt = null;
        row.UpdatedAt = _now;
    }

    /// <summary>Twitch has no such entry: it was removed there. The next pass makes it anew.</summary>
    private void GoneOnTwitch(CalendarTwitchEntryRow row)
    {
        row.TwitchId = null;
        row.State = CalendarPlaceStates.Waiting;
        row.SentMarker = null;
        row.FailedMarker = null;
        row.Error = null;
        row.ErrorAt = null;
        row.UpdatedAt = _now;
    }

    private void NoAnswer(CalendarTwitchEntryRow row)
    {
        row.State = CalendarPlaceStates.Waiting;
        row.FailedMarker = null;
        row.Error = null;
        row.ErrorAt = _now;
        row.UpdatedAt = _now;
    }

    private void Refused(CalendarEvent calendarEvent, CalendarTwitchEntryRow row, string action, TwitchFailure failure, string marker) =>
        Failed(calendarEvent, row, action, TwitchErrors.Sentence(failure, _now), marker);

    private void Failed(CalendarEvent calendarEvent, CalendarTwitchEntryRow row, string action, string error, string marker)
    {
        row.State = CalendarPlaceStates.Failed;
        row.Error = error;
        row.ErrorAt = _now;
        row.FailedMarker = marker;
        row.UpdatedAt = _now;

        _failures.Add((calendarEvent, new JsonObject
        {
            ["place"] = CalendarPlaces.TwitchSchedule,
            ["action"] = action,
            ["error"] = error,
        }));

        _log.Warning("Twitch schedule {Action} for the event {EventId} failed: {Reason}", action, calendarEvent.Id, error);
    }

    /// <summary>A failure that should not be sent again yet.</summary>
    private bool Held(CalendarTwitchEntryRow row, string marker)
    {
        if (row.State == CalendarPlaceStates.Failed)
            return row.FailedMarker == marker;

        // No answer: again after a while, not every pass.
        return row.FailedMarker is null && row.ErrorAt is { } sent && _now - sent < NoAnswerWait;
    }

    private bool Settling(CalendarEvent calendarEvent) => _now - calendarEvent.UpdatedAt < SettleFor;

    // ── The event's place ────────────────────────────────────────────────────────────────

    /// <summary>
    /// One place row for the event, so Open, Health and the details screen read Twitch as they read every place.
    /// Failed when anything is wrong, else Waiting when a date or an entry is still to come, else Published.
    /// </summary>
    private void Summarise(
        CalendarEvent calendarEvent,
        CalendarTwitchPlan plan,
        List<CalendarTwitchEntryRow> rows,
        Dictionary<Guid, CalendarEventPlace> places)
    {
        var active = rows.Where(r => r.RemovedAt is null).ToList();

        var failed = active.FirstOrDefault(r => r.State == CalendarPlaceStates.Failed)?.Error
            ?? plan.Problem
            ?? plan.Dates.FirstOrDefault(d => d.Action == CalendarTwitchDateAction.Held)?.Message;

        var waitingDate = plan.Dates.Any(d => d.Action == CalendarTwitchDateAction.Waiting);

        var waiting = waitingDate
            || (plan.Mode == CalendarTwitchMode.Remove && active.Count > 0)
            || active.Any(r => IsDate(r) && r.State != CalendarPlaceStates.Failed && r.SentMarker != CancelledMarker)
            || plan.Entries.Any(e => !e.Started
                && !e.Body.Cancelled
                && !active.Any(r => r.Slot == e.Slot && r.TwitchId is not null));

        var onTwitch = active.Any(r => !IsDate(r) && r.TwitchId is not null);

        var state = failed is not null ? CalendarPlaceStates.Failed
            : waiting ? CalendarPlaceStates.Waiting
            : onTwitch ? CalendarPlaceStates.Published
            : CalendarPlaceStates.Removed;

        var error = failed ?? (waitingDate ? CalendarTwitchPlanner.WaitingForTwitch : null);

        if (!places.TryGetValue(calendarEvent.Id, out var place))
        {
            if (state == CalendarPlaceStates.Removed)
                return;

            place = new CalendarEventPlace
            {
                EventId = calendarEvent.Id,
                Place = CalendarPlaces.TwitchSchedule,
                State = CalendarPlaceStates.Waiting,
                UpdatedAt = _now,
            };

            _db.CalendarEventPlaces.Add(place);
            places[calendarEvent.Id] = place;
        }

        if (place.State != state || place.Error != error)
        {
            place.UpdatedAt = _now;
            place.ErrorAt = state == CalendarPlaceStates.Failed ? _now : null;
        }

        place.State = state;
        place.Error = error;

        if (state == CalendarPlaceStates.Published)
            place.SentFingerprint = PlaceMarker;
        else if (state == CalendarPlaceStates.Removed)
            place.SentFingerprint = null;
    }

    // ── Calls ────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// One call to Twitch with the owner's token. A refused token gets one new token and one more try; a
    /// limit stops the lane (never retried); a sign-in that is gone stops it until the owner signs in
    /// again. Null when nothing came of it that the caller should act on: no call was made, or the lane
    /// stopped. An app token is never used here: writes take the owner's only.
    /// </summary>
    private async Task<TwitchResult<T>?> CallAsync<T>(Func<string, Task<TwitchResult<T>>> call, bool write, CancellationToken ct)
    {
        if (OutOfCalls)
            return null;

        if (await TokenAsync(ct).ConfigureAwait(false) is not { } token || OutOfCalls)
            return null;

        // Writes keep their distance from each other.
        if (write && _writes++ > 0)
            await _delay(TwitchScheduleLimit.WriteGap, ct).ConfigureAwait(false);

        _calls++;
        var result = await call(token).ConfigureAwait(false);

        if (result.Failure is { Problem: TwitchProblem.SignInAgain, Status: 401 } && !_refreshedToken)
        {
            // Not accepted before its time: a new one once, then it is a refusal like any other.
            _refreshedToken = true;
            await _signIn.RefusedAsync(_db, token, ct).ConfigureAwait(false);
            _token = null;

            if (await TokenAsync(ct).ConfigureAwait(false) is not { } renewed || OutOfCalls)
                return null;

            _calls++;
            result = await call(renewed).ConfigureAwait(false);
        }

        if (result.Failure is { Problem: TwitchProblem.SignInAgain })
        {
            SignInProblem(TwitchErrors.SignInAgain);
            return null;
        }

        if (result.Failure is { IsALimit: true } limited)
        {
            Stop(limited);
            return null;
        }

        // An answer after a limit's wait: the probe went through, and the lane is open again.
        if (result.Failure is null || result.Failure.Problem != TwitchProblem.Unavailable)
        {
            if (_settings.TwitchStoppedUntil is not null)
            {
                // The probe is the whole of this pass: the full number of calls comes back with the next one.
                _settings.TwitchStoppedUntil = null;
            }
        }

        if (write && result.Failure is null)
            _wrote = true;

        return result;
    }

    private async Task<string?> TokenAsync(CancellationToken ct)
    {
        if (_token is not null)
            return _token;

        var answer = await _signIn.AccessTokenAsync(_db, ct).ConfigureAwait(false);

        if (answer.Value is { } token)
            return _token = token;

        var failure = answer.Failure!;

        if (failure.Problem == TwitchProblem.SignInAgain)
            SignInProblem(TwitchErrors.SignInAgain);
        else if (failure.Problem == TwitchProblem.CredentialsRefused)
            SignInProblem(TwitchErrors.CredentialsNotAccepted);
        else if (failure.IsALimit)
            Stop(failure);
        else
            _stopped = true;

        return null;
    }

    /// <summary>A limit: no call of any kind before it ends (CLAUDE.md: never retry a 429).</summary>
    private void Stop(TwitchFailure failure)
    {
        var until = TwitchErrors.StopUntil(failure, _now);

        if (_settings.TwitchStoppedUntil is not { } already || already < until)
            _settings.TwitchStoppedUntil = until;

        _stopped = true;

        _log.Warning("Twitch is limiting Modbot ({Status}); nothing is sent to Twitch until {Until}", failure.Status, _settings.TwitchStoppedUntil);
    }

    /// <summary>
    /// The owner's sign-in cannot be used: written where Sign in to Twitch writes its problem, so Settings
    /// says so, and nothing more is tried until the owner signs in again.
    /// </summary>
    private void SignInProblem(string sentence)
    {
        _settings.TwitchScheduleProblem = sentence;
        _stopped = true;

        _log.Warning("Twitch schedule sending stopped: {Problem}", sentence);
    }

    // ── Facts ────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A fact for each place that got onto Twitch for the first time or came off it in this pass, and one
    /// for each failure. An edit writes none.
    /// </summary>
    private async Task RecordFactsAsync(
        List<CalendarEvent> events,
        Dictionary<Guid, CalendarEventPlace> places,
        Dictionary<Guid, (string State, bool OnTwitch)> was,
        CancellationToken ct)
    {
        foreach (var calendarEvent in events)
        {
            if (!places.TryGetValue(calendarEvent.Id, out var place))
                continue;

            var (before, onTwitch) = was.TryGetValue(calendarEvent.Id, out var seen) ? seen : (null, false);

            if (place.State == before)
                continue;

            if (place.State == CalendarPlaceStates.Published && !onTwitch)
            {
                await _facts.RecordAsync(
                    FactType.PlannedEventPublished,
                    calendarEvent,
                    new JsonObject { ["place"] = CalendarPlaces.TwitchSchedule },
                    ct: ct).ConfigureAwait(false);
            }
            else if (place.State == CalendarPlaceStates.Removed && onTwitch)
            {
                await _facts.RecordAsync(
                    FactType.PlannedEventTakenDown,
                    calendarEvent,
                    new JsonObject { ["place"] = CalendarPlaces.TwitchSchedule, ["was"] = before },
                    ct: ct).ConfigureAwait(false);
            }
        }

        foreach (var (calendarEvent, data) in _failures)
            await _facts.RecordAsync(FactType.PlannedEventPublishFailed, calendarEvent, data, ct: ct).ConfigureAwait(false);
    }
}
