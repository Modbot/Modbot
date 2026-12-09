using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Security;
using Modbot.Core.Time;

namespace Modbot.Core.Twitch;

/// <summary>A Sign in to Twitch that is waiting for the browser to come back.</summary>
/// <param name="State">The random value Twitch must bring back with the code.</param>
/// <param name="StartedBy">The Modbot account that started it; only that account may finish it.</param>
/// <param name="StartedAt">When it started: it is good for <see cref="TwitchUserSignIn.PendingLifetime"/>.</param>
/// <param name="RedirectUri">The callback address sent to Twitch; the code is traded with the same one.</param>
public sealed record TwitchSignInPending(string State, Guid StartedBy, DateTimeOffset StartedAt, string RedirectUri)
{
    // The state is a secret; keep it out of any ToString.
    public override string ToString() => $"TwitchSignInPending({StartedAt:O})";
}

/// <summary>How a Sign in to Twitch ended, as the callback says it to the page.</summary>
public enum TwitchSignInEnd
{
    /// <summary>Signed in, as the channel's own account.</summary>
    SignedIn,

    /// <summary>The person said no on Twitch's page.</summary>
    Cancelled,

    /// <summary>No sign-in was waiting, the state did not match, or it took longer than ten minutes.</summary>
    Expired,

    /// <summary>The browser coming back is not signed in to Modbot as the person who started it.</summary>
    OtherPerson,

    /// <summary>Another callback took the waiting sign-in first: the page was loaded twice.</summary>
    AlreadyUsed,

    /// <summary>The account that signed in on Twitch is not the channel Modbot is set up for.</summary>
    WrongChannel,

    /// <summary>Twitch refused the sign-in, or did not give the schedule permission.</summary>
    Refused,

    /// <summary>Twitch did not answer.</summary>
    Unreachable,

    /// <summary>Twitch is limiting Modbot.</summary>
    Limited,
}

/// <summary>What finishing a Sign in to Twitch came to.</summary>
public sealed record TwitchSignInFinish(
    TwitchSignInEnd End,
    TwitchUserToken? Token = null,
    TwitchChannel? Channel = null,
    TwitchFailure? Failure = null);

/// <summary>
/// The channel owner's own Twitch sign-in, for writing the channel's schedule (calendar on the Twitch
/// schedule, step 1). One per process: a singleton.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Sign in.</strong> The owner is sent to Twitch's authorize page asking for one scope only,
/// <see cref="Scope"/>, with a random state kept on the settings row. The callback
/// (<see cref="CallbackPath"/>, on the public address) leaves the waiting sign-in alone unless the
/// state and the person match, then takes it once, trades the code with the stored client secret, and
/// accepts the tokens only for the channel Check found: the signed-in account's id must equal
/// <see cref="Settings.TwitchChannelId"/>.
/// </para>
/// <para>
/// <strong>Tokens.</strong> Both are encrypted with <see cref="ISecretProtector"/> and never shown.
/// <see cref="AccessTokenAsync"/> refreshes when under <see cref="RenewBefore"/> is left, one refresh at
/// a time. Twitch gives a new refresh token with every refresh and spends the old one, so both new tokens
/// are written in one statement before the new access token is handed out. A refresh Twitch answers 401
/// to, or whose new token lacks the scope, clears the tokens and stores the problem "Sign in to Twitch
/// again.": nothing else mends it.
/// </para>
/// <para>
/// Nothing here retries. A rate limit comes back as a <see cref="TwitchFailure"/> that
/// <see cref="TwitchFailure.IsALimit"/> and the caller stops until Twitch's <c>Ratelimit-Reset</c>
/// (CLAUDE.md: never retry a 429). While <see cref="Settings.TwitchStoppedUntil"/> is ahead no refresh is sent.
/// </para>
/// </remarks>
public sealed class TwitchUserSignIn(TwitchClient twitch, ISecretProtector protector, IModbotClock clock)
{
    /// <summary>Where Twitch sends the browser back, on the public address.</summary>
    public const string CallbackPath = "/api/twitch/callback";

