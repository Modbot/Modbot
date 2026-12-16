using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Modbot.Backups.Tools;

namespace Modbot.Backups;

/// <summary>Registers scheduled backups (scheduled backups plan, 2026-12-05).</summary>
public static class BackupsServiceCollectionExtensions
{
    /// <summary>The tools, the recovery key, and where backups go.</summary>
    public static IServiceCollection AddModbotBackups(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<BackupTools>();
        services.TryAddSingleton<RecoveryKeys>();
        services.TryAddSingleton<BackupRunState>();
        services.TryAddSingleton<BackupTrigger>();
        services.TryAddScoped<BackupFiles>();
        services.TryAddScoped<RestoreTest>();
        services.TryAddScoped<BackupRunner>();
        services.TryAddSingleton(sp => BackupPaths.Under(
            sp.GetService<IHostEnvironment>()?.ContentRootPath ?? AppContext.BaseDirectory));

        return services;
    }

    /// <summary>
    /// The schedule: backups on their own, and Back up now. Registered by the host, which decides
    /// what runs in the background; a demo does not back up its made-up data.
    /// </summary>
    public static IServiceCollection AddModbotBackupSchedule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddModbotBackups();
        services.AddHostedService<BackupService>();

        return services;
    }
}
