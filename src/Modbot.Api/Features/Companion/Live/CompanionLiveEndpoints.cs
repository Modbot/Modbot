using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.Companion.Alerts;
using Modbot.Api.Features.Companion.ClipRequests;
using Modbot.Api.Features.Companion.Devices;
using Modbot.Api.Features.Companion.HeadsUps;
using Modbot.Api.Features.Events;
using Modbot.Api.Features.Live.Stream;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;
using Modbot.Core.Users;
using Modbot.Shared.Clips;

namespace Modbot.Api.Features.Companion.Live;

/// <summary>
/// The companion's live updates: the WebSocket, and long polling as its backup (live updates
/// design §5). It replaces the flagged-join long poll, which stays for older clients.
/// </summary>
/// <remarks>
/// <para>
/// <strong>A device token in the header, and only that.</strong> The companion sets headers on
/// its WebSocket, so there are no tickets here and nothing in the address but the instance and
/// the cursor, and <c>moderation=true</c> from a client that can show moderation events. The same
/// resolver every other companion endpoint uses answers who is calling, and a device sees exactly
/// what <see cref="LiveScope.ForDevice"/> says: presence in the instance it named, and, when it
/// asked and its owner may read the audit log, the audit log's facts about that instance and the
/// people seen in it (<see cref="InstanceAudit"/>). A client built before that never asks, so it
/// is never sent a kind it would show as a raw row.
/// </para>
/// <para>
/// <strong>Naming the instance is the same signal the roster read gives.</strong> A device that
/// opens the stream for an instance is standing in it, so <see cref="DeviceLocations"/> is told,
/// the way it is told by a roster read -- a by-product of a request the device makes anyway,
/// never a report made for its own sake.
/// </para>
/// <para>
/// <strong>Clips settings ride along.</strong> The device's four Clips values arrive as a socket
/// message when it connects and when one changes, or in the query of each poll, and are kept by
/// <see cref="ClipSettingsReports"/> (<see cref="ClipSettingsReport"/>).
/// </para>
/// </remarks>
public static class CompanionLiveEndpoints
{
    public static async Task<IResult> SocketAsync(
        int apiVersion,
        string? instanceId,
        string? worldId,
        string? after,
        bool? moderation,
        HttpContext context,
        DeviceAuthenticator authenticator,
        DeviceLocations locations,
        ClipSettingsReports clipSettings,
        CompanionConnections connections,
        HeadsUpSignal headsUps,
        ClipRequestSignal clipRequests,
        EventSocketOptions options,
        IModbotClock clock,
        CancellationToken ct)
    {
        if (!CompanionApiVersion.IsSupported(apiVersion))
            return CompanionApiErrors.VersionUnsupported(apiVersion);

        if (!context.WebSockets.IsWebSocketRequest)
            return CompanionApiErrors.Malformed("Connect with a WebSocket.");

        var authentication = await authenticator.AuthenticateAsync(context, ct);
        if (!authentication.Succeeded)
            return authentication.Failure!;

        var device = authentication.Device!;
        var tokenHash = DeviceTokens.Hash(DeviceAuthenticator.ReadBearer(context)!);

        using var socket = await context.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
        {
            KeepAliveInterval = options.PingInterval,
            KeepAliveTimeout = options.PingTimeout,
        });

        using var open = connections.Opened(device.Id);

        if (!LiveStreams.TryParseCursor(after, out var cursor))
        {
            await LiveStreams.RefuseAsync(socket, EventCloseCodes.NoSubscribe, "The cursor is not valid");
            return Results.Empty;
        }

        if (instanceId is { Length: > 0 })
            locations.Record(device.Id, instanceId, clock.UtcNow, worldId);

        await LiveStreams.RunSocketAsync(
            context,
            socket,
            LiveScope.ForDevice(
                device.Id, instanceId, worldId, authentication.OwnerPermissions, device.IssuedToUserId, moderation == true),
            DeviceRefresh(tokenHash),
            cursor,
            $"live:device:{device.Id}",
            (named, namedWorld) => locations.Record(device.Id, named, clock.UtcNow, namedWorld),

            // Heads-ups are not facts, so the stream would never carry them. A change to the ones
            // where this device stands is a nudge to read its roster again; the long poll has
            // none, and its companion finds them at its next roster read instead.
            new LiveNudge("heads_ups", () => headsUps.VersionOf(device.Id), () => headsUps.NextAsync(device.Id)),

            // A clip request is sent once on this connection; the set remembers which. A request the
            // companion asked for by poll earlier arrives here again and is the same request.
            ClipRequestDelivery(device.Id, clipRequests, clock, sendOnce: true),

            // The companion's Clips settings, sent when it connects and again when one changes.
            report => clipSettings.Record(device.Id, report));

