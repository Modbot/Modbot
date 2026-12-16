using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modbot.Api.Features.Settings;
using Modbot.Backups;
using Modbot.Backups.Places;
using Modbot.Backups.Tools;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;

namespace Modbot.Api.Features.Backups;

/// <summary>
/// The Backups card: the schedule, where backups go, and the recovery key.
/// </summary>
/// <remarks>
/// <para>
/// <strong>The recovery key's private half passes through here once and is never kept.</strong>
/// <see cref="MakeRecoveryKeyAsync"/> stores the public half and returns the private half in its
/// answer; <see cref="CheckRecoveryKeyAsync"/> hands a pasted one to <c>age</c> and forgets it.
/// Neither writes it to the row, the audit log, or a log line.
/// </para>
/// <para>
/// Backups cannot be turned on until a key exists and somebody has ticked "I saved the recovery
/// key", because a backup nobody can open is worse than none: it looks like safety.
/// </para>
/// </remarks>
public sealed class BackupSettingsService
{
    private const int RunsShown = 10;

    private readonly ModbotContext _db;
    private readonly IModbotClock _clock;
    private readonly BackupTools _tools;
    private readonly RecoveryKeys _keys;
    private readonly BackupPaths _paths;
    private readonly BackupRunState _state;
    private readonly Core.Security.ISecretProtector _protector;
    private readonly string? _webRoot;
    private readonly Microsoft.Extensions.Logging.ILogger<BackupSettingsService> _log;

    public BackupSettingsService(
        ModbotContext db,
        IModbotClock clock,
        BackupTools tools,
        RecoveryKeys keys,
        BackupPaths paths,
        BackupRunState state,
        Core.Security.ISecretProtector protector,
        Microsoft.Extensions.Logging.ILogger<BackupSettingsService>? log = null,
        Microsoft.AspNetCore.Hosting.IWebHostEnvironment? web = null)
    {
        _webRoot = web is null ? null : web.WebRootPath ?? Path.Combine(web.ContentRootPath, "wwwroot");
        _protector = protector;
        _log = log ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<BackupSettingsService>.Instance;
        _db = db;
        _clock = clock;
        _tools = tools;
        _keys = keys;
        _paths = paths;
        _state = state;
    }

    public async Task<BackupSettingsView> DescribeAsync(CancellationToken ct)
    {
        var settings = await _db.GetSettingsAsync(ct);

        var runs = await _db.BackupRuns.AsNoTracking()
            .OrderByDescending(r => r.StartedAt)
            .ThenByDescending(r => r.Id)
            .Take(RunsShown)
            .ToListAsync(ct);

        var kept = await _db.BackupRuns.AsNoTracking()
            .Where(r => r.Outcome == BackupOutcomes.Ok)
            .OrderByDescending(r => r.StartedAt)
            .Take(settings.BackupsKeep)
            .SumAsync(r => r.Bytes ?? 0, ct);

        var bucketReady = BackupBuckets.Ready(settings);

        return new BackupSettingsView(
            settings.BackupsOn,
            settings.BackupsWhere,
            settings.BackupsFolder,
            _paths.DefaultFolder,
            settings.BackupsEvery,
            settings.BackupsAtHour,
            settings.BackupsKeep,
            settings.BackupsRecoveryPublicKey is not null,
            settings.BackupsRecoveryKeyMadeAt,
            settings.BackupsRecoveryKeySavedAt is not null,
            bucketReady,
            BackupBuckets.WritesTo(settings.BackupsWhere, bucketReady),
            _state.Running,
            ToolsProblem(),
            kept,
            [.. runs.Select(ViewOf)],
            BucketView(settings),
            _clock.UtcNow);
    }

    /// <summary>Saves the card. Returns the error sentence instead when something is not allowed.</summary>
    /// <summary>The answer when somebody who is not an Administrator changes On, Where or Folder.</summary>
    public const string AdministratorsOnly = "Only an Administrator can change On, Where or Folder.";

    /// <param name="administrator">
    /// Whether the caller is an Administrator. On, Where and Folder decide whether a copy of every
    /// secret and the key that opens them is written, and where to: Administrators only, like the
    /// recovery key and the bucket. Every, At and Keep newest stay with Change settings.
    /// </param>
    public async Task<(BackupSettingsView? Saved, string? Error)> SaveAsync(
        BackupSettingsRequest request,
        bool administrator,
        Func<SettingsChange, CancellationToken, Task> record,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!BackupPlaces.IsKnown(request.Where))
            return (null, "Where must be automatic, folder, bucket or both.");

        if (!BackupPeriods.IsKnown(request.Every))
            return (null, "Every must be day or week.");

        if (request.AtHour is < 0 or > 23)
            return (null, "At must be an hour from 0 to 23.");

