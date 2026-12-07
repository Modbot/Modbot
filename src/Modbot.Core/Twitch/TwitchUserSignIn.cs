using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Security;
using Modbot.Core.Time;

namespace Modbot.Core.Twitch;

/// <summary>A sign-in that was started and waits for Twitch to send the browser back.</summary>
/// <param name="State">The random text the callback must bring back.</param>
/// <param name="RedirectUri">The address Twitch was told to send the browser to; the code is traded with the same one.</param>
/// <param name="StartedBy">The Modbot account that started it; only that account may finish it.</param>
/// <param name="StartedAt">When it started: it is good for <see cref="TwitchUserSignIn.PendingLifetime"/>.</param>
public sealed record TwitchSignInPending(string State, string RedirectUri, Guid StartedBy, DateTimeOffset StartedAt)
{
    // The state is a secret; keep it out of any ToString.
    public override string ToString() => $"TwitchSignInPending({StartedAt:O})";
}

/// <summary>How a sign-in to Twitch ended, as the callback says it to the page.</summary>
public enum TwitchSignInEnd
{
    /// <summary>Signed in, as the channel's owner.</summary>
    SignedIn,

    /// <summary>The person said no on Twitch's page, or went back.</summary>
    Cancelled,

    /// <summary>No sign-in was waiting, the state did not match, or it took longer than ten minutes.</summary>
    Expired,

    /// <summary>The browser coming back is not signed in to Modbot as the person who started it.</summary>
    OtherPerson,

    /// <summary>Another callback took the waiting sign-in first: the page was loaded twice.</summary>
    AlreadyUsed,

    /// <summary>Twitch signed in somebody who is not the channel's owner.</summary>
    WrongUser,

    /// <summary>Twitch refused the sign-in, or did not grant what the schedule needs.</summary>
    Refused,

    /// <summary>Twitch did not answer.</summary>
    Unreachable,

    /// <summary>Twitch is limiting Modbot.</summary>
    Limited,
}

/// <summary>What finishing a sign-in to Twitch came to.</summary>
/// <param name="End">How it ended.</param>
/// <param name="Login">The login that signed in, when it did.</param>
/// <param name="Failure">What Twitch refused with, when it did.</param>
public sealed record TwitchSignInFinish(TwitchSignInEnd End, string? Login = null, TwitchFailure? Failure = null);

/// <summary>What starting a sign-in to Twitch came to: an address to send the browser to, or why not.</summary>
public sealed record TwitchSignInStart(Uri? Address, string? Problem);

/// <summary>
/// The channel owner's own sign-in to Twitch, for the calls that need a user token (Twitch schedule
/// design, 4.2): the authorize address, the code's trade, and an access token kept fresh. One per
/// process: a singleton.
/// </summary>
/// <remarks>
/// <para>
/// The scope is <see cref="Scope"/> and nothing else. The tokens are kept encrypted on the settings
/// row, and are only the channel's owner's: the user the token belongs to must be the channel Check
/// found.
/// </para>
/// <para>
/// A refresh token is spent when it is used: the answer carries a new one, and the new tokens are
/// written in one statement before the access token goes to any caller. One refresh runs at a time.
/// A refresh Twitch refuses ends the sign-in: the tokens are cleared and the problem
/// <see cref="TwitchErrors.SignInAgain"/> is kept. A limit or no answer changes nothing, and a
/// limit is never tried again.
/// </para>
/// </remarks>
public sealed class TwitchUserSignIn(TwitchClient twitch, ISecretProtector protector, IModbotClock clock)
{
    /// <summary>The only thing the sign-in asks Twitch for: making and changing the schedule.</summary>
    public const string Scope = "channel:manage:schedule";

    /// <summary>Where Twitch sends the browser back.</summary>
    public const string CallbackPath = "/api/twitch/callback";

    /// <summary>Where the owner is sent to say yes.</summary>
    public const string AuthorizeAddress = "https://id.twitch.tv/oauth2/authorize";

    public const string CheckFirst = "Check Twitch first.";
    public const string NeedsPublicAddress = "Needs a public address.";

