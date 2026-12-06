using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modbot.Analytics.Facts;
using Modbot.Api.Features.Companion.Alerts;
using Modbot.Api.Features.Companion.Context;
using Modbot.Api.Features.Companion.Devices;
using Modbot.Api.Features.PossibleCrash;
using Modbot.Api.Features.ProblemAvatars;
using Modbot.Api.Features.Watches;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Notifications;
using Modbot.Core.Time;

namespace Modbot.Api.Features.Companion.Events;

public sealed record CompanionEventDto(
    [property: JsonPropertyName("companionEventId")] string? CompanionEventId,
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("occurredAt")] DateTimeOffset OccurredAt,
    [property: JsonPropertyName("occurredBefore")] DateTimeOffset? OccurredBefore,
    [property: JsonPropertyName("subjectId")] string? SubjectId,
    [property: JsonPropertyName("worldId")] string? WorldId,
    [property: JsonPropertyName("instanceId")] string? InstanceId,
    [property: JsonPropertyName("groupId")] string? GroupId,
    [property: JsonPropertyName("data")] Dictionary<string, string>? Data,
    [property: JsonPropertyName("signedInAs")] string? SignedInAs = null,
    [property: JsonPropertyName("otherClientHere")] bool OtherClientHere = false);

public sealed record EventBatchDto(
    [property: JsonPropertyName("batchId")] string? BatchId,
    [property: JsonPropertyName("companionVersion")] string? CompanionVersion,
    [property: JsonPropertyName("clockOffsetMs")] long ClockOffsetMs,
    [property: JsonPropertyName("clockConfidence")] string? ClockConfidence,
    [property: JsonPropertyName("events")] IReadOnlyList<CompanionEventDto>? Events);

/// <param name="Index">Which event in the submitted batch. Position, so the client can point at it.</param>
public sealed record RejectedEvent(
    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("reason")] string Reason);

public sealed record EventBatchResponse(
    [property: JsonPropertyName("accepted")] int Accepted,
    [property: JsonPropertyName("deduplicated")] int Deduplicated,
    [property: JsonPropertyName("rejected")] IReadOnlyList<RejectedEvent> Rejected);

/// <summary>
/// Presence ingest: one batch, from one moderator's client, about one group.
/// </summary>
/// <remarks>
/// <para><strong>Partial acceptance is the normal case, not an error.</strong> Four to six
/// moderators in one instance all see the same join and all report it, so a batch where a quarter
/// of the events were already known is a completely successful request. Deduplication happens
/// inside <see cref="IFactWriter"/> as a windowed range check under a transaction-scoped advisory
/// lock; its failure mode is silent, and every time-spent metric would simply be wrong by six.</para>
/// <para><strong>Events for another group are rejected, not stored.</strong> The client is meant
/// to have decided routing locally and never sent them, so one arriving is a client bug or a
/// hostile caller; either way it is named in the response rather than quietly dropped.</para>
/// <para><strong>The server stamps its own <c>observed_at</c>.</strong> A moderator's PC with a
/// wrong clock must not be able to reorder the log, so the client's timestamp is what it claims
/// and the server's is what orders it.</para>
/// </remarks>
public static class EventsHandler
{
    /// <summary>Protocol 4.4. Above this the client is told to halve and retry.</summary>
    public const int MaxEventsPerBatch = 500;

    /// <summary>
    /// How far in the past a client may claim something happened.
    /// </summary>
    /// <remarks>
    /// Generous enough to cover any realistic offline buffer -- the client's own bound is three
    /// days -- and short enough to stay inside the fact log's monthly partitions, which exist for
    /// the previous month, this one, and two ahead. Thirty days back is at worst the previous
    /// calendar month, whatever day of the month it is now.
    /// </remarks>
    public static readonly TimeSpan MaxBackdate = TimeSpan.FromDays(30);

    /// <summary>
    /// How far into the future a client may claim something happened: transport delay and a little
    /// slack, and nothing more. The future is not somewhere observations come from.
    /// </summary>
    public static readonly TimeSpan MaxSkewAhead = TimeSpan.FromMinutes(5);

