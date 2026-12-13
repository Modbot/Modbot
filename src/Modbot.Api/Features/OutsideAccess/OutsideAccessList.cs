using Modbot.Api.Features.Proxy;
using Modbot.Api.Features.Supporters;
using Modbot.Core.Data.Entities;
using SettingsRow = Modbot.Core.Data.Entities.Settings;

namespace Modbot.Api.Features.OutsideAccess;

/// <summary>
/// Everything Modbot answers without a sign-in, in one list.
/// </summary>
/// <remarks>
/// <para>
/// The limits, the size caps, the risk warning and the owner's page all read this list, so a new
/// outside address cannot be added without showing up in each of them. A test walks the app and
/// fails when an anonymous route is missing here, or listed here and gone from the app.
/// </para>
/// <para>
/// Adding an anonymous route: put it in a group (or start one) with its switch, its limit, its
/// size cap and the secrets it uses. Design: <c>.agent/specs/2026-12-05-outside-access-design.md</c>.
/// </para>
/// <para>
/// The numbers are the plan's Part 1 table. NOT MEASURED: no traffic figures exist, so they are
/// generous floors meant to stop floods, not to ration normal use. <see cref="OutsideLimits"/> enforces them.
/// </para>
/// </remarks>
public static class OutsideAccessList
{
    private const long Kb = 1024;

    private const string CompanionPath = "/api/v{apiVersion:int}/companion";

    private const string LinkPagePath = "/api/discord-link";

    // SettingsRow is the Settings entity: the plain name is taken by the Settings feature folder.
    private const string SettingsTable = "Settings";

    private static OutsideSetting Setting(string name, params string[] columns) =>
        new(name, SettingsTable, columns);

    private static readonly OutsideSetting McpSwitch =
        Setting("MCP server", nameof(SettingsRow.McpServerEnabled));

    // Not a Settings column: the first pairing code is what makes the companion routes reachable
    // from other computers (plan, question 4).
    private static readonly OutsideSetting PairingSwitch =
        new("Pairing a companion", SettingsTable, []);

