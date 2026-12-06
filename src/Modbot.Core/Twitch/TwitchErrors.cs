using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Modbot.Core.Twitch;

/// <summary>What went wrong with a call to Twitch, in the few kinds Modbot acts on differently.</summary>
public enum TwitchProblem
{
    /// <summary>The token request was refused: the client id or secret is not Twitch's, or was reset.</summary>
    CredentialsRefused,

    /// <summary>The access token was not accepted (401). A new one is asked for once.</summary>
    Unauthorized,

    /// <summary>
    /// A rate limit (429). Never retried; every call stops until Twitch's <c>Ratelimit-Reset</c>
    /// (CLAUDE.md: never retry a 429).
    /// </summary>
    Limited,

    /// <summary>No answer, or a 5xx: the outcome of the call is not known.</summary>
    Unavailable,

    /// <summary>
    /// The channel owner's sign-in is gone or unusable: nobody is signed in, the refresh token was
    /// refused (a password change or a disconnect), or the token lacks the schedule scope. Only a new
    /// Sign in to Twitch mends it.
    /// </summary>
    SignInAgain,

    /// <summary>Anything else Twitch refused (a login with characters Twitch will not take, say), held with Twitch's own words.</summary>
    Other,

    /// <summary>A single (non-repeating) schedule entry was refused: only Affiliates and Partners may add them (403).</summary>
    AffiliatesOnly,

    /// <summary>Twitch refused the entry's title, most likely at AutoMod (400).</summary>
    TitleRefused,

    /// <summary>The entry overlaps another on the schedule (400).</summary>
    Overlap,

    /// <summary>The schedule holds the most entries Twitch allows, 365 (400).</summary>
    ScheduleFull,

    /// <summary>Twitch cannot change one date of a weekly entry, only the whole series (400).</summary>
    WeeklyDate,

    /// <summary>Twitch has no entry by that id (404): it was removed on Twitch.</summary>
    NotFound,
}

/// <summary>Which schedule call failed; Twitch's refusals mean different things for each.</summary>
public enum TwitchScheduleCall
{
    /// <summary>Get Schedule or Search Categories.</summary>
    Read,

    /// <summary>Create Schedule Segment.</summary>
    Create,

    /// <summary>Update Schedule Segment, a cancel included.</summary>
    Change,

    /// <summary>Delete Schedule Segment.</summary>
    Remove,
}

/// <summary>One refusal from Twitch.</summary>
/// <param name="Status">The HTTP status, or 0 when no answer arrived.</param>
/// <param name="Message">Twitch's own sentence (<c>message</c>), when it gave one.</param>
/// <param name="ResetAt">
/// When Twitch says the bucket is full again: its <c>Ratelimit-Reset</c>, a Unix time in seconds.
/// Null when it sent none or one that does not read as a time.
/// </param>
public sealed record TwitchFailure(
    TwitchProblem Problem,
    int Status,
    string? Message = null,
    DateTimeOffset? ResetAt = null)
{
    /// <summary>Whether this failure stops every call to Twitch for a while.</summary>
    public bool IsALimit => Problem == TwitchProblem.Limited;
}

/// <summary>A value from Twitch, or why there is none.</summary>
public readonly record struct TwitchResult<T>(T? Value, TwitchFailure? Failure)
{
    public static TwitchResult<T> Ok(T value) => new(value, null);

    public static TwitchResult<T> Failed(TwitchFailure failure) => new(default, failure);
}

/// <summary>
/// Sorts Twitch's answers into <see cref="TwitchProblem"/>s, works out how long a rate limit stops
/// Modbot, and says each in a plain sentence (Twitch design).
/// </summary>
/// <remarks>
/// Twitch answers <c>{"error":"Unauthorized","status":401,"message":"Invalid OAuth token"}</c>, and the
/// token endpoint <c>{"status":400,"message":"invalid client"}</c>. Both are read here, and nothing
/// else in Modbot looks at Twitch's error bodies.
/// </remarks>
public static class TwitchErrors
{
    /// <summary>How long Modbot stops after a rate limit when Twitch names no time.</summary>
    public static readonly TimeSpan LimitStop = TimeSpan.FromMinutes(15);

    /// <summary>The shortest stop after a rate limit, whatever Twitch's reset says.</summary>
    public static readonly TimeSpan LeastStop = TimeSpan.FromMinutes(1);

