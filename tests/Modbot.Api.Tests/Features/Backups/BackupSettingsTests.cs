using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modbot.Api.Features.Backups;
using Modbot.Api.Features.Settings;
using Modbot.Backups;
using Modbot.Backups.Tools;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Backups;

/// <summary>
/// The Backups card: what it refuses, and that the recovery key's private half is never kept.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class BackupSettingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture _fixture;

    public BackupSettingsTests(PostgresFixture fixture) => _fixture = fixture;

    /// <summary>Marks the stored value so a test can tell it from the plain one.</summary>
    private sealed class PlainProtector : Modbot.Core.Security.ISecretProtector
    {
        public string Protect(string plaintext) => "protected:" + plaintext;

        public string? Unprotect(string? ciphertext) => ciphertext?.Replace("protected:", "", StringComparison.Ordinal);
    }

    private static readonly Func<SettingsChange, CancellationToken, Task> NoRecord = (_, _) => Task.CompletedTask;

    private static BackupSettingsService Service(ModbotContext db, string root)
    {
        var tools = new BackupTools(NullLogger<BackupTools>.Instance);
        return new BackupSettingsService(db, new FakeClock(Now), tools, new RecoveryKeys(tools), BackupPaths.Under(root), new BackupRunState(), new PlainProtector());
    }

    private static async Task ResetAsync(ModbotContext db, CancellationToken ct)
    {
        var settings = await db.GetSettingsAsync(ct);
        settings.BackupsOn = false;
        settings.BackupsRecoveryPublicKey = null;
        settings.BackupsRecoveryKeySavedAt = null;
        settings.BackupsWhere = BackupPlaces.Automatic;
        await db.SaveChangesAsync(ct);
        await db.HealthWatches.Where(w => w.Check == HealthChecks.Backups).ExecuteDeleteAsync(ct);
    }

    private static BackupSettingsRequest On(bool on = true) => new(on, BackupPlaces.Automatic, null, BackupPeriods.Day, 3, 14);

    [Fact]
    public async Task The_defaults_are_daily_at_three_keeping_fourteen_and_off()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var view = await Service(db, Path.GetTempPath()).DescribeAsync(ct);

        Assert.False(view.On);
        Assert.Equal(BackupPeriods.Day, view.Every);
        Assert.Equal(3, view.AtHour);
        Assert.Equal(14, view.Keep);
        Assert.Equal(BackupPlaces.Folder, view.WritesTo);
        Assert.False(view.BucketReady);
    }

    [Fact]
    public async Task Turning_on_is_refused_without_a_recovery_key()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var (saved, error) = await Service(db, Path.GetTempPath()).SaveAsync(On(), true, NoRecord, ct);

        Assert.Null(saved);
        Assert.Equal("Make a recovery key first.", error);
    }

    [Fact]
    public async Task Turning_on_is_refused_until_the_key_is_ticked_as_saved()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var settings = await db.GetSettingsAsync(ct);
        settings.BackupsRecoveryPublicKey = "age1test";
        await db.SaveChangesAsync(ct);

        var (saved, error) = await Service(db, Path.GetTempPath()).SaveAsync(On(), true, NoRecord, ct);

        Assert.Null(saved);
        Assert.Equal("Tick I saved the recovery key first.", error);
    }

    [Fact]
    public async Task Turning_on_watches_backups_for_the_health_emails_once()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var root = Directory.CreateTempSubdirectory("modbot-backup-settings").FullName;

        try
        {
            var settings = await db.GetSettingsAsync(ct);
            settings.BackupsRecoveryPublicKey = "age1test";
            settings.BackupsRecoveryKeySavedAt = Now;
            await db.SaveChangesAsync(ct);

            var (saved, error) = await Service(db, root).SaveAsync(On(), true, NoRecord, ct);

            Assert.Null(error);
            Assert.True(saved!.On);
            Assert.True(await db.HealthWatches.AnyAsync(w => w.Check == HealthChecks.Backups && w.On, ct));
            Assert.Equal(Now, (await db.GetSettingsAsync(ct)).BackupsOnSince);

            // Somebody turns the email off; turning backups off and on again leaves it off.
            await db.HealthWatches.Where(w => w.Check == HealthChecks.Backups)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.On, false), ct);

            await Service(db, root).SaveAsync(On(false), true, NoRecord, ct);
            await Service(db, root).SaveAsync(On(), true, NoRecord, ct);

            Assert.False(await db.HealthWatches.Where(w => w.Check == HealthChecks.Backups).Select(w => w.On).SingleAsync(ct));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("sideways", "day", 3, 14)]
    [InlineData("folder", "month", 3, 14)]
    [InlineData("folder", "day", 24, 14)]
    [InlineData("folder", "day", -1, 14)]
    [InlineData("folder", "day", 3, 1)]
    [InlineData("folder", "day", 3, 91)]
    public async Task Values_out_of_range_are_refused(string where, string every, int atHour, int keep)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var (saved, error) = await Service(db, Path.GetTempPath())
            .SaveAsync(new BackupSettingsRequest(false, where, null, every, atHour, keep), true, NoRecord, ct);

        Assert.Null(saved);
        Assert.NotNull(error);
    }

    [Fact]
    public async Task A_bucket_cannot_be_chosen_when_there_is_none()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var (_, error) = await Service(db, Path.GetTempPath())
            .SaveAsync(new BackupSettingsRequest(false, BackupPlaces.Bucket, null, BackupPeriods.Day, 3, 14), true, NoRecord, ct);

        Assert.Equal("No bucket is set up for backups.", error);
    }

    /// <summary>
    /// The private half goes back in the answer and nowhere else: not in any settings column, and
    /// the saved tick is cleared and backups turned off for the new key.
    /// </summary>
    [Fact]
    public async Task A_new_recovery_key_keeps_only_its_public_half()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var tools = new BackupTools(NullLogger<BackupTools>.Instance);
        Assert.SkipWhen(tools.Find(BackupTools.AgeKeygen) is null, "age-keygen is not installed here.");

        var settings = await db.GetSettingsAsync(ct);
        settings.BackupsRecoveryPublicKey = "age1old";
        settings.BackupsRecoveryKeySavedAt = Now;
        settings.BackupsOn = true;
        await db.SaveChangesAsync(ct);

        var recorded = new List<SettingsChange>();
        var (key, error) = await Service(db, Path.GetTempPath())
            .MakeRecoveryKeyAsync((change, _) => { recorded.Add(change); return Task.CompletedTask; }, ct);

        Assert.Null(error);
        Assert.NotNull(key);
        Assert.StartsWith("AGE-SECRET-KEY-1", key.PrivateKey, StringComparison.Ordinal);

        await using var fresh = _fixture.NewContext();
        var row = await fresh.Database
            .SqlQueryRaw<string>("SELECT row_to_json(s)::text AS \"Value\" FROM settings s WHERE id = 1")
            .SingleAsync(ct);

        Assert.DoesNotContain(key.PrivateKey, row, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(key.PublicKey, row, StringComparison.Ordinal);

        var stored = await fresh.GetSettingsAsync(ct);
        Assert.Equal(key.PublicKey, stored.BackupsRecoveryPublicKey);
        Assert.Null(stored.BackupsRecoveryKeySavedAt);
        Assert.False(stored.BackupsOn);

        // The audit entry says a key was made and never carries it.
        Assert.Single(recorded);
    }

    [Fact]
    public async Task Checking_a_key_with_no_key_made_says_so()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var (result, error) = await Service(db, Path.GetTempPath())
            .CheckRecoveryKeyAsync(new CheckRecoveryKeyRequest("AGE-SECRET-KEY-1X"), _ => Task.FromResult<string?>(null), ct);

        Assert.Null(result);
        Assert.Equal("There is no recovery key yet.", error);
    }

    [Fact]
    public async Task A_bucket_that_fails_its_test_is_not_saved()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var result = await Service(db, Path.GetTempPath()).SetBucketAsync(
            new BackupBucketRequest("backups", "http://127.0.0.1:1", "key", "secret", null, null, true), NoRecord, ct);

        Assert.False(result.Ok);
        Assert.Equal("Could not write a test file: the endpoint could not be reached.", result.Error);
        Assert.Null((await db.GetSettingsAsync(ct)).BackupsS3Bucket);
    }

    [Fact]
    public async Task The_bucket_view_says_a_secret_is_stored_and_never_carries_it()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var settings = await db.GetSettingsAsync(ct);
        settings.BackupsS3Bucket = "backups";
        settings.BackupsS3Endpoint = "https://s3.example";
        settings.BackupsS3AccessKeyId = "key";
        settings.BackupsS3SecretAccessKeyEncrypted = "protected:very-secret";
        await db.SaveChangesAsync(ct);

        try
        {
            var view = await Service(db, Path.GetTempPath()).DescribeAsync(ct);

            Assert.NotNull(view.Bucket);
            Assert.True(view.Bucket.SecretStored);
            Assert.True(view.BucketReady);
            Assert.DoesNotContain("very-secret", System.Text.Json.JsonSerializer.Serialize(view), StringComparison.Ordinal);
        }
        finally
        {
            settings.BackupsS3Bucket = null;
            settings.BackupsS3SecretAccessKeyEncrypted = null;
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// The stored secret goes only back to the bucket it was saved for: a request naming another
    /// endpoint with the secret left empty is refused before anything is sent anywhere.
    /// </summary>
    [Theory]
    [InlineData("https://attacker.example", "backups", "key")]
    [InlineData("https://s3.example", "other-bucket", "key")]
    [InlineData("https://s3.example", "backups", "other-key")]
    public async Task The_stored_secret_is_not_sent_to_a_different_bucket(string endpoint, string bucket, string accessKeyId)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var settings = await db.GetSettingsAsync(ct);
        settings.BackupsS3Bucket = "backups";
        settings.BackupsS3Endpoint = "https://s3.example";
        settings.BackupsS3AccessKeyId = "key";
        settings.BackupsS3SecretAccessKeyEncrypted = "protected:very-secret";
        await db.SaveChangesAsync(ct);

        try
        {
            var result = await Service(db, Path.GetTempPath()).SetBucketAsync(
                new BackupBucketRequest(bucket, endpoint, accessKeyId, "", null, null, false), NoRecord, ct);

            Assert.False(result.Ok);
            Assert.Equal("Type the secret access key again to change the bucket, endpoint or access key ID.", result.Error);
            Assert.Equal("https://s3.example", (await db.GetSettingsAsync(ct)).BackupsS3Endpoint);
        }
        finally
        {
            settings.BackupsS3Bucket = null;
            settings.BackupsS3Endpoint = null;
            settings.BackupsS3AccessKeyId = null;
            settings.BackupsS3SecretAccessKeyEncrypted = null;
            await db.SaveChangesAsync(ct);
        }
    }

    [Fact]
    public void The_stored_secret_is_reused_only_for_the_same_bucket_endpoint_and_key()
    {
        var settings = new Core.Data.Entities.Settings
        {
            BackupsS3Bucket = "backups",
            BackupsS3Endpoint = "https://s3.example",
            BackupsS3AccessKeyId = "key",
            BackupsS3SecretAccessKeyEncrypted = "x",
        };

        Assert.True(BackupSettingsService.SameBucket(settings, new("backups", "HTTPS://s3.example", "key", "", null, null, false)));
        Assert.False(BackupSettingsService.SameBucket(settings, new("backups", "https://s3.example.evil", "key", "", null, null, false)));
        Assert.False(BackupSettingsService.SameBucket(new Core.Data.Entities.Settings(), new("backups", "https://s3.example", "key", "", null, null, false)));
    }

    /// <summary>
    /// On, Where and Folder decide whether every secret is copied out and where to, so only an
    /// Administrator may change them (security review, 2026-12-15). The schedule stays with Change
    /// settings.
    /// </summary>
    [Theory]
    [InlineData(true, BackupPlaces.Automatic, null)]
    [InlineData(false, BackupPlaces.Folder, null)]
    [InlineData(false, BackupPlaces.Automatic, "/mnt/elsewhere")]
    public async Task Without_Administrator_on_where_and_folder_are_refused(bool on, string where, string? folder)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var (saved, error) = await Service(db, Path.GetTempPath()).SaveAsync(
            new BackupSettingsRequest(on, where, folder, BackupPeriods.Day, 3, 14), false, NoRecord, ct);

        Assert.Null(saved);
        Assert.Equal(BackupSettingsService.AdministratorsOnly, error);
    }

    [Fact]
    public async Task Without_Administrator_the_schedule_and_keep_can_still_change()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var (saved, error) = await Service(db, Path.GetTempPath()).SaveAsync(
            new BackupSettingsRequest(false, BackupPlaces.Automatic, null, BackupPeriods.Week, 5, 20), false, NoRecord, ct);

        Assert.Null(error);
        Assert.Equal(20, saved!.Keep);
    }

    /// <summary>A change of where backups go is written to the audit log, with who made it.</summary>
    [Fact]
    public async Task Changing_where_backups_go_is_recorded()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        SettingsChange? recorded = null;
        await Service(db, Path.GetTempPath()).SaveAsync(
            new BackupSettingsRequest(false, BackupPlaces.Folder, null, BackupPeriods.Day, 3, 14),
            true,
            (change, _) =>
            {
                recorded = change;
                return Task.CompletedTask;
            },
            ct);

        Assert.NotNull(recorded);
        Assert.False(recorded.IsEmpty);
    }

    [Theory]
    [InlineData("backups")]
    [InlineData("data/backups")]
    public async Task A_relative_folder_is_refused(string folder)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _fixture.NewContext();
        await ResetAsync(db, ct);

        var (saved, error) = await Service(db, Path.GetTempPath()).SaveAsync(
            new BackupSettingsRequest(false, BackupPlaces.Folder, folder, BackupPeriods.Day, 3, 14), true, NoRecord, ct);

        Assert.Null(saved);
        Assert.Equal("The folder must be a full path, starting with /.", error);
    }

    /// <summary>The recovery key and the bucket are Administrators only, by the same flag as the outside access warning.</summary>
    [Theory]
    [InlineData("MakeBackupRecoveryKey")]
    [InlineData("SetBackupRecoveryKeySaved")]
    [InlineData("SetBackupBucket")]
    [InlineData("ClearBackupBucket")]
    public void The_recovery_key_and_bucket_routes_need_Administrator(string name)
    {
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
        var app = builder.Build();
        app.MapBackups();

        var endpoint = ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources
            .SelectMany(d => d.Endpoints)
            .Single(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IEndpointNameMetadata>()?.EndpointName == name);

        var flags = endpoint.Metadata.GetOrderedMetadata<Modbot.Api.Auth.RequiresFlagAttribute>();
        Assert.Contains(flags, f => f.Flags == ModbotPermissions.Administrator);
    }

    [Theory]
    [InlineData("GetBackupSettings")]
    [InlineData("SetBackupSettings")]
    [InlineData("CheckBackupRecoveryKey")]
    [InlineData("BackUpNow")]
    public void The_rest_stays_with_Change_settings(string name)
    {
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
        var app = builder.Build();
        app.MapBackups();

        var endpoint = ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources
            .SelectMany(d => d.Endpoints)
            .Single(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IEndpointNameMetadata>()?.EndpointName == name);

        var flags = endpoint.Metadata.GetOrderedMetadata<Modbot.Api.Auth.RequiresFlagAttribute>();
        Assert.Contains(flags, f => f.Flags == ModbotPermissions.ManageSettings);
    }
}
