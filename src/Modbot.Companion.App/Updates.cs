using System.Reflection;
using Avalonia.Threading;
using Modbot.Companion.Presentation;
using Modbot.Companion.Updating;
using Modbot.Core.Time;
using Serilog;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace Modbot.Companion.App;

/// <summary>
/// How an installed copy of the client gets newer versions of itself.
/// </summary>
/// <remarks>
/// <para><strong>What this reads and writes.</strong> The installer's own folder,
/// <c>%LOCALAPPDATA%\Modbot</c>: the installed program files, and a <c>packages</c> folder where
/// a downloaded update waits until it is installed. Under <c>%APPDATA%\Modbot</c> the client keeps its
/// pairings, the queues, the record of what has been sent, the logs and <c>update-record.json</c>
/// (see below). An update never deletes or rewrites any of them but that last small record, which
/// is why updating keeps every pairing.</para>
/// <para><strong>What leaves the machine.</strong> A request to the release feed — by default
/// Modbot Cloud, which answers with the list of releases the project published to GitHub — asking
/// what the newest version is, and then, if there is one, the download, which comes from GitHub
/// because that is where the feed points. Cloud and GitHub each see your IP address, as any site
/// does. Nothing about you, your pairings or VRChat is sent; the request does not identify this
/// install, nothing about it is recorded, and Cloud answers every caller the same thing out of one
/// cached copy. Checking for updates is not a Modbot Cloud feature and does not link this client to
/// anything: turning Cloud backup off does not turn it off, and turning this off does not turn Cloud
/// backup off.</para>
/// <para><strong>It never restarts Modbot while Modbot is running.</strong> A newer version is
/// downloaded in the background and the window says so. It is installed the next time Modbot
/// starts, whenever that is — quitting from the tray icon and opening Modbot again is enough.
/// Nothing is swapped underneath a running session that may be recording presence.</para>
/// <para><strong>When an update does not work.</strong> Before it installs a downloaded update this
/// writes <c>%APPDATA%\Modbot\update-record.json</c>: the version it was on, the version it is
/// going to, how often it tried, and the version before. Only version names and a date; nothing in
/// it is sent anywhere. The next start reads it to tell an update that did not install from a new
/// version that did not start properly, says so in the window, and offers Try again or Go back.
/// Try again downloads the same version again. Go back asks GitHub's release list for the earlier
/// version's file, the one extra request this makes, and installs it the same way. A version that
/// has been gone back from is not offered again by the next check.</para>
/// <para><strong>Turning it off.</strong> <c>"checkForUpdates": false</c> in
/// <c>%APPDATA%\Modbot\settings.json</c> stops the client asking the feed at all. A copy run from
/// source or from a plain folder is not an installed copy and never checks.</para>
/// <para><strong>This is the one file in the client that talks to Velopack</strong>, the
/// installer and updater the client ships with, and the source guard holds it to being the only
/// one. Velopack is also the one thing in the client that starts another program: its own
/// <c>Update.exe</c>, from Modbot's own install folder, to swap the files while Modbot is not
/// running. The client itself starts, inspects and attaches to nothing.</para>
/// </remarks>
internal sealed class Updates
{
    /// <summary>
    /// Long enough after start that the log reader and the window are up first; an update check
    /// is the least urgent thing the client does at launch.
    /// </summary>
    private static readonly TimeSpan FirstCheckAfter = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A client that runs for days with VRChat should learn about a release soon after it goes
    /// out. Every quarter of an hour is that, and the check is one small request to Modbot Cloud,
    /// which reads the release feed no more often than that itself.
    /// </summary>
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(15);

    /// <summary>The build property the release workflow sets; see Modbot.Companion.App.csproj.</summary>
    private const string FeedMetadataKey = "ModbotUpdateFeed";

    /// <summary>
    /// Where Go back looks for the earlier version's file when the update feed is not itself a
    /// GitHub repository, which is the case for Modbot Cloud's feed: GitHub keeps every release.
    /// </summary>
    private const string ReleasesRepository = "https://github.com/Modbot/Modbot";

