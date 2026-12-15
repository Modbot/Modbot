namespace Modbot.Api.Features.Backups;

/// <summary>The Backups card on Settings → Server.</summary>
/// <param name="On">Whether Modbot makes backups by itself.</param>
/// <param name="Where"><c>automatic</c> (the bucket when there is one, the folder until then), <c>folder</c>, <c>bucket</c> or <c>both</c>.</param>
/// <param name="Folder">The folder set, or null for the default.</param>
/// <param name="DefaultFolder">The folder used when none is set.</param>
/// <param name="Every"><c>day</c> or <c>week</c>.</param>
/// <param name="AtHour">The UTC hour a backup is made.</param>
/// <param name="Keep">How many backups are kept.</param>
/// <param name="HasRecoveryKey">A recovery key has been made.</param>
/// <param name="RecoveryKeyMadeAt">When.</param>
/// <param name="RecoveryKeySaved">Somebody ticked "I saved the recovery key" for this key.</param>
/// <param name="BucketReady">A bucket is set up that backups can be written to.</param>
/// <param name="WritesTo">Where the next backup goes: <c>folder</c>, <c>bucket</c> or <c>both</c>.</param>
/// <param name="Running">A backup is being made right now.</param>
/// <param name="ToolsProblem">Why this server cannot make a backup at all, or null.</param>
/// <param name="StoredBytes">The size of the backups the last runs wrote and has not deleted.</param>
/// <param name="Runs">The newest runs, newest first.</param>
/// <param name="Bucket">The bucket set for backups only, or null when backups use the evidence bucket.</param>
/// <param name="Now">The server's clock.</param>
public sealed record BackupSettingsView(
    bool On,
    string Where,
    string? Folder,
    string DefaultFolder,
    string Every,
    int AtHour,
    int Keep,
    bool HasRecoveryKey,
    DateTimeOffset? RecoveryKeyMadeAt,
    bool RecoveryKeySaved,
    bool BucketReady,
    string WritesTo,
    bool Running,
    string? ToolsProblem,
    long StoredBytes,
    IReadOnlyList<BackupRunView> Runs,
    BackupBucketView? Bucket,
    DateTimeOffset Now);

/// <summary>One backup run.</summary>
/// <param name="Outcome"><c>running</c>, <c>ok</c> or <c>failed</c>.</param>
/// <param name="Manual">Started with Back up now.</param>
/// <param name="Place"><c>folder</c>, <c>bucket</c> or <c>both</c>.</param>
/// <param name="Bytes">The size of the locked file.</param>
/// <param name="Checked">Every check that applies passed.</param>
/// <param name="CheckResult">What the checks found.</param>
/// <param name="RestoreTestResult">What the full test restore found, when this run made one.</param>
/// <param name="RestoreTestPassed">True when it passed, false when it failed, null when not tried or not possible.</param>
/// <param name="Error">Why the run failed.</param>
public sealed record BackupRunView(
    long Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    string Outcome,
    bool Manual,
    string? FileName,
    string? Place,
    long? Bytes,
    bool Checked,
    string? CheckResult,
    string? RestoreTestResult,
    bool? RestoreTestPassed,
    string? Error);

/// <summary>The bucket set for backups only. The secret is never sent back.</summary>
/// <param name="SecretStored">Whether a secret is on file.</param>
public sealed record BackupBucketView(
    string Bucket,
    string Endpoint,
    string AccessKeyId,
    string Region,
    string? Prefix,
    bool UsePathStyle,
    bool SecretStored);

/// <summary>Saves the Backups card.</summary>
/// <param name="On">Turning on needs a recovery key that has been ticked as saved.</param>
/// <param name="Where"><c>automatic</c>, <c>folder</c>, <c>bucket</c> or <c>both</c>.</param>
/// <param name="Folder">Empty for the default.</param>
/// <param name="Every"><c>day</c> or <c>week</c>.</param>
/// <param name="AtHour">0 to 23, UTC.</param>
/// <param name="Keep">2 to 90.</param>
public sealed record BackupSettingsRequest(
    bool On,
    string Where,
    string? Folder,
    string Every,
    int AtHour,
    int Keep);

/// <summary>
/// A new recovery key. The private half is in this answer and nowhere else, ever: Modbot keeps
/// only the public half.
/// </summary>
public sealed record RecoveryKeyView(string PublicKey, string PrivateKey);

/// <summary>Ticks or clears "I saved the recovery key".</summary>
public sealed record RecoveryKeySavedRequest(bool Saved);

/// <summary>A pasted recovery key, used in memory and never stored.</summary>
public sealed record CheckRecoveryKeyRequest(string Key);

/// <summary>What checking a pasted key found.</summary>
/// <param name="Result">
/// <c>opens</c> (it opened the newest backup), <c>matches</c> (it is the right key and there is no
/// backup yet to open), <c>wrongKey</c>, or <c>notAKey</c>.
/// </param>
public sealed record CheckRecoveryKeyView(string Result);

/// <summary>Back up now.</summary>
/// <param name="Started">False when one is already running.</param>
public sealed record BackupNowView(bool Started);

/// <summary>Sets a bucket for backups only, or clears it to use the evidence bucket again.</summary>
/// <param name="SecretAccessKey">Empty to keep the one on file.</param>
public sealed record BackupBucketRequest(
    string Bucket,
    string Endpoint,
    string AccessKeyId,
    string? SecretAccessKey,
    string? Region,
    string? Prefix,
    bool UsePathStyle);

/// <summary>What testing a bucket found.</summary>
/// <param name="Ok">The test write, read and delete worked, and the settings were saved.</param>
/// <param name="Error">What failed, in one sentence.</param>
public sealed record BackupBucketResult(bool Ok, string? Error, BackupSettingsView? Settings);
