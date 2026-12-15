using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Modbot.Evidence.Options;
using Modbot.Evidence.Storage.S3;

namespace Modbot.Backups.Places;

/// <summary>
/// Proves a bucket can take backups before it is saved: a small test file is written under the
/// backups folder, read back, compared and deleted, the way the evidence settings test a bucket.
/// </summary>
public static class BucketTest
{
    private const string TestName = ".modbot-backup-test";

    /// <summary>Null when it worked; otherwise which step failed, in one sentence.</summary>
    public static async Task<string?> RunAsync(S3EvidenceOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);

        using var client = new AmazonS3Client(
            new BasicAWSCredentials(options.AccessKeyId, options.SecretAccessKey),
            S3EvidenceStore.BuildConfig(options));

        var key = BackupBuckets.PrefixFor(options) + TestName;
        var body = "modbot backup test " + Guid.NewGuid().ToString("n");
        var step = "write a test file";

        try
        {
            await client.PutObjectAsync(new PutObjectRequest { BucketName = options.Bucket, Key = key, ContentBody = body }, ct)
                .ConfigureAwait(false);

            step = "read the test file back";
            using (var response = await client.GetObjectAsync(options.Bucket, key, ct).ConfigureAwait(false))
            using (var reader = new StreamReader(response.ResponseStream))
            {
                if (await reader.ReadToEndAsync(ct).ConfigureAwait(false) != body)
                    return "The test file read back from the bucket was not the one written.";
            }

            step = "delete the test file";
            await client.DeleteObjectAsync(options.Bucket, key, ct).ConfigureAwait(false);

            return null;
        }
        catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException or IOException)
        {
            var reason = e is AmazonS3Exception s3 && !string.IsNullOrWhiteSpace(s3.ErrorCode) ? $"{s3.ErrorCode}. {s3.Message}" : e.Message;
            reason = reason.ReplaceLineEndings(" ").Trim();
            if (reason.Length > 300)
                reason = reason[..300] + "…";
            return $"Could not {step}: {reason}";
        }
    }
}
