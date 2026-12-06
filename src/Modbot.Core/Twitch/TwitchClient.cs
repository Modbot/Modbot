using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Modbot.Core.Twitch;

/// <summary>A Twitch channel, as Get Users gives it.</summary>
/// <param name="Id">Twitch's user id. Opaque text, never parsed.</param>
/// <param name="Login">The channel's login name, lower case.</param>
/// <param name="DisplayName">The name Twitch shows.</param>
/// <param name="Kind">
/// What Get Users' <c>broadcaster_type</c> says: <c>affiliate</c>, <c>partner</c> or <c>none</c> (Twitch's empty
/// string). Null when Twitch sent no such field.
/// </param>
public sealed record TwitchChannel(string Id, string Login, string DisplayName, string? Kind = null);

/// <summary>A stream that is live, as Get Streams gives it.</summary>
/// <param name="Id">Twitch's stream id. Opaque text, never parsed.</param>
/// <param name="Type"><c>live</c>, or whatever else Twitch says it is (a rerun, say).</param>
/// <param name="Title">The stream's title.</param>
/// <param name="Category">The category (game) name.</param>
/// <param name="Viewers">The viewer count.</param>
/// <param name="StartedAt">When Twitch says it started.</param>
public sealed record TwitchLiveStream(
    string Id,
    string Type,
    string? Title,
    string? Category,
    int Viewers,
    DateTimeOffset StartedAt);

/// <summary>One entry on a channel's schedule, as Get Schedule and the write calls give it.</summary>
/// <param name="Id">Twitch's segment id. Opaque text, never parsed.</param>
/// <param name="StartsAt">The entry's start (a weekly entry: the date Twitch gives this answer for).</param>
/// <param name="EndsAt">The entry's end.</param>
/// <param name="Title">The title; empty when Twitch has none.</param>
/// <param name="CanceledUntil">Set when the entry is cancelled: the time its cancelling lasts to.</param>
/// <param name="CategoryId">The category's id; null for none.</param>
/// <param name="CategoryName">The category's name; null for none.</param>
/// <param name="IsRecurring">Whether it repeats every week.</param>
public sealed record TwitchScheduleEntry(
    string Id,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string Title,
    DateTimeOffset? CanceledUntil,
    string? CategoryId,
    string? CategoryName,
    bool IsRecurring);

/// <summary>What Create Schedule Segment is sent. Twitch takes only these.</summary>
/// <param name="StartsAt">The start; Twitch refuses one in the past.</param>
/// <param name="TimeZone">The IANA zone a weekly entry keeps its time in.</param>
/// <param name="Minutes">How long it lasts, 30 to 1380.</param>
/// <param name="IsRecurring">Whether it repeats every week.</param>
/// <param name="CategoryId">The category's id; null sends none.</param>
/// <param name="Title">The title, at most 140 characters.</param>
public sealed record TwitchSegmentToSend(
    DateTimeOffset StartsAt,
    string TimeZone,
    int Minutes,
    bool IsRecurring,
    string? CategoryId,
    string Title);

/// <summary>
/// What Update Schedule Segment is sent. A null field is left out and stays as it is on Twitch.
/// </summary>
/// <param name="StartsAt">A new start; only for Affiliates and Partners, only on a single entry.</param>
/// <param name="Minutes">A new length. On a weekly entry it changes the whole series.</param>
/// <param name="CategoryId">A new category; the empty text removes it.</param>
/// <param name="Title">A new title. On a weekly entry it changes the whole series.</param>
/// <param name="TimeZone">A new zone.</param>
/// <param name="IsCanceled">True cancels the entry (on a weekly one, the next date); false lifts the cancel.</param>
public sealed record TwitchSegmentChange(
    DateTimeOffset? StartsAt = null,
    int? Minutes = null,
    string? CategoryId = null,
    string? Title = null,
    string? TimeZone = null,
    bool? IsCanceled = null);

/// <summary>A category (a game) from Search Categories.</summary>
/// <param name="Id">Twitch's category id. Opaque text, never parsed.</param>
/// <param name="Name">The name Twitch shows.</param>
public sealed record TwitchCategory(string Id, string Name);

