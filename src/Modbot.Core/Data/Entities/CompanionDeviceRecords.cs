namespace Modbot.Core.Data.Entities;

/// <summary>
/// One moderator's install of the Windows client, as this deployment knows it.
/// </summary>
/// <remarks>
/// <para>
/// Every fact a client reports records which device reported it, which is what makes a
/// compromised or misbehaving install identifiable and its facts revocable as a set.
/// </para>
/// <para>
/// One row per device per server, individually revocable (M3 §4). A moderator leaving the team
/// must not require rotating every other moderator's token.
/// </para>
/// </remarks>
public class CompanionDeviceRecord
{
    public Guid Id { get; set; }

    /// <summary>
    /// A hash of the token. The token itself is shown once, to the client that redeemed the code,
    /// and never reaches this deployment's disk — so a database dump does not hand anybody the
    /// ability to report facts as somebody else's moderator.
    /// </summary>
    public string TokenHash { get; set; } = string.Empty;

    public string CompanionVersion { get; set; } = string.Empty;

    public string Platform { get; set; } = string.Empty;

    /// <summary>
    /// Whose client this is, inherited from the pairing code. It is the one thing that identifies
    /// a device to an operator: there is no device name, because a moderator's own label for their
    /// machine told the operator nothing they could act on and was one more thing to store.
    /// </summary>
    public Guid IssuedToUserId { get; set; }

    public DateTimeOffset IssuedAt { get; set; }

    /// <summary>
    /// When this device last spoke. An operator reading a list of installs needs to tell the ones
    /// still reporting from the ones left behind on a machine somebody stopped using.
    /// </summary>
    public DateTimeOffset? LastSeenAt { get; set; }

    /// <summary>
    /// Set, never deleted.
    /// </summary>
    /// <remarks>
    /// The facts this device reported point at it, and deleting the row would leave a moderation
    /// record where nobody can say where it came from — which is the opposite of what §5.8's
    /// accountability story needs. A revoked device is refused at every endpoint from the moment
    /// this is set; it just remains explicable.
    /// </remarks>
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>
/// The latest health report from one companion: how it says it is doing. One row per device,
/// replaced by each report.
/// </summary>
/// <remarks>
/// <para>
/// A report is rewritten only when something changed or five minutes have passed, like
/// last-seen, and the newest report is also held in memory so the Health page is never a minute
/// behind. A revoked device keeps its row until the retention pass removes it.
/// </para>
/// <para>
/// <see cref="QuietSince"/> and <see cref="QuietToldAt"/> are the state of the "gone quiet"
/// notice, kept here so a restart does not tell the same thing twice.
/// </para>
/// </remarks>
public class CompanionHealthRecord
{
    public Guid DeviceId { get; set; }

    /// <summary>When the server last heard a report, on its own clock.</summary>
    public DateTimeOffset ReportedAt { get; set; }

    public bool Paused { get; set; }

    public bool TurnedOff { get; set; }

    public bool Closing { get; set; }

    public string LogReading { get; set; } = string.Empty;

    public string Clips { get; set; } = string.Empty;

    public string Microphone { get; set; } = string.Empty;

    public bool MicrophoneMissing { get; set; }

    public string Overlay { get; set; } = string.Empty;

    public string LiveLink { get; set; } = string.Empty;

    public int Waiting { get; set; }

    /// <summary>When the quiet checker first found this companion quiet during an event. Null while it is heard from.</summary>
    public DateTimeOffset? QuietSince { get; set; }

    /// <summary>When the "has not been heard from" notice went out. Null when none is owed a "back".</summary>
    public DateTimeOffset? QuietToldAt { get; set; }
}

/// <summary>
/// One warning or error line a companion sent, in the reduced form it was sent in.
/// </summary>
/// <remarks>
/// At most 50 are kept per device, and none past 30 days.
/// </remarks>
public class CompanionErrorRecord
{
    public long Id { get; set; }

    public Guid DeviceId { get; set; }

    public DateTimeOffset At { get; set; }

    public string Level { get; set; } = string.Empty;

    public string Area { get; set; } = string.Empty;

    public string What { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public int Times { get; set; }
}

/// <summary>
/// A pairing code, between being shown in the web UI and being redeemed by a client.
/// </summary>
/// <remarks>
/// Short, single-use and short-lived, because it is the one credential in this flow a human reads
/// off a screen and retypes. The long-lived token is never displayed — a token somebody has to
/// read ends up pasted into a Discord message.
/// </remarks>
public class CompanionPairingCodeRecord
{
    /// <summary>
    /// Hashed, like the token. A code is only useful before it is redeemed, but a database dump
    /// taken during that window should not contain a usable one.
    /// </summary>
    public string CodeHash { get; set; } = string.Empty;

    public Guid IssuedToUserId { get; set; }

    public DateTimeOffset IssuedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>
    /// Set atomically on redemption.
    /// </summary>
    /// <remarks>
    /// Two clients racing on one code is precisely the case a single-use credential exists to
    /// prevent, so redemption is one conditional update rather than a read followed by a write.
    /// </remarks>
    public DateTimeOffset? RedeemedAt { get; set; }
}
