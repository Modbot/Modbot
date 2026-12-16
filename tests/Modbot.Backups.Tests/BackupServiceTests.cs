using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Backups.Tests;

/// <summary>The schedule's question to the database: are backups on, and is one due.</summary>
[Collection(nameof(PostgresCollection))]
public sealed class BackupServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture _fixture;
    private string _connectionString = string.Empty;

    public BackupServiceTests(PostgresFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
        => _connectionString = await _fixture.CreateMigratedDatabaseAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await TestDatabases.DropAsync(_fixture.ConnectionString, _connectionString);

    private ModbotContext NewContext()
        => new(new DbContextOptionsBuilder<ModbotContext>().UseNpgsql(_connectionString).Options);

    private static async Task OnAsync(ModbotContext db, bool on, CancellationToken ct)
    {
        var settings = await db.GetSettingsAsync(ct);
        settings.BackupsOn = on;
        settings.BackupsRecoveryPublicKey = "age1test";
        settings.BackupsAtHour = 3;
        await db.SaveChangesAsync(ct);
    }

    [Fact]
    public async Task Nothing_is_due_while_backups_are_off()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();
        await OnAsync(db, on: false, ct);

        Assert.False(await BackupService.IsDueAsync(db, Now, ct));
    }

    [Fact]
    public async Task The_first_one_is_due_once_backups_are_on()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();
        await OnAsync(db, on: true, ct);

        Assert.True(await BackupService.IsDueAsync(db, Now, ct));
    }

    [Fact]
    public async Task A_good_backup_this_morning_means_none_is_due_until_tomorrow()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();
        await OnAsync(db, on: true, ct);

        db.BackupRuns.Add(new BackupRun { StartedAt = Now.AddHours(-7), FinishedAt = Now.AddHours(-6.5), Outcome = BackupOutcomes.Ok });
        await db.SaveChangesAsync(ct);

        Assert.False(await BackupService.IsDueAsync(db, Now, ct));
        Assert.True(await BackupService.IsDueAsync(db, Now.AddHours(17), ct));
    }

    [Fact]
    public async Task A_recent_failure_holds_the_next_one_back()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();
        await OnAsync(db, on: true, ct);

        db.BackupRuns.Add(new BackupRun { StartedAt = Now.AddHours(-1), FinishedAt = Now.AddMinutes(-50), Outcome = BackupOutcomes.Failed, Error = "x" });
        await db.SaveChangesAsync(ct);

        Assert.False(await BackupService.IsDueAsync(db, Now, ct));
        Assert.True(await BackupService.IsDueAsync(db, Now.AddHours(3), ct));
    }
}