        if (request.Keep is < Core.Data.Entities.Settings.MinBackupsKeep or > Core.Data.Entities.Settings.MaxBackupsKeep)
            return (null, $"Keep newest must be from {Core.Data.Entities.Settings.MinBackupsKeep} to {Core.Data.Entities.Settings.MaxBackupsKeep}.");

        var folder = string.IsNullOrWhiteSpace(request.Folder) ? null : request.Folder.Trim();

        if (folder is { Length: > 500 })
            return (null, "That folder name is too long.");

        if (_paths.RefusalFor(folder, _webRoot) is { } refused)
            return (null, refused);

        var settings = await _db.GetSettingsAsync(ct);
        var bucketReady = BackupBuckets.Ready(settings);

        if (!administrator
            && (request.On != settings.BackupsOn
                || request.Where != settings.BackupsWhere
                || !string.Equals(folder, settings.BackupsFolder, StringComparison.Ordinal)))
            return (null, AdministratorsOnly);

        if (request.Where is BackupPlaces.Bucket or BackupPlaces.Both && !bucketReady)
            return (null, "No bucket is set up for backups.");

        if (request.On && settings.BackupsRecoveryPublicKey is null)
            return (null, "Make a recovery key first.");

        if (request.On && settings.BackupsRecoveryKeySavedAt is null)
            return (null, "Tick I saved the recovery key first.");

        var writesTo = BackupBuckets.WritesTo(request.Where, bucketReady);

        if (request.On && BackupBuckets.IncludesFolder(writesTo) && FolderProblem(_paths.FolderFor(folder)) is { } problem)
            return (null, problem);

        var change = new SettingsChange("backups")
            .Field("on", settings.BackupsOn, request.On)
            .Field("where", settings.BackupsWhere, request.Where)
            .Field("folder", settings.BackupsFolder, folder)
            .Field("every", settings.BackupsEvery, request.Every)
            .Field("atHour", settings.BackupsAtHour, request.AtHour)
            .Field("keep", settings.BackupsKeep, request.Keep);

        if (request.On && !settings.BackupsOn)
        {
            settings.BackupsOnSince = _clock.UtcNow;
            await WatchBackupsAsync(ct);
        }

        settings.BackupsOn = request.On;
        settings.BackupsWhere = request.Where;
        settings.BackupsFolder = folder;
        settings.BackupsEvery = request.Every;
        settings.BackupsAtHour = request.AtHour;
        settings.BackupsKeep = request.Keep;

        await _db.SaveChangesAsync(ct);
        await record(change, ct);

