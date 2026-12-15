using Modbot.Core.Data.Entities;
using Modbot.Core.Security;
using Modbot.Evidence.Options;

namespace Modbot.Backups;

/// <summary>
/// Which bucket backups go to, and where in it.
/// </summary>
/// <remarks>
/// <para>
/// A bucket set for backups only, when there is one (plan step 8b). Otherwise the evidence bucket,
/// when evidence is kept in one, under <c>modbot-backups/</c> beside
/// evidence's own <c>sha256/</c> and <c>staging/</c>. Evidence never lists its bucket (every
/// evidence key is worked out from a hash or an upload id), so nothing of evidence's can touch a
/// backup, and backup pruning only deletes names that are backups.
/// </para>
/// <para>
/// The S3 secret is in the database, so after a disaster it comes back only from the backup
/// itself: the docs tell the operator to keep the bucket's details from the provider as well.
/// </para>
/// </remarks>
public static class BackupBuckets
{
    /// <summary>The folder in the bucket backups go under.</summary>
    public const string Folder = "modbot-backups/";

    /// <summary>
    /// The bucket for backups, or null when there is none: evidence is not in a bucket and no
    /// bucket is set for backups.
    /// </summary>
    public static S3EvidenceOptions? For(Settings settings, ISecretProtector protector)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(protector);

        if (OwnBucket(settings) is { } own)
        {
            own.SecretAccessKey = protector.Unprotect(settings.BackupsS3SecretAccessKeyEncrypted) ?? string.Empty;
            return own;
        }

        if (settings.EvidenceBackend != (short)EvidenceBackend.S3 || string.IsNullOrWhiteSpace(settings.EvidenceS3Bucket))
            return null;

        return new S3EvidenceOptions
        {
            Bucket = settings.EvidenceS3Bucket,
            Endpoint = settings.EvidenceS3Endpoint ?? string.Empty,
            AccessKeyId = settings.EvidenceS3AccessKeyId ?? string.Empty,
            SecretAccessKey = protector.Unprotect(settings.EvidenceS3SecretAccessKeyEncrypted) ?? string.Empty,
            Region = string.IsNullOrWhiteSpace(settings.EvidenceS3Region) ? "us-east-1" : settings.EvidenceS3Region,
            UsePathStyle = settings.EvidenceS3UsePathStyle,
            Prefix = settings.EvidenceS3Prefix,
        };
    }

    /// <summary>Whether a bucket is there to write to, without reading the secret.</summary>
    public static bool Ready(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return !string.IsNullOrWhiteSpace(settings.BackupsS3Bucket)
               || (settings.EvidenceBackend == (short)EvidenceBackend.S3 && !string.IsNullOrWhiteSpace(settings.EvidenceS3Bucket));
    }

    /// <summary>The bucket set for backups only, without its secret, or null when none is set.</summary>
    public static S3EvidenceOptions? OwnBucket(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (string.IsNullOrWhiteSpace(settings.BackupsS3Bucket))
            return null;

        return new S3EvidenceOptions
        {
            Bucket = settings.BackupsS3Bucket,
            Endpoint = settings.BackupsS3Endpoint ?? string.Empty,
            AccessKeyId = settings.BackupsS3AccessKeyId ?? string.Empty,
            Region = string.IsNullOrWhiteSpace(settings.BackupsS3Region) ? "us-east-1" : settings.BackupsS3Region,
            UsePathStyle = settings.BackupsS3UsePathStyle,
            Prefix = settings.BackupsS3Prefix,
        };
    }

    /// <summary>The key prefix backups are written under: the bucket's own prefix, then <see cref="Folder"/>.</summary>
    public static string PrefixFor(S3EvidenceOptions bucket)
    {
        ArgumentNullException.ThrowIfNull(bucket);

        var own = string.IsNullOrWhiteSpace(bucket.Prefix) ? string.Empty : bucket.Prefix.Trim('/') + "/";
        return own + Folder;
    }

    /// <summary>
    /// Where the next backup goes: <see cref="BackupPlaces.Folder"/>, <see cref="BackupPlaces.Bucket"/>
    /// or <see cref="BackupPlaces.Both"/>. Automatic is the bucket when there is one, the folder
    /// until then (owner's answer to the plan's Q1).
    /// </summary>
    public static string WritesTo(string? where, bool bucketReady) => where switch
    {
        BackupPlaces.Folder => BackupPlaces.Folder,
        BackupPlaces.Bucket => BackupPlaces.Bucket,
        BackupPlaces.Both => BackupPlaces.Both,
        _ => bucketReady ? BackupPlaces.Bucket : BackupPlaces.Folder,
    };

    public static bool IncludesFolder(string writesTo) => writesTo is BackupPlaces.Folder or BackupPlaces.Both;

    public static bool IncludesBucket(string writesTo) => writesTo is BackupPlaces.Bucket or BackupPlaces.Both;
}
