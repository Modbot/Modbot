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

    /// <summary>
    /// Null when it worked. Otherwise which step failed and a short category of why, for the caller,
    /// and what the endpoint said, trimmed, for the log only: the endpoint is whatever the request
    /// named, and its own words must not be handed back to whoever asked.
    /// </summary>
    public static async Task<BucketTestFailure?> RunAsync(S3EvidenceOptions options, CancellationToken ct)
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
                    return new BucketTestFailure("The test file read back from the bucket was not the one written.", "content differed");
            }

            step = "delete the test file";
            await client.DeleteObjectAsync(options.Bucket, key, ct).ConfigureAwait(false);

            return null;
        }
        catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException or IOException)
        {
            return new BucketTestFailure($"Could not {step}: {Category(e)}", Trim($"{e.GetType().Name}: {e.Message}"));
        }
    }

    /// <summary>A short, fixed sentence for what kind of failure it was. Never the endpoint's own words.</summary>
    internal static string Category(Exception e) => e switch
    {
        AmazonS3Exception { ErrorCode: "AccessDenied" or "InvalidAccessKeyId" or "SignatureDoesNotMatch" or "Forbidden" }
            => "the access key or secret was refused.",
        AmazonS3Exception { ErrorCode: "NoSuchBucket" } => "there is no such bucket.",
        AmazonS3Exception { StatusCode: System.Net.HttpStatusCode.Forbidden } => "the access key or secret was refused.",
        AmazonS3Exception { StatusCode: System.Net.HttpStatusCode.NotFound } => "there is no such bucket.",
        AmazonServiceException => "the bucket answered with an error.",
        _ => "the endpoint could not be reached.",
    };

    private static string Trim(string text)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length <= 300 ? text : text[..300] + "…";
    }
}

/// <summary>Why a bucket test failed.</summary>
/// <param name="Sentence">For the caller: the step and a fixed category.</param>
/// <param name="Detail">For the log only: what the endpoint said, trimmed.</param>
public sealed record BucketTestFailure(string Sentence, string Detail);
