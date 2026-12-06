namespace Modbot.Core.Captcha;

/// <summary>What the provider said about one captcha answer.</summary>
public enum CaptchaResult
{
    /// <summary>The person passed.</summary>
    Passed,

    /// <summary>The answer is wrong, too old or already used. The person can try again.</summary>
    BadToken,

    /// <summary>
    /// The check itself did not work: the provider could not be reached or did not give an answer
    /// that can be read. Not the person's fault.
    /// </summary>
    CheckFailed,

    /// <summary>
    /// The check cannot work with the secret key as saved: there is none that can be read, or the
    /// provider refused it. Trying later does not help; somebody has to save the keys again.
    /// </summary>
    KeysRefused,
}

/// <summary>
/// Asks the captcha provider whether the answer the page got is good (join gate captcha step). One
/// provider today, Cloudflare Turnstile.
/// </summary>
public interface ICaptchaCheck
{
    /// <param name="secret">The provider's secret key, unprotected. Never logged.</param>
    /// <param name="token">What the widget on the page handed out. Never logged or kept.</param>
    Task<CaptchaResult> CheckAsync(string secret, string token, CancellationToken ct);
}
