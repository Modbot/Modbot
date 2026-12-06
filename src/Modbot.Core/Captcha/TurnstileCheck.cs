using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Modbot.Core.Captcha;

/// <summary>
/// Cloudflare Turnstile's server check.
/// </summary>
/// <remarks>
/// <para>
/// A token lives 300 seconds and Cloudflare takes it once. The member's address is not sent: Modbot
/// does not keep it or pass it on.
/// </para>
/// <para>
/// One request and no second try, a 429 included. Neither the secret nor the token is ever logged;
/// only the status and Cloudflare's own error codes are.
/// </para>
/// </remarks>
public sealed class TurnstileCheck(IHttpClientFactory clients, ILogger<TurnstileCheck> log) : ICaptchaCheck
{
    public const string HttpClientName = "turnstile";

    public const string Address = "https://challenges.cloudflare.com/turnstile/v0/siteverify";

    /// <summary>The longest token Cloudflare hands out.</summary>
    public const int MaxTokenLength = 2048;

    /// <summary>The error codes that say the token, and nothing else, was no good.</summary>
    private static readonly string[] TokenErrors =
        ["invalid-input-response", "missing-input-response", "timeout-or-duplicate"];

    /// <summary>The error codes that say the check could not be made at all.</summary>
    private static readonly string[] CheckErrors =
        ["missing-input-secret", "invalid-input-secret", "bad-request", "internal-error"];

    /// <summary>Those of <see cref="CheckErrors"/> that say the secret key itself is refused.</summary>
    private static readonly string[] SecretErrors = ["missing-input-secret", "invalid-input-secret"];

    public async Task<CaptchaResult> CheckAsync(string secret, string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(secret))
            return CaptchaResult.KeysRefused;

        if (string.IsNullOrWhiteSpace(token) || token.Length > MaxTokenLength)
            return CaptchaResult.BadToken;

        try
        {
            using var client = clients.CreateClient(HttpClientName);
            using var form = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("secret", secret),
                new KeyValuePair<string, string>("response", token),
            ]);

            using var response = await client.PostAsync(new Uri(Address), form, ct);

            var result = Read(await response.Content.ReadAsStringAsync(ct));

            if (response.IsSuccessStatusCode)
                return result;

            // A refused secret comes with status 400, so the body is read before the status counts.
            log.LogWarning("Turnstile check failed: Cloudflare answered {Status}.", (int)response.StatusCode);
            return result == CaptchaResult.KeysRefused ? result : CaptchaResult.CheckFailed;
        }
        catch (HttpRequestException e)
        {
            log.LogWarning("Turnstile check failed: no answer from Cloudflare ({Error}).", e.HttpRequestError);
            return CaptchaResult.CheckFailed;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Turnstile check failed: Cloudflare did not answer in time.");
            return CaptchaResult.CheckFailed;
        }
    }

    private CaptchaResult Read(string body)
    {
        bool success;
        var codes = new List<string>();

        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("success", out var passed)
                || passed.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                log.LogWarning("Turnstile check failed: Cloudflare's answer could not be read.");
                return CaptchaResult.CheckFailed;
            }

            success = passed.GetBoolean();

            if (root.TryGetProperty("error-codes", out var errors) && errors.ValueKind == JsonValueKind.Array)
            {
                codes.AddRange(errors.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.String)
                    .Select(e => e.GetString()!));
            }
        }
        catch (JsonException)
        {
            log.LogWarning("Turnstile check failed: Cloudflare's answer could not be read.");
            return CaptchaResult.CheckFailed;
        }

        if (success)
            return CaptchaResult.Passed;

        if (!codes.Intersect(CheckErrors).Any() && codes.Intersect(TokenErrors).Any())
            return CaptchaResult.BadToken;

        // Only the codes Cloudflare documents go in the log, never whatever else came back.
        log.LogWarning(
            "Turnstile check failed: Cloudflare said {Codes}.", string.Join(", ", codes.Intersect(CheckErrors)));
        return codes.Intersect(SecretErrors).Any() ? CaptchaResult.KeysRefused : CaptchaResult.CheckFailed;
    }
}

public static class CaptchaServices
{
    /// <summary>
    /// The captcha check and its named client, which follows no redirects and uses no proxy:
    /// Cloudflare's address is fixed, and the VRChat egress proxy is for VRChat only. With it, the
    /// tickets and whether the check is working.
    /// </summary>
    public static IServiceCollection AddCaptcha(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddHttpClient(TurnstileCheck.HttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(10);
                client.MaxResponseContentBufferSize = 64 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                UseCookies = false,
            });

        services.TryAddSingleton<ICaptchaCheck, TurnstileCheck>();
        services.TryAddSingleton<CaptchaCheckState>();
        services.TryAddScoped<CaptchaTickets>();

        return services;
    }
}
