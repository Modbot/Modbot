using Modbot.Api.Features.Auth.Login;
using Modbot.Core.Time;

namespace Modbot.Api.Features.Onboarding;

/// <summary>
/// Wrong setup codes, counted per address and slowed the way failed sign-ins are.
/// </summary>
/// <remarks>
/// The wizard of a fresh deployment answers anybody who can reach it, and the code is what keeps a
/// stranger from taking it. Until this existed a wrong code was answered as fast as it was sent. The
/// wait doubles per wrong code from one address and stops at <see cref="AttemptSlowdown.MaxWait"/>;
/// the right code after the wait still works, so nobody is ever locked out of their own setup.
/// Keyed on the address alone, like <see cref="Companion.Pair.PairingSlowdown"/>.
/// </remarks>
public sealed class SetupCodeSlowdown : AttemptSlowdown
{
    public SetupCodeSlowdown(IModbotClock clock) : base(clock) { }

    /// <summary>How long this attempt should wait before its code is checked.</summary>
    public TimeSpan WaitFor(string? address) => WaitFor(address, address);

    public void RecordFailure(string? address) => RecordFailure(address, address);

    public void RecordSuccess(string? address) => RecordSuccess(address, address);
}
