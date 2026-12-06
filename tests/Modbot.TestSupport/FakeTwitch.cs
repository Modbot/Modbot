using System.Net;
using System.Text;
using System.Text.Json;

namespace Modbot.TestSupport;

/// <summary>
/// Twitch's token endpoint and API, answered from a script: the client credentials grant, Get Users
/// and Get Streams. Records every request with its method, address, headers and form body, so a test
/// can check exactly what was sent, and what was not.
/// </summary>
/// <remarks>
/// Any request it has no answer for is a 500 and is still recorded, so a test that expects "only
/// these calls" sees the stray one. A rate limit answers 429 with a <c>Ratelimit-Reset</c> Unix time
/// and is counted in <see cref="LimitedRequests"/>, so a test can show it was not sent again.
/// </remarks>
public sealed class FakeTwitch : HttpMessageHandler
{
    public const string ClientId = "abcdefghij0123456789klmnopqrst";
    public const string ClientSecret = "secret0123456789abcdefghijklmn";
    public const string Login = "ourgroup";
    public const string ChannelId = "141981764";
    public const string DisplayName = "OurGroup";

    private int _tokens;

    public List<Recorded> Requests { get; } = [];

    /// <summary>The token endpoint's answer. 200 gives a token.</summary>
    public HttpStatusCode TokenStatus { get; set; } = HttpStatusCode.OK;

    public string TokenError { get; set; } = """{"status":400,"message":"invalid client"}""";

    /// <summary>How many tokens were handed out. Each is <c>token-1</c>, <c>token-2</c> and so on.</summary>
    public int TokensMade => _tokens;

    /// <summary>The token a call must carry. Null means the latest one made.</summary>
    public string? AcceptedToken { get; set; }

    /// <summary>The next API call answers 401 once, as an expired or revoked token does.</summary>
    public bool RefuseTokenOnce { get; set; }

    /// <summary>The channel Get Users knows. Null means Twitch has no channel by that login.</summary>
    public bool ChannelExists { get; set; } = true;

    /// <summary>The stream Get Streams gives. Null means the channel is not live.</summary>
    public FakeStream? Live { get; set; }

    /// <summary>Every API call answers this instead, when set (a 429, a 500, a 403).</summary>
    public HttpStatusCode? ApiStatus { get; set; }

    /// <summary>A <c>Ratelimit-Reset</c> Unix time sent with a 429. Null sends none.</summary>
    public long? ResetAt { get; set; }

    /// <summary>How many calls were answered 429.</summary>
    public int LimitedRequests { get; private set; }

    /// <summary>The code the owner's browser comes back with. The only one the token endpoint trades.</summary>
    public const string OwnerCode = "owner-code-1";

    public const string ScheduleScope = "channel:manage:schedule";

    private int _userTokens;

    /// <summary>The scopes the owner's tokens carry, as Twitch's <c>scope</c> array.</summary>
    public string[] GrantedScopes { get; set; } = [ScheduleScope];

    /// <summary>The account the owner signed in as. Defaults to the channel.</summary>
    public string OwnerId { get; set; } = ChannelId;

    public string OwnerLogin { get; set; } = Login;

    /// <summary>Twitch's <c>broadcaster_type</c> for the owner: empty, <c>affiliate</c> or <c>partner</c>.</summary>
    public string OwnerKind { get; set; } = "affiliate";

    /// <summary>Seconds an owner access token lasts, as <c>expires_in</c>.</summary>
    public int UserTokenSeconds { get; set; } = 14400;

    /// <summary>How many pairs of owner tokens were made. Access <c>user-access-N</c>, refresh <c>user-refresh-N</c>.</summary>
    public int UserTokensMade => _userTokens;

    /// <summary>The owner access token the API takes. Null means the latest one made.</summary>
    public string? AcceptedUserToken { get; set; }

    /// <summary>The owner refresh token Twitch has not spent yet: the latest one made.</summary>
    public string CurrentRefreshToken => "user-refresh-" + _userTokens;

    /// <summary>The refresh grant answers this instead, when set (401, 400 or 429).</summary>
    public HttpStatusCode? RefreshStatus { get; set; }

    public string RefreshError { get; set; } = """{"status":401,"message":"Invalid refresh token"}""";

    /// <summary>A <c>Ratelimit-Reset</c> Unix time sent with a 429 from the token endpoint. Null sends none.</summary>
    public long? RefreshResetAt { get; set; }

