using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Features.Companion.HealthReports;
using Modbot.Api.Features.Health.Alerts;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Notifications;
using Modbot.Core.Users;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Health;

/// <summary>
/// Telling the health alert recipients when a paired companion goes quiet during an event, and
/// when it is back: said once each way, never for a companion that is away on purpose, and kept
/// across a restart. Written, not run (Docker needed).
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CompanionQuietCheckerTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Start = new(2026, 9, 16, 12, 0, 0, TimeSpan.Zero);

    private sealed record Rig(FakeClock Clock, string Person, Guid DeviceId);

    /// <summary>
    /// A clean deployment with one recipient, one companion last heard at <see cref="Start"/> and
    /// (unless told otherwise) an event that runs from an hour before to three hours after it.
    /// </summary>
    private async Task<Rig> ReadyAsync(
        bool withEvent = true,
        bool recipient = true,
        bool paused = false,
        bool turnedOff = false,
        bool closing = false,
        bool revoked = false,
        TimeSpan? heardAgo = null)
    {
        await using var context = db.NewContext();

        await context.HealthAlertRecipients.ExecuteDeleteAsync(Ct);
        await context.HealthAlertSettings.ExecuteDeleteAsync(Ct);
        await context.NotificationSends.ExecuteDeleteAsync(Ct);
        await context.NotificationsForPeople.ExecuteDeleteAsync(Ct);
        await context.Notifications.ExecuteDeleteAsync(Ct);
        await context.NotificationChoices.ExecuteDeleteAsync(Ct);
        await context.CompanionDevices.ExecuteDeleteAsync(Ct);
        await context.CalendarEvents.IgnoreAutoIncludes().ExecuteDeleteAsync(Ct);

        context.HealthAlertSettings.Add(new HealthAlertSettings { Id = 1, QuietHours = 6 });

        if (recipient)
            await AddRecipientAsync(context);

        var person = $"pc_{Guid.NewGuid():N}";
        var owner = await TestAccounts.CreateAsync(
            context, person, TestAccounts.Password, ModbotPermissions.PairCompanion, linked: true, Ct);

        var deviceId = Guid.NewGuid();
        var heard = Start - (heardAgo ?? TimeSpan.Zero);

        context.CompanionDevices.Add(new CompanionDeviceRecord
        {
            Id = deviceId,
            TokenHash = Guid.NewGuid().ToString("N"),
            CompanionVersion = "2026.9.0",
            Platform = "windows",
            IssuedToUserId = owner.Id,
            IssuedAt = Start.AddDays(-30),
            RevokedAt = revoked ? Start.AddMinutes(-5) : null,
        });

        context.CompanionHealth.Add(new CompanionHealthRecord
        {
            DeviceId = deviceId,
            ReportedAt = heard,
            Paused = paused,
            TurnedOff = turnedOff,
            Closing = closing,
            LogReading = "healthy",
            Clips = "recording",
            Microphone = "listening",
            Overlay = "on",
            LiveLink = "live",
        });

        if (withEvent)
            context.CalendarEvents.Add(Event("Movie night", Start.AddHours(-1), Start.AddHours(3), "UTC", CalendarRepeats.None));

        await context.SaveChangesAsync(Ct);

        return new Rig(new FakeClock(Start), person, deviceId);
    }

    private static CalendarEvent Event(string title, DateTimeOffset starts, DateTimeOffset ends, string zone, string repeat) => new()
    {
        Id = Guid.CreateVersion7(),
        Title = title,
        StartsAt = starts,
        EndsAt = ends,
        TimeZone = zone,
        Repeat = repeat,
        State = CalendarEventStates.Scheduled,
        CreatedAt = Start,
        UpdatedAt = Start,
    };

    private async Task AddRecipientAsync(ModbotContext context)
    {
        var keeper = await TestAccounts.CreateAsync(
            context, $"keeper_{Guid.NewGuid():N}", TestAccounts.Password, ModbotPermissions.ViewOperationalLog, linked: true, Ct);

        context.HealthAlertRecipients.Add(new HealthAlertRecipient { UserId = keeper.Id });
        await context.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// One pass, the way the host runs it: a fresh scope each time (so nothing is carried between
    /// passes but the rows), over <paramref name="memory"/>.
    /// </summary>
    private async Task<CompanionQuietRun> RunAsync(Rig rig, CompanionHealthMemory? memory = null)
    {
        await using var context = db.NewContext();

        var checker = new CompanionQuietChecker(
            context,
            rig.Clock,
            new Notifier(context, rig.Clock, []),
            new UserAccountService(context, new PasswordHasher<ModbotUser>(), rig.Clock),
            memory ?? new CompanionHealthMemory());

        return await checker.RunOnceAsync(Ct);
    }

    private async Task<int> NoticesAsync(string kind)
    {
        await using var context = db.NewContext();
        return await context.Notifications.CountAsync(n => n.Kind == kind, Ct);
    }

    /// <summary>What a report from the companion does to its row: heard now, no longer found quiet.</summary>
    private async Task HeardAgainAsync(Rig rig)
    {
        var now = rig.Clock.UtcNow;

        await using var context = db.NewContext();
        await context.CompanionHealth.Where(h => h.DeviceId == rig.DeviceId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(h => h.ReportedAt, now)
                .SetProperty(h => h.QuietSince, (DateTimeOffset?)null), Ct);
    }

    [Fact]
    public async Task QuietForOverFifteenMinutesDuringAnEvent_IsSaidOnce()
    {
        var rig = await ReadyAsync();

        rig.Clock.Advance(TimeSpan.FromMinutes(16));
        var first = await RunAsync(rig);

        Assert.Equal([rig.Person], first.Quiet);
        Assert.Empty(first.Back);
        Assert.Equal(1, await NoticesAsync(NotificationKinds.CompanionQuiet));

        // Still quiet, already said.
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        var next = await RunAsync(rig);

        Assert.Empty(next.Quiet);
        Assert.Empty(next.Back);
        Assert.Equal(1, await NoticesAsync(NotificationKinds.CompanionQuiet));
    }

    [Fact]
    public async Task QuietForUnderFifteenMinutes_SaysNothing()
    {
        var rig = await ReadyAsync();

        rig.Clock.Advance(TimeSpan.FromMinutes(14));
        var run = await RunAsync(rig);

        Assert.Empty(run.Quiet);
        Assert.Equal(0, await NoticesAsync(NotificationKinds.CompanionQuiet));
    }

    [Fact]
    public async Task AReportAfterBeingQuiet_IsSaidOnceAsBack()
    {
        var rig = await ReadyAsync();

        rig.Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Single((await RunAsync(rig)).Quiet);

        rig.Clock.Advance(TimeSpan.FromMinutes(6));
        await HeardAgainAsync(rig);

        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var back = await RunAsync(rig);

        Assert.Equal([rig.Person], back.Back);
        Assert.Empty(back.Quiet);
        Assert.Equal(1, await NoticesAsync(NotificationKinds.CompanionBack));

        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        var after = await RunAsync(rig);

        Assert.Empty(after.Back);
        Assert.Empty(after.Quiet);
        Assert.Equal(1, await NoticesAsync(NotificationKinds.CompanionBack));
    }

    [Fact]
    public async Task WithNoEventOn_NothingIsSaid()
    {
        var rig = await ReadyAsync(withEvent: false);

        rig.Clock.Advance(TimeSpan.FromMinutes(16));
        var run = await RunAsync(rig);

        Assert.Empty(run.Quiet);
        Assert.Equal(0, await NoticesAsync(NotificationKinds.CompanionQuiet));
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("turnedOff")]
    [InlineData("closing")]
    public async Task ACompanionThatSaidItWasGoingAway_IsNeverQuiet(string flag)
    {
        var rig = await ReadyAsync(
            paused: flag == "paused", turnedOff: flag == "turnedOff", closing: flag == "closing");

        rig.Clock.Advance(TimeSpan.FromMinutes(40));
        var run = await RunAsync(rig);

        Assert.Empty(run.Quiet);
        Assert.Equal(0, await NoticesAsync(NotificationKinds.CompanionQuiet));
    }

    [Fact]
    public async Task ARevokedCompanion_IsNeverQuiet()
    {
        var rig = await ReadyAsync(revoked: true);

        rig.Clock.Advance(TimeSpan.FromMinutes(40));
        var run = await RunAsync(rig);

        Assert.Empty(run.Quiet);
        Assert.Equal(0, await NoticesAsync(NotificationKinds.CompanionQuiet));
    }

    [Fact]
    public async Task ACompanionLastHeardEightDaysAgo_IsNotExpected()
    {
        var rig = await ReadyAsync(heardAgo: TimeSpan.FromDays(8));

        var run = await RunAsync(rig);

        Assert.Empty(run.Quiet);
        Assert.Equal(0, await NoticesAsync(NotificationKinds.CompanionQuiet));
    }

    [Fact]
    public async Task ARestart_DoesNotSayItAgain()
    {
        var rig = await ReadyAsync();
        var before = new CompanionHealthMemory();

        rig.Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Single((await RunAsync(rig, before)).Quiet);

        // A new checker over a new memory and a new context, over the same rows.
        rig.Clock.Advance(TimeSpan.FromMinutes(10));
        var after = await RunAsync(rig, new CompanionHealthMemory());

        Assert.Empty(after.Quiet);
        Assert.Empty(after.Back);
        Assert.Equal(1, await NoticesAsync(NotificationKinds.CompanionQuiet));
    }

    [Fact]
    public async Task WithNobodyToTell_NothingIsRaisedOrMarked_UntilSomebodyIs()
    {
        var rig = await ReadyAsync(recipient: false);

        rig.Clock.Advance(TimeSpan.FromMinutes(16));
        var none = await RunAsync(rig);

        Assert.Empty(none.Quiet);
        Assert.Equal(0, await NoticesAsync(NotificationKinds.CompanionQuiet));

        await using (var context = db.NewContext())
        {
            var row = await context.CompanionHealth.AsNoTracking().SingleAsync(h => h.DeviceId == rig.DeviceId, Ct);
            Assert.Null(row.QuietToldAt);
            await AddRecipientAsync(context);
        }

        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        var told = await RunAsync(rig);

        Assert.Equal([rig.Person], told.Quiet);
        Assert.Equal(1, await NoticesAsync(NotificationKinds.CompanionQuiet));
    }

    /// <summary>
    /// A weekly event at 20:00 London time, first held while London was on summer time, so its
    /// later dates are an hour later in UTC after the clocks go back on 25 October 2026. Read by
    /// the calendar's own repeat code, the date on 31 October is 20:00 to 22:00 UTC; read as a
    /// fixed UTC time it would be 19:00 to 21:00.
    /// </summary>
    [Fact]
    public async Task ARepeatingEvent_FollowsItsOwnZoneAcrossTheClocksGoingBack()
    {
        var first = new DateTimeOffset(2026, 10, 17, 19, 0, 0, TimeSpan.Zero);
        var rig = await ReadyAsync(withEvent: false);

        await using (var context = db.NewContext())
        {
            context.CalendarEvents.Add(
                Event("Saturday night", first, first.AddHours(2), "Europe/London", CalendarRepeats.Weekly));
            await context.SaveChangesAsync(Ct);
        }

        // Last heard on the morning of the date, so the companion has been quiet a long while.
        var heard = new DateTimeOffset(2026, 10, 31, 9, 0, 0, TimeSpan.Zero);
        await using (var context = db.NewContext())
        {
            await context.CompanionHealth.Where(h => h.DeviceId == rig.DeviceId)
                .ExecuteUpdateAsync(s => s.SetProperty(h => h.ReportedAt, heard), Ct);
        }

        // 19:15 UTC is before the event (20:00 UTC, with its ten minutes' lead from 19:50).
        rig.Clock.UtcNow = new DateTimeOffset(2026, 10, 31, 19, 15, 0, TimeSpan.Zero);
        var early = await RunAsync(rig);

        Assert.Empty(early.Quiet);

        // 21:30 UTC is inside it, though a fixed 19:00 to 21:00 UTC would be over.
        rig.Clock.UtcNow = new DateTimeOffset(2026, 10, 31, 21, 30, 0, TimeSpan.Zero);
        var during = await RunAsync(rig);

        Assert.Equal([rig.Person], during.Quiet);
        Assert.Equal(1, await NoticesAsync(NotificationKinds.CompanionQuiet));
    }
}
