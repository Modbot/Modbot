using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modbot.Core.Calendar;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Logging;
using Modbot.Core.Time;
using Modbot.VRChat.Sync;
using Serilog;
using CalendarEventAccess = VRChat.API.Model.CalendarEventAccess;
using CalendarEventOccurrenceKind = VRChat.API.Model.CalendarEventOccurrenceKind;
using PaginatedCalendarEventList = VRChat.API.Model.PaginatedCalendarEventList;
using VRChatCalendarEvent = VRChat.API.Model.CalendarEvent;

namespace Modbot.VRChat.Calendar;

public enum CalendarPublishOutcome
{
    /// <summary>No managed group is set.</summary>
    NotConfigured = 1,

    /// <summary>Everything is as it should be, or waiting for edits to settle.</summary>
    NothingToDo = 2,

    /// <summary>One write went through.</summary>
    Written = 3,

    /// <summary>The calendar bucket is cold-stopped, or a sign-in is being waited out. Nothing was retried.</summary>
    RateLimited = 4,

    /// <summary>VRChat refused, or did not answer.</summary>
    Failed = 5,
}

/// <param name="Action"><c>create</c>, <c>update</c> or <c>delete</c>, when a write was attempted.</param>
public sealed record CalendarPublishResult(CalendarPublishOutcome Outcome, Guid? EventId = null, string? Action = null);

/// <summary>
/// Keeps the group's VRChat calendar in line with the events planned in Modbot (calendar design §3.1).
/// </summary>
/// <remarks>
/// <para>
/// <strong>One write a pass.</strong> The calendar lane allows one write a minute and the gate waits
/// for it, so a second write in the same pass would only hold the pass up.
/// </para>
/// <para>
/// <strong>Quick edits fold into one update.</strong> An event is not written until it has gone
/// <see cref="SettleFor"/> without a change, and then whatever it says at that moment is sent.
/// </para>
/// <para>
/// <strong>A 429 is never retried.</strong> The limiter cold-stops the calendar bucket; the place
/// shows "waiting"; the next pass asks again, and the limiter refuses without sending until the
/// stop's own wait is over and its single probe is due (foundation §4.3.1).
/// </para>
/// <para>
/// A refusal is not sent again until the event changes. An update or delete with no answer -- a
/// timeout, or VRChat's own 5xx -- is tried again after <see cref="RetryUnansweredAfter"/>.
/// </para>
/// <para>
/// <strong>A create with no answer is never sent again on its own.</strong> VRChat has answered
/// creates with a 500 and made the event anyway (2026-09-25, and three times on 2026-10-01), so the
/// place waits, and <see cref="LookAfter"/> later the group's calendar is read, every page of the
/// event's month, for the copy (<see cref="CalendarVRChatMatch"/>). One found is taken as this
/// event's own, or deleted if the event is no longer wanted. It is looked for as the create sent it
/// (<see cref="CalendarEventPlace.CreateSent"/>), so a fix made meanwhile goes out as an update.
/// With none found after a whole read, the place fails with <see cref="NotAddedError"/>, and only a
/// moderator's Try again (<see cref="TryAgain"/>) sends the create again, after one more look. Until
/// 2026-10-01 the look ran only before an automatic retry 15 minutes on, compared titles exactly,
/// and read one page; the calendar read had already taken VRChat's copy in as a second event by then.
/// </para>
/// <para>
/// While the place waits for the look nothing has failed yet, so no failure fact is written until
/// the create is found not added.
/// </para>
/// <para>
/// <strong>What can be known is checked before sending</strong> (added 2026-10-02,
/// <see cref="CalendarVRChatChecks"/>): Manage Group Calendar, as the group was last read and read
/// once more before refusing on it, and the fields VRChat would refuse. Every problem found is
/// shown together, the permission first, and nothing is sent.
/// </para>
/// <para>
/// <strong>A refusal for a missing group permission stands only while the account still lacks
/// it.</strong> Until 2026-10-02 it was held like any refusal, until the event changed, so giving
/// the permission did nothing: saving the event again unchanged kept the same content and the same
/// hold, and the place went on showing the old failure. Now the next pass after a read of the
/// group finds the permission sends it again, with no edit; and a 403 is judged against a fresh
/// read of the group rather than the last poll's.
/// </para>
/// </remarks>
public sealed class CalendarVRChatPublisher
{
    public static readonly TimeSpan SettleFor = TimeSpan.FromSeconds(20);

    public static readonly TimeSpan RetryUnansweredAfter = TimeSpan.FromMinutes(15);

    /// <summary>
    /// How long after a create with no answer the calendar is read for the copy it may have made.
    /// A look that could not be made is made again <see cref="RetryUnansweredAfter"/> later.
    /// </summary>
    public static readonly TimeSpan LookAfter = TimeSpan.FromMinutes(2);

    /// <summary>What the place says when a create with no answer is not on VRChat's calendar either.</summary>
    public const string NotAddedError = "VRChat did not add the event.";

    /// <summary>The fingerprint a refused delete is kept under, so it is not repeated every pass.</summary>
    private const string DeleteFingerprint = "delete";

    /// <summary>
    /// The store marker kept as the failed fingerprint of a create with no answer that was then not
    /// found on VRChat's calendar: nothing is sent until a moderator presses Try again.
    /// </summary>
    public const string NotAddedFingerprint = "not-added";

    /// <summary>
    /// The store marker for a moderator's Try again: the calendar is looked at once more, and the
    /// create is sent only when the copy is not there.
    /// </summary>
    public const string TryAgainFingerprint = "try-again";

    /// <summary>
    /// How long after a create that was not added the calendar read still takes a copy that turns
    /// up late as that event's own. Later than this, a row like it is somebody else's.
    /// </summary>
    public static readonly TimeSpan FindLateCopyFor = TimeSpan.FromHours(24);

    private readonly IVRChatGate _gate;
    private readonly ModbotContext _db;
    private readonly IModbotClock _clock;
    private readonly CalendarFacts _facts;
    private readonly CalendarVRChatSeriesChecks _seriesChecks;
    private readonly ILogger _log;

    /// <summary>
    /// Why this pass could not look for an earlier copy before a retry, when that is what failed.
    /// The fact says so as its own thing rather than as a failed write: nothing was written.
    /// </summary>
    private string? _couldNotCheck;

    /// <summary>
    /// A create got no answer this pass. The place only waits: whether it failed is not known until
    /// the calendar is read, so no failure fact is written yet.
    /// </summary>
    private bool _waitingToLook;

    /// <summary>The group was read once more for the account's permissions in this pass already.</summary>
    private bool _readAccount;

    public CalendarVRChatPublisher(
        IVRChatGate gate, ModbotContext db, IModbotClock clock, CalendarFacts facts,
        CalendarVRChatSeriesChecks seriesChecks, ILogger? log = null)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(seriesChecks);

