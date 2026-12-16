using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modbot.Api.Features.Companion.Alerts;
using Modbot.Api.Features.Companion.AvatarMarks;
using Modbot.Api.Features.Companion.Chat;
using Modbot.Api.Features.Companion.ClipRequests;
using Modbot.Api.Features.Companion.Context;
using Modbot.Api.Features.Companion.Devices;
using Modbot.Api.Features.Companion.Events;
using Modbot.Api.Features.Companion.Find;
using Modbot.Api.Features.Companion.HeadsUps;
using Modbot.Api.Features.Companion.Live;
using Modbot.Api.Features.Companion.Pair;
using Modbot.Api.Features.Companion.PairingCodes;
using Modbot.Api.Features.Companion.Standing;
using Modbot.Api.Features.Events;
using Modbot.Api.Features.Feedback;
using Modbot.Api.Features.Live.Stream;
using Modbot.Core.Time;

namespace Modbot.Api.Features.Companion;

/// <summary>
/// The Windows client's whole surface: pairing, ingest, clock, and the overlay's reads.
/// </summary>
/// <remarks>
/// <para><strong>One folder, one credential type.</strong> Every endpoint here is reached with a
/// device token, which is ingest-scoped: it can submit presence facts and read one group's roster
/// context, and it can do nothing else anywhere in Modbot. A moderator acting on what the overlay
/// showed them goes through the normal authenticated API as themselves. The one exception is
/// issuing a pairing code, which is a staff action in a browser and is authenticated as one.</para>
/// <para><strong>There is no endpoint here that tells a client to do anything.</strong> The server
/// never commands the client; the client observes and reports. That is what keeps the client's
/// behaviour fully described by its own source, which is what its comments promise a suspicious
/// reader.</para>
/// <para><strong>The version is in the path and is checked per request.</strong> It is settled
/// once per pairing rather than negotiated per call, but a server upgraded past a client's range
/// still has to answer — with a <c>409</c> that means "renegotiate", not with failures the client
/// would read as transient and retry forever.</para>
/// </remarks>
public static class CompanionApi
{
    public const string Tag = "Companion";

    /// <summary>
    /// Registers what the client endpoints need.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="ICompanionDeviceStore"/> is <see cref="DatabaseCompanionDeviceStore"/>, backed by
    /// <c>companion_device</c> and <c>companion_pairing_code</c>. It replaced an in-memory store that
    /// was correct and deliberately not durable: with that one every redeploy silently unpaired
    /// every moderator, and since a client treats <c>401</c> as terminal and stops rather than
    /// retrying, the symptom was presence data quietly ceasing after each deploy.
    /// </para>
    /// <para>
    /// Scoped rather than singleton, because it holds a <c>ModbotContext</c> for the request.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddClientApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddScoped<ICompanionDeviceStore, DatabaseCompanionDeviceStore>();

        // Singletons because a long poll opened against one request must be woken by an ingest
        // batch arriving on another, and because where each device is standing is shared routing
        // state for that channel rather than anything belonging to a request.
        services.AddSingleton<DeviceLocations>();
        services.AddSingleton<Modbot.VRChat.Sync.ICompanionPresence, CompanionPresence>();
        services.AddSingleton<ClipSettingsReports>();
        services.AddSingleton<Live.CompanionConnections>();
        services.AddScoped<Modbot.Api.Features.AutomaticRoles.ModeratorFactsGatherer>();

        // Automatic roles: the job that gives and takes the roles, woken by what the companions report.
        services.AddSingleton<Modbot.Api.Features.AutomaticRoles.AutomaticRoleSignal>();
        services.AddScoped<Modbot.Core.AutomaticRoles.AutomaticRoleGrantStore>();
        services.AddScoped<Modbot.Api.Features.AutomaticRoles.AutomaticRoleGiver>();
        services.AddHostedService<Modbot.Api.Features.AutomaticRoles.AutomaticRoleGiverService>();
        services.AddSingleton<AlertHub>();
        services.AddSingleton<ProblemAvatars.ProblemAvatarSeen>();
        services.AddSingleton<PossibleCrash.PossibleCrashWatch>();
        services.AddSingleton<HeadsUpSignal>();
        services.AddScoped<DeviceAuthenticator>();

        // The newest health report per companion, and the pace a companion may report at: shared
        // by the report route, the Health page's read and the quiet checker.
        services.TryAddSingleton<HealthReports.CompanionHealthMemory>();

