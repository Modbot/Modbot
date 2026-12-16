using System.Security.Cryptography;
using Amazon.S3;
using Amazon.S3.Model;
using Modbot.Backups.Places;
using Modbot.Evidence.Options;

namespace Modbot.Backups.Tests;

/// <summary>Backups in a real S3 implementation (MinIO): written, read back, listed, pruned, and nothing else touched.</summary>
[Collection(nameof(MinioCollection))]
public sealed class BucketPlaceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 12, 15, 3, 0, 0, TimeSpan.Zero);

    private readonly MinioFixture _minio;
    private readonly string _root = Directory.CreateTempSubdirectory("modbot-bucket-place").FullName;
    private S3EvidenceOptions _options = new();
    private IAmazonS3 _client = null!;

    public BucketPlaceTests(MinioFixture minio) => _minio = minio;

    public async ValueTask InitializeAsync()
    {
        _options = _minio.OptionsFor($"modbot-{Guid.NewGuid():N}");
        _options.Prefix = "deployment-one";
        _client = _minio.CreateClient(_options);
        await _client.PutBucketAsync(new PutBucketRequest { BucketName = _options.Bucket }, TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }

    private BucketPlace Place() => new(_client, _options.Bucket, BackupBuckets.PrefixFor(_options));

    private async Task<(string File, byte[] Hash, long Bytes)> LockedAsync(int size, CancellationToken ct)
    {
        var file = Path.Combine(_root, $"locked-{Guid.NewGuid():N}");
        var bytes = RandomNumberGenerator.GetBytes(size);
        await File.WriteAllBytesAsync(file, bytes, ct);
        return (file, SHA256.HashData(bytes), bytes.Length);
    }

    [Fact]
    public void Backups_go_under_their_own_folder_beside_the_bucket_prefix()
        => Assert.Equal("deployment-one/modbot-backups/", BackupBuckets.PrefixFor(_options));

    /// <summary>Bigger than one 16 MB part, so the upload is a multipart one.</summary>
    [Fact]
    public async Task A_backup_larger_than_a_part_is_written_and_read_back_the_same()
    {
        var ct = TestContext.Current.CancellationToken;
        var (file, hash, bytes) = await LockedAsync((int)BucketPlace.PartBytes + 1_000_000, ct);
        var name = BackupNames.For(At, "m");

        Assert.Null(await Place().PutAsync(name, file, hash, bytes, ct));

        var head = await _client.GetObjectMetadataAsync(_options.Bucket, "deployment-one/modbot-backups/" + name, ct);
        Assert.Equal(bytes, head.ContentLength);
        Assert.Equal([name], await Place().ListAsync(ct));
    }

    [Fact]
    public async Task A_read_back_that_does_not_match_fails_and_leaves_no_backup_named_object()
    {
        var ct = TestContext.Current.CancellationToken;
        var (file, hash, bytes) = await LockedAsync(10_000, ct);
        var name = BackupNames.For(At, "m");

        var problem = await Place().PutAsync(name, file, SHA256.HashData([1, 2, 3]), bytes, ct);

        Assert.NotNull(problem);
        Assert.Empty(await Place().ListAsync(ct));
    }

    [Fact]
    public async Task Pruning_keeps_the_newest_and_leaves_evidence_and_other_objects_alone()
    {
        var ct = TestContext.Current.CancellationToken;
        var place = Place();

        // Evidence's own keys, and a stray file a person put in the backups folder.
        foreach (var key in new[] { "deployment-one/sha256/ab/abcdef", "deployment-one/staging/upload-1", "deployment-one/modbot-backups/readme.txt" })
            await _client.PutObjectAsync(new PutObjectRequest { BucketName = _options.Bucket, Key = key, ContentBody = "x" }, ct);

        var names = new List<string>();
        for (var day = 0; day < 4; day++)
        {
            var (file, hash, bytes) = await LockedAsync(1000, ct);
            var name = BackupNames.For(At.AddDays(day), "m");
            Assert.Null(await place.PutAsync(name, file, hash, bytes, ct));
            names.Add(name);
        }

        foreach (var name in BackupRunner.Prunable(BackupNames.OldestFirst(await place.ListAsync(ct)).ToList(), 2, names[^1]))
            await place.DeleteAsync(name, ct);

        Assert.Equal(names.TakeLast(2), BackupNames.OldestFirst(await place.ListAsync(ct)));

        var everything = (await _client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _options.Bucket }, ct))
            .S3Objects.Select(o => o.Key).ToList();

        Assert.Contains("deployment-one/sha256/ab/abcdef", everything);
        Assert.Contains("deployment-one/staging/upload-1", everything);
        Assert.Contains("deployment-one/modbot-backups/readme.txt", everything);
    }

    [Fact]
    public async Task A_bucket_that_refuses_the_write_is_one_sentence()
    {
        var ct = TestContext.Current.CancellationToken;
        var (file, hash, bytes) = await LockedAsync(1000, ct);

        var missing = new BucketPlace(_client, $"no-such-{Guid.NewGuid():N}", "modbot-backups/");
        var problem = await missing.PutAsync(BackupNames.For(At, "m"), file, hash, bytes, ct);

        Assert.NotNull(problem);
        Assert.StartsWith("Could not write to the bucket", problem, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', problem);
    }

    [Fact]
    public async Task The_start_of_a_backup_is_copied_for_the_key_check()
    {
        var ct = TestContext.Current.CancellationToken;
        var (file, hash, bytes) = await LockedAsync(1_000_000, ct);
        var name = BackupNames.For(At, "m");
        await Place().PutAsync(name, file, hash, bytes, ct);

        var start = await Place().StartOfAsync(name, _root, ct);

        Assert.NotNull(start);
        Assert.Equal(256 * 1024, new FileInfo(start).Length);
    }

    [Fact]
    public async Task The_bucket_test_writes_reads_and_deletes_and_leaves_nothing()
    {
        var ct = TestContext.Current.CancellationToken;

        Assert.Null(await BucketTest.RunAsync(_options, ct));

        var left = await _client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _options.Bucket }, ct);
        Assert.Empty(left.S3Objects ?? []);
    }

    [Fact]
    public async Task The_bucket_test_names_the_step_that_failed()
    {
        var ct = TestContext.Current.CancellationToken;
        var wrong = _minio.OptionsFor(_options.Bucket);
        wrong.SecretAccessKey = "not-the-secret";

        var failed = await BucketTest.RunAsync(wrong, ct);

        Assert.NotNull(failed);
        Assert.Equal("Could not write a test file: the access key or secret was refused.", failed.Sentence);
        Assert.NotEmpty(failed.Detail);
    }

    [Fact]
    public async Task An_endpoint_that_cannot_be_reached_is_a_fixed_sentence_with_nothing_of_its_own()
    {
        var ct = TestContext.Current.CancellationToken;
        var nowhere = _minio.OptionsFor(_options.Bucket);
        nowhere.Endpoint = "http://127.0.0.1:1";

        var failed = await BucketTest.RunAsync(nowhere, ct);

        Assert.Equal("Could not write a test file: the endpoint could not be reached.", failed!.Sentence);
    }
}
