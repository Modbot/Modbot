using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Auth;
using Modbot.Api.Features.Settings;
using Modbot.Api.Features.Users;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Net;
using Modbot.Core.Time;
using SettingsRow = Modbot.Core.Data.Entities.Settings;

namespace Modbot.Api.Features.OutsideAccess;

/// <summary>
/// The outside access warning: one acceptance, by an Administrator, before anything in
/// <see cref="OutsideAccessList.Warned"/> may be turned on (outside exposure plan, Part 2).
/// </summary>
/// <remarks>
/// <para>
/// The plan calls it <c>OutsideAccess</c>. That is the name of this folder's namespace, and a class
/// of the same name inside it cannot be named from the code that uses it (CS0118).
/// </para>
/// <para>
/// Every write that turns a warned feature on asks <see cref="Require"/> first. Only a change from
/// off to on is refused: features that were on before the warning existed stay on, and a save
/// that leaves one on is not a new decision. Once one is turned off, it needs the acceptance to
/// come back.
/// </para>
/// </remarks>
public static class OutsideAccessWarning
{
    /// <summary>
    /// The wording's version. Goes up only when a new kind of feature joins the list or the wording
    /// changes, so the owner is asked again only then.
    /// </summary>
    public const int Version = 1;

    /// <summary>The error a refused switch answers with.</summary>
    public const string NotAccepted = "Accept the outside access warning first.";

    /// <summary>The fact subject for the acceptance and the take-back, as for any settings save.</summary>
    public const string FactSubject = "settings";

    private const string PairingName = "Pairing a companion";

    /// <summary>Whether the warning, as it reads now, is accepted.</summary>
    public static bool IsAccepted(SettingsRow settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.OutsideAccessAcceptedAt is not null && settings.OutsideAccessWarningVersion >= Version;
    }

    /// <summary>The 409 a refused switch answers with.</summary>
    public static IResult Refusal() => Results.Conflict(new { error = NotAccepted });

    /// <summary>
    /// The refusal when a feature goes from off to on and the warning is not accepted; null when
    /// the save may go ahead.
    /// </summary>
    public static IResult? Require(SettingsRow settings, bool wasOn, bool isOn)
        => isOn && !wasOn && !IsAccepted(settings) ? Refusal() : null;

    /// <summary>
    /// Whether a public address puts Modbot in front of strangers: any address but localhost or a
    /// private network address, which nobody outside can reach.
    /// </summary>
    public static bool IsPublic(string? address)
        => address is not null
           && Uri.TryCreate(address, UriKind.Absolute, out var uri)
           && !PublicAddresses.IsBlockedHost(uri.Host);

    /// <summary>The captcha page answers only while the gate is on and asks for it.</summary>
    public static bool CaptchaOn(SettingsRow settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.DiscordGateMode == DiscordGateModes.On && settings.DiscordGateNeedsCaptcha;
    }

    /// <summary>The link page answers only with a client id and its secret both saved.</summary>
    public static bool LinkPageOn(string? clientId, string? clientSecretEncrypted)
        => !string.IsNullOrWhiteSpace(clientId) && clientSecretEncrypted is not null;

    /// <summary>Whether one warned feature is on now.</summary>
    /// <param name="paired">Whether any companion was ever paired.</param>
    public static bool IsOn(OutsideSetting feature, SettingsRow settings, bool paired)
    {
        ArgumentNullException.ThrowIfNull(feature);
        ArgumentNullException.ThrowIfNull(settings);

        return feature.Name switch
        {
            "MCP server" => settings.McpServerEnabled,
            "VRChat proxy" => settings.VRChatProxyEnabled,
            "Public calendar feed" => settings.CalendarPublicFeed,
            "Ko-fi" => settings.KofiOn,
            "Patreon" => settings.PatreonOn,
            "Join gate with captcha" => CaptchaOn(settings),
            "Discord account link page" => LinkPageOn(settings.DiscordOAuthClientId, settings.DiscordOAuthClientSecretEncrypted),
            "Bluesky sign-in" => settings.BlueskyOAuthSignedIn,
            PairingName => paired,
            "Public address" => IsPublic(settings.PublicAddress),
            _ => throw new InvalidOperationException(
                $"The outside access warning does not know when '{feature.Name}' is on. Add it here."),
        };
    }

    /// <summary>The warned features that are on now, by name.</summary>
    public static IReadOnlyList<string> On(SettingsRow settings, bool paired)
        => [.. OutsideAccessList.Warned.Where(feature => IsOn(feature, settings, paired)).Select(feature => feature.Name)];

    /// <summary>Whether any companion was ever paired, removed ones included.</summary>
    public static Task<bool> AnyPairedAsync(ModbotContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.CompanionDevices.AsNoTracking().AnyAsync(ct);
    }

    /// <summary>
    /// Whether a pairing code may be made. Only the first pairing needs the acceptance (owner's
    /// answer 4): a Modbot that already has a companion keeps pairing more, unless the acceptance
    /// was taken back, which refuses new codes until it is accepted again.
    /// </summary>
    public static async Task<bool> MayPairAsync(ModbotContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        if (IsAccepted(await db.GetSettingsAsync(ct)))
            return true;

        if (!await AnyPairedAsync(db, ct))
            return false;

        return !await db.Events.AsNoTracking().AnyAsync(e => e.Type == FactType.OutsideAccessWithdrawn, ct);
    }

