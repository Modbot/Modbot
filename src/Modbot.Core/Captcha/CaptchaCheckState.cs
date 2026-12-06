namespace Modbot.Core.Captcha;

/// <summary>
/// Whether the captcha check itself is working, as the last answer showed it. Whoever asks the
/// provider reports each result; the join gate counts no time against anybody while it is failing
/// (captcha-on-join research §3).
/// </summary>
/// <remarks>
/// Kept in memory, one for the process. A failure is remembered until a later check works, or for
/// <see cref="FailureHolds"/> when nobody tries again: otherwise an outage nobody came back after
/// would stop time for good.
/// </remarks>
public sealed class CaptchaCheckState
{
    /// <summary>How long a failure keeps time from counting when nobody tries again.</summary>
    public static readonly TimeSpan FailureHolds = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private DateTimeOffset? _lastFailureAt;

    /// <summary>When the check last failed, or null once a later one worked.</summary>
    public DateTimeOffset? LastFailureAt
    {
        get
        {
            lock (_gate)
                return _lastFailureAt;
        }
    }

    /// <summary>Takes one result. A wrong answer counts as working: the provider was asked and said so.</summary>
    public void Report(CaptchaResult result, DateTimeOffset now)
    {
        lock (_gate)
            _lastFailureAt = result == CaptchaResult.CheckFailed ? now : null;
    }

    public bool IsFailing(DateTimeOffset now)
        => LastFailureAt is { } at && now - at < FailureHolds;
}