        _gate = gate;
        _db = db;
        _clock = clock;
        _facts = facts;
        _seriesChecks = seriesChecks;
        _log = (log ?? Log.Logger).ForContext(LogArea.Name, LogArea.Sync);
    }

    public async Task<CalendarPublishResult> RunOnceAsync(CancellationToken ct = default)
    {
        var settings = await _db.GetSettingsAsync(ct).ConfigureAwait(false);

        if (settings.ManagedGroupId is not { Length: > 0 } groupId)
            return new CalendarPublishResult(CalendarPublishOutcome.NotConfigured);

        var now = _clock.UtcNow;

        var places = await _db.CalendarEventPlaces
            .Where(p => p.Place == CalendarPlaces.VRChat && p.State != CalendarPlaceStates.Removed)
            .ToDictionaryAsync(p => p.EventId, ct).ConfigureAwait(false);

        var placeIds = places.Keys.ToList();

        // What each place said before this pass, and whether VRChat held a copy of it, so a change
        // of state writes its fact (below).
        var was = places.ToDictionary(p => p.Key, p => (State: p.Value.State, OnVRChat: p.Value.ExternalId is not null));

        var events = await _db.CalendarEvents
            .Where(e => placeIds.Contains(e.Id)
                || (e.PublishToVRChat
                    && e.DeletedAt == null
                    && (e.State == CalendarEventStates.Scheduled || e.State == CalendarEventStates.Open)))
            .OrderBy(e => e.UpdatedAt)
            .ToListAsync(ct).ConfigureAwait(false);

        await CalendarAutoLinks.ResolveAsync(_db, settings, events, ct).ConfigureAwait(false);

        // Places taken down whose event wants VRChat again (turned off and on, say). A place is one
        // row per event and kind of place, so the row left behind is used again: adding a second
        // one broke the key (event, place) and stopped every pass saving, as the Discord loop's did
        // until staging's eea76aba.
        var wantedIds = events.Where(Wants).Select(e => e.Id).Where(id => !places.ContainsKey(id)).ToList();
        var takenDown = wantedIds.Count == 0
            ? []
            : await _db.CalendarEventPlaces
                .Where(p => p.Place == CalendarPlaces.VRChat
                    && p.State == CalendarPlaceStates.Removed
                    && wantedIds.Contains(p.EventId))
                .ToDictionaryAsync(p => p.EventId, ct).ConfigureAwait(false);

        (CalendarEvent Event, CalendarEventPlace Place, string Action, string Fingerprint)? due = null;

        foreach (var calendarEvent in events)
        {
            places.TryGetValue(calendarEvent.Id, out var place);

            if (Wants(calendarEvent))
            {
                if (place is null && takenDown.Remove(calendarEvent.Id, out var again))
                {
                    // From the start, with nothing of before: VRChat no longer has it.
                    Revive(again, now);
                    place = again;
                    places[calendarEvent.Id] = place;
                }

                if (place is null)
                {
                    place = new CalendarEventPlace
                    {
                        EventId = calendarEvent.Id,
                        Place = CalendarPlaces.VRChat,
                        State = CalendarPlaceStates.Waiting,
                        UpdatedAt = now,
                    };

                    _db.CalendarEventPlaces.Add(place);
                    places[calendarEvent.Id] = place;
                }

                var fingerprint = CalendarVRChatRequests.Fingerprint(calendarEvent);

                // A create that got no answer: its copy is looked for, and it is never sent again
                // except by a moderator's Try again.
                if (NotAdded(place))
                    continue;

                // A moderator's Try again: one more look, then the create.
                if (TryingAgain(place))
                {
                    due ??= (calendarEvent, place, "create", fingerprint);
                    continue;
                }

                if (MayHaveBeenCreated(place))
                {
                    if (LookDue(place, now))
                        due ??= (calendarEvent, place, "create", fingerprint);

                    continue;
                }

                if (place.ExternalId is not null && place.SentFingerprint == fingerprint)
                {
                    // VRChat has this already. A failure of a later version, cleared by an edit back
                    // or by Try again, is over: without this the place would wait for a write that
                    // never comes.
                    if (place.State != CalendarPlaceStates.Published || place.Error == CalendarVRChatRequests.StartedNote)
                    {
                        place.State = CalendarPlaceStates.Published;
                        place.FailedFingerprint = null;
                        place.Error = null;
                        place.ErrorAt = null;
                        place.MissingGroupPermission = null;
                        place.Problems = null;
                        place.UpdatedAt = now;
                    }

                    continue;
                }

                // Changed after it started: VRChat takes no change to a running event, so none is
                // sent. A repeating event is not marked as sent, so it goes out once its next date
                // is the one Modbot deals with.
                if (place.ExternalId is not null && CalendarVRChatRequests.HasStarted(calendarEvent, now))
                {
                    HoldStarted(place, now);
                    continue;
                }

                if (Held(place, fingerprint, now, settings))
                    continue;

                if (place.State != CalendarPlaceStates.Waiting)
                {
                    place.State = CalendarPlaceStates.Waiting;
                    place.UpdatedAt = now;
                }

                // Still being edited: wait for it to settle, so three quick fixes are one write.
                if (now - calendarEvent.UpdatedAt < SettleFor)
                    continue;

                due ??= (calendarEvent, place, place.ExternalId is null ? "create" : "update", fingerprint);
                continue;
            }

            if (place is null)
                continue;

            // A finished event stays on VRChat's calendar as history, as long as it is still ticked.
            if (calendarEvent.State == CalendarEventStates.Finished
                && calendarEvent.PublishToVRChat
                && calendarEvent.DeletedAt is null)
            {
                continue;
            }

            // Never on VRChat, unless a create that got no answer made it anyway: then look first.
            if (place.ExternalId is null && !MayHaveBeenCreated(place))
            {
                place.State = CalendarPlaceStates.Removed;
                place.UpdatedAt = now;
                continue;
            }

            if (MayHaveBeenCreated(place))
            {
                if (LookDue(place, now))
                    due ??= (calendarEvent, place, "delete", DeleteFingerprint);

                continue;
            }

            if (Held(place, DeleteFingerprint, now, settings))
                continue;

            due ??= (calendarEvent, place, "delete", DeleteFingerprint);
        }

        if (due is not { } work)
        {
            // The series are as they should be: a date changed on its own is next (§2.2).
            if (DueDate(events, places, now) is { } date)
            {
                var dateOutcome = await WriteDateAsync(date.Event, date.Place, date.Change, date.Fingerprint, groupId, settings, now, ct)
                    .ConfigureAwait(false);

                await _db.SaveChangesAsync(ct).ConfigureAwait(false);

                if (dateOutcome == CalendarPublishOutcome.Failed)
                {
                    await _facts.RecordAsync(
                        FactType.PlannedEventPublishFailed,
                        date.Event,
                        new JsonObject
                        {
                            ["place"] = CalendarPlaces.VRChat,
                            ["action"] = "date",
                            ["date"] = date.Change.PlannedStartsAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                            ["error"] = date.Change.VRChatError,
                        },
                        ct: ct).ConfigureAwait(false);
                }

                return new CalendarPublishResult(dateOutcome, date.Event.Id, "date");
            }

            // Then the dates VRChat lists for a series that was just updated (§3.1).
            var seriesDate = await CheckSeriesDatesAsync(events, places, groupId, settings, now, ct).ConfigureAwait(false);

            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            await RecordChangesAsync(events, places, was, ct).ConfigureAwait(false);
            return seriesDate ?? new CalendarPublishResult(CalendarPublishOutcome.NothingToDo);
        }

        var outcome = await WriteAsync(work.Event, work.Place, work.Action, work.Fingerprint, groupId, settings, now, ct)
            .ConfigureAwait(false);

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        await RecordChangesAsync(events, places, was, ct).ConfigureAwait(false);

        if (outcome == CalendarPublishOutcome.Failed && !_waitingToLook)
        {
            var failed = new JsonObject
            {
                ["place"] = CalendarPlaces.VRChat,
                ["action"] = _couldNotCheck is null ? work.Action : "check",
                ["error"] = _couldNotCheck ?? work.Place.Error,
            };

            // A refusal for a group permission Modbot's VRChat account lacks says which one, so the
            // fact's card in a Discord channel can say what to give it as the calendar page does.
            // Found before sending, the error already says so first, with the other problems.
            if (_couldNotCheck is null
                && work.Place.MissingGroupPermission is { Length: > 0 } permission
                && work.Place.Problems is null)
            {
                failed["fix"] = VRChatGroupPermissions.Sentence(
                    new MissingGroupPermission(permission, groupId, null, null));
            }

            await _facts.RecordAsync(FactType.PlannedEventPublishFailed, work.Event, failed, ct: ct).ConfigureAwait(false);
        }

        return new CalendarPublishResult(outcome, work.Event.Id, work.Action);
    }

    /// <summary>
    /// A fact for each VRChat place that got onto VRChat's calendar for the first time or came off
    /// it in this pass, so the live stream tells the calendar page (added 2026-10-01). A failure
    /// already wrote its own. An edit writes none: a place that VRChat already held goes through
    /// waiting and back to published on every edit, and that is not "published" again. A place
    /// that VRChat never held has nothing to be taken down from.
    /// </summary>
    private async Task RecordChangesAsync(
        List<CalendarEvent> events,
        Dictionary<Guid, CalendarEventPlace> places,
        Dictionary<Guid, (string State, bool OnVRChat)> was,
        CancellationToken ct)
    {
        foreach (var calendarEvent in events)
        {
            if (!places.TryGetValue(calendarEvent.Id, out var place))
                continue;

            var (before, onVRChat) = was.TryGetValue(calendarEvent.Id, out var seen) ? seen : (null, false);
            if (place.State == before)
                continue;

            if (place.State == CalendarPlaceStates.Published && !onVRChat)
            {
                await _facts.RecordAsync(
                    FactType.PlannedEventPublished,
                    calendarEvent,
                    new JsonObject { ["place"] = CalendarPlaces.VRChat },
                    ct: ct).ConfigureAwait(false);
            }
            else if (place.State == CalendarPlaceStates.Removed && onVRChat)
            {
                await _facts.RecordAsync(
                    FactType.PlannedEventTakenDown,
                    calendarEvent,
                    new JsonObject { ["place"] = CalendarPlaces.VRChat, ["was"] = before },
                    ct: ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Whether an event belongs on VRChat's calendar right now.</summary>
    public static bool Wants(CalendarEvent calendarEvent) =>
        calendarEvent.PublishToVRChat
        && calendarEvent.DeletedAt is null
        && CalendarEventStates.IsLive(calendarEvent.State);

    // ── One date of a series (calendar design §2.2) ──────────────────────────────────────
    //
    // VRChat keeps a repeating event as a series, and lists each of its dates as an "occurrence"
    // with an id of its own and the series' id beside it. A date cancelled in Modbot is deleted on
    // VRChat by that date's own id, and a date moved or reworded is updated by it -- the same delete
    // and update calls the series uses, on the same calendar budget. The id is found by reading the
    // month the date is in before every write, never taken from an earlier pass: when the series is
    // written again VRChat makes its dates afresh with new ids, and a write to an old id answered
    // 200 and changed nothing (seen 2026-10-01), so a kept id cannot be trusted.
    //
    // Never sent to the series' own id: deleting that would take every date off VRChat. A date that
    // VRChat does not list apart from its series is shown as failed rather than guessed at.

    /// <summary>
    /// The first date changed on its own that VRChat has not been told about, of an event whose
    /// series VRChat already has as it should be.
    /// </summary>
    private static (CalendarEvent Event, CalendarEventPlace Place, CalendarDateChange Change, string Fingerprint)? DueDate(
        List<CalendarEvent> events, Dictionary<Guid, CalendarEventPlace> places, DateTimeOffset now)
    {
        foreach (var calendarEvent in events)
        {
            // A finished event is still on VRChat as history, and may have finished only because its
            // last date was cancelled: that date's delete still goes out.
            var kept = Wants(calendarEvent)
                || (calendarEvent.State == CalendarEventStates.Finished && calendarEvent.PublishToVRChat && calendarEvent.DeletedAt is null);

            if (!kept || calendarEvent.Repeat == CalendarRepeats.None || calendarEvent.DateChanges.Count == 0)
                continue;

            if (!places.TryGetValue(calendarEvent.Id, out var place)
                || place.ExternalId is null
                || place.State != CalendarPlaceStates.Published
                || place.SentFingerprint != CalendarVRChatRequests.Fingerprint(calendarEvent))
            {
                continue;
            }

            foreach (var change in calendarEvent.DateChanges.OrderBy(c => c.PlannedStartsAt))
            {
                if (IsOver(calendarEvent, change, now))
                    continue;

                // Put back as planned and already sent back to VRChat: the row is kept only for
                // another place (Google) that still holds the change. A write of the series clears
                // the marker, and the planned date is sent again then, as before 2026-10-03.
                if (change.VRChatSentFingerprint == CalendarDates.VRChatHasPlannedDate
                    && CalendarDates.IsPlain(change, CalendarRepeat.LengthOf(calendarEvent)))
                {
                    continue;
                }

                var fingerprint = CalendarVRChatRequests.DateFingerprint(calendarEvent, change);

                if (change.VRChatSentFingerprint == fingerprint || DateHeld(change, fingerprint, now))
                    continue;

                // Still being changed: three quick fixes to one date are one write, as for a series.
                if (now - change.UpdatedAt < SettleFor)
                    continue;

                // A date that has started is not sent: VRChat takes no change to it. Kept as sent,
                // with the line saying why, so it is not picked again every pass (a cancel still
                // goes out, and a write of the series clears this, as it clears any date's mark).
                if (!change.Cancelled && DateStarted(calendarEvent, change, now))
                {
                    change.VRChatSentFingerprint = fingerprint;
                    change.VRChatFailedFingerprint = null;
                    change.VRChatError = CalendarVRChatRequests.StartedNote;
                    change.VRChatErrorAt = null;
                    continue;
                }

                return (calendarEvent, place, change, fingerprint);
            }
        }

        return null;
    }

    /// <summary>A date that has started, at its planned time or at the time it was moved to.</summary>
    private static bool DateStarted(CalendarEvent calendarEvent, CalendarDateChange change, DateTimeOffset now) =>
        change.PlannedStartsAt <= now
        || CalendarRepeat.Changed(change, CalendarRepeat.LengthOf(calendarEvent)).StartsAt <= now;

    /// <summary>A date that has ended, at its planned time and at its own: nothing to tell VRChat about it.</summary>
    private static bool IsOver(CalendarEvent calendarEvent, CalendarDateChange change, DateTimeOffset now) =>
        change.PlannedStartsAt + CalendarRepeat.LengthOf(calendarEvent) <= now
        && (change.EndsAt is not { } ends || ends <= now);

    /// <summary>A date's failure that should not be sent again yet, by the same rule as a series'.</summary>
    private static bool DateHeld(CalendarDateChange change, string fingerprint, DateTimeOffset now)
    {
        if (change.VRChatErrorAt is not { } at)
            return false;

        if (change.VRChatFailedFingerprint == fingerprint)
            return true;

        return change.VRChatFailedFingerprint is null && now - at < RetryUnansweredAfter;
    }

    private async Task<CalendarPublishOutcome> WriteDateAsync(
        CalendarEvent calendarEvent,
        CalendarEventPlace place,
        CalendarDateChange change,
        string fingerprint,
        string groupId,
        Settings settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var seriesId = place.ExternalId!;
        string? id = null;

        // Looked up before every write, never sent to an id kept from an earlier pass (see above).
        {
            // Every page of the month the date is planned in, the neighbouring month when it is near
            // the edge (VRChat's month is not exactly the UTC month), and the month it was moved to:
            // read the way the calendar page reads them, until the date turns up.
            var months = CalendarVRChatReader.MonthsListing(change.PlannedStartsAt)
                .Concat(change.StartsAt is { } movedTo ? CalendarVRChatReader.MonthsListing(movedTo) : [])
                .Concat(change.VRChatSentStartsAt is { } sentTo ? CalendarVRChatReader.MonthsListing(sentTo) : [])
                .Distinct()
                .ToList();

            var whole = true;

            foreach (var month in months)
            {
                var look = await CalendarVRChatReader
                    .ReadMonthPagesAsync(_gate, groupId, month, VRChatCallPriority.Background, ct)
                    .ConfigureAwait(false);

                if (look.Failed is { } failed)
                {
                    if (failed.Kind is VRChatFailureKind.RateLimited or VRChatFailureKind.SignInWaiting)
                        return CalendarPublishOutcome.RateLimited;

                    DateFailed(change, "Could not read VRChat's calendar: " + Reason(failed.Kind, failed.RawResponse, failed.ErrorMessage, failed.StatusCode), refused: null, now);
                    return CalendarPublishOutcome.Failed;
                }

                whole &= look.Whole;
                id = FindDate(look.Rows, seriesId, change);

                if (id is not null)
                    break;
            }

            // Not found is never taken as "nothing to do": a cancel would then be marked sent while
            // the date is still on VRChat. It shows on the date instead, and is not looked for again
            // until the date changes.
            if (id is null)
            {
                DateFailed(
                    change,
                    whole
                        ? "Could not find this date on VRChat's calendar."
                        : "Could not find this date on VRChat's calendar: that month has more events than Modbot reads at once.",
                    refused: fingerprint,
                    now);
                return CalendarPublishOutcome.Failed;
            }
        }

        int status;
        bool success;
        string? error;
        string? body;
        VRChatFailureKind kind;
        DateTimeOffset? answeredUpdatedAt = null;
        var pictureDropped = false;
        var dateId = id;

        if (change.Cancelled)
        {
            var result = await _gate.ExecuteAsync(
                new VRChatEndpoint(VRChatEndpointClass.CalendarWrite, groupId, "DeleteGroupCalendarEvent"),
                (client, token) => client.Calendar.DeleteGroupCalendarEventWithHttpInfoAsync(groupId, dateId, token),
                VRChatCallPriority.Background,
                ct).ConfigureAwait(false);

            (status, success, error, body, kind) = (result.StatusCode, result.Success, result.ErrorMessage, result.RawResponse, result.Kind);

            // Already gone is what a cancel wanted: the id was found in this very pass.
            if (status == 404)
                success = true;
        }
        else
        {
            var (result, dropped) = await SendDateAsync(calendarEvent, change, dateId, groupId, settings, now, ct).ConfigureAwait(false);
            pictureDropped = dropped;

            (status, success, error, body, kind) = (result.StatusCode, result.Success, result.ErrorMessage, result.RawResponse, result.Kind);
            answeredUpdatedAt = CalendarVRChatCopy.UpdatedAt(result.Value);

            // A 404 for an id found in this very pass is a failure like any other, shown on the
            // date: it is not looked for again until the date changes, so the two cannot go round
            // in a loop.
        }

        if (success)
        {
            change.VRChatId = dateId;
            DateSent(change, fingerprint);

            // Sent without the picture VRChat could not find: shown as a line, not a failure.
            if (pictureDropped)
                change.VRChatError = CalendarVRChatRequests.PictureNotFoundNote;

            // Where VRChat now has the date, so a later look for it can find it there even after
            // the date is put back as planned and its own times are gone from the row.
            if (!change.Cancelled)
                change.VRChatSentStartsAt = CalendarRepeat.Changed(change, CalendarRepeat.LengthOf(calendarEvent)).StartsAt;

            // A date put back as planned was kept only until VRChat had the planned date back: VRChat
            // holds it as planned now. The row itself goes only when no other place still holds the
            // date as changed (Google Calendar design §3.5); until 2026-10-03 it went here at once,
            // which would have left Google's moved copy behind for good. With Google not holding
            // it, the row goes here as it always did.
            var length = CalendarRepeat.LengthOf(calendarEvent);

            if (CalendarDates.IsPlain(change, length))
            {
                CalendarDates.PlannedOnVRChat(change);

                if (CalendarDates.CanForget(change, length))
                    calendarEvent.DateChanges.Remove(change);
            }

            // The series' dates carry this write's time now; a read of the calendar should not take
            // it for a change made on VRChat.
            if (answeredUpdatedAt is { } updatedAt && (place.VRChatUpdatedAt is null || updatedAt > place.VRChatUpdatedAt))
                place.VRChatUpdatedAt = updatedAt;

            _log.Information(
                "VRChat calendar {Action} for one date of the event {EventId}",
                change.Cancelled ? "delete" : "update", calendarEvent.Id);

            return CalendarPublishOutcome.Written;
        }

        if (kind is VRChatFailureKind.RateLimited or VRChatFailureKind.SignInWaiting)
        {
            // Never retried here: the limiter decides when anything is sent again.
            return CalendarPublishOutcome.RateLimited;
        }

        DateFailed(change, Reason(kind, body, error, status), refused: status == 0 || status >= 500 ? null : fingerprint, now);

        _log.Warning(
            "VRChat calendar write for one date of the event {EventId} failed: {Status} {Reason}",
            calendarEvent.Id, status, change.VRChatError);

        return CalendarPublishOutcome.Failed;
    }

    /// <summary>
    /// VRChat's own id for the date: the one listed with the series' id beside it, at the date's
    /// planned start, or at the time it was moved to when VRChat has it there already.
    /// </summary>
    internal static string? FindDate(IEnumerable<VRChatCalendarEvent> rows, string seriesId, CalendarDateChange change)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(change);

        var dates = DatesOfSeries(rows, seriesId).ToList();

        if (change.VRChatId is { Length: > 0 } known && dates.FirstOrDefault(r => r.Id == known) is { } listed)
            return listed.Id;

        var planned = dates.FirstOrDefault(r => SameTime(r.StartsAt, change.PlannedStartsAt));
        if (planned is not null)
            return planned.Id;

        // Where it was moved to, and where Modbot last sent it: a date put back as planned has no
        // times of its own any more, but VRChat still has it where the last write put it.
        foreach (var at in new[] { change.StartsAt, change.VRChatSentStartsAt })
        {
            if (at is { } time && dates.FirstOrDefault(r => SameTime(r.StartsAt, time)) is { } found)
                return found.Id;
        }

        return null;
    }

    /// <summary>The dates VRChat lists apart for one series: never the series' own id.</summary>
    private static IEnumerable<VRChatCalendarEvent> DatesOfSeries(IEnumerable<VRChatCalendarEvent> rows, string seriesId) =>
        rows.Where(r => r.Id is { Length: > 0 }
            && r.DeletedAt is null
            && r.OccurrenceKind == CalendarEventOccurrenceKind.Occurrence
            && string.Equals(r.SeriesId, seriesId, StringComparison.Ordinal)
            && !string.Equals(r.Id, seriesId, StringComparison.Ordinal));

    /// <summary>The calendar refuses a language it does not list, so one is left out of what is sent; this says which.</summary>
    private void LogDroppedLanguages(CalendarEvent calendarEvent)
    {
        var dropped = CalendarLanguages.Unknown(calendarEvent.Languages);

        if (dropped.Count > 0)
        {
            _log.Information(
                "Calendar event {EventId}: left out of the languages sent, not on the calendar's list: {Languages}",
                calendarEvent.Id,
                dropped);
        }
    }

    /// <summary>The update of one date, sent to that date's own id (never the series').</summary>
    /// <returns>VRChat's answer, and whether the picture was left out because VRChat could not find it.</returns>
    private async Task<(VRChatResult<VRChatCalendarEvent> Result, bool PictureDropped)> SendDateAsync(
        CalendarEvent calendarEvent,
        CalendarDateChange change,
        string dateId,
        string groupId,
        Settings settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        LogDroppedLanguages(CalendarDateValues.EventOn(calendarEvent, change));
        var canPicture = CalendarVRChatRequests.CanUsePicture(settings);
        var request = CalendarVRChatRequests.UpdateDate(calendarEvent, change, CalendarVRChatRequests.CanFeature(settings, now), canPicture);
        var endpoint = new VRChatEndpoint(VRChatEndpointClass.CalendarWrite, groupId, "UpdateGroupCalendarEvent");
        var result = await _gate.ExecuteAsync(
            endpoint,
            (client, token) => client.Calendar.UpdateGroupCalendarEventWithHttpInfoAsync(groupId, dateId, request, token),
            VRChatCallPriority.Background,
            ct).ConfigureAwait(false);

        result = await WithoutFeaturedIfRefusedAsync(
            result, request.Featured, settings, calendarEvent, now,
            () => _gate.ExecuteAsync(
                endpoint,
                (client, token) => client.Calendar.UpdateGroupCalendarEventWithHttpInfoAsync(
                    groupId, dateId, CalendarVRChatRequests.UpdateDate(calendarEvent, change, canFeature: false, canUsePicture: canPicture), token),
                VRChatCallPriority.Background,
                ct)).ConfigureAwait(false);

        return await WithoutPictureIfRefusedAsync(
            result, request.ImageId, calendarEvent,
            () => _gate.ExecuteAsync(
                endpoint,
                (client, token) => client.Calendar.UpdateGroupCalendarEventWithHttpInfoAsync(
                    groupId, dateId, CalendarVRChatRequests.UpdateDate(calendarEvent, change, CalendarVRChatRequests.CanFeature(settings, now), canUsePicture: false), token),
                VRChatCallPriority.Background,
                ct)).ConfigureAwait(false);
    }

    /// <summary>
    /// A write VRChat refused for the picture alone ("Couldn't find the image you wanted to use for
    /// your calendar entry", a 404) is sent again without the picture, so VRChat keeps its own and the
    /// rest of the edit goes through: nobody asked for the picture to change (2026-12-31). The answer
    /// is returned as it is when nothing was refused about a picture, or none was sent. Goes through
    /// the gate like any write, and is never sent again for a 429 (that is no image refusal).
    /// </summary>
    private async Task<(VRChatResult<T> Result, bool PictureDropped)> WithoutPictureIfRefusedAsync<T>(
        VRChatResult<T> result,
        string? sentPicture,
        CalendarEvent calendarEvent,
        Func<Task<VRChatResult<T>>> again)
    {
        if (result.Success
            || sentPicture is null
            || !CalendarVRChatRequests.IsImageRefusal(result.StatusCode, result.RawResponse, result.ErrorMessage))
        {
            return (result, false);
        }

        _log.Warning(
            "VRChat could not find the picture of the event {EventId}: {Status}; sending it again without the picture",
            calendarEvent.Id, result.StatusCode);

        return (await again().ConfigureAwait(false), true);
    }

    // ── The dates of a series just updated (§3.1) ────────────────────────────────────────
    //
    // An update of the series goes to the series' id. Whether VRChat then gives what it says to
    // the dates it already lists apart is not measured, so they are looked at: each one to come
    // that differs from what a write of it would send is updated by its own id, one write a pass,
    // and answered at most once for each update of the series. A date changed on its own is left
    // to the code above.

    /// <summary>
    /// One month's look, and at most one write, for the first series update whose dates are still waiting.
    /// Null when there was nothing to write.
    /// </summary>
    private async Task<CalendarPublishResult?> CheckSeriesDatesAsync(
        List<CalendarEvent> events,
        Dictionary<Guid, CalendarEventPlace> places,
        string groupId,
        Settings settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        foreach (var calendarEvent in events)
        {
            if (_seriesChecks.For(calendarEvent.Id) is not { } check)
                continue;

            if (!Wants(calendarEvent)
                || calendarEvent.Repeat == CalendarRepeats.None
                || now - check.WrittenAt > CalendarVRChatSeriesChecks.GiveUpAfter)
            {
                _seriesChecks.Done(calendarEvent.Id);
                continue;
            }

            // An edit still to go out as a series update waits for it, which starts a new check.
            if (!places.TryGetValue(calendarEvent.Id, out var place)
                || place.ExternalId is null
                || place.State != CalendarPlaceStates.Published
                || place.SentFingerprint != check.Fingerprint
                || check.Fingerprint != CalendarVRChatRequests.Fingerprint(calendarEvent)
                || now < check.NotBefore)
            {
                continue;
            }

            return await CheckDatesAsync(calendarEvent, place, check, groupId, settings, now, ct).ConfigureAwait(false);
        }

        return null;
    }

    /// <remarks>
    /// Reads one month a pass, as <see cref="CalendarVRChatReader.ReadMonthPagesAsync"/> reads one:
    /// the first month a coming date may be listed in that is not yet found as it should be, as far
    /// as <see cref="CalendarVRChatSeriesChecks.MonthsAhead"/> months ahead. A month the repeat has
    /// no date in is not read. The check ends after the last of them, or at a month VRChat lists no
    /// date of the series in although the repeat has one well inside it. The id written to is the
    /// one found by this very read.
    /// </remarks>
    private async Task<CalendarPublishResult?> CheckDatesAsync(
        CalendarEvent calendarEvent,
        CalendarEventPlace place,
        CalendarVRChatSeriesCheck check,
        string groupId,
        Settings settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var coming = CalendarRepeat.PlannedBetween(calendarEvent, now, now.AddMonths(CalendarVRChatSeriesChecks.MonthsAhead))
            .Select(o => o.StartsAt)
            .ToList();

        var months = coming
            .SelectMany(CalendarVRChatReader.MonthsListing)
            .Distinct()
            .Where(m => check.FromMonth is not { } from || m >= from)
            .Order()
            .ToList();

        if (months.Count == 0)
        {
            _seriesChecks.Done(calendarEvent.Id);
            return null;
        }

        var month = months[0];
        var look = await CalendarVRChatReader
            .ReadMonthPagesAsync(_gate, groupId, month, VRChatCallPriority.Background, ct)
            .ConfigureAwait(false);

        if (look.Failed is { } failed)
        {
            // A rate limit is never retried here: the limiter decides when anything is sent again.
            if (failed.Kind is VRChatFailureKind.RateLimited or VRChatFailureKind.SignInWaiting)
                return new CalendarPublishResult(CalendarPublishOutcome.RateLimited, calendarEvent.Id, "date");

            check.NotBefore = now + RetryUnansweredAfter;

            _log.Warning(
                "Could not read VRChat's calendar for the dates of the event {EventId}: {Status} {Reason}",
                calendarEvent.Id, failed.StatusCode, Reason(failed.Kind, failed.RawResponse, failed.ErrorMessage, failed.StatusCode));

            return new CalendarPublishResult(CalendarPublishOutcome.Failed, calendarEvent.Id, "date");
        }

        var listed = DatesOfSeries(look.Rows, place.ExternalId!).OrderBy(r => r.StartsAt).ToList();

        foreach (var row in listed)
        {
            // A date with a change of its own keeps it, and is sent by the date's own path.
            if (HasOwnChange(calendarEvent, row))
                continue;

            // Only a date the repeat has too, so no time is ever made up from VRChat's row.
            if (CalendarRepeat.PlannedBetween(calendarEvent, now, AsUtc(row.StartsAt) + TimeSpan.FromSeconds(1))
                    .Where(o => SameTime(row.StartsAt, o.StartsAt))
                    .Select(o => (DateTimeOffset?)o.StartsAt)
                    .FirstOrDefault() is not { } planned
                || check.Sent.Contains(planned))
            {
                continue;
            }

            // Not a row of the database: only what UpdateDate needs to build the date's write.
            var change = new CalendarDateChange { EventId = calendarEvent.Id, PlannedStartsAt = planned };
            var wanted = CalendarVRChatRequests.UpdateDate(calendarEvent, change, CalendarVRChatRequests.CanFeature(settings, now), CalendarVRChatRequests.CanUsePicture(settings));

            if (SaysTheSame(row, calendarEvent, wanted))
                continue;

            var (result, _) = await SendDateAsync(calendarEvent, change, row.Id, groupId, settings, now, ct).ConfigureAwait(false);

            if (result.Kind is VRChatFailureKind.RateLimited or VRChatFailureKind.SignInWaiting)
                return new CalendarPublishResult(CalendarPublishOutcome.RateLimited, calendarEvent.Id, "date");

            // Counted as sent only when VRChat answered: taken, or refused. No answer or a 5xx is
            // tried again later, as other writes are.
            if (result.Success || result.IsRefusal)
                check.Sent.Add(planned);
            else
                check.NotBefore = now + RetryUnansweredAfter;

            if (result.Success)
            {
                // As for a date's own change: a read of the calendar should not take this write
                // for a change made on VRChat.
                if (CalendarVRChatCopy.UpdatedAt(result.Value) is { } updatedAt
                    && (place.VRChatUpdatedAt is null || updatedAt > place.VRChatUpdatedAt))
                {
                    place.VRChatUpdatedAt = updatedAt;
                }

                _log.Information("VRChat calendar update for one date of the series {EventId}", calendarEvent.Id);
                return new CalendarPublishResult(CalendarPublishOutcome.Written, calendarEvent.Id, "date");
            }

            var error = Trim(Reason(result.Kind, result.RawResponse, result.ErrorMessage, result.StatusCode));

            _log.Warning(
                "VRChat calendar write for one date of the series {EventId} failed: {Status} {Reason}",
                calendarEvent.Id, result.StatusCode, error);

            await _facts.RecordAsync(
                FactType.PlannedEventPublishFailed,
                calendarEvent,
                new JsonObject
                {
                    ["place"] = CalendarPlaces.VRChat,
                    ["action"] = "date",
                    ["date"] = planned.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                    ["error"] = error,
                },
                ct: ct).ConfigureAwait(false);

            return new CalendarPublishResult(CalendarPublishOutcome.Failed, calendarEvent.Id, "date");
        }

        if (!look.Whole)
        {
            _log.Warning(
                "Not every date of the series {EventId} was looked at: that month has more events than Modbot reads at once",
                calendarEvent.Id);
        }

        check.FromMonth = month.AddMonths(1);

        // VRChat has listed the series no further: a date the repeat has well inside this month, not
        // cancelled or moved on its own, would be here.
        var listedNoFurther = look.Whole
            && listed.Count == 0
            && coming.Any(start => CalendarVRChatReader.MonthsListing(start) is [var only]
                && only == month
                && !calendarEvent.DateChanges.Any(c => c.PlannedStartsAt == start));

        if (listedNoFurther || months.Count == 1)
            _seriesChecks.Done(calendarEvent.Id);

        return null;
    }

    /// <summary>Whether a row VRChat lists is a date that has a change of its own in Modbot.</summary>
    private static bool HasOwnChange(CalendarEvent calendarEvent, VRChatCalendarEvent row) =>
        calendarEvent.DateChanges.Any(c => c.VRChatId == row.Id
            || SameTime(row.StartsAt, c.PlannedStartsAt)
            || (c.StartsAt is { } movedTo && SameTime(row.StartsAt, movedTo))
            || (c.VRChatSentStartsAt is { } sentTo && SameTime(row.StartsAt, sentTo)));

    /// <summary>
    /// Whether a listed date already has everything a write of it would send, as far as VRChat's row
    /// carries it: the words (<see cref="CalendarVRChatMatch.SameWords"/>), category, tags, languages,
    /// platforms, who sees it, the length, and, where the write sends them, the picture, Featured, the
    /// roles and VRChat's own minutes. A description with the Discord event's address counts both with
    /// it, as the series has it, and without it, as a date sent on its own has it.
    /// </summary>
    private static bool SaysTheSame(VRChatCalendarEvent row, CalendarEvent calendarEvent, CalendarUpdateBody wanted)
    {
        var ends = row.EndsAt > row.StartsAt ? row.EndsAt - row.StartsAt : TimeSpan.FromMilliseconds(row.DurationInMs);

        return CalendarVRChatMatch.SameWords(row.Title, wanted.Title)
            && (CalendarVRChatMatch.SameWords(row.Description, wanted.Description)
                || CalendarVRChatMatch.SameWords(row.Description, CalendarSiteText.Description(calendarEvent, CalendarSite.VRChat)))
            && CalendarVRChatCopy.CategoryWord(row.Category) == wanted.Category
            && SameSet(row.Tags, wanted.Tags)
            && SameSet(row.Languages, wanted.Languages)
            && SameSet(row.Platforms?.Select(CalendarVRChatCopy.PlatformWord), wanted.Platforms)
            && (row.AccessType == CalendarEventAccess.Public) == (wanted.AccessType == "public")
            && (ends - CalendarRepeat.LengthOf(calendarEvent)).Duration() < TimeSpan.FromSeconds(1)
            && (wanted.ImageId is not { } picture || row.ImageId == picture)
            && (wanted.Featured is not { } featured || row.Featured == featured)
            && (wanted.RoleIds is not { } roles || SameSet(row.RoleIds, roles))
            && row.UsesInstanceOverflow == wanted.UsesInstanceOverflow
            // Minutes of 0 are left out of the write (see Update), so VRChat keeps its own.
            && (wanted.HostEarlyJoinMinutes == 0 || row.HostEarlyJoinMinutes == wanted.HostEarlyJoinMinutes)
            && (wanted.GuestEarlyJoinMinutes == 0 || row.GuestEarlyJoinMinutes == wanted.GuestEarlyJoinMinutes)
            && (wanted.CloseInstanceAfterEndMinutes == 0 || row.CloseInstanceAfterEndMinutes == wanted.CloseInstanceAfterEndMinutes);
    }

    private static bool SameSet(IEnumerable<string>? vrchat, IEnumerable<string>? modbot) =>
        new HashSet<string>(vrchat ?? [], StringComparer.Ordinal).SetEquals(modbot ?? []);

    private static bool SameTime(DateTime vrchat, DateTimeOffset modbot) =>
        Math.Abs((AsUtc(vrchat) - modbot.UtcDateTime).TotalSeconds) < 1;

    private static void DateSent(CalendarDateChange change, string fingerprint)
    {
        change.VRChatSentFingerprint = fingerprint;
        change.VRChatFailedFingerprint = null;
        change.VRChatError = null;
        change.VRChatErrorAt = null;
    }

    /// <param name="refused">The fingerprint VRChat refused, not sent again until it changes; null tries again later.</param>
    private static void DateFailed(CalendarDateChange change, string error, string? refused, DateTimeOffset now)
    {
        change.VRChatError = Trim(error);
        change.VRChatErrorAt = now;
        change.VRChatFailedFingerprint = refused;
    }

    /// <summary>
    /// A create was sent and got no answer, and nothing has been confirmed since, so the event may
    /// be on VRChat's calendar without Modbot knowing its id. <see cref="CalendarEventPlace.ErrorAt"/>
    /// is when that create was sent.
    /// </summary>
    internal static bool MayHaveBeenCreated(CalendarEventPlace place) =>
        place.ExternalId is null && place.ErrorAt is not null && place.FailedFingerprint is null;

    /// <summary>
    /// A create that got no answer and was not on VRChat's calendar either: it waits for a
    /// moderator's Try again. <see cref="CalendarEventPlace.ErrorAt"/> is still when it was sent.
    /// </summary>
    public static bool NotAdded(CalendarEventPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);

        return place.Place == CalendarPlaces.VRChat
            && place.ExternalId is null
            && place.State == CalendarPlaceStates.Failed
            && place.FailedFingerprint == NotAddedFingerprint;
    }

    /// <summary>
    /// A moderator's Try again on a failed VRChat place: the next pass sends it again, as it is,
    /// without the event being edited. False, changing nothing, for a place that has not failed --
    /// which is also what a second press finds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A create that was not added keeps its own way (2026-10-01): the next pass looks at the
    /// calendar once more, takes the copy if it has turned up, and otherwise sends the create. When
    /// the first create was sent, and what it sent, are kept for that look.
    /// </para>
    /// <para>
    /// A create with no answer whose look could not be made is looked for now, never sent without
    /// the look: VRChat may have made it. Anything else -- a refusal, a check made before sending,
    /// an update or delete with no answer -- is cleared and sent on the next pass (added
    /// 2026-10-02). A refusal for a missing permission is checked against a fresh read of the
    /// group first, so a press before the permission is given sends nothing to VRChat's calendar.
    /// </para>
    /// </remarks>
    public static bool TryAgain(CalendarEventPlace place, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(place);

        if (place.Place != CalendarPlaces.VRChat || place.State != CalendarPlaceStates.Failed)
            return false;

        if (NotAdded(place))
        {
            place.State = CalendarPlaceStates.Waiting;
            place.FailedFingerprint = TryAgainFingerprint;
            place.Error = null;
            place.MissingGroupPermission = null;
            place.Problems = null;
            place.UpdatedAt = now;
            return true;
        }

        if (MayHaveBeenCreated(place))
        {
            // The look is due as if just after the create: LookDue counts from the time it was sent
            // while the place's own time is not later than that.
            place.State = CalendarPlaceStates.Waiting;
            place.Error = null;
            place.MissingGroupPermission = null;
            place.Problems = null;
            place.UpdatedAt = place.ErrorAt!.Value;
            return true;
        }

        ClearFailure(place, now);
        return true;
    }

    /// <summary>
    /// An edit of the event, or of one of its dates, clears the old failure at once, so the event
    /// shows it being sent rather than the failure the edit may have fixed (added 2026-10-02). The
    /// next pass sends it, even when nothing VRChat is sent changed: saving again is how a
    /// moderator says "send it again". False, changing nothing, for a place that has not failed,
    /// and for a create VRChat may have made (looked for first) or did not add (only Try again
    /// sends that again).
    /// </summary>
    public static bool ClearAfterEdit(CalendarEventPlace place, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(place);

        if (place.Place != CalendarPlaces.VRChat
            || place.State != CalendarPlaceStates.Failed
            || NotAdded(place)
            || MayHaveBeenCreated(place)
            || TryingAgain(place))
        {
            return false;
        }

        ClearFailure(place, now);
        return true;
    }

    /// <summary>
    /// A moderator's Try again on one date that failed: sent again on the next pass, and looked
    /// up on VRChat's calendar again first, as every date write is. False for a date with no
    /// failure.
    /// </summary>
    public static bool TryDateAgain(CalendarDateChange change)
    {
        ArgumentNullException.ThrowIfNull(change);

        if (change.VRChatErrorAt is null && change.VRChatError is null)
            return false;

        change.VRChatError = null;
        change.VRChatErrorAt = null;
        change.VRChatFailedFingerprint = null;
        return true;
    }

    /// <summary>
    /// A change that is not sent because the event has started: published, as VRChat still holds the
    /// event, with the line saying why. Written once, not on every pass.
    /// </summary>
    private static void HoldStarted(CalendarEventPlace place, DateTimeOffset now)
    {
        if (place.State == CalendarPlaceStates.Published && place.Error == CalendarVRChatRequests.StartedNote)
            return;

        place.State = CalendarPlaceStates.Published;
        place.Error = CalendarVRChatRequests.StartedNote;
        place.ErrorAt = null;
        place.FailedFingerprint = null;
        place.MissingGroupPermission = null;
        place.Problems = null;
        place.UpdatedAt = now;
    }

    /// <summary>A place taken down and wanted again: waiting, as a place never sent is.</summary>
    private static void Revive(CalendarEventPlace place, DateTimeOffset now)
    {
        place.State = CalendarPlaceStates.Waiting;
        place.ExternalId = null;
        place.SentFingerprint = null;
        place.VRChatUpdatedAt = null;
        place.FailedFingerprint = null;
        place.Error = null;
        place.ErrorAt = null;
        place.MissingGroupPermission = null;
        place.Problems = null;
        place.CreateSent = null;
        place.UpdatedAt = now;
    }

    /// <summary>Back to waiting, with nothing of the failure left to hold it.</summary>
    private static void ClearFailure(CalendarEventPlace place, DateTimeOffset now)
    {
        place.State = CalendarPlaceStates.Waiting;
        place.FailedFingerprint = null;
        place.Error = null;
        place.ErrorAt = null;
        place.MissingGroupPermission = null;
        place.Problems = null;
        place.UpdatedAt = now;
    }

    /// <summary>A moderator pressed Try again, and the look before the create has not run yet.</summary>
    internal static bool TryingAgain(CalendarEventPlace place) =>
        place.ExternalId is null
        && place.ErrorAt is not null
        && place.FailedFingerprint == TryAgainFingerprint;

    /// <summary>
    /// Whether the calendar is read for a create's copy this pass: <see cref="LookAfter"/> after
    /// the create, then <see cref="RetryUnansweredAfter"/> after a look that could not be made.
    /// </summary>
    private static bool LookDue(CalendarEventPlace place, DateTimeOffset now)
    {
        var sentAt = place.ErrorAt!.Value;

        return place.UpdatedAt > sentAt
            ? now - place.UpdatedAt >= RetryUnansweredAfter
            : now - sentAt >= LookAfter;
    }

    /// <summary>A failure that should not be sent again yet.</summary>
    /// <param name="settings">For Modbot's own permissions in the group, as last read.</param>
    internal static bool Held(CalendarEventPlace place, string fingerprint, DateTimeOffset now, Settings settings)
    {
        if (place.State != CalendarPlaceStates.Failed)
            return false;

        // Refused: not again until what would be sent changes -- or, when the refusal was for a
        // group permission Modbot's account lacked, until a read of the group finds it has it now.
        // Giving the permission changes nothing about the event, so holding such a refusal by the
        // event alone kept it refused after the cause was fixed (seen 2026-10-02).
        if (place.FailedFingerprint == fingerprint)
        {
            return !(place.MissingGroupPermission is { Length: > 0 } permission
                && VRChatGroupPermissions.Holds(settings.VRChatAccountPermissions, permission) == true);
        }

        // No answer: again after a while, not every pass. A look that could not be made before a
        // create has no send time, and counts from the look.
        return place.FailedFingerprint is null
            && now - (place.ErrorAt ?? place.UpdatedAt) < RetryUnansweredAfter;
    }

    /// <summary>
    /// The time a copy found must have been made after: when the create was sent. None for an event
    /// made on VRChat, whose own copy is older than any create of Modbot's.
    /// </summary>
    private static DateTimeOffset LookSince(CalendarEvent calendarEvent, CalendarEventPlace place) =>
        calendarEvent.MadeOnVRChat ? DateTimeOffset.UnixEpoch : place.ErrorAt!.Value;

    /// <summary>
    /// A write VRChat refused for Featured and nothing else is sent again without it, and the
    /// refusal is remembered (<see cref="Settings.VRChatFeaturedRefusedAt"/>): an account that may
    /// not feature should not fail every event that has the box ticked (calendar repeats and VRChat
    /// settings design §4, 2026-10-09). The answer is returned as it is when nothing about it is
    /// Featured, or when Featured was not sent.
    /// </summary>
    private async Task<VRChatResult<T>> WithoutFeaturedIfRefusedAsync<T>(
        VRChatResult<T> result,
        bool? sentFeatured,
        Settings settings,
        CalendarEvent calendarEvent,
        DateTimeOffset now,
        Func<Task<VRChatResult<T>>> again)
    {
        if (result.Success
            || sentFeatured != true
            || !CalendarVRChatRequests.IsFeaturedRefusal(result.StatusCode, result.RawResponse, result.ErrorMessage))
        {
            return result;
        }

        // Saved with the rest of the pass: the settings row is tracked by the same context, and
        // the pass saves after every write (create, update and one date alike).
        settings.VRChatFeaturedRefusedAt = now;

        _log.Warning(
            "VRChat refused Featured for the event {EventId}: {Status}; sending it again without Featured",
            calendarEvent.Id, result.StatusCode);

        return await again().ConfigureAwait(false);
    }

    private async Task<CalendarPublishOutcome> WriteAsync(
        CalendarEvent calendarEvent,
        CalendarEventPlace place,
        string action,
        string fingerprint,
        string groupId,
        Settings settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var endpoint = new VRChatEndpoint(VRChatEndpointClass.CalendarWrite, groupId, action switch
        {
            "create" => "CreateGroupCalendarEvent",
            "update" => "UpdateGroupCalendarEvent",
            _ => "DeleteGroupCalendarEvent",
        });

        int status;
        bool success;
        string? error;
        string? body;
        VRChatFailureKind kind;
        string? createdId = null;
        string? foundId = null;
        DateTimeOffset? answeredUpdatedAt = null;

        var looked = false;

        if (MayHaveBeenCreated(place))
        {
            looked = true;

            // Looked for as it was sent: VRChat's copy has none of the edits made since.
            var look = await LookForEarlierCreateAsync(
                CalendarVRChatMatch.AsSent(place, calendarEvent), LookSince(calendarEvent, place), groupId, ct).ConfigureAwait(false);

            if (look.Failed is { } failed)
                return CouldNotLook(calendarEvent, place, action, failed, now);

            foundId = look.FoundId;

            if (foundId is not null && action == "create")
            {
                // Made after all: taken as this event's own. An edit made since goes out as an update.
                CalendarVRChatMatch.Adopt(place, calendarEvent, foundId, look.UpdatedAt, now);

                _log.Information(
                    "VRChat calendar create for the event {EventId} had gone through after all as {VRChatEventId}",
                    calendarEvent.Id, foundId);

                return CalendarPublishOutcome.NothingToDo;
            }

            if (foundId is null && !look.Whole)
            {
                // Too many events that month to read them all: nothing is decided, and the look is
                // made again later.
                place.UpdatedAt = now;
                return CalendarPublishOutcome.NothingToDo;
            }

            if (foundId is null && action == "create")
            {
                // Not made. Never sent again on its own: a moderator's Try again sends it.
                place.State = CalendarPlaceStates.Failed;
                place.FailedFingerprint = NotAddedFingerprint;
                place.Error = NotAddedError;
                place.MissingGroupPermission = null;
                place.Problems = null;
                place.UpdatedAt = now;

                _log.Warning(
                    "VRChat calendar create for the event {EventId} got no answer and is not on VRChat's calendar",
                    calendarEvent.Id);

                return CalendarPublishOutcome.Failed;
            }

            if (foundId is null && action == "delete")
            {
                // Never made: nothing to take off.
                place.State = CalendarPlaceStates.Removed;
                place.FailedFingerprint = null;
                place.Error = null;
                place.MissingGroupPermission = null;
                place.Problems = null;
                place.ErrorAt = null;
                place.CreateSent = null;
                place.UpdatedAt = now;
                return CalendarPublishOutcome.NothingToDo;
            }
        }

        if (TryingAgain(place) && action == "create")
        {
            // One more look before a moderator's Try again sends the create: the copy may have
            // turned up since. A look that fails goes back to waiting for the copy, as after a
            // create with no answer; nothing is sent without it.
            looked = true;

            var look = await LookForEarlierCreateAsync(
                CalendarVRChatMatch.AsSent(place, calendarEvent), LookSince(calendarEvent, place), groupId, ct).ConfigureAwait(false);

            if (look.Failed is { } failed)
            {
                // A rate limit keeps the Try again for the next pass; the limiter decides when.
                if (failed.Kind is not (VRChatFailureKind.RateLimited or VRChatFailureKind.SignInWaiting))
                    place.FailedFingerprint = null;

                return CouldNotLook(calendarEvent, place, action, failed, now);
            }

            if (look.FoundId is { } lateId)
            {
                CalendarVRChatMatch.Adopt(place, calendarEvent, lateId, look.UpdatedAt, now);

                _log.Information(
                    "VRChat calendar create for the event {EventId} was found as {VRChatEventId} before it was tried again",
                    calendarEvent.Id, lateId);

                return CalendarPublishOutcome.NothingToDo;
            }
        }

        if (action == "create" && calendarEvent.MadeOnVRChat && !looked)
        {
            // An event made on VRChat already has a copy there: the one it was read from. Looked
            // for before a create, so a place that lost its id (a 404 taken for a delete, before
            // 2026-10-19) takes the series back rather than making a second one. Nothing is sent
            // without the look.
            var look = await LookForEarlierCreateAsync(
                calendarEvent, LookSince(calendarEvent, place), groupId, ct).ConfigureAwait(false);

            if (look.Failed is { } failed)
                return CouldNotLook(calendarEvent, place, action, failed, now);

            if (look.FoundId is { } ownId)
            {
                CalendarVRChatMatch.Adopt(place, calendarEvent, ownId, look.UpdatedAt, now);

                _log.Information(
                    "VRChat calendar create for the event {EventId} made on VRChat was found there as {VRChatEventId}; taken instead of making it again",
                    calendarEvent.Id, ownId);

                return CalendarPublishOutcome.NothingToDo;
            }

            if (!look.Whole)
            {
                // Too many events that month to read them all: it may be on the part not read, so
                // nothing is made. Held until the event changes or a moderator presses Try again.
                place.State = CalendarPlaceStates.Failed;
                place.Error = Trim("Could not check VRChat's calendar for this event: that month has more events than Modbot reads at once.");
                place.ErrorAt = now;
                place.FailedFingerprint = fingerprint;
                place.MissingGroupPermission = null;
                place.Problems = null;
                place.UpdatedAt = now;

                _log.Warning(
                    "VRChat calendar create for the event {EventId} made on VRChat is held: its month was not read to the end",
                    calendarEvent.Id);

                return CalendarPublishOutcome.Failed;
            }
        }

        // What can be known before sending, after any look for an earlier copy: a copy found is
        // taken whatever the event says, as nothing is written to take it.
        if (action is "create" or "update"
            && await CheckFirstAsync(calendarEvent, place, action, fingerprint, groupId, settings, now, ct).ConfigureAwait(false))
        {
            return CalendarPublishOutcome.Failed;
        }

        // The picture goes only when it changed since Modbot last sent it (or VRChat last said what it
        // holds), and never for an account with no VRChat+. When VRChat cannot find it, the write goes
        // again without it and the place says so (2026-12-31).
        var canPicture = CalendarVRChatRequests.CanUsePicture(settings);
        var pictureDropped = false;
        string? sentPicture = null;

        switch (action)
        {
            case "create":
            {
                LogDroppedLanguages(calendarEvent);
                var request = CalendarVRChatRequests.Create(calendarEvent, CalendarVRChatRequests.CanFeature(settings, now), canPicture);
                sentPicture = request.ImageId;
                var result = await _gate.ExecuteAsync(
                    endpoint,
                    (client, token) => client.Calendar.CreateGroupCalendarEventWithHttpInfoAsync(groupId, request, token),
                    VRChatCallPriority.Background,
                    ct).ConfigureAwait(false);

                // Refused for Featured alone: the same event goes again without it.
                result = await WithoutFeaturedIfRefusedAsync(
                    result, request.Featured, settings, calendarEvent, now,
                    () => _gate.ExecuteAsync(
                        endpoint,
                        (client, token) => client.Calendar.CreateGroupCalendarEventWithHttpInfoAsync(
                            groupId, CalendarVRChatRequests.Create(calendarEvent, canFeature: false, canUsePicture: canPicture), token),
                        VRChatCallPriority.Background,
                        ct)).ConfigureAwait(false);

                (result, pictureDropped) = await WithoutPictureIfRefusedAsync(
                    result, sentPicture, calendarEvent,
                    () => _gate.ExecuteAsync(
                        endpoint,
                        (client, token) => client.Calendar.CreateGroupCalendarEventWithHttpInfoAsync(
                            groupId, CalendarVRChatRequests.Create(calendarEvent, CalendarVRChatRequests.CanFeature(settings, now), canUsePicture: false), token),
                        VRChatCallPriority.Background,
                        ct)).ConfigureAwait(false);

                (status, success, error, body, kind) = (result.StatusCode, result.Success, result.ErrorMessage, result.RawResponse, result.Kind);
                createdId = result.Value?.Id;
                answeredUpdatedAt = CalendarVRChatCopy.UpdatedAt(result.Value);

                if (success && string.IsNullOrEmpty(createdId))
                {
                    success = false;
                    error = "VRChat created the event but did not say its id.";
                }

                break;
            }

            case "update":
            {
                LogDroppedLanguages(calendarEvent);
                var request = CalendarVRChatRequests.Update(calendarEvent, CalendarVRChatRequests.CanFeature(settings, now), canPicture);
                sentPicture = request.ImageId;
                var id = place.ExternalId!;
                var result = await _gate.ExecuteAsync(
                    endpoint,
                    (client, token) => client.Calendar.UpdateGroupCalendarEventWithHttpInfoAsync(groupId, id, request, token),
                    VRChatCallPriority.Background,
                    ct).ConfigureAwait(false);

                result = await WithoutFeaturedIfRefusedAsync(
                    result, request.Featured, settings, calendarEvent, now,
                    () => _gate.ExecuteAsync(
                        endpoint,
                        (client, token) => client.Calendar.UpdateGroupCalendarEventWithHttpInfoAsync(
                            groupId, id, CalendarVRChatRequests.Update(calendarEvent, canFeature: false, canUsePicture: canPicture), token),
                        VRChatCallPriority.Background,
                        ct)).ConfigureAwait(false);

                (result, pictureDropped) = await WithoutPictureIfRefusedAsync(
                    result, sentPicture, calendarEvent,
                    () => _gate.ExecuteAsync(
                        endpoint,
                        (client, token) => client.Calendar.UpdateGroupCalendarEventWithHttpInfoAsync(
                            groupId, id, CalendarVRChatRequests.Update(calendarEvent, CalendarVRChatRequests.CanFeature(settings, now), canUsePicture: false), token),
                        VRChatCallPriority.Background,
                        ct)).ConfigureAwait(false);

                (status, success, error, body, kind) = (result.StatusCode, result.Success, result.ErrorMessage, result.RawResponse, result.Kind);
                answeredUpdatedAt = CalendarVRChatCopy.UpdatedAt(result.Value);

                // Deleted on VRChat's side while an edit made in Modbot was waiting to go out: the
                // edit is the newer of the two, so the event is made again (calendar design §12.3).
                // Not when the 404 is VRChat refusing the picture: the event is there, and making
                // it again would make a second one. That is a refusal shown on the place, like any.
                if (status == 404 && !CalendarVRChatRequests.IsImageRefusal(status, body, error))
                {
                    place.ExternalId = null;
                    place.SentFingerprint = null;
                    place.VRChatUpdatedAt = null;
                    place.ErrorAt = null;
                    place.CreateSent = null;
                    place.State = CalendarPlaceStates.Waiting;
                    place.UpdatedAt = now;
                    return CalendarPublishOutcome.NothingToDo;
                }

                break;
            }

            default:
            {
                var id = place.ExternalId ?? foundId!;
                var result = await _gate.ExecuteAsync(
                    endpoint,
                    (client, token) => client.Calendar.DeleteGroupCalendarEventWithHttpInfoAsync(groupId, id, token),
                    VRChatCallPriority.Background,
                    ct).ConfigureAwait(false);

                (status, success, error, body, kind) = (result.StatusCode, result.Success, result.ErrorMessage, result.RawResponse, result.Kind);

                // Already gone is what a delete wanted.
                if (status == 404)
                    success = true;

                break;
            }
        }

        place.UpdatedAt = now;

        if (success)
        {
            if (action == "delete")
            {
                place.ExternalId = null;
                place.SentFingerprint = null;
                place.State = CalendarPlaceStates.Removed;
                place.VRChatUpdatedAt = null;
            }
            else
            {
                place.ExternalId = createdId ?? place.ExternalId;
                place.SentFingerprint = fingerprint;
                place.State = CalendarPlaceStates.Published;

                // What VRChat holds for the picture now: the one sent, or (when it could not be found
                // and the write went without it) the one the event had, so it is not sent again until
                // it changes. A picture left out leaves this as it was.
                if (pictureDropped)
                    calendarEvent.VRChatPictureId = calendarEvent.VRChatImageId;
                else if (sentPicture is not null)
                    calendarEvent.VRChatPictureId = sentPicture;

                // What VRChat says now is Modbot's own write, so a read of the calendar does not take
                // it for a change made there. Null when VRChat did not say; the next read starts from
                // whatever it finds.
                place.VRChatUpdatedAt = answeredUpdatedAt;

                // A series made or written again may not hold the dates changed on their own any
                // more, and whether VRChat keeps them through an update is not known: each one still
                // to come is looked for again and sent again. A cancelled date before where the
                // series now starts is not in it, so there is nothing to take off.
                var seriesStartsAt = CalendarVRChatRequests.SeriesStartsAt(calendarEvent);

                foreach (var change in calendarEvent.DateChanges.Where(c => !IsOver(calendarEvent, c, now)))
                {
                    // VRChat makes the series' dates afresh, with new ids, and puts a moved date back
                    // at its planned time (seen 2026-10-01): every changed date -- cancelled, moved,
                    // reworded or put back -- is looked for again and sent again. Where it was last
                    // sent no longer holds either.
                    change.VRChatId = null;
                    change.VRChatSentStartsAt = null;

                    change.VRChatSentFingerprint = change.Cancelled && change.PlannedStartsAt < seriesStartsAt
                        ? CalendarVRChatRequests.DateFingerprint(calendarEvent, change)
                        : null;
                    change.VRChatFailedFingerprint = null;
                    change.VRChatError = null;
                    change.VRChatErrorAt = null;
                }

                // The dates with no change of their own are looked at too, once VRChat has had a
                // moment (§3.1). A create makes every date afresh, so only an update needs it.
                if (action == "update" && calendarEvent.Repeat != CalendarRepeats.None)
                    _seriesChecks.Start(calendarEvent.Id, fingerprint, now);
            }

            place.FailedFingerprint = null;
            place.Error = pictureDropped ? CalendarVRChatRequests.PictureNotFoundNote : null;
            place.MissingGroupPermission = null;
            place.Problems = null;
            place.ErrorAt = null;
            place.CreateSent = null;

            _log.Information("VRChat calendar {Action} for the event {EventId}", action, calendarEvent.Id);
            return CalendarPublishOutcome.Written;
        }

        place.Problems = null;

        if (kind is VRChatFailureKind.RateLimited or VRChatFailureKind.SignInWaiting)
        {
            // Not an error and never retried here: the limiter decides when anything is sent again.
            place.State = CalendarPlaceStates.Waiting;
            _log.Information(
                "VRChat calendar {Action} for the event {EventId} is waiting: {Reason}",
                action, calendarEvent.Id, error ?? "the calendar bucket is stopped");

            return CalendarPublishOutcome.RateLimited;
        }

        // A create with no answer, VRChat's own trouble, or an answer with no id: the event may be
        // on VRChat's calendar. The place waits, what was sent is kept, and the calendar is read for
        // it before anything else is sent (calendar design §3.1). No failure fact yet: nothing is
        // known to have failed.
        if (action == "create" && (status == 0 || status >= 500 || status is >= 200 and < 300))
        {
            place.State = CalendarPlaceStates.Waiting;
            place.Error = null;
            place.ErrorAt = now;
            place.FailedFingerprint = null;
            place.MissingGroupPermission = null;
            place.CreateSent = CalendarVRChatMatch.Remember(calendarEvent);
            _waitingToLook = true;

            _log.Warning(
                "VRChat calendar create for the event {EventId} got no answer: {Status} {Reason}; its calendar is read for it before anything else is sent",
                calendarEvent.Id, status, Trim(Reason(kind, body, error, status)));

            return CalendarPublishOutcome.Failed;
        }

        if (action == "create")
            place.CreateSent = null;

        // An update VRChat refuses because the date has started is no failure: nothing can be changed
        // there until it is over. Held as sent, with the line, so it is not sent again (2026-12-31).
        if (action == "update" && CalendarVRChatRequests.IsStartedRefusal(status, body, error))
        {
            place.State = CalendarPlaceStates.Published;
            place.Error = CalendarVRChatRequests.StartedNote;
            place.SentFingerprint = fingerprint;
            place.FailedFingerprint = null;
            place.ErrorAt = null;
            place.Problems = null;
            place.MissingGroupPermission = null;

            _log.Information(
                "VRChat calendar update for the event {EventId} was refused because it has started: {Status}",
                calendarEvent.Id, status);

            return CalendarPublishOutcome.NothingToDo;
        }

        place.State = CalendarPlaceStates.Failed;
        place.Error = Trim(Reason(kind, body, error, status));
        place.ErrorAt = now;

        // A 403 is judged against the account's permissions as they are now, not as the last poll of
        // the group left them: read once more, so a permission given or taken since decides whether
        // this is shown as the missing permission or in VRChat's own words (added 2026-10-02).
        if (status == 403 && kind != VRChatFailureKind.WafBlocked && VRChatGroupPermissions.NeededFor(endpoint.Operation) is not null)
            await ReadAccountAgainAsync(settings, groupId, ct).ConfigureAwait(false);

        // A 403 because Modbot's VRChat account lacks Manage Group Calendar: kept apart from the
        // text, so the page can say which permission and link to where it is given.
        place.MissingGroupPermission =
            VRChatGroupPermissions.Refusal(status, kind, endpoint.Operation, groupId, body, settings)?.Permission;

        // Featuring an event may be more than the group or Modbot's account is allowed, and what
        // VRChat answers then is not known (calendar repeats and VRChat settings design §6).
        // Saying it was on names the one switch to try without.
        if (action != "delete" && CalendarVRChatRequests.FeaturedToSend(calendarEvent, CalendarVRChatRequests.CanFeature(settings, now)) == true
            && place.MissingGroupPermission is null && status is >= 400 and < 500)
            place.Error = Trim($"{place.Error} (sent with Featured on)");

        // Nothing came back, or VRChat's own trouble: try again later. Anything else is a refusal of
        // this content, and sending it again would get the same answer.
        place.FailedFingerprint = status == 0 || status >= 500 ? null : fingerprint;

        _log.Warning(
            "VRChat calendar {Action} for the event {EventId} failed: {Status} {Reason}",
            action, calendarEvent.Id, status, place.Error);

        return CalendarPublishOutcome.Failed;
    }

    /// <summary>
    /// Reads every page of the group's calendar for the month the event's current time starts in
    /// (and the month beside it, when the start is near the edge: VRChat's month is not exactly the
    /// UTC month), for the copy a create sent at <paramref name="sentAt"/> made that no other Modbot
    /// event already owns.
    /// </summary>
    /// <returns>
    /// VRChat's answer when a read failed; the id found (a repeating event's series id), with
    /// VRChat's <c>updatedAt</c> for it; and whether every month was read to its end.
    /// </returns>
    private async Task<(VRChatResult<PaginatedCalendarEventList>? Failed, string? FoundId, DateTimeOffset? UpdatedAt, bool Whole)> LookForEarlierCreateAsync(
        CalendarEvent calendarEvent, DateTimeOffset sentAt, string groupId, CancellationToken ct)
    {
        var starts = calendarEvent.OccurrenceStartsAt ?? calendarEvent.StartsAt;
        var months = new[] { starts - CalendarVRChatReader.MonthEdge, starts, starts + CalendarVRChatReader.MonthEdge }
            .Select(CalendarVRChatReader.MonthOf)
            .Distinct()
            .ToList();

        var rows = new List<global::VRChat.API.Model.CalendarEvent>();
        var whole = true;

        foreach (var month in months)
        {
            var read = await CalendarVRChatReader.ReadMonthPagesAsync(_gate, groupId, month, VRChatCallPriority.Background, ct)
                .ConfigureAwait(false);

            if (read.Failed is { } failed)
                return (failed, null, null, false);

            rows.AddRange(read.Rows);
            whole &= read.Whole;
        }

        var owned = await _db.CalendarEventPlaces
            .Where(p => p.Place == CalendarPlaces.VRChat && p.ExternalId != null)
            .Select(p => p.ExternalId!)
            .ToListAsync(ct).ConfigureAwait(false);

        var found = rows.FirstOrDefault(r => CalendarVRChatMatch.IsCopyOf(r, calendarEvent, sentAt)
            && !owned.Contains(CalendarVRChatReader.KeyOf(r))
            && !owned.Contains(r.Id));

        return found is null
            ? (null, null, null, whole)
            : (null, CalendarVRChatReader.KeyOf(found), CalendarVRChatCopy.UpdatedAt(found), whole);
    }

    /// <summary>The look before a retry could not be made. Nothing is written without it.</summary>
    private CalendarPublishOutcome CouldNotLook(
        CalendarEvent calendarEvent,
        CalendarEventPlace place,
        string action,
        VRChatResult<PaginatedCalendarEventList> result,
        DateTimeOffset now)
    {
        // Asked again on the next pass: the limiter refuses without sending until its own wait is over.
        if (result.Kind is VRChatFailureKind.RateLimited or VRChatFailureKind.SignInWaiting)
        {
            place.State = CalendarPlaceStates.Waiting;
            return CalendarPublishOutcome.RateLimited;
        }

        // Kept as "no answer", so the look is made again later rather than skipped. The time the
        // create was sent is kept too: a copy must have been made after it.
        place.UpdatedAt = now;
        place.State = CalendarPlaceStates.Failed;
        place.FailedFingerprint = null;
        _couldNotCheck = Trim(Reason(result.Kind, result.RawResponse, result.ErrorMessage, result.StatusCode));
        place.Error = Trim("Could not check VRChat's calendar for an earlier copy: " + _couldNotCheck);
        place.MissingGroupPermission = null;
        place.Problems = null;

        _log.Warning(
            "VRChat calendar {Action} for the event {EventId} is held: {Status} {Reason}",
            action, calendarEvent.Id, result.StatusCode, place.Error);

        return CalendarPublishOutcome.Failed;
    }

    /// <summary>
    /// Checks what can be known before a create or an update is sent (<see cref="CalendarVRChatChecks"/>),
    /// and when anything is wrong, fails the place with every problem and sends nothing. True when
    /// it did.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The permission is judged by the group as last read, and when that says Manage Group
    /// Calendar is missing the group is read once more before refusing on it: the last poll may be
    /// minutes old, and a permission given since must not be refused from a stale copy. A read that
    /// fails leaves the last one standing.
    /// </para>
    /// <para>
    /// Held like a refusal: not checked again until the event changes, a moderator presses Try
    /// again, or -- for the permission -- a read of the group finds it (<see cref="Held"/>). So the
    /// group is read again at most once for each of those, never every pass.
    /// </para>
    /// </remarks>
    private async Task<bool> CheckFirstAsync(
        CalendarEvent calendarEvent,
        CalendarEventPlace place,
        string action,
        string fingerprint,
        string groupId,
        Settings settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var lacks = CalendarVRChatChecks.LacksCalendarPermission(settings);

        if (lacks)
        {
            await ReadAccountAgainAsync(settings, groupId, ct).ConfigureAwait(false);
            lacks = CalendarVRChatChecks.LacksCalendarPermission(settings);
        }

        var problems = CalendarVRChatChecks.FieldProblems(calendarEvent, CalendarVRChatRequests.CanUsePicture(settings));

        if (!lacks && problems.Count == 0)
            return false;

        var permission = lacks ? VRChatGroupPermissions.ManageCalendar : null;

        // Every sentence in the place's error too, the permission first, for the fact and for
        // anything that shows the error alone.
        var sentences = permission is null
            ? problems
            : [VRChatGroupPermissions.Sentence(new MissingGroupPermission(permission, groupId, null, null)), .. problems];

        place.State = CalendarPlaceStates.Failed;
        place.Error = Trim(string.Join(" ", sentences));
        place.ErrorAt = now;
        place.FailedFingerprint = fingerprint;
        place.MissingGroupPermission = permission;
        place.Problems = problems;
        place.UpdatedAt = now;

        // A create looked for before this keeps nothing of what it sent: it was not found, and
        // nothing is sent now.
        if (action == "create")
            place.CreateSent = null;

        _log.Warning(
            "VRChat calendar {Action} for the event {EventId} was not sent: {Reason}",
            action, calendarEvent.Id, place.Error);

        return true;
    }

    /// <summary>
    /// Reads the group once more for Modbot's own roles and permissions in it, and keeps what it
    /// says, so the next poll's work is done now. At most once a pass.
    /// </summary>
    /// <remarks>
    /// The very read the group poll makes (<see cref="GroupInfoSync"/>): <c>GetGroup</c> on
    /// <c>groups.read</c>, whose limit is already set (foundation §4.2, one request every 10
    /// seconds), so no new endpoint. A 429 cold-stops that class like any other and is not retried;
    /// the last read then stands.
    /// </remarks>
    private async Task ReadAccountAgainAsync(Settings settings, string groupId, CancellationToken ct)
    {
        if (_readAccount)
            return;

        _readAccount = true;

        var result = await _gate.ExecuteAsync(
            new VRChatEndpoint(VRChatEndpointClass.GroupsRead, groupId, "GetGroup"),
            (client, token) => client.Groups.GetGroupWithHttpInfoAsync(groupId, includeRoles: true, cancellationToken: token),
            VRChatCallPriority.Background,
            ct).ConfigureAwait(false);

        if (result.Success)
        {
            GroupInfoSync.RecordAccount(settings, result.RawResponse);
            return;
        }

        _log.Information(
            "Could not read the group again for Modbot's own permissions: {Status} {Reason}; the last read stands",
            result.StatusCode, result.ErrorMessage);
    }

    /// <summary>VRChat's own words when it gave any, otherwise the gate's.</summary>
    private static string Reason(VRChatFailureKind kind, string? body, string? error, int status) =>
        (kind == VRChatFailureKind.WafBlocked ? null : VRChatRefusal.MessageOf(body))
        ?? error
        ?? $"VRChat answered {status}.";

    private static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();

    private static string Trim(string text) => text.Length <= 1024 ? text : text[..1023] + "…";
}