    private readonly CompanionAppState _state;
    private readonly UpdateRecordFile _file;
    private readonly DispatcherTimer _timer = new() { Interval = FirstCheckAfter };
    private readonly UpdateManager? _manager;
    private bool _checking;

    public Updates(CompanionAppState state, UpdateRecordFile file)
    {
        _state = state;
        _file = file;
        _manager = CreateManager();
    }

    /// <summary>Where updates come from when the build said nothing else.</summary>
    public const string DefaultFeed = "https://cloud.modbot.co/api/v1/updates/companion";

    /// <summary>
    /// Where updates come from. Baked in by the release build so an installed client and the
    /// workflow that published it agree, with Modbot Cloud as the default.
    /// </summary>
    /// <remarks>
    /// A fork or a group that mirrors the feed sets it to its own address at build time and this
    /// file does not care which it is: an address on github.com is read as GitHub releases, and
    /// anything else as a plain folder of release files, which is the shape Cloud serves.
    /// </remarks>
    public static string Feed { get; } =
        typeof(Updates).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == FeedMetadataKey)?.Value
        ?? DefaultFeed;

    /// <summary>
    /// Velopack's installer hooks. The first thing <c>Main</c> does, before the log, the
    /// single-instance check or anything else.
    /// </summary>
    /// <remarks>
    /// The installer starts this exe with a flag while installing, updating or uninstalling; this
    /// call does what that flag asks and exits the process. An ordinary start returns straight
    /// away. Applying a downloaded update at start is turned off here and done by
    /// <see cref="InstallDownloadedUpdate"/> instead, once this copy knows it is the only one —
    /// Velopack's default would also fire in the second copy a browser link starts, and swap the
    /// files under the copy that is running.
    /// </remarks>
    public static void RunInstallerHooks(string[] args)
    {
        var app = VelopackApp.Build()
            .SetArgs(args)
            .SetAutoApplyOnStartup(false);

        // Uninstalling takes the start-with-Windows entry with it, so nothing is left starting a
        // program that is gone. Only Windows has an uninstaller; an AppImage is deleted. The
        // guard is repeated inside the callback because the analyzer does not carry it in.
        if (OperatingSystem.IsWindows())
            app.OnBeforeUninstallFastCallback(_ =>
            {
                if (OperatingSystem.IsWindows())
                    StartupRegistration.Remove();
            });

        app.Run();
    }

    /// <summary>
    /// Where Windows should start an installed copy from, or null when this copy is not installed.
    /// </summary>
    /// <remarks>
    /// Velopack's own answer, never a guess from the path: a copy run from source, a build folder or
    /// a copied folder is not installed, and gets no start-with-Windows switch. The path is the
    /// installer's <c>current</c> folder, which updates replace in place, so it does not change
    /// from one version to the next.
    /// </remarks>
    public static string? InstalledLauncherPath()
    {
        try
        {
            var manager = CreateManager();
            if (manager is null || !manager.IsInstalled)
                return null;

            // The portable zip also counts as installed to Velopack, but it can be unzipped anywhere
            // and moved or deleted at will, which is what a startup entry must not point at.
            var locator = VelopackLocator.Current;
            if (locator.IsPortable)
                return null;

            return locator.AppContentDir is { Length: > 0 } content && locator.ThisExeRelativePath is { Length: > 0 } exe
                ? Path.Combine(content, exe)
                : null;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not tell whether this copy is installed; treating it as not installed");
            return null;
        }
    }

    /// <summary>
    /// Reads the update record and installs what it and the downloaded files call for, then reopens
    /// the client. Called once this copy owns the single-instance mutex and before the window
    /// exists, so nothing is being recorded yet and the restart costs nothing. Returns what the
    /// record said when nothing is installed; does not return when something is.
    /// </summary>
    /// <remarks>
    /// An update that was downloaded is installed once: the record is written before the install
    /// starts, so a copy that comes back still on the old version sees that it was tried and does
    /// not try it again by itself. Try again and Go back start a new try.
    /// </remarks>
    public static UpdateVerdict InstallDownloadedUpdate(string[] args, UpdateRecordFile file, IModbotClock clock)
    {
        var manager = CreateManager();
        if (manager is null || !manager.IsInstalled || manager.CurrentVersion is not { } current)
            return UpdateVerdict.Nothing;

        var running = current.ToString();
        var record = file.Read();
        var pending = manager.UpdatePendingRestart;

        var verdict = UpdateDecision.Decide(record, running, pending?.Version.ToString(), clock.UtcNow);
        if (verdict.Write is { } write)
        {
            file.Write(write);
            record = write;
        }

        if (verdict.Trouble is { } trouble)
            Log.Warning("{Line}", trouble.Line);

        if (verdict.SafeStart)
            Log.Warning("Modbot {Version} did not start properly twice in a row; opening only the window this time", running);

        switch (verdict.Install)
        {
            case UpdateInstall.Pending when pending is not null:
                // Without the record a failed update could not be told from a fresh start, and the
                // same update would be tried again on every start. So no record, no install.
                if (!file.Write(UpdateRecords.Installing(record, running, pending.Version.ToString(), back: false)))
                {
                    Log.Warning("Could not save the update record, so Modbot {Version} is not installed this time", pending.Version);
                    return verdict with { Install = UpdateInstall.None };
                }

                Log.Information(
                    "Installing Modbot {Version}, downloaded earlier, before starting. The companion reopens when it is done",
                    pending.Version);
                CompanionLog.Stop();

                // Exits this process, swaps the files, and starts the new version with the same
                // arguments -- so a pairing link that started this copy still arrives.
                manager.ApplyUpdatesAndRestart(pending, args);
                break;

            case UpdateInstall.GoBack when record is not null:
                if (!file.Write(UpdateRecords.Installing(record, running, record.To, back: true)))
                {
                    Log.Warning("Could not save the update record, so going back to Modbot {Version} is not done this time", record.To);
                    return verdict with { Install = UpdateInstall.None };
                }

                if (VelopackLocator.Current.GetLatestLocalFullPackage() is { } older
                    && UpdateVersion.Same(older.Version.ToString(), record.To))
                {
                    Log.Information(
                        "Going back from Modbot {Running} to {Version}. The companion reopens when it is done", running, record.To);
                    CompanionLog.Stop();
                    manager.ApplyUpdatesAndRestart(older, args);
                    break;
                }

                // Counted as tried, so the next start says it failed instead of trying forever.
                Log.Warning("Modbot {Version} was downloaded to go back to, but its file is not there", record.To);
                return verdict with
                {
                    Trouble = new UpdateTrouble(UpdateTroubleKind.GoBackFailed, record.To, running),
                    Install = UpdateInstall.None,
                };
        }

        return verdict;
    }

    /// <summary>
    /// Saves that this version has run for a minute with its window open. Null when the record needs
    /// no change or this is not an installed copy; otherwise the record that was written.
    /// </summary>
    public static UpdateRecord? ConfirmRunning(UpdateRecordFile file, IModbotClock clock)
    {
        if (RunningVersion() is not { } running)
            return null;

        var confirmed = UpdateDecision.Confirm(file.Read(), running, clock.UtcNow);
        if (confirmed is not null)
            file.Write(confirmed);

        return confirmed;
    }

    /// <summary>
    /// Saves that the client quit on its own, so a version opened and closed again at once is not
    /// counted as one that did not start.
    /// </summary>
    public static void AfterCleanExit(UpdateRecordFile file)
    {
        if (RunningVersion() is not { } running)
            return;

        if (UpdateDecision.AfterCleanExit(file.Read(), running) is { } changed)
            file.Write(changed);
    }

    /// <summary>The installed version, or null when this is not an installed copy.</summary>
    private static string? RunningVersion()
    {
        var manager = CreateManager();
        return manager is { IsInstalled: true, CurrentVersion: { } current } ? current.ToString() : null;
    }

    /// <summary>
    /// Downloads the update that did not install again, from nothing, and records that it was asked
    /// for. True when the next start will install it: the host restarts the client to do that.
    /// </summary>
    public async Task<bool> TryAgainAsync()
    {
        if (_manager is null || !_manager.IsInstalled || _manager.CurrentVersion is not { } current || _checking)
            return false;

        _checking = true;
        try
        {
            var update = await _manager.CheckForUpdatesAsync();
            if (update is null)
            {
                Log.Warning("Try again: the feed lists nothing newer than {Version}", current);
                return false;
            }

            // The file that came down last time may be the broken part, so it goes first.
            if (VelopackLocator.Current.PackagesDir is { Length: > 0 } packages)
            {
                var package = Path.Combine(packages, update.TargetFullRelease.FileName);
                if (File.Exists(package))
                    File.Delete(package);
            }

            var version = update.TargetFullRelease.Version.ToString();
            await _manager.DownloadUpdatesAsync(update);

            _file.Write(UpdateRecords.Asked(_file.Read(), current.ToString(), version, back: false));
            Log.Information("Try again: Modbot {Version} is downloaded again and will be installed when the client restarts", version);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Try again could not download the update");
            return false;
        }
        finally
        {
            _checking = false;
        }
    }

    /// <summary>
    /// Downloads an earlier version's whole file from GitHub and records that the moderator asked to
    /// go back to it. True when the next start will install it: the host restarts the client to do that.
    /// </summary>
    /// <param name="version">The version to go back to.</param>
    public async Task<bool> GoBackAsync(string version)
    {
        if (_manager is null || !_manager.IsInstalled || _manager.CurrentVersion is not { } current || _checking)
            return false;

        _checking = true;
        try
        {
            var running = current.ToString();

            // The channel the install came with, so a preview goes back to a preview and the
            // normal client to a normal release. GitHub lists every release; Cloud's feed lists one.
            var locator = VelopackLocator.Current;
            var channel = locator.Channel ?? VelopackRuntimeInfo.GetOsShortName(VelopackRuntimeInfo.SystemOs);
            var repository = Uri.TryCreate(Feed, UriKind.Absolute, out var uri)
                             && uri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase)
                ? Feed
                : ReleasesRepository;
            var source = new GithubSource(
                repository,
                accessToken: null,
                prerelease: channel.Contains("preview", StringComparison.OrdinalIgnoreCase));

            var feed = await source.GetReleaseFeed(locator.Log, _manager.AppId, channel);
            var files = feed.Assets.Select(a => new ReleaseFile(a.Version.ToString(), a.Type == VelopackAssetType.Full)).ToList();

            if (GoBack.Choose(files, version, running) is not { } choice)
            {
                Log.Warning("Go back: GitHub lists no whole file for Modbot {Version}", version);
                return false;
            }

            var asset = feed.Assets.First(a => a.Type == VelopackAssetType.Full
                                               && UpdateVersion.Same(a.Version.ToString(), choice.File.Version));

            await _manager.DownloadUpdatesAsync(new UpdateInfo(asset, choice.IsDowngrade, null!, []));

            _file.Write(UpdateRecords.Asked(_file.Read(), running, choice.File.Version, back: true));
            Log.Information("Go back: Modbot {Version} is downloaded and will be installed when the client restarts", choice.File.Version);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Go back could not download Modbot {Version}", version);
            return false;
        }
        finally
        {
            _checking = false;
        }
    }

    /// <summary>Starts checking: once shortly after launch, then every 15 minutes.</summary>
    /// <returns>Whether this copy checks at all: false when it is not an installed copy.</returns>
    public bool Start()
    {
        if (_manager is null)
            return false;

        if (!_manager.IsInstalled)
        {
            Log.Information("Not an installed copy of the companion (run from source or a plain folder), so not checking for updates");
            return false;
        }

        Log.Information("Installed as Modbot {Version}; checking {Feed} for newer versions every {Minutes} minutes",
            _manager.CurrentVersion, Feed, CheckEvery.TotalMinutes);

        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = CheckEvery;
            await CheckAsync();
        };
        _timer.Start();
        return true;
    }

    public void Stop() => _timer.Stop();

    /// <summary>
    /// One check, never overlapping itself. A failure is a log line and a retry 15 minutes
    /// later, never a dialog: a feed that is unreachable, private or empty is an ordinary
    /// condition for a client that works offline and must not interrupt anybody.
    /// </summary>
    /// <summary>
    /// One check now, as the sidebar's Check for updates button asks for one: the same check the
    /// timer makes, with what came of it. A newer version is downloaded here too, and installs on
    /// the next start or through the sidebar's Restart to update.
    /// </summary>
    public Task<UpdateCheckOutcome> CheckNowAsync() => CheckAsync();

    private async Task<UpdateCheckOutcome> CheckAsync()
    {
        if (_manager is null || !_manager.IsInstalled)
            return UpdateCheckOutcome.CannotCheck;

        if (_checking)
            return UpdateCheckOutcome.AlreadyChecking;

        _checking = true;
        try
        {
            var update = await _manager.CheckForUpdatesAsync();
            if (update is null)
            {
                Log.Debug("Checked for updates: {Version} is the newest", _manager.CurrentVersion);
                return UpdateCheckOutcome.UpToDate;
            }

            var version = update.TargetFullRelease.Version.ToString();
            if (string.Equals(_state.UpdateReady, version, StringComparison.Ordinal))
                return UpdateCheckOutcome.Downloaded;

            // A version the moderator went back from, or one that just failed to install, waits for
            // them: Try again is the button for the second, and a check must not install either by itself.
            if (UpdateVersion.Same(_file.Read()?.Skip, version)
                || (_state.UpdateTrouble is { Kind: UpdateTroubleKind.InstallFailed } failed
                    && UpdateVersion.Same(failed.Version, version)))
            {
                Log.Debug("Modbot {Version} is available but was set aside, so it is not downloaded", version);
                return UpdateCheckOutcome.UpToDate;
            }

            Log.Information("Modbot {Version} is available; downloading it in the background", version);
            _state.UpdateFound = version;
            await _manager.DownloadUpdatesAsync(update);

            _state.UpdateFound = null;
            _state.UpdateReady = version;
            Log.Information("Modbot {Version} is downloaded and will be installed the next time Modbot starts", version);
            return UpdateCheckOutcome.Downloaded;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not check for updates at {Feed}; trying again in {Minutes} minutes", Feed, CheckEvery.TotalMinutes);
            return UpdateCheckOutcome.Failed;
        }
        finally
        {
            // A download that failed is not a version being downloaded any more.
            _state.UpdateFound = null;
            _checking = false;
        }
    }

    /// <summary>
    /// GitHub releases when the feed is a GitHub repository, a plain folder of release files at
    /// an HTTPS address otherwise — the shape Modbot Cloud serves, and the shape a group
    /// mirroring the feed would host.
    /// </summary>
    /// <remarks>
    /// Velopack's web source asks the address for <c>releases.{channel}.json</c> — <c>win</c> or
    /// <c>linux</c>, the same two files the release workflow publishes — and follows the download
    /// address inside it, so Cloud serves a few kilobytes of index and the packages themselves
    /// still come from GitHub.
    /// </remarks>
    private static UpdateManager? CreateManager()
    {
        try
        {
            IUpdateSource source = Uri.TryCreate(Feed, UriKind.Absolute, out var uri)
                                   && uri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase)
                ? new GithubSource(Feed, accessToken: null, prerelease: false)
                : new SimpleWebSource(Feed);

            return new UpdateManager(source);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "The update feed {Feed} could not be used, so this companion will not check for updates", Feed);
            return null;
        }
    }
}

/// <summary>What came of one check for updates.</summary>
public enum UpdateCheckOutcome
{
    /// <summary>Not an installed copy, or update checks are turned off: nothing was asked.</summary>
    CannotCheck,

    /// <summary>A check was already running; its answer is the one that counts.</summary>
    AlreadyChecking,

    /// <summary>This is the newest version.</summary>
    UpToDate,

    /// <summary>A newer version is downloaded and waiting for a restart.</summary>
    Downloaded,

    /// <summary>The feed could not be read, or the download did not finish.</summary>
    Failed,
}
