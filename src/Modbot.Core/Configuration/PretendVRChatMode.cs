using System.Net;

namespace Modbot.Core.Configuration;

/// <summary>What <see cref="PretendVRChatMode"/> decided, and why.</summary>
public enum PretendVRChatOutcome
{
    /// <summary>Not asked for, and the database was never marked. Modbot is exactly what it was.</summary>
    Off = 0,

    /// <summary>Asked for, and every rule let it through.</summary>
    On = 1,

    /// <summary>
    /// The database was set up with pretend VRChat and pretend VRChat is not on this time (the
    /// variable is missing, or a rule turned it away). The gate stays off.
    /// </summary>
    Locked = 2,

    /// <summary>Asked for with an address that is not this computer or the pretend server. Ignored.</summary>
    IgnoredAddress = 3,

    /// <summary>Asked for on a hosting platform. Ignored.</summary>
    IgnoredHostingPlatform = 4,

    /// <summary>Asked for over a database that already holds a real VRChat account. Ignored.</summary>
    IgnoredRealSignIn = 5,
}

/// <summary>
/// Whether this process talks to a pretend VRChat, and the one place that decides it.
/// </summary>
/// <remarks>
/// <para>
/// A tester points the local stack at a pretend VRChat so every page that reads or writes VRChat
/// can be tried in a browser before anything ships. The danger is the other way round: a live
/// deployment that ends up talking to a pretend VRChat, or a pretend database that ends up talking
/// to the real one. So the switch follows <see cref="DemoMode"/>: it is an environment variable
/// (<c>MODBOT_PRETEND_VRCHAT</c>), because a database row somebody can edit would not give "can never
/// be on by accident", and <see cref="Decide(string?, bool, bool, bool)"/> is the single gate. It
/// is called once, during startup, before anything is registered.
/// </para>
/// <para>The rules, in the order they are checked:</para>
/// <list type="number">
///   <item>the address must be this computer, or the one name <c>pretend-vrchat</c>
///   (see <see cref="TryReadAddress"/>), so <c>api.vrchat.cloud</c> can never be the target;</item>
///   <item>the host must read as self-hosted, never a hosting platform;</item>
///   <item>the database must not already hold a real VRChat account, unless it was marked pretend.</item>
/// </list>
/// <para>
/// Once it turns on, the database is marked. A marked database that starts without the variable
/// (or with one a rule turned away) is <see cref="PretendVRChatOutcome.Locked"/>: the gate stays off
/// and Health says why, so a pretend group id can never reach the real VRChat.
/// </para>
/// </remarks>
public sealed class PretendVRChatMode
{
    public const string Variable = "MODBOT_PRETEND_VRCHAT";

    /// <summary>The one name without a dot that is accepted: the pretend server's name in Docker.</summary>
    public const string PretendHostName = "pretend-vrchat";

    /// <summary>What Health says while a pretend database is started without pretend VRChat.</summary>
    public const string LockedMessage =
        "This database was set up with pretend VRChat. Reset it before using a real account.";

    /// <summary>
    /// What every VRChat call says while pretend VRChat is on. Until there is a pretend client to
    /// send them to, nothing may go out at all, because the only client there is reaches the real
    /// VRChat.
    /// </summary>
    public const string NoClientYetMessage = "Pretend VRChat is on, and there is no pretend VRChat to talk to yet.";

    private bool _decided;
    private PretendVRChatOutcome _outcome;
    private Uri? _address;

    /// <summary>The value of <c>MODBOT_PRETEND_VRCHAT</c>, or null when it is not set.</summary>
    public string? Requested { get; init; }

    /// <summary>
    /// The outcome, once startup has decided.
    /// </summary>
    /// <exception cref="InvalidOperationException">Read before startup decided.</exception>
    public PretendVRChatOutcome Outcome => _decided
        ? _outcome
        : throw new InvalidOperationException(
            "Pretend VRChat was read before startup decided it. Call PretendVRChatMode.Decide first.");

    /// <summary>True only when the variable was set and every rule let it through.</summary>
    public bool IsOn => Outcome == PretendVRChatOutcome.On;

    /// <summary>True when the database was set up with pretend VRChat and it is not on this time.</summary>
    public bool IsLocked => Outcome == PretendVRChatOutcome.Locked;

    /// <summary>The pretend server's address. Only while <see cref="IsOn"/>; otherwise null.</summary>
    public Uri? Address => IsOn ? _address : null;

    /// <summary>True once <see cref="Decide(bool, bool, bool)"/> has run.</summary>
    public bool Decided => _decided;

    /// <summary>True when the variable was set and something turned it away. The startup log calls that an error.</summary>
    public bool WasTurnedAway => Outcome >= PretendVRChatOutcome.IgnoredAddress
        || (IsLocked && !string.IsNullOrWhiteSpace(Requested));