    /// <summary>The longest stop after a rate limit: a reset further off than this is not believed.</summary>
    public static readonly TimeSpan MostStop = TimeSpan.FromHours(24);

    public const string CredentialsNotAccepted = "Twitch did not accept the client id and secret.";
    public const string TokenNotAccepted = "Twitch did not accept the sign-in.";
    public const string Limiting = "Twitch is limiting Modbot.";
    public const string DidNotAnswer = "Twitch did not answer.";
    public const string ChannelNotFound = "Twitch has no channel with that name.";
    public const string SignInAgain = "Sign in to Twitch again.";
    public const string AffiliatesOnly = "Twitch only takes single entries from Affiliates and Partners.";
    public const string TitleRefused = "Twitch refused the title.";
    public const string Overlaps = "This overlaps another entry on your schedule.";
    public const string ScheduleFull = "Your schedule is full (365 entries).";
    public const string WeeklyDate = "Twitch can't change one date of a weekly entry.";
    public const string NotOnTwitch = "That entry is no longer on Twitch.";

    /// <summary>Classifies a Helix API answer that was not a success.</summary>
    public static TwitchFailure FromApi(HttpStatusCode status, string? body, HttpResponseHeaders? headers = null)
    {
        var code = (int)status;
        var message = ReadMessage(body);
        var reset = ResetOf(headers);

        var problem = code switch
        {
            401 => TwitchProblem.Unauthorized,
            429 => TwitchProblem.Limited,
            >= 500 => TwitchProblem.Unavailable,
            _ => TwitchProblem.Other,
        };

        return new TwitchFailure(problem, code, message, reset);
    }

    /// <summary>Classifies a token endpoint answer that was not a success.</summary>
    public static TwitchFailure FromToken(HttpStatusCode status, string? body, HttpResponseHeaders? headers = null)
    {
        var code = (int)status;
        var message = ReadMessage(body);
        var reset = ResetOf(headers);

        if (code == 429)
            return new TwitchFailure(TwitchProblem.Limited, code, message, reset);

        if (code >= 500)
            return new TwitchFailure(TwitchProblem.Unavailable, code, message, reset);

        // 400 "invalid client", 403 "invalid client secret": the id or the secret is wrong.
        if (code is 400 or 401 or 403)
            return new TwitchFailure(TwitchProblem.CredentialsRefused, code, message, reset);

        return new TwitchFailure(TwitchProblem.Other, code, message, reset);
    }

    /// <summary>
    /// Classifies a refresh that was not a success. Twitch answers 401, or 400 "Invalid refresh token",
    /// when the owner changed their password or disconnected the app: that is
    /// <see cref="TwitchProblem.SignInAgain"/>, not a wrong client secret.
    /// </summary>
    public static TwitchFailure FromRefresh(HttpStatusCode status, string? body, HttpResponseHeaders? headers = null)
    {
        var code = (int)status;
        var message = ReadMessage(body);

        if (code == 401
            || (code == 400 && message?.Contains("refresh token", StringComparison.OrdinalIgnoreCase) == true))
        {
            return new TwitchFailure(TwitchProblem.SignInAgain, code, message);
        }

        return FromToken(status, body, headers);
    }

    /// <summary>
    /// Classifies a schedule call that was not a success. A 401 on the owner's token is
    /// <see cref="TwitchProblem.SignInAgain"/> (the token is renewed before it ends, so a 401 means the owner
    /// disconnected the app or changed the password); on an app token it is
    /// <see cref="TwitchProblem.Unauthorized"/>. A 429 and a 5xx sort as in <see cref="FromApi"/>.
    /// </summary>
    /// <remarks>
    /// The 400 sorting reads Twitch's <c>message</c> for a word (overlap, AutoMod or title, full or 365,
    /// recurring). Those words come from the schedule reference's list of refusals, not from a real channel's
    /// answers: NOT CONFIRMED on a real channel (plan §3). A 400 with none of them stays
    /// <see cref="TwitchProblem.Other"/> with Twitch's own words.
    /// </remarks>
    public static TwitchFailure FromSchedule(
        HttpStatusCode status, string? body, HttpResponseHeaders? headers, TwitchScheduleCall call, bool ownerToken)
    {
        var code = (int)status;
        var message = ReadMessage(body);
        var reset = ResetOf(headers);

        var problem = code switch
        {
            401 => ownerToken ? TwitchProblem.SignInAgain : TwitchProblem.Unauthorized,
            429 => TwitchProblem.Limited,
            >= 500 => TwitchProblem.Unavailable,
            403 when call == TwitchScheduleCall.Create => TwitchProblem.AffiliatesOnly,
            404 when call is TwitchScheduleCall.Change or TwitchScheduleCall.Remove => TwitchProblem.NotFound,
            400 => SortBadRequest(message, call),
            _ => TwitchProblem.Other,
        };

        return new TwitchFailure(problem, code, message, reset);
    }