        return (await DescribeAsync(ct), null);
    }

    /// <summary>
    /// Makes a new recovery key, keeps its public half, and returns the private half this once.
    /// </summary>
    /// <remarks>
    /// A new key turns backups off and clears the saved tick: the key that will lock the next
    /// backup has not been saved by anybody yet. Backups already made stay locked to the old key.
    /// </remarks>
    public async Task<(RecoveryKeyView? Key, string? Error)> MakeRecoveryKeyAsync(
        Func<SettingsChange, CancellationToken, Task> record,
        CancellationToken ct)
    {
        var (pair, problem) = await _keys.MakeAsync(ct);

        if (pair is null)
            return (null, problem);

        var settings = await _db.GetSettingsAsync(ct);

        var change = new SettingsChange("backups")
            .Secret("recoveryKey", true)
            .Field("on", settings.BackupsOn, false);

        settings.BackupsRecoveryPublicKey = pair.PublicKey;
        settings.BackupsRecoveryKeyMadeAt = _clock.UtcNow;
        settings.BackupsRecoveryKeySavedAt = null;
        settings.BackupsRecoveryKeySavedBy = null;
        settings.BackupsOn = false;

        await _db.SaveChangesAsync(ct);
        await record(change, ct);

        return (new RecoveryKeyView(pair.PublicKey, pair.PrivateKey), null);
    }

    /// <summary>Ticks or clears "I saved the recovery key".</summary>
    public async Task<(BackupSettingsView? Saved, string? Error)> SetKeySavedAsync(
        bool saved,
        Guid? userId,
        Func<SettingsChange, CancellationToken, Task> record,
        CancellationToken ct)
    {
        var settings = await _db.GetSettingsAsync(ct);

        if (settings.BackupsRecoveryPublicKey is null)
            return (null, "Make a recovery key first.");

        var was = settings.BackupsRecoveryKeySavedAt is not null;

        if (!saved && settings.BackupsOn)
            return (null, "Turn backups off first.");

        settings.BackupsRecoveryKeySavedAt = saved ? settings.BackupsRecoveryKeySavedAt ?? _clock.UtcNow : null;
        settings.BackupsRecoveryKeySavedBy = saved ? settings.BackupsRecoveryKeySavedBy ?? userId : null;

        await _db.SaveChangesAsync(ct);
        await record(new SettingsChange("backups").Field("recoveryKeySaved", was, saved), ct);

        return (await DescribeAsync(ct), null);
    }

    /// <summary>
    /// Whether a pasted key is the recovery key, by opening the start of the newest backup with it.
    /// The key is used in memory and never stored.
    /// </summary>
    public async Task<(CheckRecoveryKeyView? Result, string? Error)> CheckRecoveryKeyAsync(
        CheckRecoveryKeyRequest request,
        Func<CancellationToken, Task<string?>> newestLockedFile,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var settings = await _db.GetSettingsAsync(ct);

        if (settings.BackupsRecoveryPublicKey is null)
            return (null, "There is no recovery key yet.");

        if (string.IsNullOrWhiteSpace(request.Key) || request.Key.Length > 2000)
            return (new CheckRecoveryKeyView("notAKey"), null);

        var file = await newestLockedFile(ct);

        var found = await _keys.CheckAsync(request.Key, settings.BackupsRecoveryPublicKey, file, ct);

        return (new CheckRecoveryKeyView(found switch
        {
            RecoveryKeyCheck.Opens => file is null ? "matches" : "opens",
            RecoveryKeyCheck.WrongKey => "wrongKey",
            _ => "notAKey",
        }), null);
    }

    /// <summary>
    /// Sets a bucket for backups only, after a test write, read and delete in it under the backups
    /// folder. Nothing is saved unless the test passed. An empty secret keeps the one on file.
    /// </summary>
    public async Task<BackupBucketResult> SetBucketAsync(
        BackupBucketRequest request,
        Func<SettingsChange, CancellationToken, Task> record,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Bucket) || string.IsNullOrWhiteSpace(request.Endpoint)
            || string.IsNullOrWhiteSpace(request.AccessKeyId))
            return new BackupBucketResult(false, "Bucket, endpoint and access key ID are all needed.", null);

        if (!Uri.TryCreate(request.Endpoint.Trim(), UriKind.Absolute, out var endpoint)
            || endpoint.Scheme is not ("http" or "https"))
            return new BackupBucketResult(false, "The endpoint must be a web address starting with https://.", null);

        var settings = await _db.GetSettingsAsync(ct);

        // The stored secret is sent only back to the bucket it was saved for. Without this, anyone
        // with Change settings could name an endpoint of their own, leave the secret empty, and be
        // sent the stored one by the test write.
        string? secret;

        if (!string.IsNullOrEmpty(request.SecretAccessKey))
        {
            secret = request.SecretAccessKey;
        }
        else if (!SameBucket(settings, request))
        {
            return new BackupBucketResult(false, "Type the secret access key again to change the bucket, endpoint or access key ID.", null);
        }
        else
        {
            secret = _protector.Unprotect(settings.BackupsS3SecretAccessKeyEncrypted);
        }

        if (string.IsNullOrEmpty(secret))
            return new BackupBucketResult(false, "The secret access key is needed.", null);

        var options = new Modbot.Evidence.Options.S3EvidenceOptions
        {
            Bucket = request.Bucket.Trim(),
            Endpoint = request.Endpoint.Trim(),
            AccessKeyId = request.AccessKeyId.Trim(),
            SecretAccessKey = secret,
            Region = string.IsNullOrWhiteSpace(request.Region) ? "us-east-1" : request.Region.Trim(),
            Prefix = string.IsNullOrWhiteSpace(request.Prefix) ? null : request.Prefix.Trim().Trim('/'),
            UsePathStyle = request.UsePathStyle,
        };

        if (await BucketTest.RunAsync(options, ct) is { } failed)
        {
            // The caller gets the category; what the endpoint actually said stays in the log, so a
            // bucket test cannot be used to read answers from other servers on the network.
            _log.LogWarning("The backup bucket test failed: {Detail}", failed.Detail);
            return new BackupBucketResult(false, failed.Sentence, null);
        }

        var change = new SettingsChange("backups")
            .Field("bucket", settings.BackupsS3Bucket, options.Bucket)
            .Field("bucketEndpoint", settings.BackupsS3Endpoint, options.Endpoint)
            .Field("bucketAccessKeyId", settings.BackupsS3AccessKeyId, options.AccessKeyId)
            .Field("bucketRegion", settings.BackupsS3Region, options.Region)
            .Field("bucketPrefix", settings.BackupsS3Prefix, options.Prefix)
            .Field("bucketUsePathStyle", settings.BackupsS3UsePathStyle, options.UsePathStyle)
            .Secret("bucketSecretAccessKey", !string.IsNullOrEmpty(request.SecretAccessKey));

        settings.BackupsS3Bucket = options.Bucket;
        settings.BackupsS3Endpoint = options.Endpoint;
        settings.BackupsS3AccessKeyId = options.AccessKeyId;
        settings.BackupsS3Region = options.Region;
        settings.BackupsS3Prefix = options.Prefix;
        settings.BackupsS3UsePathStyle = options.UsePathStyle;
        settings.BackupsS3SecretAccessKeyEncrypted = _protector.Protect(secret);

        await _db.SaveChangesAsync(ct);
        await record(change, ct);

        return new BackupBucketResult(true, null, await DescribeAsync(ct));
    }

    /// <summary>Forgets the bucket for backups only; backups use the evidence bucket again, if there is one.</summary>
    public async Task<(BackupSettingsView? Saved, string? Error)> ClearBucketAsync(
        Func<SettingsChange, CancellationToken, Task> record,
        CancellationToken ct)
    {
        var settings = await _db.GetSettingsAsync(ct);

        if (settings.BackupsS3Bucket is null)
            return (await DescribeAsync(ct), null);

        var evidenceBucket = settings.EvidenceBackend == (short)Modbot.Evidence.Options.EvidenceBackend.S3
                             && !string.IsNullOrWhiteSpace(settings.EvidenceS3Bucket);

        if (!evidenceBucket && settings.BackupsWhere is BackupPlaces.Bucket or BackupPlaces.Both)
            return (null, "Set Where to Folder or Automatic first.");

        var change = new SettingsChange("backups")
            .Field("bucket", settings.BackupsS3Bucket, (string?)null)
            .Secret("bucketSecretAccessKey", true);

        settings.BackupsS3Bucket = null;
        settings.BackupsS3Endpoint = null;
        settings.BackupsS3AccessKeyId = null;
        settings.BackupsS3Region = null;
        settings.BackupsS3Prefix = null;
        settings.BackupsS3UsePathStyle = false;
        settings.BackupsS3SecretAccessKeyEncrypted = null;

        await _db.SaveChangesAsync(ct);
        await record(change, ct);

        return (await DescribeAsync(ct), null);
    }

    /// <summary>Whether a request names the bucket the stored secret was saved for.</summary>
    internal static bool SameBucket(Core.Data.Entities.Settings settings, BackupBucketRequest request)
        => settings.BackupsS3SecretAccessKeyEncrypted is { Length: > 0 }
           && string.Equals(settings.BackupsS3Bucket, request.Bucket?.Trim(), StringComparison.Ordinal)
           && string.Equals(settings.BackupsS3Endpoint, request.Endpoint?.Trim(), StringComparison.OrdinalIgnoreCase)
           && string.Equals(settings.BackupsS3AccessKeyId, request.AccessKeyId?.Trim(), StringComparison.Ordinal);

    /// <summary>The bucket set for backups only, with the secret shown as stored or not, never itself.</summary>
    private static BackupBucketView? BucketView(Core.Data.Entities.Settings settings)
        => BackupBuckets.OwnBucket(settings) is { } own
            ? new BackupBucketView(
                own.Bucket,
                own.Endpoint,
                own.AccessKeyId,
                own.Region,
                own.Prefix,
                own.UsePathStyle,
                settings.BackupsS3SecretAccessKeyEncrypted is { Length: > 0 })
            : null;

    /// <summary>Why this server cannot make a backup at all, or null when it can.</summary>
    public string? ToolsProblem()
    {
        foreach (var program in new[] { BackupTools.PgDump, BackupTools.PgRestore, BackupTools.Age, BackupTools.AgeKeygen })
        {
            if (_tools.Find(program) is null)
                return $"{program} is not installed on this server.";
        }

        return null;
    }

    public static BackupRunView ViewOf(BackupRun run) => new(
        run.Id,
        run.StartedAt,
        run.FinishedAt,
        run.Outcome,
        run.Manual,
        run.FileName,
        run.Place,
        run.Bytes,
        run.CheckedAt is not null,
        run.CheckResult,
        run.RestoreTestResult,
        run.RestoreTestPassed,
        run.Error);

    /// <summary>
    /// The backups check emails by default for whoever already gets health emails (owner's answer
    /// to the plan's Q6), the first time backups are turned on. A watch somebody already turned
    /// off stays off.
    /// </summary>
    private async Task WatchBackupsAsync(CancellationToken ct)
    {
        if (await _db.HealthWatches.AnyAsync(w => w.Check == HealthChecks.Backups, ct))
            return;

        _db.HealthWatches.Add(new HealthWatch { Check = HealthChecks.Backups, On = true });
    }

    /// <summary>Whether Modbot can make the folder and write a file in it.</summary>
    private static string? FolderProblem(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, ".modbot-write-test");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return $"Modbot cannot write to {folder}.";
        }
    }
}