    /// <summary>The one scope asked for: it lets Modbot change the channel's schedule and nothing else.</summary>
    public const string Scope = "channel:manage:schedule";

    /// <summary>Where the owner is sent to sign in.</summary>
    public const string AuthorizeAddress = "https://id.twitch.tv/oauth2/authorize";

    /// <summary>How long a started sign-in waits for Twitch to send the browser back.</summary>
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);

    /// <summary>How long before its end an access token is renewed.</summary>
    public static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// The callback address for this public address: https, or http on this computer, as Twitch takes
    /// for a redirect address. Null when there is no usable public address, and then Sign in to Twitch
    /// is not offered.
    /// </summary>
    public static string? RedirectFor(string? publicAddress)
    {
        if (string.IsNullOrWhiteSpace(publicAddress) || !Uri.TryCreate(publicAddress.Trim(), UriKind.Absolute, out var uri))
            return null;

        var allowed = uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);

        return allowed && uri.UserInfo.Length == 0
            ? uri.GetLeftPart(UriPartial.Authority) + CallbackPath
            : null;
    }

    /// <summary>
    /// Starts a sign-in: keeps a new state on the settings row, and answers the address of Twitch's
    /// authorize page. Nothing is sent to Twitch.
    /// </summary>
    public async Task<Uri> StartAsync(ModbotContext db, string clientId, string redirectUri, Guid startedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);

        var state = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var pending = new TwitchSignInPending(state, startedBy, clock.UtcNow, redirectUri);
        var sealedPending = protector.Protect(JsonSerializer.Serialize(pending, JsonOptions));

        await db.Settings
            .Where(s => s.Id == 1)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.TwitchSignInPendingEncrypted, sealedPending), ct)
            .ConfigureAwait(false);

        return new Uri(
            AuthorizeAddress
            + "?client_id=" + Uri.EscapeDataString(clientId)
            + "&redirect_uri=" + Uri.EscapeDataString(redirectUri)
            + "&response_type=code"
            + "&scope=" + Uri.EscapeDataString(Scope)
            + "&state=" + Uri.EscapeDataString(state));
    }

    /// <summary>
    /// Finishes a sign-in Twitch sent the browser back from. The waiting sign-in is left alone unless
    /// the state and the person match; then it is taken, once, by one atomic statement, whatever
    /// follows. Writes nothing else; the caller keeps the tokens (<see cref="StoreAsync"/>).
    /// </summary>
    /// <param name="person">The Modbot account the browser coming back is signed in as.</param>
    public async Task<TwitchSignInFinish> FinishAsync(
        ModbotContext db, string? code, string? state, string? error, Guid? person, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        var row = await db.Settings.AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => new
            {
                s.TwitchSignInPendingEncrypted,
                s.TwitchClientId,
                s.TwitchClientSecretEncrypted,
                s.TwitchChannelId,
            })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

        var pending = ReadPending(row?.TwitchSignInPendingEncrypted);

        // A callback that does not carry the waiting sign-in's state, or comes from anyone but the
        // person who started it, leaves it alone: the address is open to anyone, and a junk request
        // must not wipe a sign-in under way.
        if (row is null || pending is null || string.IsNullOrEmpty(state) || !Same(pending.State, state))
            return new TwitchSignInFinish(TwitchSignInEnd.Expired);

        if (person != pending.StartedBy)
            return new TwitchSignInFinish(TwitchSignInEnd.OtherPerson);

        // Taken now, once: only the callback whose statement takes it goes on. A page loaded twice
        // gets "already used", not a code traded twice.
        var stored = row.TwitchSignInPendingEncrypted;
        var taken = await db.Settings
            .Where(s => s.Id == 1 && s.TwitchSignInPendingEncrypted == stored)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.TwitchSignInPendingEncrypted, (string?)null), ct)
            .ConfigureAwait(false);

        if (taken != 1)
            return new TwitchSignInFinish(TwitchSignInEnd.AlreadyUsed);

        var now = clock.UtcNow;

        if (now < pending.StartedAt || now - pending.StartedAt >= PendingLifetime)
            return new TwitchSignInFinish(TwitchSignInEnd.Expired);

        if (!string.IsNullOrEmpty(error))
            return new TwitchSignInFinish(TwitchSignInEnd.Cancelled);

        var secret = protector.Unprotect(row.TwitchClientSecretEncrypted);

        if (string.IsNullOrEmpty(code)
            || string.IsNullOrWhiteSpace(row.TwitchClientId)
            || string.IsNullOrEmpty(secret)
            || string.IsNullOrEmpty(row.TwitchChannelId))
        {
            return new TwitchSignInFinish(TwitchSignInEnd.Refused);
        }

        var traded = await twitch.ExchangeCodeAsync(row.TwitchClientId, secret, code, pending.RedirectUri, ct).ConfigureAwait(false);

        if (traded.Value is not { } token)
            return Ended(traded.Failure!);

        // Twitch says what the token can do; without the schedule scope it is of no use here.
        if (!HasScope(token))
            return new TwitchSignInFinish(TwitchSignInEnd.Refused);

        var own = await twitch.OwnChannelAsync(token.Access, row.TwitchClientId, ct).ConfigureAwait(false);

        if (own.Failure is { } notRead)
            return Ended(notRead);

        if (own.Value is not { } channel)
            return new TwitchSignInFinish(TwitchSignInEnd.Refused);

        // Twitch also refuses a broadcaster id that is not the token's own, so a token for anyone but the
        // channel would be of no use: refused here, with the real reason.
        if (!string.Equals(channel.Id, row.TwitchChannelId, StringComparison.Ordinal))
            return new TwitchSignInFinish(TwitchSignInEnd.WrongChannel);

        return new TwitchSignInFinish(TwitchSignInEnd.SignedIn, token, channel);
    }

    /// <summary>Keeps a finished sign-in's tokens, encrypted, and clears any sign-in problem.</summary>
    public async Task StoreAsync(ModbotContext db, TwitchUserToken token, TwitchChannel channel, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(channel);

        var access = protector.Protect(token.Access);
        var refresh = protector.Protect(token.Refresh);
        var ends = clock.UtcNow + token.LastsFor;

        await db.Settings
            .Where(s => s.Id == 1)
            .ExecuteUpdateAsync(
                u => u
                    .SetProperty(s => s.TwitchUserTokenEncrypted, access)
                    .SetProperty(s => s.TwitchRefreshTokenEncrypted, refresh)
                    .SetProperty(s => s.TwitchTokenExpiresAt, (DateTimeOffset?)ends)
                    .SetProperty(s => s.TwitchSignedInLogin, channel.Login)
                    .SetProperty(s => s.TwitchScheduleProblem, (string?)null),
                ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The owner's access token, renewed first when under <see cref="RenewBefore"/> is left (or after
    /// <see cref="RefusedAsync"/>). One refresh at a time: a second caller waits and then reads the
    /// tokens the first one wrote. Fails with <see cref="TwitchProblem.SignInAgain"/> when nobody is
    /// signed in or Twitch refused the refresh token.
    /// </summary>
    public async Task<TwitchResult<string>> AccessTokenAsync(ModbotContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        await _gate.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            var row = await db.Settings.AsNoTracking()
                .Where(s => s.Id == 1)
                .Select(s => new
                {
                    s.TwitchUserTokenEncrypted,
                    s.TwitchRefreshTokenEncrypted,
                    s.TwitchTokenExpiresAt,
                    s.TwitchClientId,
                    s.TwitchClientSecretEncrypted,
                    s.TwitchStoppedUntil,
                })
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);

            var access = protector.Unprotect(row?.TwitchUserTokenEncrypted);
            var refresh = protector.Unprotect(row?.TwitchRefreshTokenEncrypted);

            if (row is null || string.IsNullOrEmpty(access) || string.IsNullOrEmpty(refresh))
                return TwitchResult<string>.Failed(new TwitchFailure(TwitchProblem.SignInAgain, 0));

            var now = clock.UtcNow;

            if (row.TwitchTokenExpiresAt is { } ends && now < ends - RenewBefore)
                return TwitchResult<string>.Ok(access);

            // Cold stop: no refresh goes out while Twitch limits Modbot.
            if (row.TwitchStoppedUntil is { } until && now < until)
                return TwitchResult<string>.Failed(new TwitchFailure(TwitchProblem.Limited, 0, ResetAt: until));

            var secret = protector.Unprotect(row.TwitchClientSecretEncrypted);

            if (string.IsNullOrWhiteSpace(row.TwitchClientId) || string.IsNullOrEmpty(secret))
                return TwitchResult<string>.Failed(new TwitchFailure(TwitchProblem.CredentialsRefused, 0));

            var renewed = await twitch.RefreshTokenAsync(row.TwitchClientId, secret, refresh, ct).ConfigureAwait(false);

            if (renewed.Value is { } token && HasScope(token))
            {
                // Both new tokens are written, in one statement, before the new access token is handed out:
                // the old refresh token is spent, so a crash after this call and before the write would
                // lose the sign-in.
                var sealedAccess = protector.Protect(token.Access);
                var sealedRefresh = protector.Protect(token.Refresh);
                var newEnds = clock.UtcNow + token.LastsFor;

                await db.Settings
                    .Where(s => s.Id == 1)
                    .ExecuteUpdateAsync(
                        u => u
                            .SetProperty(s => s.TwitchUserTokenEncrypted, sealedAccess)
                            .SetProperty(s => s.TwitchRefreshTokenEncrypted, sealedRefresh)
                            .SetProperty(s => s.TwitchTokenExpiresAt, (DateTimeOffset?)newEnds),
                        CancellationToken.None)
                    .ConfigureAwait(false);

                return TwitchResult<string>.Ok(token.Access);
            }

            // A token without the scope is the same as a refused one: only a new sign-in mends it.
            var failure = renewed.Failure ?? new TwitchFailure(TwitchProblem.SignInAgain, 200);

            if (failure.Problem == TwitchProblem.SignInAgain)
            {
                await db.Settings
                    .Where(s => s.Id == 1)
                    .ExecuteUpdateAsync(
                        u => u
                            .SetProperty(s => s.TwitchUserTokenEncrypted, (string?)null)
                            .SetProperty(s => s.TwitchRefreshTokenEncrypted, (string?)null)
                            .SetProperty(s => s.TwitchTokenExpiresAt, (DateTimeOffset?)null)
                            .SetProperty(s => s.TwitchScheduleProblem, TwitchErrors.SignInAgain),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }

            return TwitchResult<string>.Failed(failure);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Twitch answered 401 to <paramref name="accessToken"/> before its time: it is not handed out
    /// again, so the next <see cref="AccessTokenAsync"/> refreshes.
    /// </summary>
    public async Task RefusedAsync(ModbotContext db, string accessToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        var stored = await db.Settings.AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => s.TwitchUserTokenEncrypted)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

        if (protector.Unprotect(stored) != accessToken)
            return;

        var now = clock.UtcNow;

        await db.Settings
            .Where(s => s.Id == 1 && s.TwitchUserTokenEncrypted == stored)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.TwitchTokenExpiresAt, (DateTimeOffset?)now), ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Forgets the sign-in on a settings row the caller saves: both tokens, when they end, who signed in,
    /// what was wrong with the sign-in and any sign-in waiting for the browser.
    /// </summary>
    public static void Clear(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        settings.TwitchUserTokenEncrypted = null;
        settings.TwitchRefreshTokenEncrypted = null;
        settings.TwitchTokenExpiresAt = null;
        settings.TwitchSignedInLogin = null;
        settings.TwitchScheduleProblem = null;
        settings.TwitchSignInPendingEncrypted = null;
    }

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

    private static bool HasScope(TwitchUserToken token) =>
        token.Scopes.Contains(Scope, StringComparer.Ordinal);

    private static TwitchSignInFinish Ended(TwitchFailure failure) =>
        new(
            failure.IsALimit ? TwitchSignInEnd.Limited
                : failure.Problem == TwitchProblem.Unavailable ? TwitchSignInEnd.Unreachable
                : TwitchSignInEnd.Refused,
            Failure: failure);

    private static bool Same(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