    /// <summary>How long a started sign-in waits for Twitch to send the browser back.</summary>
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);

    /// <summary>How long before its end an access token is renewed.</summary>
    public static readonly TimeSpan RefreshBefore = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// The address Twitch sends the browser back to, for this public address: https on a host name,
    /// or localhost over http or https, with nothing after the host and port. Null when there is none,
    /// and then Sign in to Twitch is not offered.
    /// </summary>
    public static string? RedirectFor(string? publicAddress)
    {
        if (string.IsNullOrWhiteSpace(publicAddress) || !Uri.TryCreate(publicAddress.Trim(), UriKind.Absolute, out var uri))
            return null;

        var local = string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
        var schemeOk = uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && local);

        if (!schemeOk
            || uri.HostNameType != UriHostNameType.Dns
            || uri.UserInfo.Length > 0
            || uri.AbsolutePath is not ("/" or "")
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0)
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Authority) + CallbackPath;
    }

    /// <summary>
    /// Starts a sign-in for the channel Check found: keeps the waiting sign-in (encrypted) and answers
    /// the address to send the browser to. Sends nothing to Twitch.
    /// </summary>
    public async Task<TwitchSignInStart> StartAsync(
        ModbotContext db, Settings settings, string? publicAddress, Guid startedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(settings);

        if (!TwitchRules.SetUp(settings))
            return new TwitchSignInStart(null, CheckFirst);

        if (RedirectFor(publicAddress) is not { } redirect)
            return new TwitchSignInStart(null, NeedsPublicAddress);

        var state = Random();
        var pending = new TwitchSignInPending(state, redirect, startedBy, clock.UtcNow);
        var sealedPending = protector.Protect(JsonSerializer.Serialize(pending, JsonOptions));

        await db.Settings
            .Where(s => s.Id == 1)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.TwitchSignInPendingEncrypted, sealedPending), ct);

        // force_verify: the owner sees Twitch's page and its scope each time, not a silent yes.
        var address = AuthorizeAddress
            + "?client_id=" + Uri.EscapeDataString(settings.TwitchClientId!)
            + "&redirect_uri=" + Uri.EscapeDataString(redirect)
            + "&response_type=code"
            + "&scope=" + Uri.EscapeDataString(Scope)
            + "&state=" + Uri.EscapeDataString(state)
            + "&force_verify=true";

        return new TwitchSignInStart(new Uri(address), null);
    }

    /// <summary>
    /// Finishes a sign-in Twitch sent the browser back from. The waiting sign-in is left alone unless
    /// the state and the person match; then it is taken, once, by one atomic statement, whatever
    /// follows. On success the tokens are stored, encrypted, and the sign-in problem is cleared.
    /// </summary>
    /// <param name="person">The Modbot account the browser coming back is signed in as.</param>
    public async Task<TwitchSignInFinish> FinishAsync(
        ModbotContext db, string? code, string? state, string? error, Guid? person, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        var row = await db.Settings.AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => new { s.TwitchSignInPendingEncrypted, s.TwitchClientId, s.TwitchClientSecretEncrypted, s.TwitchChannelId })
            .FirstOrDefaultAsync(ct);

        var pending = ReadPending(row?.TwitchSignInPendingEncrypted);

        // A callback that does not carry the waiting sign-in's state leaves it alone: the address is
        // open to anyone, and a junk request must not wipe a sign-in under way.
        if (row is null || pending is null || string.IsNullOrEmpty(state) || !Same(pending.State, state))
            return new TwitchSignInFinish(TwitchSignInEnd.Expired);

        if (person != pending.StartedBy)
            return new TwitchSignInFinish(TwitchSignInEnd.OtherPerson);

        // Taken now, once: only the callback whose statement takes it goes on. A page loaded twice
        // gets "already used", not a code traded twice.
        var stored = row.TwitchSignInPendingEncrypted;
        var taken = await db.Settings
            .Where(s => s.Id == 1 && s.TwitchSignInPendingEncrypted == stored)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.TwitchSignInPendingEncrypted, (string?)null), ct);

        if (taken != 1)
            return new TwitchSignInFinish(TwitchSignInEnd.AlreadyUsed);

        var now = clock.UtcNow;

        if (now < pending.StartedAt || now - pending.StartedAt >= PendingLifetime)
            return new TwitchSignInFinish(TwitchSignInEnd.Expired);

        if (!string.IsNullOrEmpty(error))
            return new TwitchSignInFinish(TwitchSignInEnd.Cancelled);

        var secret = Unprotect(row.TwitchClientSecretEncrypted);

        if (string.IsNullOrEmpty(code) || string.IsNullOrWhiteSpace(row.TwitchClientId) || secret is null || string.IsNullOrEmpty(row.TwitchChannelId))
            return new TwitchSignInFinish(TwitchSignInEnd.Refused);

        var traded = await twitch.ExchangeCodeAsync(row.TwitchClientId, secret, code, pending.RedirectUri, ct);

        if (traded.Value is not { } tokens)
            return Ended(traded.Failure!);

        var validated = await twitch.ValidateAsync(tokens.AccessToken, ct);

        if (validated.Value is not { } who)
            return Ended(validated.Failure!);

        if (!string.Equals(who.UserId, row.TwitchChannelId, StringComparison.Ordinal))
            return new TwitchSignInFinish(TwitchSignInEnd.WrongUser);

        if (!who.Scopes.Contains(Scope, StringComparer.Ordinal))
            return new TwitchSignInFinish(TwitchSignInEnd.Refused);

        var access = protector.Protect(tokens.AccessToken);
        var refresh = protector.Protect(tokens.RefreshToken);
        var endsAt = now + tokens.LastsFor;
        var scope = string.Join(' ', who.Scopes);
        var login = who.Login;
        var channelId = row.TwitchChannelId;

        // Only while the channel is still the one the sign-in was checked against.
        var written = await db.Settings
            .Where(s => s.Id == 1 && s.TwitchChannelId == channelId)
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.TwitchUserTokenEncrypted, access)
                .SetProperty(s => s.TwitchRefreshTokenEncrypted, refresh)
                .SetProperty(s => s.TwitchTokenExpiresAt, endsAt)
                .SetProperty(s => s.TwitchTokenScope, scope)
                .SetProperty(s => s.TwitchSignedInLogin, login)
                .SetProperty(s => s.TwitchSignInProblem, (string?)null), ct);

        return written == 1
            ? new TwitchSignInFinish(TwitchSignInEnd.SignedIn, login)
            : new TwitchSignInFinish(TwitchSignInEnd.WrongUser);
    }

    /// <summary>
    /// The owner's access token, renewed first when it is under <see cref="RefreshBefore"/> from its
    /// end or when <paramref name="refused"/> (a token Twitch answered 401 to) is the one stored. The
    /// new refresh token is written before the new access token is returned. A refresh Twitch refuses
    /// ends the sign-in (<see cref="TwitchProblem.SignInNeeded"/>); a limit or no answer changes nothing.
    /// </summary>
    public async Task<TwitchResult<string>> AccessTokenAsync(ModbotContext db, string? refused, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        await _gate.WaitAsync(ct);

        try
        {
            // Read again under the lock: another caller may have refreshed while this one waited.
            var row = await db.Settings.AsNoTracking()
                .Where(s => s.Id == 1)
                .Select(s => new
                {
                    s.TwitchClientId,
                    s.TwitchClientSecretEncrypted,
                    s.TwitchUserTokenEncrypted,
                    s.TwitchRefreshTokenEncrypted,
                    s.TwitchTokenExpiresAt,
                })
                .FirstOrDefaultAsync(ct);

            var signInNeeded = TwitchResult<string>.Failed(new TwitchFailure(TwitchProblem.SignInNeeded, 0));

            if (row is null || (row.TwitchUserTokenEncrypted is null && row.TwitchRefreshTokenEncrypted is null))
                return signInNeeded;

            var access = Unprotect(row.TwitchUserTokenEncrypted);
            var refresh = Unprotect(row.TwitchRefreshTokenEncrypted);

            // Tokens that cannot be read (the database's key changed) are as good as gone.
            if (access is null || refresh is null)
                return await EndedAsync(db, signInNeeded, ct);

            var now = clock.UtcNow;
            var near = row.TwitchTokenExpiresAt is not { } endsAt || now >= endsAt - RefreshBefore;

            if (!near && !string.Equals(access, refused, StringComparison.Ordinal))
                return TwitchResult<string>.Ok(access);

            var secret = Unprotect(row.TwitchClientSecretEncrypted);

            if (string.IsNullOrWhiteSpace(row.TwitchClientId) || secret is null)
                return signInNeeded;

            var renewed = await twitch.RefreshAsync(row.TwitchClientId, secret, refresh, ct);

            if (renewed.Value is not { } fresh)
            {
                // Twitch says the refresh token is no good: nothing renews it, the owner signs in again.
                if (renewed.Failure!.Problem is TwitchProblem.CredentialsRefused or TwitchProblem.Unauthorized)
                    return await EndedAsync(db, signInNeeded, ct);

                return TwitchResult<string>.Failed(renewed.Failure);
            }

            // What Twitch granted must still hold what the schedule needs.
            if (fresh.Scopes.Count > 0 && !fresh.Scopes.Contains(Scope, StringComparer.Ordinal))
                return await EndedAsync(db, signInNeeded, ct);

            var sealedAccess = protector.Protect(fresh.AccessToken);
            var sealedRefresh = protector.Protect(fresh.RefreshToken);
            var newEnd = now + fresh.LastsFor;

            // One statement: the new refresh token is in the row before this method returns the new
            // access token, so a crash after it never leaves a spent refresh token as the only one.
            await db.Settings
                .Where(s => s.Id == 1)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(s => s.TwitchRefreshTokenEncrypted, sealedRefresh)
                    .SetProperty(s => s.TwitchUserTokenEncrypted, sealedAccess)
                    .SetProperty(s => s.TwitchTokenExpiresAt, newEnd), ct);

            return TwitchResult<string>.Ok(fresh.AccessToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Forgets the owner's sign-in on the settings row and the waiting one with it: the tokens, what
    /// they may do, who signed in and the problem. For Sign out, Forget, and a changed app or channel.
    /// </summary>
    public static void Clear(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        settings.TwitchUserTokenEncrypted = null;
        settings.TwitchRefreshTokenEncrypted = null;
        settings.TwitchTokenExpiresAt = null;
        settings.TwitchTokenScope = null;
        settings.TwitchSignedInLogin = null;
        settings.TwitchSignInProblem = null;
        settings.TwitchSignInPendingEncrypted = null;
    }

    /// <summary>Whether an owner is signed in: the tokens are stored.</summary>
    public static bool SignedIn(Settings settings) =>
        settings.TwitchUserTokenEncrypted is not null && settings.TwitchRefreshTokenEncrypted is not null;

    /// <summary>The waiting sign-in as stored, or null when there is none or it cannot be read.</summary>
    public TwitchSignInPending? ReadPending(string? encrypted)
    {
        try
        {
            return protector.Unprotect(encrypted) is { Length: > 0 } json
                ? JsonSerializer.Deserialize<TwitchSignInPending>(json, JsonOptions)
                : null;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Clears the tokens and keeps the sign-in problem, for a sign-in that cannot be used any more.</summary>
    private async Task<TwitchResult<string>> EndedAsync(ModbotContext db, TwitchResult<string> failed, CancellationToken ct)
    {
        await db.Settings
            .Where(s => s.Id == 1)
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.TwitchUserTokenEncrypted, (string?)null)
                .SetProperty(s => s.TwitchRefreshTokenEncrypted, (string?)null)
                .SetProperty(s => s.TwitchTokenExpiresAt, (DateTimeOffset?)null)
                .SetProperty(s => s.TwitchTokenScope, (string?)null)
                .SetProperty(s => s.TwitchSignedInLogin, (string?)null)
                .SetProperty(s => s.TwitchSignInProblem, TwitchErrors.SignInAgain), ct);

        return failed;
    }

    private static TwitchSignInFinish Ended(TwitchFailure failure) => new(
        failure.IsALimit ? TwitchSignInEnd.Limited
        : failure.Problem == TwitchProblem.Unavailable ? TwitchSignInEnd.Unreachable
        : TwitchSignInEnd.Refused,
        Failure: failure);

    private string? Unprotect(string? encrypted)
    {
        try
        {
            return protector.Unprotect(encrypted);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private static string Random() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static bool Same(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
