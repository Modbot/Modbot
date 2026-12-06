namespace Modbot.Core.Captcha;

/// <summary>
/// Whether the captcha check itself is working, as the last answer showed it. Whoever asks the
/// provider reports each result; the join gate counts no time against anybody while it is failing
/// (captcha-on-join research §3).
/// </summary>
/// <remarks>
/// Kept in memory, one for the process. A failure is remembered until a later check works, until the
/// captcha's keys or step are changed, or for <see cref="FailureHolds"/> when nobody tries again: otherwise
/// an outage nobody came back after would stop time for good. A refused secret key does not pass by
/// itself, so that one is not forgotten with time.
/// </remarks>
public sealed class CaptchaCheckState
{
    /// <summary>How long a failure keeps time from counting when nobody tries again.</summary>
    public static readonly TimeSpan FailureHolds = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private DateTimeOffset? _lastFailureAt;
    private bool _keysRefused;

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
        {
            if (result is CaptchaResult.CheckFailed or CaptchaResult.KeysRefused)
            {
                _lastFailureAt = now;

                // A later failure of another kind says nothing about the key: it stays refused.
                _keysRefused |= result == CaptchaResult.KeysRefused;
            }
            else
            {
                _lastFailureAt = null;
                _keysRefused = false;
            }
        }
    }

    /// <summary>Forgets a failure: the captcha's keys or step were changed, so what failed may be gone.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _lastFailureAt = null;
            _keysRefused = false;
        }
    }

    public bool IsFailing(DateTimeOffset now)
    {
        lock (_gate)
            return _lastFailureAt is { } at && (_keysRefused || now - at < FailureHolds);
    }
}
