namespace Modbot.Backups.Tests;

/// <summary>
/// Which folders backups may not be put in (security review, 2026-12-15): anywhere a backup file
/// could be served, or mixed up with Modbot's own files. Any other drive, mounted anywhere, is fine.
/// </summary>
public sealed class BackupFolderRefusalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modbot-folder-tests", Guid.NewGuid().ToString("n"));
    private readonly string _elsewhere = Path.Combine(Path.GetTempPath(), "modbot-folder-elsewhere", Guid.NewGuid().ToString("n"));
    private readonly BackupPaths _paths;
    private readonly string _webRoot;

    public BackupFolderRefusalTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_elsewhere);
        _paths = BackupPaths.Under(_root);
        _webRoot = Path.Combine(_root, "wwwroot");
        Directory.CreateDirectory(_webRoot);
        Directory.CreateDirectory(_paths.WorkFolder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        try { Directory.Delete(_elsewhere, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void The_default_is_always_fine()
    {
        Assert.Null(_paths.RefusalFor(null, _webRoot));
        Assert.Null(_paths.RefusalFor("  ", _webRoot));
    }

    [Fact]
    public void A_relative_folder_is_refused()
        => Assert.Equal("The folder must be a full path, starting with /.", _paths.RefusalFor("backups", _webRoot));

    [Fact]
    public void The_web_root_and_anything_in_it_is_refused()
    {
        Assert.Equal("Backups cannot go in the folder the web app is served from.", _paths.RefusalFor(_webRoot, _webRoot));
        Assert.Equal("Backups cannot go in the folder the web app is served from.", _paths.RefusalFor(Path.Combine(_webRoot, "assets"), _webRoot));
    }

    [Fact]
    public void The_work_folder_is_refused()
        => Assert.Equal("Backups cannot go in the backup work folder.", _paths.RefusalFor(Path.Combine(_paths.WorkFolder, "x"), _webRoot));

    [Fact]
    public void The_install_folder_outside_data_is_refused()
    {
        Assert.Equal("Backups cannot go in Modbot's own install folder.", _paths.RefusalFor(_root, _webRoot));
        Assert.Equal("Backups cannot go in Modbot's own install folder.", _paths.RefusalFor(Path.Combine(_root, "bin"), _webRoot));
        Assert.Equal("Backups cannot go in Modbot's own install folder.", _paths.RefusalFor(AppContext.BaseDirectory, _webRoot));
    }

    [Fact]
    public void A_folder_under_data_or_on_another_drive_is_fine()
    {
        Assert.Null(_paths.RefusalFor(_paths.DefaultFolder, _webRoot));
        Assert.Null(_paths.RefusalFor(Path.Combine(_root, "data", "nas"), _webRoot));
        Assert.Null(_paths.RefusalFor(_elsewhere, _webRoot));
    }

    [Fact]
    public void A_look_alike_name_is_not_inside()
        => Assert.Null(_paths.RefusalFor(_root + "-backups", _webRoot));

    /// <summary>A link from elsewhere into the web root is followed and refused.</summary>
    [Fact]
    public void A_link_into_the_web_root_is_refused()
    {
        var link = Path.Combine(_elsewhere, "innocent");

        try
        {
            Directory.CreateSymbolicLink(link, _webRoot);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This machine does not allow making links.");
        }

        Assert.Equal("Backups cannot go in the folder the web app is served from.", _paths.RefusalFor(Path.Combine(link, "backups"), _webRoot));
    }
}