    public static async Task<IResult> HandleAsync(
        int apiVersion,
        HttpContext context,
        IOptions<JsonOptions> json,
        DeviceAuthenticator authenticator,
        IFactWriter facts,
        ICompanionDeviceStore devices,
        AlertHub alerts,
        ProblemAvatarSeen problemAvatars,
        PossibleCrashWatch crashWatch,
        DeviceLocations locations,
        ModbotContext database,
        IModbotClock clock,
        CancellationToken ct)
    {
        if (!CompanionApiVersion.IsSupported(apiVersion))
            return CompanionApiErrors.VersionUnsupported(apiVersion);

        var authentication = await authenticator.AuthenticateAsync(context, ct);
        if (!authentication.Succeeded)
            return authentication.Failure!;

        var (read, batch) = await EventBatchReader.ReadAsync(context.Request, json.Value.SerializerOptions, ct);
        if (read == BatchReadOutcome.TooLarge)
            return CompanionApiErrors.TooLarge("The batch is too big to read; send fewer events at a time.");
        if (read == BatchReadOutcome.Malformed)
            return CompanionApiErrors.Malformed("The body is not a readable batch.");

        if (batch?.Events is not { Count: > 0 } events)
            return CompanionApiErrors.Malformed("A batch must carry at least one event.");

        // 413, so the client halves and retries rather than dropping. Nothing is lost: the events
        // are still in its buffer.
        if (events.Count > MaxEventsPerBatch)
        {
            return CompanionApiErrors.TooLarge(
                $"A batch may carry at most {MaxEventsPerBatch} events; this one carried {events.Count}.");
        }

        var settings = await database.GetSettingsAsync(ct);
        if (settings.ManagedGroupId is not { Length: > 0 } managedGroupId)
            return CompanionApiErrors.NotReady();

        var rejected = new List<RejectedEvent>();
        var candidates = new List<FactRecord>(events.Count);

        // Who a saved clip is credited to is the device's owner, never what the event says: only
        // asked for when a batch carries one, because every other event is about who was seen.
        var owner = events.Any(e => e.Type == ClipSavedType)
            ? await ClipOwnerAsync(database, authentication.Device!.IssuedToUserId, ct)
            : null;

        for (var index = 0; index < events.Count; index++)
        {
            if (ToFact(events[index], managedGroupId, authentication.Device!.Id, clock.UtcNow, owner) is { } fact)
                candidates.Add(fact);
            else
                rejected.Add(new RejectedEvent(index, Reason(events[index], managedGroupId, owner)));
        }

        if (candidates.Count == 0)
            return Results.Ok(new EventBatchResponse(0, 0, rejected));

        // Where this batch says its reporter is standing, which is what lets a flagged-join alert
        // go to the moderators who can act on it instead of to every paired device. It is read out
        // of a request the client was making anyway -- no extra field, no extra call, and nothing
        // a paused client discloses, because a paused client sends no batches.
        NoteWhere(locations, authentication.Device!.Id, candidates, clock.UtcNow);

        var results = await facts.WriteManyAsync(candidates, ct);

        await RaiseAlertsAsync(
            events,
            results,
            candidates,
            authentication.Device!.Id,
            devices,
            alerts,
            context.RequestServices.GetService<INotifier>(),
            context.RequestServices.GetService<IDiscordChannelPoster>(),
            database,
            clock,
            ct);

        try
        {
            await ProblemAvatarAlerts.RaiseAsync(
                candidates,
                results,
                devices,
                alerts,
                problemAvatars,
                context.RequestServices.GetService<IDiscordChannelPoster>(),
                database,
                clock,
                ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Like the other alerts: the facts are written and losing an alert must not cost the batch.
            Serilog.Log.Warning(e, "Could not raise a problem avatar alert");
        }

        try
        {
            await PossibleCrashAlerts.RaiseAsync(
                candidates,
                results,
                devices,
                alerts,
                crashWatch,
                context.RequestServices.GetService<IDiscordChannelPoster>(),
                database,
                clock,
                ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Like the other alerts: the facts are written and losing an alert must not cost the batch.
            Serilog.Log.Warning(e, "Could not raise a possible crash alert");
        }

        return Results.Ok(new EventBatchResponse(
            results.Count(r => !r.WasDeduplicated),
            results.Count(r => r.WasDeduplicated),
            rejected));
    }

    /// <summary>
    /// Wakes every other moderator's overlay when somebody the flag rules match walks in.
    /// </summary>
    /// <remarks>
    /// <para><strong>Arrivals and people already there, and only the first report of either.</strong>
    /// A presence-observed is somebody who was already there when a moderator arrived. It is told
    /// the same way as a join, but only when the rules match them: a quiet instance stays quiet, and
    /// a flagged person nobody saw arrive is exactly the one a moderator walking in needs to hear
    /// about. A deduplicated report is one another client already made and already alerted on, so
    /// alerting again would interrupt six times for one arrival. An overlay that interrupts
    /// constantly gets disabled, and a disabled overlay notifies nobody.</para>
    /// <para><strong>Only the moderators in that instance.</strong> Every live device is offered
    /// to the hub, which keeps for itself the decision about which of them are standing there.
    /// A moderator in a different instance cannot act on the card and has no business being told
    /// which instance a colleague is in or who just walked into it.</para>
    /// <para>A failure here is swallowed: an alert is a convenience on top of ingest, and losing
    /// one must never cost a fact that cannot be filled in later.</para>
    /// <para><strong>A watched person is told about twice over.</strong> The card above, to the
    /// moderators standing there, and a notification to the team through the one pipeline
    /// (watching a person design §4), because the moderator who asked to be told may not be in
    /// VRChat at all.</para>
    /// </remarks>
    private static async Task RaiseAlertsAsync(
        IReadOnlyList<CompanionEventDto> submitted,
        IReadOnlyList<FactWriteResult> results,
        IReadOnlyList<FactRecord> written,
        Guid reportingDeviceId,
        ICompanionDeviceStore devices,
        AlertHub alerts,
        INotifier? notifier,
        IDiscordChannelPoster? discord,
        ModbotContext database,
        IModbotClock clock,
        CancellationToken ct)
    {
        var arrivals = written
            .Where((fact, index) => (fact.Type is FactType.InstanceJoined or FactType.InstancePresenceObserved)
                                    && !results[index].WasDeduplicated)
            .ToList();

        if (arrivals.Count == 0)
            return;

        var people = arrivals.Select(a => a.SubjectId).Distinct(StringComparer.Ordinal).ToList();
        var ranks = await ContextHandler.TrustRanksAsync(database, people, ct);
        var rules = FlagRuleSettings.Read(
            await database.Settings.AsNoTracking().Where(s => s.Id == 1).Select(s => s.FlagRules).FirstOrDefaultAsync(ct));
        var joiningNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in submitted)
        {
            if (e.SubjectId is { Length: > 0 } who && e.Data?.GetValueOrDefault("displayName") is { Length: > 0 } joining)
                joiningNames.TryAdd(who, joining);
        }

        var flagged = await FlagRules.ReadAsync(database, rules, people, ranks, clock.UtcNow, ct, joiningNames);

        if (!flagged.Values.Any(m => m.IsFlagged))
            return;

        // The headset card goes first: a slow notification or Discord post must not delay it.
        var paired = await devices.ListDevicesAsync(ct);
        var recipients = paired.Where(d => !d.IsRevoked).Select(d => d.Id).ToList();

        foreach (var arrival in arrivals)
        {
            if (flagged.GetValueOrDefault(arrival.SubjectId) is not { IsFlagged: true } match)
                continue;

            var name = submitted
                .FirstOrDefault(e => e.SubjectId == arrival.SubjectId)?
                .Data?.GetValueOrDefault("displayName");

            alerts.Raise(
                AlertHub.ForFlaggedJoin(
                    clock, arrival.SubjectId, name, arrival.InstanceId!, match, ranks.GetValueOrDefault(arrival.SubjectId), arrival.WorldId),
                reportingDeviceId,
                recipients,
                clock.UtcNow);
        }

        // Somebody already there is for the headset card only: the team's notification and the
        // Discord post are for a person walking in, which is what a moderator elsewhere can still act on.
        var joins = arrivals.Where(a => a.Type == FactType.InstanceJoined).ToList();

        if (notifier is not null)
        {
            try
            {
                await WatchAlerts.RaiseAsync(notifier, joins, flagged, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // The facts are written and the headset card has already gone out.
                Serilog.Log.Warning(e, "Could not raise the notification for a watched person's arrival");
            }
        }

        if (discord is not null)
        {
            try
            {
                await FlaggedDiscordPost.RaiseForJoinsAsync(
                    discord,
                    rules,
                    joins,
                    flagged,
                    id => submitted.FirstOrDefault(e => e.SubjectId == id)?.Data?.GetValueOrDefault("displayName"),
                    ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // The headset card has already gone out.
                Serilog.Log.Warning(e, "Could not post a flagged join in Discord");
            }
        }
    }

    /// <summary>
    /// Tells <see cref="DeviceLocations"/> what a batch shows about where this PC's VRChat clients
    /// are.
    /// </summary>
    /// <remarks>
    /// A batch can span several instances, because a PC may run several clients and any of them may
    /// walk from one into another between flushes. So every event is applied, oldest first, which
    /// ends with where they ended up; events of the same time keep the order of the list, which is
    /// the order the client observed them in. A client's own leave keeps the instance it left for a
    /// while, since it may have gone where nothing is reported from (see
    /// <see cref="DeviceLocations.RecordLeave"/>). A stopped log means no client of this PC is left
    /// in that instance, so it is forgotten rather than offered more alerts for it; an app that
    /// names no account runs one client, which can then see nowhere. A saved clip can be sent long
    /// after its client has moved on, so it moves no client: its instance is only added or
    /// refreshed. Away and back are noted with the account that said them, so that a device whose
    /// moderators have all been away for a while is left out of an Ask for help.
    /// </remarks>
    public static void NoteWhere(
        DeviceLocations locations, Guid deviceId, IReadOnlyList<FactRecord> facts, DateTimeOffset now)
    {
        foreach (var fact in facts.OrderBy(f => f.OccurredAt))
        {
            if (fact.InstanceId is not { Length: > 0 } instance)
                continue;

            var signedInAs = fact.Data?[ClientReport.SignedInAsKey]?.GetValue<string>();

            if (fact.Type == FactType.InstanceLogStopped)
            {
                if (signedInAs is null)
                    locations.Forget(deviceId);
                else
                    locations.Forget(deviceId, instance, fact.WorldId);
            }
            else if (fact.Type == FactType.InstanceClipSaved)
            {
                locations.Record(deviceId, instance, now, fact.WorldId);
            }
            else if (fact.Type == FactType.InstanceLeft)
            {
                locations.RecordLeave(deviceId, instance, now, fact.WorldId, fact.SubjectId, signedInAs);
            }
            else if (fact.Type is FactType.InstanceAway or FactType.InstanceBack && signedInAs is not null)
            {
                locations.RecordAway(
                    deviceId, instance, now, fact.WorldId, signedInAs, fact.Type == FactType.InstanceAway, fact.OccurredAt);
            }
            else
            {
                locations.RecordReport(deviceId, instance, now, fact.WorldId, signedInAs);
            }
        }
    }

    private static string Reason(CompanionEventDto submitted, string managedGroupId, ClipOwner? owner)
        => submitted.GroupId is { Length: > 0 } group && !string.Equals(group, managedGroupId, StringComparison.Ordinal)
            ? "unknown_group"
            : submitted.Type == ClipSavedType && !IsOwnersOwn(submitted, owner)
                ? "not_the_device_owner"
                : "malformed_event";

    private const string ClipSavedType = "ClipSaved";

    /// <summary>
    /// The account a device was paired to, as a saved clip is credited: its Modbot id and username,
    /// and the VRChat account linked to it.
    /// </summary>
    internal sealed record ClipOwner(Guid UserId, string Username, string? VRChatUserId);

    private static Task<ClipOwner?> ClipOwnerAsync(ModbotContext database, Guid userId, CancellationToken ct)
        => database.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new ClipOwner(u.Id, u.Username, u.VRChatUserId))
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Whether a saved clip is reported by the moderator it names: the subject has to be the
    /// VRChat account linked to the account the device was paired to.
    /// </summary>
    /// <remarks>
    /// Without this, any paired device could announce a fingerprint "saved on" somebody else's PC,
    /// and whoever holds that file could attach it stamped as that person's clip. A device whose
    /// owner has no VRChat account linked cannot report clips at all: there is no way to tell which
    /// subject is the moderator, the same rule <c>InstanceWatching</c> applies to a watch.
    /// </remarks>
    private static bool IsOwnersOwn(CompanionEventDto submitted, ClipOwner? owner)
        => owner is { VRChatUserId: { Length: > 0 } linked }
           && string.Equals(submitted.SubjectId, linked, StringComparison.Ordinal);

    /// <summary>
    /// Turns one submitted event into a fact, or returns null when it is not one this server will
    /// record.
    /// </summary>
    /// <remarks>
    /// Ids are never validated for shape — legacy VRChat ids follow no structure — so the checks
    /// here are about presence and about ownership, never about format.
    /// </remarks>
    private static FactRecord? ToFact(
        CompanionEventDto submitted,
        string managedGroupId,
        Guid deviceId,
        DateTimeOffset now,
        ClipOwner? owner = null)
    {
        if (submitted is not { SubjectId.Length: > 0, WorldId.Length: > 0, InstanceId.Length: > 0 })
            return null;

        // The one authorisation check on the payload itself. A pairing sees exactly one group,
        // and an event for another one is a client bug or a hostile caller.
        if (!string.Equals(submitted.GroupId, managedGroupId, StringComparison.Ordinal))
            return null;

        if (ToFactType(submitted.Type) is not { } type)
            return null;

        var data = new JsonObject
        {
            // Which device reported it, so a misbehaving client's facts are revocable as a set.
            [ClientReport.DeviceIdKey] = deviceId.ToString(),
        };

        // Which of that PC's VRChat clients saw it: the account its log is signed in as. Not
        // checked against the pairing -- a second client is signed in as another account.
        if (submitted.SignedInAs is { Length: > 0 } signedInAs)
            data[ClientReport.SignedInAsKey] = signedInAs;

        // An "already here" list sent beside another client of the same PC, which only adds people.
        // On any other kind of report it means nothing and is not kept.
        if (submitted.OtherClientHere && type == FactType.InstancePresenceObserved)
            data[ClientReport.OtherClientHereKey] = true;

        // Clamped and flagged, never rejected and never trusted. A moderator whose PC clock is
        // years out still sees genuine arrivals, and their observations are worth keeping -- but
        // an unclamped timestamp would land outside the fact log's partitions and fail the insert,
        // which the client reads as server trouble and retries forever, filling its buffer while
        // nothing is ever recorded. The claim is kept beside the fact so the correction is visible
        // in the data rather than being a silent rewrite.
        var occurredAt = Clamp(submitted.OccurredAt, now);
        if (occurredAt != submitted.OccurredAt)
        {
            data["clockClamped"] = true;
            data["claimedOccurredAt"] = submitted.OccurredAt.ToString("O");
        }

        foreach (var (key, value) in submitted.Data ?? [])
        {
            // Only the fields the protocol declares. An unknown key is dropped rather than stored:
            // an ingest endpoint that writes whatever it is handed is a storage surface for
            // anything holding a device token.
            if (key is "displayName" or "avatarName" && value.Length > 0)
                data[key] = value;
        }

        // A saved clip's fingerprint, and nothing else about it. Checked rather than copied: the
        // hash is what a later upload is matched against, so one that is not a SHA-256 is a
        // malformed event, and a size that is not a whole number of bytes is not a size.
        if (type == FactType.InstanceClipSaved)
        {
            if (!IsOwnersOwn(submitted, owner) || ClipFingerprint(submitted.Data) is not { } clip)
                return null;

            data[ClipKeys.Hash] = clip.Hash;
            data[ClipKeys.Bytes] = clip.Bytes;

            // Credited from the pairing, not from the event: the account the device was issued to,
            // which is the name a case file shows as "saved on …'s PC".
            data[ClipKeys.SavedByUserId] = owner!.UserId.ToString();
            data[ClipKeys.SavedByUsername] = owner.Username;
        }

        return new FactRecord
        {
            Type = type,
            OccurredAt = occurredAt,

            // "Already here when I arrived" has an unknown *lower* bound, not an upper one. The
            // person was present at this instant and arrived at some earlier, unknown time, so
            // there is no occurredBefore to state and inventing one would add precision in the
            // wrong direction.
            OccurredBefore = submitted.OccurredBefore is { } before ? Clamp(before, now) : null,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = submitted.SubjectId,
            WorldId = submitted.WorldId,
            InstanceId = submitted.InstanceId,
            Source = FactSource.Companion,
            Data = data,
        };
    }

    private static DateTimeOffset Clamp(DateTimeOffset claimed, DateTimeOffset now)
        => claimed < now - MaxBackdate ? now - MaxBackdate
         : claimed > now + MaxSkewAhead ? now + MaxSkewAhead
         : claimed;

    private static string? ToFactType(string? wireType) => wireType switch
    {
        "InstanceJoined" => FactType.InstanceJoined,
        "InstancePresenceObserved" => FactType.InstancePresenceObserved,
        "InstanceLeft" => FactType.InstanceLeft,
        "AvatarChanged" => FactType.AvatarChanged,
        "LogStopped" => FactType.InstanceLogStopped,
        "ClientHere" => FactType.InstanceClientHere,
        "Away" => FactType.InstanceAway,
        "Back" => FactType.InstanceBack,
        "ClipSaved" => FactType.InstanceClipSaved,
        _ => null,
    };

    /// <summary>
    /// A saved clip's SHA-256 and size from an event's data, or null when either is missing or is
    /// not what it says it is.
    /// </summary>
    internal static (string Hash, long Bytes)? ClipFingerprint(IReadOnlyDictionary<string, string>? data)
    {
        if (data is null
            || !data.TryGetValue(ClipKeys.Hash, out var hash)
            || !Modbot.Evidence.Storage.EvidenceHash.TryParse(hash, out var parsed)
            || !data.TryGetValue(ClipKeys.Bytes, out var size)
            || !long.TryParse(size, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bytes)
            || bytes <= 0)
        {
            return null;
        }

        return (parsed.Hex, bytes);
    }
}
