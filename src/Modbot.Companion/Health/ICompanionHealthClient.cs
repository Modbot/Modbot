using Modbot.Companion.Ingest;
using Modbot.Shared.Companion;

namespace Modbot.Companion.Health;

/// <summary>How a health report was received.</summary>
public enum CompanionHealthOutcome
{
    /// <summary>The server took it.</summary>
    Sent,

    /// <summary>The server does not know this device any more. Stop for this run, like the other calls do.</summary>
    Refused,

    /// <summary>An older server with no such route. Stop for this run, quietly.</summary>
    NotSupported,

    /// <summary>Too soon after the last one. Not tried again at once.</summary>
    TooSoon,

    /// <summary>The server could not be reached or answered with a fault. Try again later with backoff.</summary>
    Failed,
}

/// <summary>Sends one health report to one paired server.</summary>
public interface ICompanionHealthClient
{
    Task<CompanionHealthOutcome> SendAsync(
        ServerPairing pairing, CompanionHealthReport report, CancellationToken cancellationToken);
}

/// <summary>
/// Where the warning and error lines the companion logged are taken from, each once, so the sender
/// needs no logging library.
/// </summary>
public interface IHealthErrorSource
{
    /// <summary>The lines logged since the last call, oldest first.</summary>
    IReadOnlyList<CompanionHealthError> TakeNew();
}