    /// <summary>How many refresh grants were sent, answered or not.</summary>
    public int RefreshRequests { get; private set; }

    /// <summary>What Get Schedule answers: 200, or 404 for a channel with no schedule yet.</summary>
    public HttpStatusCode ScheduleStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>The entries on the channel's schedule, which Get Schedule gives and the write calls change.</summary>
    public List<FakeSegment> Segments { get; } = [];

    /// <summary>Twitch's limit on entries in a schedule.</summary>
    public int MostSegments { get; set; } = 365;

    /// <summary>A title holding this text fails AutoMod (400). Null refuses none.</summary>
    public string? RefusedTitleText { get; set; }

    /// <summary>The categories Search Categories knows.</summary>
    public List<FakeCategory> Categories { get; } =
    [
        new("509658", "Just Chatting"),
        new("509660", "VRChat"),
        new("512980", "Virtual Reality Games"),
    ];

    private int _segmentsMade;

    /// <summary>
    /// One schedule entry. A weekly entry is kept as its first date only: the fake does not repeat it.
    /// <see cref="CanceledUntil"/> is a guess: the end for a single entry, a week on for a weekly one.
    /// </summary>
    public sealed record FakeSegment(
        string Id,
        DateTimeOffset StartsAt,
        int Minutes,
        string Title,
        string? CategoryId,
        bool IsRecurring,
        DateTimeOffset? CanceledUntil = null);

    public sealed record FakeCategory(string Id, string Name);

    public sealed record FakeStream(
        string Id,
        DateTimeOffset StartedAt,
        string Title = "Movie night in VRChat",
        string Category = "VRChat",
        int Viewers = 12,
        string Type = "live");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var uri = request.RequestUri!;

        Requests.Add(new Recorded(
            request.Method,
            uri,
            Form(body),
            request.Headers.Authorization?.ToString(),
            request.Headers.TryGetValues("Client-Id", out var ids) ? ids.FirstOrDefault() : null,
            body));

        if (request.Method == HttpMethod.Post && uri.Host == "id.twitch.tv" && uri.AbsolutePath == "/oauth2/token")
        {
            var form = Form(body);

            var grant = form.GetValueOrDefault("grant_type");

            if (grant == "refresh_token")
                return Refresh(form);

            if (grant == "authorization_code")
                return Exchange(form);

            if (TokenStatus != HttpStatusCode.OK)
                return Json(TokenStatus, TokenError);

            if (form.GetValueOrDefault("client_id") != ClientId
                || form.GetValueOrDefault("client_secret") != ClientSecret
                || form.GetValueOrDefault("grant_type") != "client_credentials")
            {
                return Json(HttpStatusCode.BadRequest, TokenError);
            }

            _tokens++;
            return Json(HttpStatusCode.OK, $$"""{"access_token":"token-{{_tokens}}","expires_in":5011271,"token_type":"bearer"}""");
        }

        if (uri.Host == "api.twitch.tv" && uri.AbsolutePath.StartsWith("/helix/", StringComparison.Ordinal))
        {
            if (RefuseTokenOnce)
            {
                RefuseTokenOnce = false;
                return Json(HttpStatusCode.Unauthorized, """{"error":"Unauthorized","status":401,"message":"Invalid OAuth token"}""");
            }

            var bearer = request.Headers.Authorization?.Parameter;
            var ownerCall = bearer is not null && bearer.StartsWith("user-access-", StringComparison.Ordinal);

            var expected = "Bearer " + (ownerCall
                ? AcceptedUserToken ?? "user-access-" + _userTokens
                : AcceptedToken ?? "token-" + _tokens);
            if (request.Headers.Authorization?.ToString() != expected
                || !request.Headers.TryGetValues("Client-Id", out var sent)
                || sent.FirstOrDefault() != ClientId)
            {
                return Json(HttpStatusCode.Unauthorized, """{"error":"Unauthorized","status":401,"message":"Invalid OAuth token"}""");
            }

            if (ApiStatus is { } status)
            {
                if (status == HttpStatusCode.TooManyRequests)
                    LimitedRequests++;

                var response = Json(status, $$"""{"error":"Error","status":{{(int)status}},"message":"Scripted."}""");

                if (ResetAt is { } reset)
                    response.Headers.Add("Ratelimit-Reset", reset.ToString(System.Globalization.CultureInfo.InvariantCulture));

                return response;
            }

            var query = Query(uri);

            // Get Schedule takes an app or an owner's token.
            if (uri.AbsolutePath == "/helix/schedule" && request.Method == HttpMethod.Get)
            {
                return ScheduleStatus == HttpStatusCode.OK
                    ? ReadSchedule(uri, query)
                    : Json(ScheduleStatus, """{"error":"Not Found","status":404,"message":"The broadcaster has not set up a schedule."}""");
            }

            // Every schedule write takes the owner's token only.
            if (uri.AbsolutePath == "/helix/schedule/segment")
            {
                return ownerCall
                    ? WriteSegment(request.Method, query, body)
                    : Json(HttpStatusCode.Unauthorized, """{"error":"Unauthorized","status":401,"message":"Missing user token"}""");
            }

            if (uri.AbsolutePath == "/helix/search/categories" && request.Method == HttpMethod.Get)
            {
                var text = query.GetValueOrDefault("query") ?? string.Empty;
                var most = int.TryParse(query.GetValueOrDefault("first"), out var asked) ? Math.Clamp(asked, 1, 100) : 20;

                var matches = Categories
                    .Where(category => category.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                    .Take(most)
                    .Select(category => new { id = category.Id, name = category.Name, box_art_url = string.Empty })
                    .ToArray();

                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { data = matches }));
            }