/// <summary>An app access token, and how long Twitch says it lasts.</summary>
public sealed record TwitchAppToken(string Value, TimeSpan LastsFor)
{
    // The token is a secret; keep it out of any ToString.
    public override string ToString() => $"TwitchAppToken({LastsFor.TotalSeconds:0}s)";
}

/// <summary>The channel owner's tokens from Sign in to Twitch, and how long the access token lasts.</summary>
/// <param name="Access">The user access token.</param>
/// <param name="Refresh">The refresh token. Twitch gives a new one with every refresh.</param>
/// <param name="LastsFor">How long Twitch says the access token lasts.</param>
/// <param name="Scopes">The scopes Twitch says the token has.</param>
public sealed record TwitchUserToken(string Access, string Refresh, TimeSpan LastsFor, IReadOnlyList<string> Scopes)
{
    // Both tokens are secrets; keep them out of any ToString.
    public override string ToString() => $"TwitchUserToken({LastsFor.TotalSeconds:0}s)";
}

/// <summary>
/// Twitch's API, called with plain <see cref="HttpClient"/> and <see cref="JsonDocument"/> (Twitch
/// design). One per process: a singleton.
/// </summary>
/// <remarks>
/// <para>
/// The token request (client credentials), Get Users for the channel's id (Check) and Get Streams for
/// whether it is live (the poll) use an app access token and the client id. The schedule calls (create,
/// change, delete, read, search categories) are the calendar's: writes take the channel owner's user token
/// only and never fall back to an app token. Every call goes to Twitch's two fixed hosts on the named client <see cref="HttpClientName"/>,
/// which follows no redirects, uses no proxy and only ever speaks https: no address in Modbot's
/// settings is fetched, so the private-address guard the pictures and Bluesky need is not needed.
/// </para>
/// <para>
/// Nothing here retries. A rate limit comes back as a <see cref="TwitchFailure"/> that
/// <see cref="TwitchFailure.IsALimit"/>, and the caller stops until Twitch's
/// <c>Ratelimit-Reset</c> (CLAUDE.md: never retry a 429).
/// </para>
/// </remarks>
public sealed class TwitchClient(IHttpClientFactory http)
{
    /// <summary>The name of the <see cref="HttpClient"/> every Twitch call is made on.</summary>
    public const string HttpClientName = "twitch";

    /// <summary>The API's base address.</summary>
    public const string ApiAddress = "https://api.twitch.tv/helix/";

    /// <summary>Where every token request goes.</summary>
    public const string TokenAddress = "https://id.twitch.tv/oauth2/token";

    /// <summary>The largest login Twitch has.</summary>
    public const int MostLoginLength = 25;

    /// <summary>The most ids Get Schedule takes in one call.</summary>
    public const int MostIdsACall = 100;

    /// <summary>The most entries Get Schedule gives on a page.</summary>
    public const int PageSize = 25;

    /// <summary>The most pages one read follows: 500 entries, over the 365 a schedule holds.</summary>
    public const int MostPages = 20;

    /// <summary>The most categories Search Categories gives in one call.</summary>
    public const int MostCategories = 100;

    /// <summary>An app access token for the client id and secret (the client credentials grant).</summary>
    public async Task<TwitchResult<TwitchAppToken>> TokenAsync(string clientId, string clientSecret, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientSecret);

        using var content = new FormUrlEncodedContent(
        [
            new("client_id", clientId),
            new("client_secret", clientSecret),
            new("grant_type", "client_credentials"),
        ]);