        return Results.Empty;
    }

    public static async Task<IResult> PollAsync(
        int apiVersion,
        string? instanceId,
        string? worldId,
        string? after,
        int? wait,
        bool? moderation,
        bool? clipsOn,
        bool? clipsRecording,
        int? clipsMinutes,
        bool? clipsSendForActions,
        bool? clipsDiscordSound,
        bool? clipsTestClip,
        HttpContext context,
        DeviceAuthenticator authenticator,
        DeviceLocations locations,
        ClipSettingsReports clipSettings,
        CompanionConnections connections,
        ClipRequestSignal clipRequests,
        ModbotContext database,
        IModbotClock clock,
        CancellationToken ct)
    {
        if (!CompanionApiVersion.IsSupported(apiVersion))
            return CompanionApiErrors.VersionUnsupported(apiVersion);

        var authentication = await authenticator.AuthenticateAsync(context, ct);
        if (!authentication.Succeeded)
            return authentication.Failure!;

        var device = authentication.Device!;
        var tokenHash = DeviceTokens.Hash(DeviceAuthenticator.ReadBearer(context)!);

        connections.Polled(device.Id, clock.UtcNow);

        if (instanceId is { Length: > 0 })
            locations.Record(device.Id, instanceId, clock.UtcNow, worldId);

        // A companion that is polling, not holding the socket, tells us its Clips settings in the
        // query of every poll. The first four, or none: a half-told report is not kept. A companion
        // older than the fifth value leaves it out, and that counts as off; a missing test clip is not held against it.
        if (clipsOn is { } on && clipsRecording is { } recording && clipsMinutes is { } minutes && clipsSendForActions is { } send)
            clipSettings.Record(device.Id, new ClipSettingsReport(on, recording, minutes, send, clipsDiscordSound ?? false, clipsTestClip));

        return await LiveStreams.PollAsync(
            context,
            database,
            LiveScope.ForDevice(
                device.Id, instanceId, worldId, authentication.OwnerPermissions, device.IssuedToUserId, moderation == true),
            DeviceRefresh(tokenHash),
            $"live:device:{device.Id}",
            after,
            wait,
            limit: null,
            delivery: ClipRequestDelivery(device.Id, clipRequests, clock, sendOnce: false));
    }

    /// <summary>
    /// The device's open clip requests, from the database each time (one place decides what a device
    /// is sent). A socket sends each request once; a poll lists all that are still open.
    /// </summary>
    private static LiveDelivery ClipRequestDelivery(Guid deviceId, ClipRequestSignal signal, IModbotClock clock, bool sendOnce)
    {
        var sent = new HashSet<Guid>();

        return new LiveDelivery(
            () => signal.VersionOf(deviceId),
            () => signal.NextAsync(deviceId),
            async (services, ct) =>
            {
                var store = services.GetRequiredService<ClipRequestStore>();
                var now = clock.UtcNow;
                var open = await store.PendingForAsync(deviceId, now, ct);

                var toSend = open
                    .Where(r => !sendOnce || sent.Add(r.Id))
                    .ToList();

                // Only the first delivery counts; a repeat on connect or a later poll leaves the time alone.
                await store.MarkDeliveredAsync(deviceId, [.. toSend.Where(r => r.DeliveredAt is null).Select(r => r.Id)], now, ct);

                return toSend
                    .Select(r => new ClipRequestMessage(
                        ClipRequestWire.Kind,
                        r.Id,
                        ActionWord(r.Action),
                        r.ActionAt,
                        r.RequestedAt!.Value + ClipRequest.AnswerWindow))
                    .ToList();
            });
    }

    private static string ActionWord(ClipAction action) => action switch
    {
        ClipAction.Ban => ClipRequestWire.Ban,
        ClipAction.Kick => ClipRequestWire.Kick,
        ClipAction.Warning => ClipRequestWire.Warning,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    /// <summary>
    /// The same check the authenticator makes (<see cref="DeviceStanding"/>): a revoked device, an
    /// idle one, and one whose owner was disabled, deleted or lost "Pair a companion" no longer
    /// resolves, and the stream ends.
    /// </summary>
    private static LiveScopeRefresh DeviceRefresh(string tokenHash) => async (services, current, ct) =>
    {
        var standing = await DeviceStanding.ResolveWithOwnerAsync(
            tokenHash,
            services.GetRequiredService<ICompanionDeviceStore>(),
            services.GetRequiredService<UserAccountService>(),
            services.GetRequiredService<IModbotClock>().UtcNow,
            ct);

        // The owner's permissions as they are now, so a removed "See the audit log" ends the
        // moderation events at the next check, and a disabled account ends the stream.
        return standing is null ? null : current.WithOwnerPermissions(standing.Value.Permissions);
    };
}
