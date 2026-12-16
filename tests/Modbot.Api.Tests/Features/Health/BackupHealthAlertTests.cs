using Microsoft.EntityFrameworkCore;
using Modbot.Api.Features.Health.Alerts;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Email;
using Modbot.Core.Notifications;
using Modbot.Core.Time;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Health;

/// <summary>The backups check: one alert when backups go stale, one when they are good again, none while they are off.</summary>
[Collection(nameof(PostgresCollection))]
public sealed class BackupHealthAlertTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture _db;

    public BackupHealthAlertTests(PostgresFixture db) => _db = db;

    private sealed class StubSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];

        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<SendOutcome> SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            Sent.Add(message);
            return Task.FromResult(SendOutcome.Ok);
        }

        public Task<bool> WouldQueueAsync(EmailKind kind, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class MovingClock(DateTimeOffset now) : IModbotClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;

        public void Advance(TimeSpan by) => UtcNow += by;
    }

    private async Task<(ModbotContext Db, MovingClock Clock, StubSender Sender)> ReadyAsync(bool backupsOn, CancellationToken ct)
    {
        var db = _db.NewContext();

        await db.HealthWatches.ExecuteDeleteAsync(ct);
        await db.HealthAlertRecipients.ExecuteDeleteAsync(ct);
        await db.HealthAlertSettings.ExecuteDeleteAsync(ct);
        await db.NotificationSends.ExecuteDeleteAsync(ct);
        await db.NotificationsForPeople.ExecuteDeleteAsync(ct);
        await db.Notifications.ExecuteDeleteAsync(ct);
        await db.NotificationChoices.ExecuteDeleteAsync(ct);
        await db.BackupRuns.ExecuteDeleteAsync(ct);
        await db.Users.Where(u => u.Email == "backups-keeper@example.com").ExecuteDeleteAsync(ct);

        var user = new ModbotUser
        {
            Id = Guid.NewGuid(),
            Username = $"keeper_{Guid.NewGuid():N}",
            UsernameNormalized = $"KEEPER_{Guid.NewGuid():N}".ToUpperInvariant(),
            Email = "backups-keeper@example.com",
            PasswordHash = "x",
        };

        db.Users.Add(user);
        db.HealthAlertRecipients.Add(new HealthAlertRecipient { UserId = user.Id });

        // The backups check is a warning, and email carries only critical things as they happen unless
        // the person asks for warnings too. This recipient has.
        db.NotificationChoices.Add(new NotificationChoice
        {
            UserId = user.Id,
            Channel = NotificationChannels.Email,
            Level = NotificationLevels.Warning,
        });
        db.HealthWatches.Add(new HealthWatch { Check = HealthChecks.Backups, On = true });
        db.HealthAlertSettings.Add(new HealthAlertSettings { Id = 1, QuietHours = 6 });

        var settings = await db.GetSettingsAsync(ct);
        settings.BackupsOn = backupsOn;
        settings.BackupsOnSince = Start.AddDays(-10);
        settings.BackupsEvery = BackupPeriods.Day;

        db.BackupRuns.Add(new BackupRun
        {
            StartedAt = Start.AddHours(-40),
            FinishedAt = Start.AddHours(-39),
            Outcome = BackupOutcomes.Ok,
            Bytes = 1000,
            CheckedAt = Start.AddHours(-39),
        });

        await db.SaveChangesAsync(ct);

        return (db, new MovingClock(Start), new StubSender());
    }

    private static IEnumerable<INotificationChannel> Channels(StubSender sender) => [new EmailNotificationChannel(sender)];

    private static async Task<HealthAlertRun> RunAsync(ModbotContext db, MovingClock clock, StubSender sender, CancellationToken ct)
    {
        var run = await new HealthAlertChecker(db, clock, new Notifier(db, clock, Channels(sender))).RunOnceAsync(ct);
        await new NotificationPass(db, clock, Channels(sender)).RunOnceAsync(ct);
        return run;
    }

    [Fact]
    public async Task An_old_backup_raises_one_alert_and_a_new_one_one_recovery()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, clock, sender) = await ReadyAsync(backupsOn: true, ct);
        await using var _ = db;

        var first = await RunAsync(db, clock, sender, ct);

        Assert.Equal([HealthChecks.Backups], first.Problems);
        Assert.Single(sender.Sent);
        Assert.Contains("Backups", sender.Sent[0].Subject, StringComparison.Ordinal);

        // Still old a few minutes later: counted, not sent again.
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Empty((await RunAsync(db, clock, sender, ct)).Problems);
        Assert.Single(sender.Sent);

        // A good backup arrives.
        db.BackupRuns.Add(new BackupRun { StartedAt = clock.UtcNow, FinishedAt = clock.UtcNow, Outcome = BackupOutcomes.Ok, CheckedAt = clock.UtcNow });
        await db.SaveChangesAsync(ct);
        clock.Advance(TimeSpan.FromMinutes(10));

        var back = await RunAsync(db, clock, sender, ct);

        Assert.Equal([HealthChecks.Backups], back.Recoveries);
        Assert.Equal(2, sender.Sent.Count);
        Assert.Contains("working again", sender.Sent[1].Subject, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Backups_that_are_off_send_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, clock, sender) = await ReadyAsync(backupsOn: false, ct);
        await using var _ = db;

        var run = await RunAsync(db, clock, sender, ct);

        Assert.Empty(run.Problems);
        Assert.Empty(sender.Sent);
    }
}