    /// <summary>All the groups, in the order the owner's page shows them.</summary>
    public static IReadOnlyList<OutsideGroup> Groups { get; } =
    [
        new(
            "public-info",
            "Version, server info and demo",
            [
                OutsideRoute.Get("/api/version"),
                OutsideRoute.Get("/api/server"),
                OutsideRoute.Options("/api/server"),
                OutsideRoute.Get("/api/demo"),
            ],
            Switch: null,
            Limits: [OutsideLimit.EachVisitor(120)],
            Secrets: []),

        new(
            "sign-in",
            "Sign-in, sign-out and forgot password",
            [
                OutsideRoute.Post("/api/auth/login", 16 * Kb),
                OutsideRoute.Post("/api/auth/logout"),
                OutsideRoute.Get("/api/auth/forgot-password"),
                OutsideRoute.Post("/api/auth/forgot-password", 16 * Kb),
            ],
            Switch: null,
            Limits: [OutsideLimit.EachVisitor(20)],
            Secrets: [],
            Kept: "Slowdown per name and address on wrong passwords; slowdown on forgot password."),

        new(
            "links",
            "Invite, reset and event links",
            [
                OutsideRoute.Get("/api/join/{token}"),
                OutsideRoute.Post("/api/join/{token}", 16 * Kb),
                OutsideRoute.Get("/api/reset/{token}"),
                OutsideRoute.Post("/api/reset/{token}", 16 * Kb),
                OutsideRoute.Get("/api/calendar/join/{id:guid}"),
            ],
            Switch: null,
            Limits: [OutsideLimit.EachVisitor(60)],
            Secrets: []),

        new(
            "private-calendar-feed",
            "Private calendar link",
            [OutsideRoute.Get("/api/calendar/feed/{token}.ics")],
            Switch: null,
            Limits: [OutsideLimit.EachVisitor(30)],
            Secrets: [new("Private calendar link", nameof(CalendarFeed), [nameof(CalendarFeed.TokenEncrypted)])],
            Kept: "The link's own token."),

        new(
            "public-calendar-feed",
            "Public calendar feed",
            [OutsideRoute.Get("/api/calendar/public.ics")],
            Switch: Setting("Public calendar feed", nameof(SettingsRow.CalendarPublicFeed)),
            Limits: [OutsideLimit.EachVisitor(30)],
            Secrets: [],
            Kept: "404 when off; answers from a cache with an ETag.",
            Extra: "Over the limit it is refused before any database read."),

        new(
            "companion-pairing",
            "Companion pairing",
            [OutsideRoute.Post($"{CompanionPath}/pair", 4 * Kb)],
            Switch: PairingSwitch,
            Limits: [OutsideLimit.EachVisitor(10)],
            Secrets: [],
            Kept: "Slowdown per address on wrong pairing codes."),

        new(
            "companion",
            "Companion app",
            [
                OutsideRoute.Get($"{CompanionPath}/time"),
                OutsideRoute.Post($"{CompanionPath}/events", 256 * Kb),
                OutsideRoute.Get($"{CompanionPath}/context"),
                OutsideRoute.Get($"{CompanionPath}/user/{{subjectId}}"),
                OutsideRoute.Get($"{CompanionPath}/find"),
                OutsideRoute.Get($"{CompanionPath}/rules"),
                OutsideRoute.Get($"{CompanionPath}/picture/{{subjectId}}"),
                OutsideRoute.Get($"{CompanionPath}/alerts"),
                OutsideRoute.Get($"{CompanionPath}/ws"),
                OutsideRoute.Get($"{CompanionPath}/poll"),
                OutsideRoute.Post($"{CompanionPath}/heads-ups", 8 * Kb),
                OutsideRoute.Post($"{CompanionPath}/heads-ups/{{id:guid}}/clear"),
                OutsideRoute.Post($"{CompanionPath}/clip-requests/{{requestId:guid}}/clip"),
                OutsideRoute.Post($"{CompanionPath}/clip-requests/{{requestId:guid}}/answer"),
                OutsideRoute.Post($"{CompanionPath}/health"),
                OutsideRoute.Delete($"{CompanionPath}/device"),
                OutsideRoute.Get($"{CompanionPath}/chat"),
                OutsideRoute.Post($"{CompanionPath}/chat/messages", 16 * Kb),
                OutsideRoute.Get($"{CompanionPath}/feedback"),
                OutsideRoute.Post($"{CompanionPath}/feedback/tidy", 64 * Kb),
                OutsideRoute.Post($"{CompanionPath}/feedback", 64 * Kb),
                OutsideRoute.Get($"{CompanionPath}/standing"),
                OutsideRoute.Post($"{CompanionPath}/problem-avatars"),
                // 60,000 characters at up to 4 bytes each, with room for the rest of the message.
                OutsideRoute.Post($"{CompanionPath}/clip-texts", 256 * Kb),
            ],
            Switch: PairingSwitch,
            Limits: [OutsideLimit.EachVisitor(600), OutsideLimit.WrongTries(20)],
            Secrets: [],
            Kept: "The device token is checked inside each call. The clip upload keeps its own size cap.",
            Extra: "At most 20 long waits and sockets open per visitor."),

        new(
            "live-sockets",
            "Live updates for programs",
            [
                OutsideRoute.Get("/api/events/ws"),
                OutsideRoute.Get("/api/live/ws"),
            ],
            Switch: null,
            // The plan's limits table has no row for these two. Placeholder, NOT MEASURED.
            Limits: [OutsideLimit.EachVisitor(60)],
            Secrets: [],
            Kept: "The key is checked once the socket opens; 5 open connections per signed-in caller."),

        new(
            "captcha-page",
            "Join gate captcha page",
            [
                OutsideRoute.Post("/api/captcha/ticket", 8 * Kb),
                OutsideRoute.Post("/api/captcha/answer", 8 * Kb),
            ],
            Switch: Setting(
                "Join gate with captcha",
                nameof(SettingsRow.DiscordGateMode),
                nameof(SettingsRow.DiscordGateNeedsCaptcha)),
            Limits: [OutsideLimit.EachVisitor(120)],
            Secrets: [Setting("Captcha secret key", nameof(SettingsRow.DiscordGateTurnstileSecretEncrypted))],
            Kept: "30 a minute per link and 600 a minute shared; 5 checks per link and 10 links an hour.",
            Extra: "The visitor count is kept in memory only; refusals are logged without an address.",
            LogsAddress: false),

        new(
            "discord-link-page",
            "Discord account link page",
            [
                OutsideRoute.Get(LinkPagePath),
                OutsideRoute.Get($"{LinkPagePath}/sign-in"),
                OutsideRoute.Get($"{LinkPagePath}/callback"),
                OutsideRoute.Post($"{LinkPagePath}/vrchat", 4 * Kb),
                OutsideRoute.Post($"{LinkPagePath}/check", 4 * Kb),
                OutsideRoute.Post($"{LinkPagePath}/unlink", 4 * Kb),
                OutsideRoute.Post($"{LinkPagePath}/sign-out", 4 * Kb),
                // The alert sign-up page, on the same sign-in cookie as the link page.
                OutsideRoute.Get($"{LinkPagePath}/alerts"),
                OutsideRoute.Put($"{LinkPagePath}/alerts/{{roleId}}", 4 * Kb),
            ],
            Switch: Setting(
                "Discord account link page",
                nameof(SettingsRow.DiscordOAuthClientId),
                nameof(SettingsRow.DiscordOAuthClientSecretEncrypted)),
            Limits: [OutsideLimit.EachVisitor(60)],
            Secrets: [Setting("Discord link client secret", nameof(SettingsRow.DiscordOAuthClientSecretEncrypted))],
            Kept: "The check keeps its shared 30 a minute."),

        new(
            "mcp-well-known",
            "AI apps: discovery pages",
            [
                OutsideRoute.Get("/.well-known/oauth-authorization-server"),
                OutsideRoute.Get("/.well-known/oauth-protected-resource"),
                OutsideRoute.Get("/.well-known/oauth-protected-resource/mcp"),
            ],
            Switch: McpSwitch,
            Limits: [OutsideLimit.EachVisitor(60)],
            Secrets: [],
            Kept: "404 when off."),

        new(
            "mcp-register",
            "AI apps: sign-up",
            [OutsideRoute.Post("/mcp/register", 8 * Kb)],
            Switch: McpSwitch,
            Limits: [OutsideLimit.EachVisitor(10, minutes: 60)],
            Secrets: [],
            Kept: "Caps on the redirect and the name; old unused apps are swept.",
            Extra: "At most 200 unused registered apps at once."),

        new(
            "mcp-sign-in",
            "AI apps: sign-in",
            [
                OutsideRoute.Get("/mcp/authorize"),
                OutsideRoute.Post("/mcp/token", 8 * Kb),
                OutsideRoute.Post("/mcp/revoke", 8 * Kb),
            ],
            Switch: McpSwitch,
            Limits: [OutsideLimit.EachVisitor(30)],
            Secrets: []),

        new(
            "setup-wizard",
            "Setup wizard",
            [
                OutsideRoute.Get("/api/onboarding/status"),
                OutsideRoute.Post("/api/onboarding/administrator", 16 * Kb),
                OutsideRoute.Post("/api/onboarding/integrations", 16 * Kb),
                OutsideRoute.Post("/api/onboarding/vrchat", 16 * Kb),
                OutsideRoute.Post("/api/onboarding/connection-test", 16 * Kb),
                OutsideRoute.Post("/api/onboarding/group", 16 * Kb),
                OutsideRoute.Get("/api/onboarding/groups"),
                OutsideRoute.Post("/api/onboarding/complete", 16 * Kb),
            ],
            Switch: null,
            Limits: [OutsideLimit.EachVisitor(20)],
            Secrets: [],
            Kept: "The setup code while no account exists, then a signed-in owner.",
            Extra: "Wrong setup codes slow down like sign-in, with no lockout."),

        new(
            "vrchat-proxy",
            "VRChat proxy",
            [
                OutsideRoute.Get("/api/proxy/vrchat/{**path}"),
                OutsideRoute.Post("/api/proxy/vrchat/{**path}", VRChatProxyEndpoints.MaxRequestBodyBytes),
                OutsideRoute.Put("/api/proxy/vrchat/{**path}", VRChatProxyEndpoints.MaxRequestBodyBytes),
                OutsideRoute.Delete("/api/proxy/vrchat/{**path}", VRChatProxyEndpoints.MaxRequestBodyBytes),
            ],
            Switch: Setting("VRChat proxy", nameof(SettingsRow.VRChatProxyEnabled)),
            Limits: [OutsideLimit.EachVisitorWithoutKey(20), OutsideLimit.EachKey(120)],
            Secrets: [],
            Kept: "404 when off; 401 before the body is read; the VRChat gate's own pacing."),

        new(
            "bluesky-sign-in",
            "Bluesky sign-in",
            [
                OutsideRoute.Get("/oauth/bluesky/client-metadata.json"),
                OutsideRoute.Get("/api/bluesky/callback"),
            ],
            Switch: Setting("Bluesky sign-in", nameof(SettingsRow.BlueskyOAuthSignedIn)),
            Limits: [OutsideLimit.EachVisitor(20)],
            Secrets: [Setting("Bluesky sign-in key", nameof(SettingsRow.BlueskyOAuthKeyEncrypted))],
            Kept: "The sign-in state is checked."),

        // Not in the plan's endpoint table, which was read before this route was added.
        new(
            "twitch-sign-in",
            "Twitch sign-in",
            [OutsideRoute.Get("/api/twitch/callback")],
            Switch: null,
            // The plan's limits table has no row for it. Same as Bluesky sign-in, NOT MEASURED.
            Limits: [OutsideLimit.EachVisitor(20)],
            Secrets: [Setting("Twitch client secret", nameof(SettingsRow.TwitchClientSecretEncrypted))],
            Kept: "The sign-in state and a signed-in person who may change settings are checked."),

        new(
            "kofi-webhook",
            "Ko-fi messages",
            [OutsideRoute.Post(KofiWebhookEndpoint.Path, KofiWebhookEndpoint.MostBytes)],
            Switch: Setting("Ko-fi", nameof(SettingsRow.KofiOn)),
            Limits: [OutsideLimit.WrongTries(10), OutsideLimit.AllVisitors(300)],
            Secrets: [Setting("Ko-fi verification token", nameof(SettingsRow.KofiVerificationTokenEncrypted))],
            Kept: "The secret is checked; 404 when off. A good message is never refused.",
            Extra: "Only wrong secrets count against a visitor."),

        new(
            "patreon-webhook",
            "Patreon messages",
            [OutsideRoute.Post(PatreonWebhookEndpoint.Path, PatreonWebhookEndpoint.MostBytes)],
            Switch: Setting("Patreon", nameof(SettingsRow.PatreonOn)),
            Limits: [OutsideLimit.WrongTries(10), OutsideLimit.AllVisitors(300)],
            Secrets: [Setting("Patreon webhook secret", nameof(SettingsRow.PatreonWebhookSecretEncrypted))],
            Kept: "The secret is checked; 404 when off. A good message is never refused.",
            Extra: "Only wrong secrets count against a visitor."),

        new(
            "health",
            "Health checks",
            [
                OutsideRoute.HostGet("/health/live"),
                OutsideRoute.HostGet("/health/ready"),
            ],
            Switch: null,
            Limits: [OutsideLimit.EachVisitor(120)],
            Secrets: [],
            Extra: "The ready check answers from a 5-second cache."),

        new(
            "api-reference",
            "API reference",
            [
                OutsideRoute.HostGet("/api/openapi/{documentName}.json"),
                OutsideRoute.HostGet("/api/reference"),
            ],
            Switch: null,
            Limits: [OutsideLimit.EachVisitor(120)],
            Secrets: []),

        new(
            "the-app",
            "The app itself",
            [
                OutsideRoute.HostGet("wwwroot files"),
                OutsideRoute.HostGet("{*path:nonfile}"),
            ],
            Switch: null,
            // A page load fetches many files.
            Limits: [OutsideLimit.EachVisitor(600)],
            Secrets: []),
    ];

    // Not a group: no route of its own answers because of it. A public address is what puts the
    // links Modbot sends (reset emails, calendar entries, Discord messages) in front of strangers.
    // Only one that is not localhost or a private network address counts.
    private static readonly OutsideSetting PublicAddressSetting =
        Setting("Public address", nameof(SettingsRow.PublicAddress));

    /// <summary>
    /// What the outside access warning covers, each once, in the order the owner's page shows
    /// them: the switch of every group that needs acceptance, then the public address.
    /// </summary>
    public static IReadOnlyList<OutsideSetting> Warned { get; } =
    [
        .. Groups.Where(group => group.NeedsAcceptance).Select(group => group.Switch!).DistinctBy(setting => setting.Name),
        PublicAddressSetting,
    ];

    /// <summary>Every route of every group.</summary>
    public static IEnumerable<OutsideRoute> Routes => Groups.SelectMany(group => group.Routes);
}
