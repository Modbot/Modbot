using System.Net;
using System.Security.Cryptography;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Transfer;
using Modbot.Evidence.Options;
using Modbot.Evidence.Storage.S3;

namespace Modbot.Backups.Places;

/// <summary>
/// Backups in an S3-compatible bucket, under <c>modbot-backups/</c>.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Memory stays bounded however big the backup is.</strong> The locked file is already on
/// disk, so it is sent in 16 MB parts read from the file, and read back as a stream that is hashed
/// as it arrives; no whole backup is ever held in memory.
/// </para>
/// <para>
/// The client is built exactly as the evidence store builds its own
/// (<see cref="S3EvidenceStore.BuildConfig"/>): same URL style, same signing region, same checksum
/// setting, so a bucket that works for evidence works here.
/// </para>
/// <para>
/// Buckets on Railway have no versioning, so a delete here is final. Only names that are backups'
/// are ever deleted, and only under the backups folder.
/// </para>
/// </remarks>
public sealed class BucketPlace : IBackupPlace, IDisposable
{
    /// <summary>The size of each uploaded part.</summary>
    public const long PartBytes = 16L * 1024 * 1024;

    /// <summary>How much of a backup is copied for Check my recovery key: well past age's first 64 KB piece.</summary>
    private const long StartBytes = 256 * 1024;

    private readonly IAmazonS3 _client;
    private readonly bool _ownsClient;
    private readonly string _bucket;
    private readonly string _prefix;

    public BucketPlace(IAmazonS3 client, string bucket, string prefix, bool ownsClient = false)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(bucket);

        _client = client;
        _bucket = bucket;
        _prefix = prefix;
        _ownsClient = ownsClient;
    }

    /// <summary>A place on the bucket these options name, with a client of its own.</summary>
    public static BucketPlace Create(S3EvidenceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var client = new AmazonS3Client(
            new BasicAWSCredentials(options.AccessKeyId, options.SecretAccessKey),
            S3EvidenceStore.BuildConfig(options));

        return new BucketPlace(client, options.Bucket, BackupBuckets.PrefixFor(options), ownsClient: true);
    }

    public string Kind => "bucket";

    public async Task<string?> PutAsync(string name, string lockedFile, byte[] sha256, long bytes, CancellationToken ct)
    {
        Refuse(name);
        var key = _prefix + name;

        try
        {
            using (var transfer = new TransferUtility(_client))
            {
                await transfer.UploadAsync(
                    new TransferUtilityUploadRequest
                    {
                        BucketName = _bucket,
                        Key = key,
                        FilePath = lockedFile,
                        PartSize = PartBytes,
                        ContentType = "application/octet-stream",
                    },
                    ct).ConfigureAwait(false);
            }

            var (hash, length) = await ReadBackAsync(key, ct).ConfigureAwait(false);

            if (length == bytes && CryptographicOperations.FixedTimeEquals(hash, sha256))
                return null;

            // A copy that is not the backup must not carry a backup's name.
            await DeleteKeyAsync(key, ct).ConfigureAwait(false);
            return "The backup read back from the bucket was not the same as the one written.";
        }
        catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException or IOException)
        {
            return $"Could not write to the bucket {_bucket}: {Sentence(e)}";
        }
    }

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken ct)
    {
        var names = new List<string>();
        string? token = null;

        do
        {
            var page = await _client.ListObjectsV2Async(
                new ListObjectsV2Request { BucketName = _bucket, Prefix = _prefix, ContinuationToken = token },
                ct).ConfigureAwait(false);

            foreach (var item in page.S3Objects ?? [])
            {
                var name = item.Key[_prefix.Length..];
                if (BackupNames.IsBackup(name))
                    names.Add(name);
            }

            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        }
        while (token is not null);

        return names;
    }

    public Task DeleteAsync(string name, CancellationToken ct)
    {
        Refuse(name);
        return DeleteKeyAsync(_prefix + name, ct);
    }

    public async Task<string?> StartOfAsync(string name, string workFolder, CancellationToken ct)
    {
        Refuse(name);

        var target = Path.Combine(workFolder, "key-check.age");

        try
        {
            using var response = await _client.GetObjectAsync(
                new GetObjectRequest { BucketName = _bucket, Key = _prefix + name, ByteRange = new ByteRange(0, StartBytes - 1) },
                ct).ConfigureAwait(false);

            await using var file = FolderPlace.OwnerOnly(target);
            await response.ResponseStream.CopyToAsync(file, ct).ConfigureAwait(false);
            return target;
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
            _client.Dispose();
    }

    private async Task<(byte[] Hash, long Bytes)> ReadBackAsync(string key, CancellationToken ct)
    {
        using var response = await _client.GetObjectAsync(_bucket, key, ct).ConfigureAwait(false);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        var buffer = new byte[81920];
        long total = 0;
        int read;

        while ((read = await response.ResponseStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            total += read;
        }

        return (sha.GetHashAndReset(), total);
    }

    private async Task DeleteKeyAsync(string key, CancellationToken ct)
    {
        try
        {
            await _client.DeleteObjectAsync(_bucket, key, ct).ConfigureAwait(false);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            // Already gone.
        }
    }

    private static string Sentence(Exception e)
    {
        var text = e is AmazonS3Exception s3 && !string.IsNullOrWhiteSpace(s3.ErrorCode)
            ? $"{s3.ErrorCode}. {s3.Message}"
            : e.Message;

        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length <= 300 ? text : text[..300] + "…";
    }

    private static void Refuse(string name)
    {
        if (!BackupNames.IsBackup(name))
            throw new ArgumentException("That is not a backup's name.", nameof(name));
    }
}
