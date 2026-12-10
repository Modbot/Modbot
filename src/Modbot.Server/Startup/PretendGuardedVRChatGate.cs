using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Configuration;
using Modbot.Core.Time;
using Modbot.Demo;
using Modbot.VRChat;
using Modbot.VRChat.Files;
using Modbot.VRChat.Proxy;
using Modbot.VRChat.RateLimiting;
using Modbot.VRChat.Session;
using VRChat.API.Client;
using VRChat.API.Model;

namespace Modbot.Server.Startup;

/// <summary>
/// The VRChat gate with the pretend VRChat guard in front of it, asked again on every call.
/// </summary>
/// <remarks>
/// <para>
/// Whether pretend VRChat is on, or a pretend database is locked, can change once during startup:
/// when the variable is unset and the first read of the database failed, the answer is "locked"
/// only after the migrations (<see cref="PretendVRChatStartup.SettleAsync"/>). Choosing the gate at
/// registration would have chosen it before then, so the choice is made at call time instead.
/// </para>
/// <para>
/// While pretend VRChat is on, and until there is a pretend client to send calls to, every call is
/// refused: the only client there is reaches the real VRChat. While a pretend database is locked,
/// every call is refused for good. In every other case the call goes to the real gate untouched.
/// </para>
/// </remarks>
internal sealed class PretendGuardedVRChatGate : IVRChatGate
{
    private readonly IVRChatGate _real;
    private readonly PretendVRChatMode _pretend;
    private readonly IVRChatGate _locked;
    private readonly IVRChatGate _noClientYet;

    public PretendGuardedVRChatGate(IVRChatGate real, PretendVRChatMode pretend, IModbotClock clock)
    {
        ArgumentNullException.ThrowIfNull(real);
        ArgumentNullException.ThrowIfNull(pretend);
        ArgumentNullException.ThrowIfNull(clock);

        _real = real;
        _pretend = pretend;
        _locked = new DemoVRChatGate(clock, PretendVRChatMode.LockedMessage);
        _noClientYet = new DemoVRChatGate(clock, PretendVRChatMode.NoClientYetMessage);
    }

    /// <summary>
    /// Puts the guard in front of whatever gate is registered so far. Call after the real gate is
    /// registered.
    /// </summary>
    public static void Wrap(IServiceCollection services, PretendVRChatMode pretend, IModbotClock clock)
    {
        var registered = services.Last(d => d.ServiceType == typeof(IVRChatGate));
        services.Remove(registered);

        services.AddSingleton<IVRChatGate>(provider =>
        {
            var real = registered.ImplementationFactory is { } factory
                ? (IVRChatGate)factory(provider)
                : registered.ImplementationInstance is IVRChatGate instance
                    ? instance
                    : (IVRChatGate)ActivatorUtilities.CreateInstance(provider, registered.ImplementationType!);

            return new PretendGuardedVRChatGate(real, pretend, clock);
        });
    }

    private IVRChatGate Current =>
        _pretend.IsLocked ? _locked
        : _pretend.IsOn ? _noClientYet
        : _real;

    public VRChatSessionState State => Current.State;

    public Task<VRChatResult<T>> ExecuteAsync<T>(
        VRChatEndpoint endpoint,
        Func<IVRChat, CancellationToken, Task<ApiResponse<T>>> call,
        VRChatCallPriority priority = VRChatCallPriority.Background,
        CancellationToken ct = default)
        => Current.ExecuteAsync(endpoint, call, priority, ct);

    public Task<VRChatResult<CurrentUserLoginResponse>> SignInAsync(CancellationToken ct = default)
        => Current.SignInAsync(ct);

    public Task<SignInStatus> DescribeSignInAsync(CancellationToken ct = default)
        => Current.DescribeSignInAsync(ct);

    public Task ResumeAfterWaitAsync(CancellationToken ct = default)
        => Current.ResumeAfterWaitAsync(ct);

    public Task<IReadOnlyList<RateLimitBucketHealth>> DescribeBucketsAsync(CancellationToken ct = default)
        => Current.DescribeBucketsAsync(ct);

    public Task<IReadOnlyList<RateLimitLaneHealth>> DescribeLanesAsync(CancellationToken ct = default)
        => Current.DescribeLanesAsync(ct);

    public Task<VRChatResult<VRChatProxyResponse>> ForwardAsync(
        VRChatEndpoint endpoint,
        VRChatProxyRequest request,
        VRChatCallPriority priority = VRChatCallPriority.Interactive,
        CancellationToken ct = default)
        => Current.ForwardAsync(endpoint, request, priority, ct);

    public Task<VRChatFileResult> FetchFileAsync(Uri url, CancellationToken ct = default)
        => Current.FetchFileAsync(url, ct);
}
