using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modbot.Core.Logging;
using Modbot.Core.Twitch;
using Serilog;

namespace Modbot.Api.Features.Calendar;

/// <summary>
/// Runs <see cref="CalendarTwitchPublisher"/> every <see cref="TwitchScheduleLimit.PassEvery"/> (Twitch
/// schedule plan §4).
/// </summary>
/// <remarks>
/// Its own loop, apart from VRChat's, Discord's and Google's, so the Twitch schedule is kept whether or not
/// the others are working, and a limit from Twitch stops nothing else. A pass with Twitch not set up, or
/// Keep Twitch schedule updated off, reads the settings row and nothing more.
/// </remarks>
public sealed class CalendarTwitchService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly ILogger _log;

    public CalendarTwitchService(
        IServiceScopeFactory scopes,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        ILogger? log = null)
    {
        ArgumentNullException.ThrowIfNull(scopes);

        _scopes = scopes;
        _delay = delay ?? Task.Delay;
        _log = (log ?? Log.Logger).ForContext(LogArea.Name, LogArea.Sync);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<CalendarTwitchPublisher>()
                    .RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Error(ex, "The calendar's Twitch pass failed; it will run again");
            }

            try
            {
                await _delay(TwitchScheduleLimit.PassEvery, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