    /// <summary>
    /// Accepts the warning for the signed-in account (none during setup) and records it. Runs in
    /// the caller's transaction, so the acceptance and its record commit together.
    /// </summary>
    public static async Task AcceptAsync(
        HttpContext http, ModbotContext db, AccountFacts facts, IModbotClock clock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(clock);

        var settings = await db.GetSettingsAsync(ct);

        settings.OutsideAccessAcceptedAt = clock.UtcNow;
        settings.OutsideAccessAcceptedByUserId = ModbotAuth.UserIdOf(http.User);
        settings.OutsideAccessWarningVersion = Version;
        await db.SaveChangesAsync(ct);

        await facts.RecordAsync(
            FactType.OutsideAccessAccepted,
            FactSubject,
            Actor.Of(http),
            new JsonObject
            {
                ["version"] = Version,
                ["features"] = Names(OutsideAccessList.Warned.Select(feature => feature.Name)),
            },
            ct);
    }

    /// <summary>
    /// Takes the acceptance back and turns off every warned feature that is on, with the usual
    /// settings record for each and one record of the take-back naming what was turned off. Runs in
    /// the caller's transaction. Companions already paired are kept; new pairing codes are refused
    /// until the warning is accepted again (<see cref="MayPairAsync"/>).
    /// </summary>
    /// <remarks>
    /// The join gate keeps its mode: only its captcha requirement is turned off. Its waiting
    /// members' clocks are not restarted the way the gate's own save restarts them.
    /// </remarks>
    /// <returns>The names of the features turned off.</returns>
    public static async Task<IReadOnlyList<string>> TakeBackAsync(
        HttpContext http, ModbotContext db, AccountFacts facts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(facts);

        var settings = await db.GetSettingsAsync(ct);
        var turnedOff = On(settings, paired: false);

        var mcp = settings.McpServerEnabled;
        var proxy = settings.VRChatProxyEnabled;
        var feed = settings.CalendarPublicFeed;

        var supporters = new SettingsChange("supporters")
            .Field("kofiOn", settings.KofiOn, false)
            .Field("patreonOn", settings.PatreonOn, false);

        var gate = new SettingsChange("discordGate")
            .Field("needsCaptcha", settings.DiscordGateNeedsCaptcha, CaptchaOn(settings) ? false : settings.DiscordGateNeedsCaptcha);

        var linkPageOn = LinkPageOn(settings.DiscordOAuthClientId, settings.DiscordOAuthClientSecretEncrypted);
        var linking = new SettingsChange("discordLinking").Secret("clientSecret", linkPageOn);

        var signedIn = settings.BlueskyOAuthSignedIn;
        var bluesky = new SettingsChange("bluesky").Field("blueskySignedInWithBluesky", signedIn, false);

        var publicAddress = IsPublic(settings.PublicAddress);
        var address = new SettingsChange("publicAddress").Secret("address", publicAddress);

        settings.OutsideAccessAcceptedAt = null;
        settings.OutsideAccessAcceptedByUserId = null;
        settings.OutsideAccessWarningVersion = null;

        settings.McpServerEnabled = false;
        settings.VRChatProxyEnabled = false;
        settings.CalendarPublicFeed = false;
        settings.KofiOn = false;
        settings.PatreonOn = false;

        if (CaptchaOn(settings))
            settings.DiscordGateNeedsCaptcha = false;

        if (linkPageOn)
            settings.DiscordOAuthClientSecretEncrypted = null;

        if (signedIn)
        {
            settings.BlueskyOAuthSignedIn = false;
            settings.BlueskySessionEncrypted = null;
            settings.BlueskySignedInAt = null;
        }

        // A sign-in half done would finish into a signed-in account on the way back from Bluesky.
        settings.BlueskyOAuthPendingEncrypted = null;

        if (publicAddress)
            settings.PublicAddress = null;

        await db.SaveChangesAsync(ct);

        // The same records the switches' own screens write.
        await SwitchedOffAsync(http, facts, "mcpServerEnabled", mcp, ct);
        await SwitchedOffAsync(http, facts, "vrchatProxyEnabled", proxy, ct);
        await SwitchedOffAsync(http, facts, "calendarPublicFeed", feed, ct);
        await supporters.RecordAsync(http, ct);
        await gate.RecordAsync(http, ct);
        await linking.RecordAsync(http, ct);
        await bluesky.RecordAsync(http, ct);
        await address.RecordAsync(http, ct);

        await facts.RecordAsync(
            FactType.OutsideAccessWithdrawn,
            FactSubject,
            Actor.Of(http),
            new JsonObject
            {
                ["version"] = Version,
                ["turnedOff"] = Names(turnedOff),
            },
            ct);

        return turnedOff;
    }

    // The MCP, proxy and calendar screens write one record per switch in this shape.
    private static Task SwitchedOffAsync(HttpContext http, AccountFacts facts, string setting, bool wasOn, CancellationToken ct)
        => !wasOn
            ? Task.CompletedTask
            : facts.RecordAsync(
                FactType.SettingsChanged,
                "settings",
                Actor.Of(http),
                new JsonObject { ["setting"] = setting, ["before"] = true, ["after"] = false },
                ct);

    private static JsonArray Names(IEnumerable<string> names) => new([.. names.Select(name => (JsonNode?)name)]);
}
