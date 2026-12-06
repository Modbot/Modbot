using Modbot.Companion.Ingest;
using Modbot.Companion.Pairing;

namespace Modbot.Companion.Presentation;

/// <summary>
/// The sentences the main window shows for a server and for what is wrong, kept in one place so
/// the UI board (tools/ui-board) draws the same words the app does.
/// </summary>
internal static class CompanionWords
{
    /// <summary>The sentence under a server card, from its state and how many observations are queued.</summary>
    public static string ServerDetail(ConnectionState state, int pending) => state switch
    {
        ConnectionState.Paused =>
            "Paused. Nothing about what you do is being captured or sent to this server. Pausing "
            + "stops Modbot reporting what you do from now on; it does not save it up to report "
            + "later. Anything queued before you paused is still owed to this server and goes out "
            + "when you resume.",

        ConnectionState.Stopped =>
            "Stopped. This server rejected the device token, so nothing more will be sent and "
            + "nothing is being queued for it.",

        ConnectionState.NeedsRenegotiation =>
            "This server has been upgraded past what this client speaks. Observations are still "
            + "being queued, and will be sent once the client is updated.",

        ConnectionState.Waiting =>
            pending == 0
                ? "Could not reach this server on the last attempt. Waiting to retry."
                : $"Could not reach this server on the last attempt. Waiting to retry; "
                  + $"{pending:N0} observations are queued and none are lost.",

        _ => pending == 0
            ? "Up to date. Everything observed for this group has been reported."
            : $"{pending:N0} observations queued to send.",
    };

    /// <summary>The strip while the microphone is open: waiting for a name, or after the name was heard.</summary>
    public static CompanionWarning Listening(bool heardName, string called) => heardName
        ? new CompanionWarning(
            WarningSeverity.Info,
            "Modbot heard its name and is listening for what to do. Nothing is recorded or "
            + "sent; the microphone closes when VRChat does.")
        : new CompanionWarning(
            WarningSeverity.Info,
            $"Modbot is listening for “{called}”. Nothing is recorded or sent; the "
            + "microphone closes when VRChat does.");

    public static CompanionWarning ReadingFailed(string fault) => new(
        WarningSeverity.Critical,
        $"Reading VRChat's log failed: {fault}. Nothing is being recorded until this is fixed. "
        + "The details are in the client's log file under %APPDATA%\\Modbot\\logs.");

    public static CompanionWarning LogNotUnderstood() => new(
        WarningSeverity.Critical,
        "VRChat is writing the lines Modbot reads and it has understood none of them "
        + "recently. Either VRChat was started without its verbose logging flags, or "
        + "its log format has changed and this client needs updating. Nothing is being "
        + "recorded until this is fixed.");

    public static CompanionWarning UnusablePairing(PairingFault fault, string serverId) => new(
        WarningSeverity.Critical,
        fault switch
        {
            PairingFault.TokenUndecryptable =>
                $"The saved credential for “{serverId}” cannot be decrypted on this "
                + "account. That is what happens when the settings file is copied "
                + "between accounts or machines. Pair this server again.",
            _ => $"The saved settings for “{serverId}” could not be read. Pair this server again.",
        });

    public static CompanionWarning ServerStopped(string serverId) => new(
        WarningSeverity.Critical,
        $"“{serverId}” rejected this device. Reporting to it has stopped and will "
        + "not restart on its own. If you were removed from that group's staff, this is "
        + "expected and there is nothing to fix.");

    public static CompanionWarning ServerUpgradedPast(string serverId) => new(
        WarningSeverity.Warning,
        $"“{serverId}” has been upgraded past what this client can speak to. Update "
        + "Modbot's client; observations are still being queued in the meantime.");

    public static CompanionWarning EventsRefused(string serverId, int refused) => new(
        WarningSeverity.Warning,
        $"“{serverId}” refused {refused:N0} event(s) as "
        + "malformed and they were dropped rather than retried. That is a bug worth "
        + "reporting.");

    public static CompanionWarning UpdateReady(string update) => new(
        WarningSeverity.Info,
        $"Modbot {update} has been downloaded and will be installed the next time Modbot "
        + "starts. Quit from the tray icon and open Modbot again whenever suits you; "
        + "nothing changes while it is running, and your pairings are kept.");

    public static CompanionWarning ClipsHaveNoSound() => new(
        WarningSeverity.Warning,
        "Clips will have no sound: this PC's Windows is older than version 2004. Update Windows to get sound.");
}
