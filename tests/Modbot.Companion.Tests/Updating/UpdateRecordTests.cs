using Modbot.Companion.Updating;

namespace Modbot.Companion.Tests.Updating;

/// <summary>The update record's file and the records the client saves when an install starts.</summary>
public class UpdateRecordTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "modbot-update-record-tests", Guid.NewGuid().ToString("n"));

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);

        GC.SuppressFinalize(this);
    }

    private UpdateRecordFile RecordFile() => UpdateRecordFile.In(_directory);

    private string RecordPath() => Path.Combine(_directory, UpdateRecordFile.FileName);

    [Fact]
    public void ARecordWrittenIsReadBackAsItWas()
    {
        var record = new UpdateRecord
        {
            From = "2026.9.2",
            To = "2026.9.3",
            Tries = 1,
            Back = true,
            Starts = 2,
            Confirmed = true,
            Skip = "2026.9.4",
            Previous = "2026.9.1",
            At = Now,
        };

        Assert.True(RecordFile().Write(record));

        Assert.Equal(record, RecordFile().Read());
        Assert.False(File.Exists(RecordPath() + ".tmp"));
    }

    [Fact]
    public void WithNoFileThereIsNoRecord()
    {
        Assert.Null(RecordFile().Read());
    }

    [Fact]
    public void AFileThatIsNotARecordReadsAsNone()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(RecordPath(), "{ this is not json");

        Assert.Null(RecordFile().Read());
    }

    [Fact]
    public void AFileFromANewerClientIsLeftAloneAndReadsAsNone()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(RecordPath(), """{ "format": 99, "from": "2026.9.2", "to": "2026.9.3" }""");

        Assert.Null(RecordFile().Read());
        Assert.Contains("99", File.ReadAllText(RecordPath()));
    }

    [Fact]
    public void InstallingCountsTheFirstTryAsOne()
    {
        var record = UpdateRecords.Installing(null, "2026.9.2", "2026.9.3", back: false);

        Assert.Equal("2026.9.2", record.From);
        Assert.Equal("2026.9.3", record.To);
        Assert.Equal(1, record.Tries);
        Assert.False(record.Back);
        Assert.Null(record.Skip);
        Assert.False(record.Confirmed);
    }

    [Fact]
    public void InstallingTheSameVersionAgainCountsAnotherTry()
    {
        var first = UpdateRecords.Installing(null, "2026.9.2", "2026.9.3", back: false);

        Assert.Equal(2, UpdateRecords.Installing(first, "2026.9.2", "2026.9.3", back: false).Tries);
        Assert.Equal(1, UpdateRecords.Installing(first, "2026.9.2", "2026.9.4", back: false).Tries);
    }

    [Fact]
    public void InstallingKeepsTheVersionBeforeTheRunningOneAndWhenItWasConfirmed()
    {
        var running = new UpdateRecord
        {
            From = "2026.9.1",
            To = "2026.9.2",
            Confirmed = true,
            Previous = "2026.9.1",
            At = Now.AddDays(-2),
        };

        var record = UpdateRecords.Installing(running, "2026.9.2", "2026.9.3", back: false);

        Assert.Equal("2026.9.1", record.Previous);
        Assert.Equal(Now.AddDays(-2), record.At);
    }

    [Fact]
    public void InstallingDropsWhatTheOldRecordSaidAboutAnotherVersion()
    {
        var old = new UpdateRecord
        {
            From = "2026.8.1",
            To = "2026.8.2",
            Confirmed = true,
            Previous = "2026.8.1",
            At = Now.AddDays(-30),
        };

        var record = UpdateRecords.Installing(old, "2026.9.2", "2026.9.3", back: false);

        Assert.Null(record.Previous);
        Assert.Null(record.At);
    }

    [Fact]
    public void GoingBackRemembersTheVersionItWentBackFrom()
    {
        var record = UpdateRecords.Installing(null, "2026.9.3", "2026.9.2", back: true);

        Assert.True(record.Back);
        Assert.Equal("2026.9.3", record.Skip);
    }

    [Fact]
    public void AskedIsNotTriedYet()
    {
        var record = UpdateRecords.Asked(null, "2026.9.2", "2026.9.3", back: false);

        Assert.Equal(0, record.Tries);
        Assert.Equal("2026.9.3", record.To);
    }
}