            if (uri.AbsolutePath == "/helix/users" && !query.ContainsKey("login"))
            {
                // No login: the account the token belongs to. Only an owner's token has one.
                if (!ownerCall)
                    return Json(HttpStatusCode.BadRequest, """{"error":"Bad Request","status":400,"message":"Missing required parameter"}""");

                object[] own = [new { id = OwnerId, login = OwnerLogin, display_name = OwnerLogin, broadcaster_type = OwnerKind }];
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { data = own }));
            }

            if (uri.AbsolutePath == "/helix/users")
            {
                object[] data = ChannelExists && query.GetValueOrDefault("login") == Login
                    ? [new { id = ChannelId, login = Login, display_name = DisplayName, broadcaster_type = string.Empty }]
                    : [];

                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { data }));
            }

            if (uri.AbsolutePath == "/helix/streams")
            {
                object[] rows = Live is { } live && query.GetValueOrDefault("user_id") == ChannelId
                    ?
                    [
                        new
                        {
                            id = live.Id,
                            user_id = ChannelId,
                            user_login = Login,
                            game_name = live.Category,
                            type = live.Type,
                            title = live.Title,
                            viewer_count = live.Viewers,
                            started_at = live.StartedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
                        },
                    ]
                    : [];

                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { data = rows }));
            }
        }

        return new HttpResponseMessage(HttpStatusCode.InternalServerError);
    }

    private HttpResponseMessage ReadSchedule(Uri uri, Dictionary<string, string> query)
    {
        var ids = Many(uri, "id");
        var from = DateTimeOffset.TryParse(query.GetValueOrDefault("start_time"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var start)
            ? start
            : (DateTimeOffset?)null;

        var wanted = Segments
            .Where(segment => ids.Count == 0 || ids.Contains(segment.Id))
            .Where(segment => from is null || segment.StartsAt >= from)
            .OrderBy(segment => segment.StartsAt)
            .ToList();

        // A page is 25 at most; the cursor is how many were already given.
        var size = int.TryParse(query.GetValueOrDefault("first"), out var asked) ? Math.Clamp(asked, 1, 25) : 20;
        var skip = query.GetValueOrDefault("after") is { } after && after.StartsWith('c') && int.TryParse(after[1..], out var done) ? done : 0;
        var page = wanted.Skip(skip).Take(size).ToList();

        var more = skip + page.Count < wanted.Count;

        return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new
        {
            data = new
            {
                segments = page.Select(SegmentJson).ToArray(),
                broadcaster_id = ChannelId,
                broadcaster_login = Login,
            },
            pagination = new { cursor = more ? "c" + (skip + page.Count) : null },
        }));
    }

    /// <summary>
    /// Create, update and delete one schedule entry, with Twitch's documented refusals: 403 for a single entry
    /// from a channel that is not an Affiliate or Partner, 400 for an overlap, AutoMod, a bad length, a title
    /// that is too long, a full schedule or a new start on a weekly entry, 404 for an id it has not got. The
    /// wording of the 400s is a guess from the reference; Twitch's real words are not confirmed (plan §3).
    /// </summary>
    private HttpResponseMessage WriteSegment(HttpMethod method, Dictionary<string, string> query, string? body)
    {
        if (query.GetValueOrDefault("broadcaster_id") != OwnerId)
            return Refuse(HttpStatusCode.BadRequest, "The broadcaster ID must match the user ID found in the request's OAuth token.");

        var canSendSingles = OwnerKind is "affiliate" or "partner";

        if (method == HttpMethod.Post)
        {
            var parts = ReadBody(body);
            var recurring = parts.TryGetValue("is_recurring", out var flag) && flag.ValueKind == JsonValueKind.True;

            if (!recurring && !canSendSingles)
                return Refuse(HttpStatusCode.Forbidden, "Only partners and affiliates may add non-recurring broadcast segments.");

            if (!parts.TryGetValue("start_time", out var startText)
                || !DateTimeOffset.TryParse(startText.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var starts))
            {
                return Refuse(HttpStatusCode.BadRequest, "The start_time is missing or is not a time.");
            }

            var minutes = parts.TryGetValue("duration", out var length) && int.TryParse(length.GetString(), out var asked) ? asked : 0;
            var title = parts.TryGetValue("title", out var named) ? named.GetString() ?? string.Empty : string.Empty;

            var refusal = CheckLength(minutes) ?? CheckTitle(title) ?? CheckOverlap(starts, minutes, null)
                ?? (Segments.Count >= MostSegments ? Refuse(HttpStatusCode.BadRequest, "The schedule is full.") : null);

            if (refusal is not null)
                return refusal;

            var made = new FakeSegment(
                "segment-" + ++_segmentsMade,
                starts,
                minutes,
                title,
                parts.TryGetValue("category_id", out var category) ? category.GetString() : null,
                recurring);

            Segments.Add(made);

            return OneSegment(made);
        }

        var segment = Segments.FirstOrDefault(one => one.Id == query.GetValueOrDefault("id"));

        if (segment is null)
            return Refuse(HttpStatusCode.NotFound, "The segment was not found.");

        if (method == HttpMethod.Delete)
        {
            Segments.Remove(segment);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (method != HttpMethod.Patch)
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);

        var change = ReadBody(body);
        var changed = segment;

        if (change.TryGetValue("start_time", out var newStart))
        {
            if (segment.IsRecurring)
                return Refuse(HttpStatusCode.BadRequest, "Cannot change the start_time of a recurring segment.");

            if (!canSendSingles)
                return Refuse(HttpStatusCode.Forbidden, "Only partners and affiliates may change the start_time.");

            if (DateTimeOffset.TryParse(newStart.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var moved))
                changed = changed with { StartsAt = moved };
        }

        if (change.TryGetValue("duration", out var newLength) && int.TryParse(newLength.GetString(), out var newMinutes))
            changed = changed with { Minutes = newMinutes };

        if (change.TryGetValue("title", out var newTitle))
            changed = changed with { Title = newTitle.GetString() ?? string.Empty };

        if (change.TryGetValue("category_id", out var newCategory))
            changed = changed with { CategoryId = string.IsNullOrEmpty(newCategory.GetString()) ? null : newCategory.GetString() };

        if (change.TryGetValue("is_canceled", out var cancel))
        {
            changed = changed with
            {
                CanceledUntil = cancel.ValueKind != JsonValueKind.True
                    ? null
                    : segment.IsRecurring ? segment.StartsAt.AddDays(7) : segment.StartsAt.AddMinutes(segment.Minutes),
            };
        }

        var refused = CheckLength(changed.Minutes) ?? CheckTitle(changed.Title) ?? CheckOverlap(changed.StartsAt, changed.Minutes, segment.Id);

        if (refused is not null)
            return refused;

        Segments[Segments.IndexOf(segment)] = changed;

        return OneSegment(changed);
    }

    private HttpResponseMessage? CheckLength(int minutes) =>
        minutes is < 30 or > 1380 ? Refuse(HttpStatusCode.BadRequest, "The duration must be between 30 and 1380 minutes.") : null;

    private HttpResponseMessage? CheckTitle(string title) =>
        title.Length > 140 ? Refuse(HttpStatusCode.BadRequest, "The title is too long.")
        : RefusedTitleText is { } text && title.Contains(text, StringComparison.OrdinalIgnoreCase) ? Refuse(HttpStatusCode.BadRequest, "The title failed AutoMod.")
        : null;

    private HttpResponseMessage? CheckOverlap(DateTimeOffset starts, int minutes, string? except) =>
        Segments.Any(one => one.Id != except && one.StartsAt < starts.AddMinutes(minutes) && starts < one.StartsAt.AddMinutes(one.Minutes))
            ? Refuse(HttpStatusCode.BadRequest, "The segment overlaps with an existing segment.")
            : null;

    private HttpResponseMessage OneSegment(FakeSegment segment) =>
        Json(HttpStatusCode.OK, JsonSerializer.Serialize(new
        {
            data = new
            {
                segments = new[] { SegmentJson(segment) },
                broadcaster_id = ChannelId,
                broadcaster_login = Login,
            },
        }));

    private object SegmentJson(FakeSegment segment) => new
    {
        id = segment.Id,
        start_time = Stamp(segment.StartsAt),
        end_time = Stamp(segment.StartsAt.AddMinutes(segment.Minutes)),
        title = segment.Title,
        canceled_until = segment.CanceledUntil is { } until ? Stamp(until) : null,
        category = segment.CategoryId is { } id
            ? new { id, name = Categories.FirstOrDefault(one => one.Id == id)?.Name ?? "Unknown" }
            : null,
        is_recurring = segment.IsRecurring,
    };

    private static string Stamp(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    private static HttpResponseMessage Refuse(HttpStatusCode status, string message) =>
        Json(status, JsonSerializer.Serialize(new { error = status.ToString(), status = (int)status, message }));

    private static Dictionary<string, JsonElement> ReadBody(string? body)
    {
        var parts = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(body))
            return parts;

        using var document = JsonDocument.Parse(body);

        foreach (var property in document.RootElement.EnumerateObject())
            parts[property.Name] = property.Value.Clone();

        return parts;
    }

    private static List<string> Many(Uri uri, string name)
    {
        var values = new List<string>();

        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);

            if (Uri.UnescapeDataString(parts[0]) == name && parts.Length > 1)
                values.Add(Uri.UnescapeDataString(parts[1]));
        }

        return values;
    }

    private HttpResponseMessage Exchange(Dictionary<string, string> form)
    {
        if (form.GetValueOrDefault("client_id") != ClientId
            || form.GetValueOrDefault("client_secret") != ClientSecret
            || form.GetValueOrDefault("code") != OwnerCode
            || string.IsNullOrEmpty(form.GetValueOrDefault("redirect_uri")))
        {
            return Json(HttpStatusCode.BadRequest, """{"status":400,"message":"Invalid authorization code"}""");
        }

        return OwnerTokens();
    }

    private HttpResponseMessage Refresh(Dictionary<string, string> form)
    {
        RefreshRequests++;

        if (RefreshStatus is { } status)
        {
            if (status == HttpStatusCode.TooManyRequests)
                LimitedRequests++;

            var scripted = Json(status, RefreshError);

            if (RefreshResetAt is { } reset)
                scripted.Headers.Add("Ratelimit-Reset", reset.ToString(System.Globalization.CultureInfo.InvariantCulture));

            return scripted;
        }

        // A refresh token is good once: the old one is spent as soon as the new pair is made.
        if (form.GetValueOrDefault("client_id") != ClientId
            || form.GetValueOrDefault("client_secret") != ClientSecret
            || _userTokens == 0
            || form.GetValueOrDefault("refresh_token") != CurrentRefreshToken)
        {
            return Json(HttpStatusCode.BadRequest, """{"status":400,"message":"Invalid refresh token"}""");
        }

        return OwnerTokens();
    }

    private HttpResponseMessage OwnerTokens()
    {
        _userTokens++;

        return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new
        {
            access_token = "user-access-" + _userTokens,
            refresh_token = "user-refresh-" + _userTokens,
            expires_in = UserTokenSeconds,
            scope = GrantedScopes,
            token_type = "bearer",
        }));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static Dictionary<string, string> Query(Uri uri)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            values[Uri.UnescapeDataString(parts[0])] = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
        }

        return values;
    }

    private static Dictionary<string, string> Form(string? body)
    {
        var form = new Dictionary<string, string>(StringComparer.Ordinal);

        if (string.IsNullOrEmpty(body))
            return form;

        foreach (var pair in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            form[Uri.UnescapeDataString(parts[0].Replace('+', ' '))] =
                parts.Length > 1 ? Uri.UnescapeDataString(parts[1].Replace('+', ' ')) : string.Empty;
        }

        return form;
    }

    public sealed record Recorded(HttpMethod Method, Uri Uri, Dictionary<string, string> Form, string? Authorization, string? ClientId, string? Body = null);
}
