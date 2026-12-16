using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modbot.Analytics.Facts;
using Modbot.Api.Features.Audit;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;
using Npgsql;

namespace Modbot.Api.Tests.Features.Settings;

/// <summary>
/// The migration behind the outside access warning: the three acceptance columns on the settings row,
/// the table that keeps when each group last answered, and the two fact types.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class OutsideAccessMigrationTests(PostgresFixture db)
{
    private const string Migration = "AddOutsideAccessWarning";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Noon = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private static string Before(ModbotContext context)
    {
        var all = context.Database.GetMigrations().ToList();
        return all[all.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal)) - 1];
    }

    private static string Named(ModbotContext context)
        => context.Database.GetMigrations().Single(m => m.EndsWith(Migration, StringComparison.Ordinal));

    /// <summary>A fresh database in the shared container, left unmigrated so the test can stop one short.</summary>
    private async Task<string> EmptyDatabaseAsync()
    {
        var name = $"modbot_{Guid.NewGuid():N}";

        await using (var admin = new NpgsqlConnection(db.ConnectionString))
        {
            await admin.OpenAsync(Ct);

            // A fresh GUID with a fixed prefix: nothing here is caller-supplied.
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
            await create.ExecuteNonQueryAsync(Ct);
        }

        return new NpgsqlConnectionStringBuilder(db.ConnectionString) { Database = name }.ConnectionString;
    }

    private static ModbotContext Open(string connectionString)
        => new(new DbContextOptionsBuilder<ModbotContext>().UseNpgsql(connectionString).Options);

    private static async Task<long> CountAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task ADatabaseUpgradedFromTheMigrationBefore_KeepsItsSettingsRow_AndGainsTheColumnsEmpty()
    {
        var connectionString = await EmptyDatabaseAsync();

        await using (var context = Open(connectionString))
            await context.GetService<IMigrator>().MigrateAsync(Before(context), Ct);

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync(Ct);

            // Before: none of the new columns, no table.
            Assert.Equal(0, await CountAsync(connection,
                "SELECT count(*) FROM information_schema.columns WHERE table_name = 'settings' AND column_name LIKE 'outside_access_%'"));
            Assert.Equal(0, await CountAsync(connection,
                "SELECT count(*) FROM information_schema.tables WHERE table_name = 'outside_group_use'"));

            await InsertSettingsRowAsync(connection);
        }

        await using (var context = Open(connectionString))
            await context.GetService<IMigrator>().MigrateAsync(Named(context), Ct);

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync(Ct);

            Assert.Equal(3, await CountAsync(connection,
                "SELECT count(*) FROM information_schema.columns WHERE table_name = 'settings' AND column_name LIKE 'outside_access_%' AND is_nullable = 'YES'"));
            Assert.Equal(1, await CountAsync(connection,
                "SELECT count(*) FROM information_schema.tables WHERE table_name = 'outside_group_use'"));
            Assert.Equal(2, await CountAsync(connection,
                "SELECT count(*) FROM information_schema.columns WHERE table_name = 'outside_group_use' AND column_name IN ('group_key', 'last_answered_at') AND is_nullable = 'NO'"));
        }

        // The row that was there before is still the one row, with nothing accepted.
        // Read through the whole model, which has the columns of every later migration too, so finish
        // migrating first: stopping at this migration left those columns missing.
        await using var upgraded = Open(connectionString);
        await upgraded.Database.MigrateAsync(Ct);
        var settings = await upgraded.GetSettingsAsync(Ct);
        Assert.Equal(1, settings.Id);
        Assert.Null(settings.OutsideAccessAcceptedAt);
        Assert.Null(settings.OutsideAccessAcceptedByUserId);
        Assert.Null(settings.OutsideAccessWarningVersion);
    }

    /// <summary>
    /// The settings row as it stood before: every column it cannot be without, filled with a plain
    /// value of its type, so the test does not have to track the table's history.
    /// </summary>
    private static async Task InsertSettingsRowAsync(NpgsqlConnection connection)
    {
        var required = new List<(string Name, string Type)>();

        await using (var columns = new NpgsqlCommand(
            """
            SELECT column_name, data_type FROM information_schema.columns
            WHERE table_name = 'settings' AND is_nullable = 'NO' AND column_default IS NULL AND column_name <> 'id'
            """,
            connection))
        await using (var reader = await columns.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
                required.Add((reader.GetString(0), reader.GetString(1)));
        }

        var names = string.Join(string.Empty, required.Select(c => ", " + c.Name));
        var values = string.Join(string.Empty, required.Select(c => ", " + Blank(c.Type)));

        await using var insert = new NpgsqlCommand($"INSERT INTO settings (id{names}) VALUES (1{values})", connection);
        await insert.ExecuteNonQueryAsync(Ct);
    }

    private static string Blank(string type) => type switch
    {
        "boolean" => "FALSE",
        "smallint" or "integer" or "bigint" or "numeric" or "double precision" or "real" => "0",
        "jsonb" or "json" => "'{}'",
        "uuid" => "'00000000-0000-0000-0000-000000000000'",
        "timestamp with time zone" => "'2026-09-13T12:00:00Z'",
        "interval" => "'0'",
        _ => "''",
    };

    [Fact]
    public async Task GoingBack_TakesTheColumnsAndTheTableAway()
    {
        var connectionString = await EmptyDatabaseAsync();

        await using (var context = Open(connectionString))
        {
            await context.GetService<IMigrator>().MigrateAsync(Named(context), Ct);
            await context.GetService<IMigrator>().MigrateAsync(Before(context), Ct);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);

        Assert.Equal(0, await CountAsync(connection,
            "SELECT count(*) FROM information_schema.columns WHERE table_name = 'settings' AND column_name LIKE 'outside_access_%'"));
        Assert.Equal(0, await CountAsync(connection,
            "SELECT count(*) FROM information_schema.tables WHERE table_name = 'outside_group_use'"));
    }

    [Fact]
    public async Task ASettingsRow_StartsWithNoAcceptance_AndKeepsOneThatIsSaved()
    {
        var by = Guid.NewGuid();

        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            Assert.Null(settings.OutsideAccessAcceptedAt);
            Assert.Null(settings.OutsideAccessAcceptedByUserId);
            Assert.Null(settings.OutsideAccessWarningVersion);

            settings.OutsideAccessAcceptedAt = Noon;
            settings.OutsideAccessAcceptedByUserId = by;
            settings.OutsideAccessWarningVersion = 1;
            await context.SaveChangesAsync(Ct);
        }

        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            Assert.Equal(Noon, settings.OutsideAccessAcceptedAt);
            Assert.Equal(by, settings.OutsideAccessAcceptedByUserId);
            Assert.Equal(1, settings.OutsideAccessWarningVersion);

            // Taking it back clears all three.
            settings.OutsideAccessAcceptedAt = null;
            settings.OutsideAccessAcceptedByUserId = null;
            settings.OutsideAccessWarningVersion = null;
            await context.SaveChangesAsync(Ct);
        }

        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            Assert.Null(settings.OutsideAccessAcceptedAt);
            Assert.Null(settings.OutsideAccessAcceptedByUserId);
            Assert.Null(settings.OutsideAccessWarningVersion);
        }
    }

    [Fact]
    public async Task EachGroupHasOneRow_ThatIsUpdatedInPlace()
    {
        var key = $"group-{Guid.NewGuid():N}";

        await using (var context = db.NewContext())
        {
            context.OutsideGroupUses.Add(new OutsideGroupUse { GroupKey = key, LastAnsweredAt = Noon });
            await context.SaveChangesAsync(Ct);
        }

        await using (var context = db.NewContext())
        {
            var row = await context.OutsideGroupUses.SingleAsync(g => g.GroupKey == key, Ct);
            Assert.Equal(Noon, row.LastAnsweredAt);

            row.LastAnsweredAt = Noon.AddMinutes(1);
            await context.SaveChangesAsync(Ct);
        }

        await using (var context = db.NewContext())
        {
            var row = await context.OutsideGroupUses.SingleAsync(g => g.GroupKey == key, Ct);
            Assert.Equal(Noon.AddMinutes(1), row.LastAnsweredAt);
        }

        // A second row with the same key is refused: the key is the table's primary key.
        await using var duplicate = db.NewContext();
        duplicate.OutsideGroupUses.Add(new OutsideGroupUse { GroupKey = key, LastAnsweredAt = Noon });
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => duplicate.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task TheTwoFactTypes_AreStoredAndReadBack_WithTheirPlainNames()
    {
        var by = Guid.NewGuid().ToString();

        await using (var context = db.NewContext())
        {
            await new EventPartitionMaintainer(context, new FakeClock(Noon)).EnsureAsync(Ct);

            foreach (var type in new[] { FactType.OutsideAccessAccepted, FactType.OutsideAccessWithdrawn })
            {
                context.Events.Add(new ModbotEvent
                {
                    Type = type,
                    OccurredAt = Noon,
                    ObservedAt = Noon,
                    SubjectPlatform = FactPlatform.Modbot,
                    SubjectId = by,
                    ActorPlatform = FactPlatform.Modbot,
                    ActorId = by,
                    Source = FactSource.Manual,
                });
            }

            await context.SaveChangesAsync(Ct);
        }

        await using (var context = db.NewContext())
        {
            var stored = await context.Events.AsNoTracking()
                .Where(e => e.SubjectId == by)
                .Select(e => e.Type)
                .ToListAsync(Ct);

            Assert.Equal(
                new[] { FactType.OutsideAccessAccepted, FactType.OutsideAccessWithdrawn }.Order(),
                stored.Order());
        }

        Assert.Equal("Opened Modbot to the internet", FactLabels.For(FactType.OutsideAccessAccepted));
        Assert.Equal("Took back outside access", FactLabels.For(FactType.OutsideAccessWithdrawn));
        Assert.Equal(AuditCategory.Moderation, AuditVisibility.CategoryOf(FactType.OutsideAccessAccepted));
        Assert.Equal(AuditCategory.Moderation, AuditVisibility.CategoryOf(FactType.OutsideAccessWithdrawn));
    }
}