        try
        {
            using var response = await http.CreateClient(HttpClientName).PostAsync(new Uri(TokenAddress), content, ct);
            var text = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
                return TwitchResult<TwitchAppToken>.Failed(TwitchErrors.FromToken(response.StatusCode, text, response.Headers));

            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;

            var token = Text(root, "access_token");
            var seconds = root.TryGetProperty("expires_in", out var expires) && expires.TryGetInt64(out var value) ? value : 0;

            return string.IsNullOrEmpty(token) || seconds <= 0
                ? TwitchResult<TwitchAppToken>.Failed(new TwitchFailure(TwitchProblem.Other, (int)response.StatusCode))
                : TwitchResult<TwitchAppToken>.Ok(new TwitchAppToken(token, TimeSpan.FromSeconds(seconds)));
        }
        catch (Exception ex) when (IsNoAnswer(ex, ct))
        {
            return TwitchResult<TwitchAppToken>.Failed(TwitchErrors.NoAnswer());
        }
    }

    /// <summary>
    /// Get Users for a login: the channel, or a successful null when Twitch has none by that name.
    /// </summary>
    public async Task<TwitchResult<TwitchChannel?>> ChannelAsync(string accessToken, string clientId, string login, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(login);

        var answer = await GetAsync(accessToken, clientId, "users?login=" + Uri.EscapeDataString(login), ct);

        if (answer.Failure is { } failure)
            return TwitchResult<TwitchChannel?>.Failed(failure);

        var root = answer.Value;

        foreach (var row in Rows(root))
        {
            if (ChannelOf(row, login) is { } channel)
                return TwitchResult<TwitchChannel?>.Ok(channel);
        }

        return TwitchResult<TwitchChannel?>.Ok(null);
    }

    /// <summary>The first sign-in: the code Twitch sent the browser back with, traded for the owner's tokens.</summary>
    public Task<TwitchResult<TwitchUserToken>> ExchangeCodeAsync(
        string clientId, string clientSecret, string code, string redirectUri, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);

        return UserTokenAsync(
            clientId,
            clientSecret,
            [new("code", code), new("grant_type", "authorization_code"), new("redirect_uri", redirectUri)],
            TwitchErrors.FromToken,
            ct);
    }

    /// <summary>
    /// A new access token and a new refresh token for the old refresh token, which is spent. The caller
    /// writes the answer before it uses it.
    /// </summary>
    public Task<TwitchResult<TwitchUserToken>> RefreshTokenAsync(
        string clientId, string clientSecret, string refreshToken, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);

        return UserTokenAsync(
            clientId,
            clientSecret,
            [new("grant_type", "refresh_token"), new("refresh_token", refreshToken)],
            TwitchErrors.FromRefresh,
            ct);
    }

    /// <summary>Get Users with a user access token and no login: the account that token belongs to.</summary>
    public async Task<TwitchResult<TwitchChannel?>> OwnChannelAsync(string accessToken, string clientId, CancellationToken ct)
    {
        var answer = await GetAsync(accessToken, clientId, "users", ct);

        if (answer.Failure is { } failure)
            return TwitchResult<TwitchChannel?>.Failed(failure);

        foreach (var row in Rows(answer.Value))
        {
            if (ChannelOf(row, null) is { } channel)
                return TwitchResult<TwitchChannel?>.Ok(channel);
        }

        return TwitchResult<TwitchChannel?>.Ok(null);
    }

    /// <summary>
    /// One cheap Get Schedule with the owner's token, to prove it still works. A channel with no schedule
    /// yet (404) counts as working: Twitch accepted the token.
    /// </summary>
    public async Task<TwitchResult<bool>> TestScheduleAsync(string accessToken, string clientId, string broadcasterId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(broadcasterId);

        var answer = await GetAsync(accessToken, clientId, "schedule?first=1&broadcaster_id=" + Uri.EscapeDataString(broadcasterId), ct);

        return answer.Failure is { Status: not 404 } failure
            ? TwitchResult<bool>.Failed(failure)
            : TwitchResult<bool>.Ok(true);
    }

    private async Task<TwitchResult<TwitchUserToken>> UserTokenAsync(
        string clientId,
        string clientSecret,
        KeyValuePair<string, string>[] own,
        Func<HttpStatusCode, string?, HttpResponseHeaders?, TwitchFailure> classify,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientSecret);

        using var content = new FormUrlEncodedContent(
            [new("client_id", clientId), new("client_secret", clientSecret), .. own]);

        try
        {
            using var response = await http.CreateClient(HttpClientName).PostAsync(new Uri(TokenAddress), content, ct);
            var text = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
                return TwitchResult<TwitchUserToken>.Failed(classify(response.StatusCode, text, response.Headers));

            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;

            var access = Text(root, "access_token");
            var refresh = Text(root, "refresh_token");
            var seconds = root.TryGetProperty("expires_in", out var expires) && expires.TryGetInt64(out var value) ? value : 0;

            var scopes = new List<string>();
            if (root.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.Array)
            {
                foreach (var one in scope.EnumerateArray())
                {
                    if (one.ValueKind == JsonValueKind.String && one.GetString() is { Length: > 0 } name)
                        scopes.Add(name);
                }
            }

            return string.IsNullOrEmpty(access) || string.IsNullOrEmpty(refresh) || seconds <= 0
                ? TwitchResult<TwitchUserToken>.Failed(new TwitchFailure(TwitchProblem.Other, (int)response.StatusCode))
                : TwitchResult<TwitchUserToken>.Ok(new TwitchUserToken(access, refresh, TimeSpan.FromSeconds(seconds), scopes));
        }
        catch (Exception ex) when (IsNoAnswer(ex, ct))
        {
            return TwitchResult<TwitchUserToken>.Failed(TwitchErrors.NoAnswer());
        }
    }

    private static TwitchChannel? ChannelOf(JsonElement row, string? fallbackLogin)
    {
        var id = Text(row, "id");
        var login = Text(row, "login") ?? fallbackLogin;

        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(login))
            return null;

        var kind = Text(row, "broadcaster_type") switch
        {
            "affiliate" => "affiliate",
            "partner" => "partner",
            "" => "none",
            _ => null,
        };

        return new TwitchChannel(id, login, Text(row, "display_name") ?? login, kind);
    }

    /// <summary>
    /// Get Streams for one channel: its live stream, or a successful null when it is not live.
    /// </summary>
    public async Task<TwitchResult<TwitchLiveStream?>> StreamAsync(string accessToken, string clientId, string userId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var answer = await GetAsync(accessToken, clientId, "streams?first=1&user_id=" + Uri.EscapeDataString(userId), ct);

        if (answer.Failure is { } failure)
            return TwitchResult<TwitchLiveStream?>.Failed(failure);

        var root = answer.Value;

        foreach (var row in Rows(root))
        {
            var id = Text(row, "id");
            var startedAt = Text(row, "started_at");

            if (string.IsNullOrEmpty(id)
                || !DateTimeOffset.TryParse(startedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var started))
            {
                continue;
            }

            var viewers = row.TryGetProperty("viewer_count", out var count) && count.TryGetInt32(out var number) ? number : 0;

            return TwitchResult<TwitchLiveStream?>.Ok(new TwitchLiveStream(
                id,
                Text(row, "type") ?? string.Empty,
                Text(row, "title"),
                Text(row, "game_name"),
                Math.Max(0, viewers),
                started));
        }

        return TwitchResult<TwitchLiveStream?>.Ok(null);
    }

    /// <summary>
    /// The schedule's entries for these ids (any number: asked 100 at a time, a page of 25 at a time). An id
    /// Twitch does not know is left out of the answer. A channel with no schedule (404) gives an empty list.
    /// Reads take an app or the owner's token; <paramref name="ownerToken"/> says which, for a 401's meaning.
    /// </summary>
    public async Task<TwitchResult<IReadOnlyList<TwitchScheduleEntry>>> ScheduleByIdsAsync(
        string accessToken, string clientId, string broadcasterId, IReadOnlyCollection<string> ids, bool ownerToken, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(broadcasterId);
        ArgumentNullException.ThrowIfNull(ids);

        var found = new List<TwitchScheduleEntry>();

        foreach (var group in ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Chunk(MostIdsACall))
        {
            var path = "schedule?first=" + PageSize + "&broadcaster_id=" + Uri.EscapeDataString(broadcasterId)
                + string.Concat(group.Select(id => "&id=" + Uri.EscapeDataString(id)));

            var page = await SchedulePagesAsync(accessToken, clientId, path, ownerToken, until: null, ct);

            if (page.Failure is { } failure)
                return TwitchResult<IReadOnlyList<TwitchScheduleEntry>>.Failed(failure);

            found.AddRange(page.Value!);
        }

        return TwitchResult<IReadOnlyList<TwitchScheduleEntry>>.Ok(found);
    }

    /// <summary>
    /// The schedule's entries that start from <paramref name="from"/> up to (not including)
    /// <paramref name="until"/>, a page of 25 at a time. A channel with no schedule (404) gives an empty list.
    /// </summary>
    public Task<TwitchResult<IReadOnlyList<TwitchScheduleEntry>>> ScheduleWindowAsync(
        string accessToken, string clientId, string broadcasterId, DateTimeOffset from, DateTimeOffset until, bool ownerToken, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(broadcasterId);

        var path = "schedule?first=" + PageSize + "&broadcaster_id=" + Uri.EscapeDataString(broadcasterId)
            + "&start_time=" + Uri.EscapeDataString(Stamp(from));

        return SchedulePagesAsync(accessToken, clientId, path, ownerToken, until, ct);
    }

    /// <summary>
    /// Create Schedule Segment: one entry, with the owner's token. Never with an app token: Twitch takes
    /// none for a write, and nothing here falls back to one.
    /// </summary>
    public async Task<TwitchResult<TwitchScheduleEntry>> CreateSegmentAsync(
        string ownerAccessToken, string clientId, string broadcasterId, TwitchSegmentToSend segment, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerAccessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(broadcasterId);
        ArgumentNullException.ThrowIfNull(segment);

        var body = new Dictionary<string, object?>
        {
            ["start_time"] = Stamp(segment.StartsAt),
            ["timezone"] = segment.TimeZone,
            ["duration"] = segment.Minutes.ToString(CultureInfo.InvariantCulture),
            ["is_recurring"] = segment.IsRecurring,
            ["title"] = segment.Title,
        };

        if (!string.IsNullOrEmpty(segment.CategoryId))
            body["category_id"] = segment.CategoryId;

        var answer = await SendAsync(
            HttpMethod.Post,
            "schedule/segment?broadcaster_id=" + Uri.EscapeDataString(broadcasterId),
            ownerAccessToken,
            clientId,
            JsonSerializer.Serialize(body),
            Classifier(TwitchScheduleCall.Create, ownerToken: true),
            ct);

        return OneEntry(answer);
    }

    /// <summary>
    /// Update Schedule Segment with the owner's token: a new title, length, category or zone, a cancel
    /// (<see cref="TwitchSegmentChange.IsCanceled"/>) or a lifted cancel. On a weekly entry Twitch changes
    /// the whole series, and a cancel hits the next date, not necessarily the one named (plan §3).
    /// </summary>
    public async Task<TwitchResult<TwitchScheduleEntry>> ChangeSegmentAsync(
        string ownerAccessToken, string clientId, string broadcasterId, string segmentId, TwitchSegmentChange change, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerAccessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(broadcasterId);
        ArgumentException.ThrowIfNullOrWhiteSpace(segmentId);
        ArgumentNullException.ThrowIfNull(change);

        var body = new Dictionary<string, object?>();

        if (change.StartsAt is { } startsAt)
            body["start_time"] = Stamp(startsAt);

        if (change.Minutes is { } minutes)
            body["duration"] = minutes.ToString(CultureInfo.InvariantCulture);

        if (change.CategoryId is not null)
            body["category_id"] = change.CategoryId;

        if (change.Title is not null)
            body["title"] = change.Title;

        if (change.TimeZone is not null)
            body["timezone"] = change.TimeZone;

        if (change.IsCanceled is { } canceled)
            body["is_canceled"] = canceled;

        var answer = await SendAsync(
            HttpMethod.Patch,
            SegmentPath(broadcasterId, segmentId),
            ownerAccessToken,
            clientId,
            JsonSerializer.Serialize(body),
            Classifier(TwitchScheduleCall.Change, ownerToken: true),
            ct);

        return OneEntry(answer);
    }

    /// <summary>
    /// Delete Schedule Segment with the owner's token. Deleting a weekly entry removes every date of it.
    /// A 404 comes back as <see cref="TwitchProblem.NotFound"/>: the entry is already gone.
    /// </summary>
    public async Task<TwitchResult<bool>> DeleteSegmentAsync(
        string ownerAccessToken, string clientId, string broadcasterId, string segmentId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerAccessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(broadcasterId);
        ArgumentException.ThrowIfNullOrWhiteSpace(segmentId);

        var answer = await SendAsync(
            HttpMethod.Delete,
            SegmentPath(broadcasterId, segmentId),
            ownerAccessToken,
            clientId,
            json: null,
            Classifier(TwitchScheduleCall.Remove, ownerToken: true),
            ct);

        return answer.Failure is { } failure
            ? TwitchResult<bool>.Failed(failure)
            : TwitchResult<bool>.Ok(true);
    }

    /// <summary>
    /// Search Categories: the categories whose names match <paramref name="query"/>, up to
    /// <paramref name="first"/> (1 to 100). Takes an app or the owner's token.
    /// </summary>
    public async Task<TwitchResult<IReadOnlyList<TwitchCategory>>> SearchCategoriesAsync(
        string accessToken, string clientId, string query, int first, bool ownerToken, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        var path = "search/categories?first=" + Math.Clamp(first, 1, MostCategories) + "&query=" + Uri.EscapeDataString(query);
        var answer = await SendAsync(HttpMethod.Get, path, accessToken, clientId, json: null, Classifier(TwitchScheduleCall.Read, ownerToken), ct);

        if (answer.Failure is { } failure)
            return TwitchResult<IReadOnlyList<TwitchCategory>>.Failed(failure);

        var found = new List<TwitchCategory>();

        foreach (var row in Rows(answer.Value))
        {
            if (Text(row, "id") is { Length: > 0 } id && Text(row, "name") is { Length: > 0 } name)
                found.Add(new TwitchCategory(id, name));
        }

        return TwitchResult<IReadOnlyList<TwitchCategory>>.Ok(found);
    }

    private async Task<TwitchResult<IReadOnlyList<TwitchScheduleEntry>>> SchedulePagesAsync(
        string accessToken, string clientId, string path, bool ownerToken, DateTimeOffset? until, CancellationToken ct)
    {
        var entries = new List<TwitchScheduleEntry>();
        string? after = null;

        for (var page = 0; page < MostPages; page++)
        {
            var answer = await SendAsync(
                HttpMethod.Get,
                after is null ? path : path + "&after=" + Uri.EscapeDataString(after),
                accessToken,
                clientId,
                json: null,
                Classifier(TwitchScheduleCall.Read, ownerToken),
                ct);

            // A channel that has set up no schedule answers 404: it has no entries, which is an answer.
            if (answer.Failure is { Status: 404 })
                break;

            if (answer.Failure is { } failure)
                return TwitchResult<IReadOnlyList<TwitchScheduleEntry>>.Failed(failure);

            var passedTheEnd = false;

            foreach (var entry in Segments(answer.Value))
            {
                if (until is { } end && entry.StartsAt >= end)
                    passedTheEnd = true;
                else
                    entries.Add(entry);
            }

            var pagination = answer.Value.ValueKind == JsonValueKind.Object && answer.Value.TryGetProperty("pagination", out var own) ? own : default;
            after = Text(pagination, "cursor");

            if (passedTheEnd || string.IsNullOrEmpty(after))
                break;
        }

        return TwitchResult<IReadOnlyList<TwitchScheduleEntry>>.Ok(entries);
    }

    private static TwitchResult<TwitchScheduleEntry> OneEntry(TwitchResult<JsonElement> answer)
    {
        if (answer.Failure is { } failure)
            return TwitchResult<TwitchScheduleEntry>.Failed(failure);

        // A 200 with no entry in it is not the answer Twitch documents; the outcome is not known.
        return Segments(answer.Value).FirstOrDefault() is { } entry
            ? TwitchResult<TwitchScheduleEntry>.Ok(entry)
            : TwitchResult<TwitchScheduleEntry>.Failed(new TwitchFailure(TwitchProblem.Other, 200));
    }

    private static IEnumerable<TwitchScheduleEntry> Segments(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("segments", out var segments)
            || segments.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var row in segments.EnumerateArray())
        {
            var id = Text(row, "id");

            if (string.IsNullOrEmpty(id) || Time(row, "start_time") is not { } start || Time(row, "end_time") is not { } end)
                continue;

            var category = row.ValueKind == JsonValueKind.Object && row.TryGetProperty("category", out var own) ? own : default;

            yield return new TwitchScheduleEntry(
                id,
                start,
                end,
                Text(row, "title") ?? string.Empty,
                Time(row, "canceled_until"),
                Text(category, "id"),
                Text(category, "name"),
                row.TryGetProperty("is_recurring", out var recurring) && recurring.ValueKind == JsonValueKind.True);
        }
    }

    private static DateTimeOffset? Time(JsonElement row, string name) =>
        DateTimeOffset.TryParse(Text(row, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
            ? time
            : null;

    private static string Stamp(DateTimeOffset time) =>
        time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string SegmentPath(string broadcasterId, string segmentId) =>
        "schedule/segment?broadcaster_id=" + Uri.EscapeDataString(broadcasterId) + "&id=" + Uri.EscapeDataString(segmentId);

    private static Func<HttpStatusCode, string?, HttpResponseHeaders?, TwitchFailure> Classifier(TwitchScheduleCall call, bool ownerToken) =>
        (status, body, headers) => TwitchErrors.FromSchedule(status, body, headers, call, ownerToken);

    private Task<TwitchResult<JsonElement>> GetAsync(string accessToken, string clientId, string path, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, path, accessToken, clientId, json: null, TwitchErrors.FromApi, ct);

    private async Task<TwitchResult<JsonElement>> SendAsync(
        HttpMethod method,
        string path,
        string accessToken,
        string clientId,
        string? json,
        Func<HttpStatusCode, string?, HttpResponseHeaders?, TwitchFailure> classify,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri(new Uri(ApiAddress), path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("Client-Id", clientId);

        if (json is not null)
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        try
        {
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
                return TwitchResult<JsonElement>.Failed(classify(response.StatusCode, text, response.Headers));

            // A delete answers 204 with no body.
            if (string.IsNullOrWhiteSpace(text))
                return TwitchResult<JsonElement>.Ok(default);

            using var document = JsonDocument.Parse(text);
            return TwitchResult<JsonElement>.Ok(document.RootElement.Clone());
        }
        catch (Exception ex) when (IsNoAnswer(ex, ct))
        {
            return TwitchResult<JsonElement>.Failed(TwitchErrors.NoAnswer());
        }
    }

    private static bool IsNoAnswer(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or JsonException
        || (ex is TaskCanceledException && !ct.IsCancellationRequested);

    private static IEnumerable<JsonElement> Rows(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in data.EnumerateArray())
            {
                if (row.ValueKind == JsonValueKind.Object)
                    yield return row;
            }
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>Registers the Twitch client and the app token keeper.</summary>
public static class TwitchServices
{
    /// <summary>
    /// The named client follows no redirects and uses no proxy: Twitch's hosts are fixed, and the
    /// VRChat egress proxy is for VRChat only. Answers are capped at 1 MB.
    /// </summary>
    public static IServiceCollection AddTwitch(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddHttpClient(TwitchClient.HttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(20);
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                UseCookies = false,
            });

        services.TryAddSingleton<TwitchClient>();
        services.TryAddSingleton<TwitchSignIn>();
        services.TryAddSingleton<TwitchUserSignIn>();

        return services;
    }
}