    private static TwitchProblem SortBadRequest(string? message, TwitchScheduleCall call)
    {
        if (string.IsNullOrEmpty(message))
            return TwitchProblem.Other;

        bool Has(string word) => message.Contains(word, StringComparison.OrdinalIgnoreCase);

        if (call == TwitchScheduleCall.Change && Has("recurring"))
            return TwitchProblem.WeeklyDate;

        if (Has("overlap"))
            return TwitchProblem.Overlap;

        if (Has("automod") || Has("title"))
            return TwitchProblem.TitleRefused;

        if (Has("365") || Has("full"))
            return TwitchProblem.ScheduleFull;

        return TwitchProblem.Other;
    }

    /// <summary>A call that got no answer at all: a timeout or a dropped connection.</summary>
    public static TwitchFailure NoAnswer() => new(TwitchProblem.Unavailable, 0);

    /// <summary>
    /// When a rate limit stops lifting: Twitch's <c>Ratelimit-Reset</c> when it names a time, held to
    /// between a minute and a day from <paramref name="now"/>; otherwise 15 minutes from it.
    /// </summary>
    public static DateTimeOffset StopUntil(TwitchFailure failure, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(failure);

        if (failure.ResetAt is not { } reset)
            return now + LimitStop;

        var wait = reset - now;

        if (wait < LeastStop)
            wait = LeastStop;
        else if (wait > MostStop)
            wait = MostStop;

        return now + wait;
    }

    /// <summary>The sentence an operator reads for a failure.</summary>
    public static string Sentence(TwitchFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        return failure.Problem switch
        {
            TwitchProblem.CredentialsRefused => CredentialsNotAccepted,
            TwitchProblem.Unauthorized => TokenNotAccepted,
            TwitchProblem.Limited => Limiting,
            TwitchProblem.Unavailable => DidNotAnswer,
            TwitchProblem.SignInAgain => SignInAgain,
            TwitchProblem.AffiliatesOnly => AffiliatesOnly,
            TwitchProblem.TitleRefused => TitleRefused,
            TwitchProblem.Overlap => Overlaps,
            TwitchProblem.ScheduleFull => ScheduleFull,
            TwitchProblem.WeeklyDate => WeeklyDate,
            TwitchProblem.NotFound => NotOnTwitch,
            _ => OwnWords(failure),
        };
    }

    /// <summary>
    /// The sentence for a failure with the time a rate limit lifts in it: "Twitch is limiting Modbot; trying
    /// again at 14:05 UTC." Anything else reads as <see cref="Sentence(TwitchFailure)"/>. The caller passes
    /// <paramref name="now"/> from <c>IModbotClock</c>; nothing here reads the clock.
    /// </summary>
    public static string Sentence(TwitchFailure failure, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(failure);

        return failure.IsALimit ? LimitingUntil(StopUntil(failure, now)) : Sentence(failure);
    }

    /// <summary>"Twitch is limiting Modbot; trying again at 14:05 UTC."</summary>
    public static string LimitingUntil(DateTimeOffset until) =>
        $"Twitch is limiting Modbot; trying again at {until.ToUniversalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)} UTC.";

    /// <summary>Twitch's own sentence, or the status it answered with when it gave none.</summary>
    public static string OwnWords(TwitchFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        if (string.IsNullOrWhiteSpace(failure.Message))
            return $"Twitch answered {failure.Status}.";

        var text = failure.Message.Trim();
        return text.Length <= 300 ? text : text[..300];
    }

    private static DateTimeOffset? ResetOf(HttpResponseHeaders? headers)
    {
        if (headers is null || !headers.TryGetValues("Ratelimit-Reset", out var values))
            return null;

        foreach (var value in values)
        {
            if (long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
                && seconds is > 0 and < 253_402_300_799)
            {
                return DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
        }

        return null;
    }

    private static string? ReadMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String
                    ? message.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