    public static PretendVRChatMode From(ModbotEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        return new PretendVRChatMode { Requested = environment.PretendVRChat };
    }

    /// <summary>Works out, once, whether this process talks to a pretend VRChat.</summary>
    /// <param name="hostIsLocal">Whether the host reads as self-hosted rather than a hosting platform.</param>
    /// <param name="databaseHasRealVRChatSignIn">Whether the database holds a VRChat account or a sign-in.</param>
    /// <param name="databaseIsMarkedPretend">Whether the database was set up with pretend VRChat.</param>
    /// <returns>The same value <see cref="Outcome"/> then returns.</returns>
    public PretendVRChatOutcome Decide(
        bool hostIsLocal, bool databaseHasRealVRChatSignIn, bool databaseIsMarkedPretend)
    {
        _outcome = Decide(Requested, hostIsLocal, databaseHasRealVRChatSignIn, databaseIsMarkedPretend);
        _address = TryReadAddress(Requested, out var address) ? address : null;
        _decided = true;
        return _outcome;
    }

    /// <summary>
    /// Keeps VRChat off because the database turned out, after the migrations, to be one set up with
    /// pretend VRChat. Startup needs this when the variable is unset and the first read of the
    /// database failed, so it answered "not marked" without knowing.
    /// </summary>
    /// <remarks>Does nothing when pretend VRChat is on, or already locked. Startup only, before anything is used.</remarks>
    /// <exception cref="InvalidOperationException">Called before startup decided.</exception>
    public void LockBecauseMarked()
    {
        if (!_decided)
            throw new InvalidOperationException(
                "Pretend VRChat was locked before startup decided it. Call PretendVRChatMode.Decide first.");

        if (_outcome is PretendVRChatOutcome.On or PretendVRChatOutcome.Locked)
            return;

        _outcome = PretendVRChatOutcome.Locked;
        _address = null;
    }

    /// <summary>The whole decision, with nothing read from the machine.</summary>
    /// <param name="requested">The value of the variable, or null when it is not set.</param>
    public static PretendVRChatOutcome Decide(
        string? requested,
        bool hostIsLocal,
        bool databaseHasRealVRChatSignIn,
        bool databaseIsMarkedPretend)
    {
        // Whatever turns the variable away, a marked database stays off rather than falling back to
        // the real VRChat.
        var refused = databaseIsMarkedPretend ? PretendVRChatOutcome.Locked : (PretendVRChatOutcome?)null;

        if (string.IsNullOrWhiteSpace(requested))
            return refused ?? PretendVRChatOutcome.Off;

        if (!TryReadAddress(requested, out _))
            return refused ?? PretendVRChatOutcome.IgnoredAddress;

        if (!hostIsLocal)
            return refused ?? PretendVRChatOutcome.IgnoredHostingPlatform;

        // Pretend sign-ins leave the same traces as real ones, so a marked database is let through.
        if (databaseHasRealVRChatSignIn && !databaseIsMarkedPretend)
            return PretendVRChatOutcome.IgnoredRealSignIn;

        return PretendVRChatOutcome.On;
    }

    /// <summary>
    /// The address, when it is this computer (<c>localhost</c> or a loopback number) or the single
    /// name <c>pretend-vrchat</c>, over http or https, and carries no name or password.
    /// </summary>
    /// <remarks>
    /// A name with a dot that is not a number is never accepted, so <c>api.vrchat.cloud</c>,
    /// <c>vrchat.com</c> and any other real host cannot be the target. Whatever is after the port is
    /// dropped.
    /// </remarks>
    public static bool TryReadAddress(string? value, out Uri address)
    {
        address = null!;

        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length > 0)
        {
            return false;
        }

        var host = uri.Host.TrimStart('[').TrimEnd(']');

        var local = host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.Equals(PretendHostName, StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));

        if (!local)
            return false;

        address = new Uri(uri.GetLeftPart(UriPartial.Authority));
        return true;
    }

    /// <summary>One sentence for the startup log.</summary>
    public string Explain() => Outcome switch
    {
        PretendVRChatOutcome.Off => "Pretend VRChat is off.",
        PretendVRChatOutcome.On => $"Pretend VRChat is on, at {_address}. Nothing here reaches the real VRChat.",
        PretendVRChatOutcome.Locked => (string.IsNullOrWhiteSpace(Requested) ? "" : $"{Variable} is being ignored. ")
            + $"{LockedMessage} VRChat stays off until the database is reset.",
        PretendVRChatOutcome.IgnoredAddress =>
            $"{Variable} is set and is being ignored: the address must be this computer or {PretendHostName}.",
        PretendVRChatOutcome.IgnoredHostingPlatform =>
            $"{Variable} is set and is being ignored: this looks like a hosting platform.",
        PretendVRChatOutcome.IgnoredRealSignIn =>
            $"{Variable} is set and is being ignored: this database already holds a VRChat account.",
        _ => "Pretend VRChat is off.",
    };
}
