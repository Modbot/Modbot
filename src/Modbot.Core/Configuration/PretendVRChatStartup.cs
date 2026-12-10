using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Data;
using Npgsql;

namespace Modbot.Core.Configuration;

/// <summary>
/// Reads what <see cref="PretendVRChatMode"/> needs from the database, and writes its marker.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="DecideAsync"/> runs once, before the container is built, for the same reason as
/// <c>DemoStartup</c>: what the host registers depends on the answer. It reads the database
/// directly rather than through Entity Framework because the migrations have not run yet, and a
/// table or column that is not there yet means "no".
/// </para>
/// <para>
/// With the variable set it waits for a database that is not up yet and throws after a minute, as
/// demo mode does, rather than answering "no marker": a wrong "no" would let a pretend database
/// talk to the real VRChat. With the variable unset, Modbot must start exactly as it did before, so
/// the database is tried once and a failure is taken as "unknown" (not marked); the migrator then
/// reports an unreachable database in its own words. A marked database that starts without the
/// variable is still caught: <see cref="SettleAsync"/> reads the marker again after the migrations
/// and locks the mode.
/// </para>
/// </remarks>
public static class PretendVRChatStartup
{
    /// <summary>
    /// The settings columns that say somebody entered or used a VRChat account. A database that has
    /// any of them is a real one, unless it was marked pretend.
    /// </summary>
    private static readonly string[] AccountColumns =
    [
        "vr_chat_username",
        "vr_chat_password_encrypted",
        "vr_chat_auth_cookie_encrypted",
        "vr_chat_session_user_id",
        "vr_chat_verified_at",
        "vr_chat_last_signed_in_at",
    ];

    private const string MarkerColumn = "pretend_vrchat";

    /// <summary>
    /// Works out whether pretend VRChat is on, and says so in one sentence for the startup log.
    /// </summary>
    public static async Task<string> DecideAsync(
        PretendVRChatMode pretend,
        HostPlatform platform,
        string connectionString,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pretend);
        ArgumentNullException.ThrowIfNull(platform);

        var variableSet = !string.IsNullOrWhiteSpace(pretend.Requested);

        var (hasAccount, marked) = variableSet
            ? await ReadAsync(connectionString, retry: true, ct)
            : await TryReadOnceAsync(connectionString, ct);

        pretend.Decide(
            hostIsLocal: platform == HostPlatform.SelfHosted,
            databaseHasRealVRChatSignIn: hasAccount,
            databaseIsMarkedPretend: marked);

        return pretend.Explain();
    }

    /// <summary>
    /// Marks the database as one set up with pretend VRChat when pretend VRChat is on, and when it
    /// is not, locks the mode if the database turns out to carry the marker.
    /// </summary>
    /// <remarks>
    /// Called after the migrations, which add the column and prove the database is reachable, and
    /// before the first request. The lock matters only when <see cref="DecideAsync"/> could not read
    /// the database. It reads without creating the settings row, so a database that never held one
    /// is left as it was.
    /// </remarks>
    public static async Task SettleAsync(IServiceProvider services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        using var scope = services.CreateScope();

        var pretend = scope.ServiceProvider.GetRequiredService<PretendVRChatMode>();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();

        if (!pretend.IsOn)
        {
            if (await db.Settings.AsNoTracking().AnyAsync(s => s.PretendVRChat, ct))
                pretend.LockBecauseMarked();

            return;
        }

        var settings = await db.GetSettingsAsync(ct);

        if (settings.PretendVRChat)
            return;

        settings.PretendVRChat = true;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Whether the database holds a VRChat account or a sign-in, and whether it carries the marker.
    /// </summary>
    private static async Task<(bool HasAccount, bool Marked)> ReadAsync(
        string connectionString, bool retry, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await OpenAsync(connection, retry, ct);

        var hasAccount = false;
        var marked = false;

        if (await ScalarAsync(connection, "SELECT to_regclass('public.vrchat_sign_in_attempt') IS NOT NULL", ct))
            hasAccount = await ScalarAsync(connection, "SELECT EXISTS (SELECT 1 FROM vrchat_sign_in_attempt)", ct);

        if (await ScalarAsync(connection, "SELECT to_regclass('public.settings') IS NOT NULL", ct))
        {
            var columns = new HashSet<string>();

            await using (var command = new NpgsqlCommand(
                "SELECT column_name FROM information_schema.columns "
                + "WHERE table_schema = 'public' AND table_name = 'settings'",
                connection))
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                    columns.Add(reader.GetString(0));
            }

            // Only names from the lists above reach the query, never anything from outside.
            var held = AccountColumns
                .Where(columns.Contains)
                .Select(c => $"({c} IS NOT NULL AND {c}::text <> '')")
                .ToList();

            var accountSql = held.Count > 0 ? string.Join(" OR ", held) : "false";
            var markerSql = columns.Contains(MarkerColumn) ? MarkerColumn : "false";

            await using var settings = new NpgsqlCommand(
                $"SELECT {accountSql}, {markerSql} FROM settings WHERE id = 1", connection);
            await using var row = await settings.ExecuteReaderAsync(ct);

            if (await row.ReadAsync(ct))
            {
                hasAccount |= row.GetBoolean(0);
                marked = row.GetBoolean(1);
            }
        }

        return (hasAccount, marked);
    }

    /// <summary>One try, and any failure reads as "no account, not marked": the answer when the variable is unset.</summary>
    private static async Task<(bool HasAccount, bool Marked)> TryReadOnceAsync(
        string connectionString, CancellationToken ct)
    {
        try
        {
            return await ReadAsync(connectionString, retry: false, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, false);
        }
    }

    /// <summary>
    /// Opens the connection. With <paramref name="retry"/> it waits for a database that is not up
    /// yet (as <c>DemoStartup</c> does).
    /// </summary>
    private static async Task OpenAsync(NpgsqlConnection connection, bool retry, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await connection.OpenAsync(ct);
                return;
            }
            catch (NpgsqlException) when (retry && attempt < 30)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    private static async Task<bool> ScalarAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(ct) is true;
    }
}