        // A clip with every action: the requests, and the watcher that makes them.
        services.AddSingleton<ClipRequestSignal>();
        services.AddScoped<ClipRequestStore>();
        services.AddScoped<ClipRequestIntake>();
        services.AddHostedService<ClipRequestWatcher>();

        // One count for the life of the process, like sign-in's: wrong pairing codes from one
        // address slow that address down.
        services.AddSingleton<PairingSlowdown>();

        // The live stream shares the event stream's pacing, connection count and wake-up signal
        // (live updates design §4). TryAdd, because the API surface registers the same three.
        services.TryAddSingleton(new EventSocketOptions());
        services.TryAddSingleton<EventConnections>();
        services.TryAddSingleton<Modbot.Analytics.Facts.FactSignal>();

        return services;
    }

    /// <summary>
    /// Maps the client and overlay endpoints. Call from <c>ApiSurface.MapModbotApi</c>.
    /// </summary>
    public static IEndpointRouteBuilder MapClientApi(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // The companion's protocol, not an API for other programs: left out of the public API
        // reference, which documents what an API key can reach. Device tokens are not API keys.
        var companion = app.MapGroup("/api/v{apiVersion:int}/companion").WithTags(Tag).ExcludeFromDescription();

        companion.MapPost("/pair", PairHandler.HandleAsync)
            .WithName("PairClient")
            .WithSummary("Pair a client")
            .WithDescription(
                "Unauthenticated because the client has no credential yet — the code is the "
                + "credential. It is single-use, expires in minutes, and is issued only to a "
                + "signed-in account holding Pair a companion. Wrong codes from one address are "
                + "slowed down.\n\n"
                + "Returns the device token once and never again, plus the group this deployment "
                + "manages, so the client can decide locally which events this server may hear "
                + "about, and the server's current time, so its first report is already "
                + "clock-corrected.\n\n"
                + "Expired, already-redeemed and never-existed all return the same 400: telling "
                + "them apart would help only somebody guessing.")
            .Produces<PairResponse>()
            .Produces<CompanionError>(StatusCodes.Status400BadRequest)
            .Produces<CompanionError>(StatusCodes.Status409Conflict)
            .Produces<CompanionError>(StatusCodes.Status503ServiceUnavailable)
            .AllowAnonymous();

        companion.MapGet("/time", (int apiVersion, IModbotClock clock) =>
                CompanionApiVersion.IsSupported(apiVersion)
                    ? Results.Ok(new ServerTimeResponse(clock.UtcNow))
                    : CompanionApiErrors.VersionUnsupported(apiVersion))
            .WithName("GetClientServerTime")
            .WithSummary("Get server time")
            .WithDescription(
                "Timed at both ends by the client, which halves the round trip to estimate its "
                + "own offset and reports presence already corrected.\n\n"
                + "This is what makes a five-second deduplication window viable: against raw "
                + "machine clocks the window would have to exceed worst-case skew, which would "
                + "swallow the fifteen-second genuine rejoin it has to preserve.\n\n"
                + "Deliberately anonymous and deliberately trivial. It discloses the time, which "
                + "every HTTP response header already does.")
            .Produces<ServerTimeResponse>()
            .AllowAnonymous();

        companion.MapPost("/events", EventsHandler.HandleAsync)
            .WithName("SubmitClientEvents")
            .WithSummary("Send client events")
            .WithDescription(
                "Submit a batch of presence observations. "
                + "Partial acceptance is the normal case, not an error: four to six moderators in "
                + "one instance all see the same join and all report it, so a batch where a "
                + "quarter of the events were already known is a completely successful "
                + "request.\n\n"
                + "Deduplication is a windowed range check across clients; the companionEventId "
                + "handles this client retrying. Neither substitutes for the other.\n\n"
                + "Events naming a group this deployment does not manage are rejected by index "
                + "rather than stored. The client is meant never to have sent them.")

            // The handler reads the body itself, so it can undo the gzip the companion sends, and
            // the document has to be told what that body is.
            .Accepts<EventBatchDto>("application/json")
            .Produces<EventBatchResponse>()
            .Produces<CompanionError>(StatusCodes.Status400BadRequest)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces<CompanionError>(StatusCodes.Status409Conflict)
            .Produces<CompanionError>(StatusCodes.Status413PayloadTooLarge)
            .AllowAnonymous();

        companion.MapGet("/context", ContextHandler.ContextAsync)
            .WithName("GetClientInstanceContext")
            .WithSummary("Get instance roster")
            .WithDescription(
                "Roster for one instance, with flags and prior-action counts. `instanceId` is the "
                + "instance's number and `worldId` the world it is in: a number is only unique inside "
                + "one world, so send both. A client that sends no `worldId` is answered by the "
                + "number alone. "
                + "Fills the overlay's local cache. The overlay renders from that cache and never "
                + "from a live request, so a slow or unreachable server produces stale data with "
                + "its age shown rather than a blank panel.\n\n"
                + "Derived entirely from this deployment's own fact log: no VRChat call is made "
                + "to answer it, so glancing at a roster cannot spend the group's shared API "
                + "budget.")
            .Produces<InstanceContextDto>()
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .AllowAnonymous();

        companion.MapGet("/user/{subjectId}", ContextHandler.UserAsync)
            .WithName("GetClientUserSummary")
            .WithSummary("Get person summary")
            .WithDescription(
                "Deliberately not the full web profile: prior actions, roles, join date, times seen, notes and "
                + "current flags, and nothing that needs scrolling in a headset.\n\n"
                + "Somebody with nothing on record is a successful, empty answer rather than a "
                + "404.")
            .Produces<UserSummaryDto>()
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .AllowAnonymous();

        companion.MapGet("/find", FindHandler.FindAsync)
            .WithName("FindClientPeople")
            .WithSummary("Find people by name")
            .WithDescription(
                "The people on record whose name or id holds `q`, at most `limit` (default 5, max 25), "
                + "names that begin with `q` first. Needs the owner to hold See members; without it the "
                + "answer is an empty list. The panel's Find box.")
            .Produces<FindResultsDto>()
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .AllowAnonymous();

        companion.MapGet("/rules", RulesHandler.RulesAsync)
            .WithName("GetClientRules")
            .WithSummary("Get the rules")
            .WithDescription(
                "Every rule in order, each with its number, title and text: what the web Rules page "
                + "lists, read for the overlay's Rules page.")
            .Produces<List<Modbot.Api.Features.TermsAndRules.RuleView>>()
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .AllowAnonymous();

        companion.MapGet("/picture/{subjectId}", ContextHandler.PictureAsync)
            .WithName("GetClientPersonPicture")
            .WithSummary("Get person picture")
            .WithDescription(
                "The picture this server's cache holds for one person, for the overlay's roster rows. "
                + "The roster names the path in each member's `pictureUrl`. A device names a person "
                + "and never an address, so it can only be sent the picture stored for that person. "
                + "404 when there is none, when the cache does not hold it, and while VRChat "
                + "pictures are switched off on this server. It only sends what the cache holds: "
                + "no request is made to VRChat.")
            .Produces<byte[]>(
                StatusCodes.Status200OK,
                "image/png", "image/jpeg", "image/webp", "image/gif")
            .Produces(StatusCodes.Status404NotFound)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .AllowAnonymous();

        companion.MapGet("/alerts", AlertsEndpoint.WaitAsync)
            .WithName("WaitForClientAlert")
            .WithSummary("Wait for an alert")
            .WithDescription(
                "Long poll: a flagged user joined this moderator's instance, or was already there. "
                + "The only push in the protocol, and the only case that earns it — by the time a "
                + "thirty-second poll notices, the moment has passed.\n\n"
                + "A long poll rather than a websocket: one endpoint, one concern, and it "
                + "degrades to a slow poll rather than to nothing when a proxy or captive portal "
                + "interferes.\n\n"
                + "Answers 204 when the wait expires with nothing to say, which is the ordinary "
                + "outcome by a long way. The client treats it as such and does not back off.")
            .Produces<FlaggedJoinAlertDto>()
            .Produces(StatusCodes.Status204NoContent)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .AllowAnonymous();

        // Live updates (live updates design §5): who joins and leaves the instance this device is
        // standing in, flagged joins included, as a WebSocket with long polling behind it. What
        // the alert long poll above carried, and the roster's changes with it. The alert long
        // poll stays for clients built before this.
        companion.MapGet("/ws", CompanionLiveEndpoints.SocketAsync)
            .WithName("ClientLiveSocket")
            .WithSummary("Client live socket")
            .WithDescription(
                "Live updates for the instance this device is in, over a WebSocket. "
                + "Authenticate with the device token in the Authorization header. `instanceId` names "
                + "the instance the client is standing in and `worldId` its world (optional; without it the "
                + "number alone is matched); `after` is the cursor to carry on from. "
                + "`moderation=true` also asks for the audit log's events about the instance and the people seen in it "
                + "(each with a `sentence` and an `origin`), sent only when the device's owner may read the audit log. "
                + "Send `{\"op\":\"subscribe\",\"instanceId\":\"...\",\"worldId\":\"...\"}` on walking into another. "
                + "Send `{\"op\":\"clips\",\"on\":true,\"recording\":true,\"minutes\":10,\"sendForActions\":true,\"discordSound\":true}` on connecting and whenever the Clips settings change.")
            .Produces<CompanionError>(StatusCodes.Status400BadRequest)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .AllowAnonymous();

        companion.MapGet("/poll", CompanionLiveEndpoints.PollAsync)
            .WithName("ClientLivePoll")
            .WithSummary("Client live polling")
            .WithDescription(
                "The same events as the WebSocket, for the same `instanceId` and optional `worldId`: "
                + "those after `after`, at once when there are any, "
                + "otherwise after waiting up to `wait` seconds for one. Send the returned `cursor` "
                + "back as `after`. `clipsOn`, `clipsRecording`, `clipsMinutes`, `clipsSendForActions`, `clipsDiscordSound` and `clipsTestClip` "
                + "tell the server the device's Clips settings, the first four or none; a missing `clipsDiscordSound` counts as off and a missing `clipsTestClip` (an older companion) counts as passed.")
            .Produces<LivePollResponse>()
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous();

        // Heads-ups (2026-10-03): a short note a moderator leaves for the other staff standing in
        // the same instance. Placed and cleared only from that instance; read with its roster.
        companion.MapPost("/heads-ups", HeadsUpsHandler.PlaceAsync)
            .WithName("PlaceClientHeadsUp")
            .WithSummary("Place a heads-up")
            .WithDescription(
                "Leaves a heads-up in the instance this device is standing in, for the other staff "
                + "standing there. `kind` is `pin`, `keep_an_eye`, `message` or `ask_for_help`. Text is "
                + "plain, at most 140 characters, with no links. Refused with 403 when the device is "
                + "not believed to be in that instance.")
            .Produces<HeadsUpDto>()
            .Produces<CompanionError>(StatusCodes.Status400BadRequest)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces<CompanionError>(StatusCodes.Status403Forbidden)
            .AllowAnonymous();

        companion.MapPost("/heads-ups/{id:guid}/clear", HeadsUpsHandler.ClearAsync)
            .WithName("ClearClientHeadsUp")
            .WithSummary("Clear a heads-up")
            .WithDescription(
                "Clears a heads-up in the instance this device is standing in. Clearing one that is "
                + "already cleared succeeds. One that is not there, or not in this device's instance, "
                + "is a 404.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces<CompanionError>(StatusCodes.Status404NotFound)
            .AllowAnonymous();

        // Clip requests (2026-10-24): the server asks for a clip down the live connection or the
        // long poll, and the companion answers once, with the file or with a word. A wrong device, a
        // wrong id, an answer already taken and a request past its 15 minutes are all the same 404.
        companion.MapPost("/clip-requests/{requestId:guid}/clip", ClipRequestEndpoints.UploadAsync)
            .WithName("UploadClientClip")
            .WithSummary("Send the clip for a request")
            .WithDescription(
                "The clip as the raw request body, for a request this device was asked. Accepted once, "
                + "inside 15 minutes of the request; a ban's clip goes on the ban's case file. Refused "
                + "with 413 over the evidence size limit and 415 for a file that is not a video.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces<CompanionError>(StatusCodes.Status404NotFound)
            .Produces<CompanionError>(StatusCodes.Status413PayloadTooLarge)
            .Produces<CompanionError>(StatusCodes.Status415UnsupportedMediaType)
            .Produces<CompanionError>(StatusCodes.Status503ServiceUnavailable)
            .AllowAnonymous();

        companion.MapPost("/clip-requests/{requestId:guid}/answer", ClipRequestEndpoints.AnswerAsync)
            .WithName("AnswerClientClipRequest")
            .WithSummary("Answer a clip request without a file")
            .WithDescription(
                "`outcome` is `clips_off`, `could_not_cut`, `upload_failed` or `not_recording`. "
                + "Accepted once, from the device that was asked, inside 15 minutes of the request.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<CompanionError>(StatusCodes.Status400BadRequest)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces<CompanionError>(StatusCodes.Status404NotFound)
            .AllowAnonymous();

        companion.MapPost("/health", HealthReports.CompanionHealthEndpoint.ReportAsync)
            .WithName("SubmitClientHealth")
            .WithSummary("Send client health")
            .WithDescription(
                "How this companion says it is doing: state words and its own warnings in "
                + "reduced form, about once a minute. Replaces the device's last report. One "
                + "report per ten seconds per device; a body over 8 KB is refused. The token can "
                + "write only its own device's report.")
            .Accepts<Modbot.Shared.Companion.CompanionHealthReport>("application/json")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<CompanionError>(StatusCodes.Status400BadRequest)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces<CompanionError>(StatusCodes.Status413PayloadTooLarge)
            .Produces<CompanionError>(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous();

        // The companion's own Unpair. A companion built before this gets a 404 here, and one
        // talking to a server built before this gets the same; both still remove the pairing on
        // their own side, which is all an unpair ever did before.
        companion.MapDelete("/device", RemoveThisDeviceAsync)
            .WithName("RemoveThisCompanion")
            .WithSummary("Remove this companion")
            .WithDescription(
                "Revokes the device whose token is on the request. Sent once by the companion's "
                + "Unpair, which removes the pairing on its own side whatever the answer.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces<CompanionError>(StatusCodes.Status409Conflict)
            .AllowAnonymous();

        // Dictate: whether the device's owner may use AI chat, and sending what they dictated as them.
        companion.MapGet("/chat", CompanionChatEndpoints.AvailableAsync)
            .WithName("GetClientChat")
            .WithSummary("Whether the owner may use AI chat")
            .WithDescription(
                "`available` is true when Chat answers and the device's owner may use it, as the Chat "
                + "page decides. The client shows Dictate only then.")
            .Produces<CompanionChatAvailability>()
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .AllowAnonymous();

        companion.MapPost("/chat/messages", CompanionChatEndpoints.SendAsync)
            .WithName("SendClientChatMessage")
            .WithSummary("Send a dictated chat message")
            .WithDescription(
                "The Chat page's send, as the device's owner: `text` and, for a follow-up, the "
                + "`conversationId` the first answer named. The reply streams back as the Chat page's "
                + "server-sent events. Nothing else of Chat is reachable from a device.")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces<CompanionError>(StatusCodes.Status403Forbidden)
            .AllowAnonymous();

        // Feedback: whether the device's owner may send feedback, tidying what they said, and saving
        // what they confirmed as them. Kept on this server only.
        companion.MapGet("/feedback", CompanionFeedbackEndpoints.AvailableAsync)
            .WithName("GetClientFeedback")
            .WithSummary("Whether the owner may send feedback")
            .WithDescription(
                "`available` is true when the device's owner holds Send feedback, whether or not AI is "
                + "set up. `ai` is true when the words can be tidied. The client shows Feedback when "
                + "`available` is true.")
            .Produces<CompanionFeedbackAvailability>()
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .AllowAnonymous();

        companion.MapPost("/feedback/tidy", CompanionFeedbackEndpoints.TidyAsync)
            .WithName("TidyClientFeedback")
            .WithSummary("Tidy spoken feedback")
            .WithDescription(
                "Turns `text` into a draft: a kind, a title and details with the names of people, worlds "
                + "and groups removed. With AI off, over a limit or failing, the answer is the same "
                + "words with `kind` and `title` empty and `tidied` false. With `conversation` true, "
                + "`text` is a conversation and the draft sums it up. Nothing is saved.")
            .Produces<CompanionFeedbackDraft>()
            .Produces<CompanionError>(StatusCodes.Status400BadRequest)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces<CompanionError>(StatusCodes.Status403Forbidden)
            .AllowAnonymous();

        companion.MapPost("/feedback", CompanionFeedbackEndpoints.SendAsync)
            .WithName("SendClientFeedback")
            .WithSummary("Send feedback")
            .WithDescription(
                "Saves `kind` (bug, idea or change), `title` and `details` as the device's owner, on "
                + "this server only. A missing title is the first line of the details.")
            .Produces<CompanionFeedbackSaved>()
            .Produces<CompanionError>(StatusCodes.Status400BadRequest)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces<CompanionError>(StatusCodes.Status403Forbidden)
            .AllowAnonymous();

        // Where you stand: the website's ticks and crosses for the automatic roles, each cross with the
        // press that fixes it, and the roles Modbot took in the last few minutes.
        companion.MapGet("/standing", CompanionStandingEndpoints.ReadAsync)
            .WithName("GetClientStanding")
            .WithSummary("Where the owner stands on the automatic roles")
            .WithDescription(
                "The rules that apply to the device's owner, each condition with whether it is met, "
                + "the numbers behind it and, for a cross a press fixes, what to press (`fix`, and "
                + "`fixKey` for the companion window). `taken` lists the roles Modbot took from the "
                + "owner in the last ten minutes, newest first. Both are empty when nothing applies.")
            .Produces<Modbot.Shared.Standing.Standing>()
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .AllowAnonymous();

        // Mark avatar on the person card: the avatar a person was last seen wearing goes on the
        // problem avatar list, as the device's owner, who must hold Manage settings.
        companion.MapPost("/problem-avatars", CompanionProblemAvatarEndpoints.MarkAsync)
            .WithName("MarkClientProblemAvatar")
            .WithSummary("Mark a person's avatar as a problem")
            .WithDescription(
                "Adds the avatar the person (`vrchatUserId`) was last seen wearing, by its exact name, to "
                + "the problem avatar list, as the device's owner. Refused with 403 when the owner does "
                + "not hold Manage settings, and 404 when Modbot has never seen the person wear an "
                + "avatar. A name already on the list comes back unchanged. Nothing else of the list is "
                + "reachable from a device.")
            .Produces<Modbot.Api.Features.ProblemAvatars.ProblemAvatarView>()
            .Produces<CompanionError>(StatusCodes.Status400BadRequest)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces<CompanionError>(StatusCodes.Status403Forbidden)
            .Produces<CompanionError>(StatusCodes.Status404NotFound)
            .AllowAnonymous();

        // The text of a saved clip, written out on the PC, kept under the clip's fingerprint for the
        // case file that holds the clip (clips design spec section 6).
        companion.MapPost("/clip-texts", Modbot.Api.Features.Companion.ClipTexts.CompanionClipTextEndpoints.SaveAsync)
            .WithName("SendClientClipText")
            .WithSummary("Send the text of a saved clip")
            .WithDescription(
                "What was said in a clip the device's owner saved, kept under the clip's SHA-256 so a "
                + "case file that holds the clip shows it. Refused with 404 when the owner never reported "
                + "a clip with that hash in that world and instance, and with 413 when the text is too long.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<CompanionError>(StatusCodes.Status400BadRequest)
            .Produces<CompanionError>(StatusCodes.Status401Unauthorized)
            .Produces<CompanionError>(StatusCodes.Status404NotFound)
            .Produces<CompanionError>(StatusCodes.Status413PayloadTooLarge)
            .AllowAnonymous();

        // The staff side of pairing: a signed-in moderator generating a code, seeing which of
        // their devices are reporting, and revoking one. Cookie-authenticated as a person, because
        // a device token must never be able to mint another device token.
        app.MapPairingCodes();

        return app;
    }

    /// <summary>
    /// A companion unpairing itself: its device is revoked, and anything waiting for it dropped.
    /// </summary>
    /// <remarks>
    /// Authenticated the way every other companion request is, so a device that is already
    /// refused (revoked, idle, or its owner stopped) gets the same 401 and simply forgets its
    /// token -- there is nothing left on this side to remove.
    /// </remarks>
    private static async Task<IResult> RemoveThisDeviceAsync(
        int apiVersion,
        HttpContext context,
        DeviceAuthenticator authenticator,
        ICompanionDeviceStore devices,
        AlertHub alerts,
        HeadsUpSignal headsUps,
        ClipRequestSignal clipRequests,
        IModbotClock clock,
        CancellationToken ct)
    {
        if (!CompanionApiVersion.IsSupported(apiVersion))
            return CompanionApiErrors.VersionUnsupported(apiVersion);

        var authentication = await authenticator.AuthenticateAsync(context, ct);
        if (!authentication.Succeeded)
            return authentication.Failure!;

        var device = authentication.Device!;
        await devices.RevokeAsync(device.Id, clock.UtcNow, ct);
        alerts.Forget(device.Id);
        headsUps.Forget(device.Id);
        clipRequests.Forget(device.Id);

        return Results.NoContent();
    }
}

/// <param name="ServerTime">RFC 3339 with an explicit offset, like every timestamp in this API.</param>
public sealed record ServerTimeResponse(DateTimeOffset ServerTime);
