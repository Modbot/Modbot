using System.Text;
using Modbot.Companion.LogReading;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.LogReading;

/// <summary>
/// The check made when the companion starts, and again when VRChat does: is VRChat writing the
/// lines Modbot reads.
/// </summary>
public sealed class VRChatLogSetupCheckTests : IDisposable
{
    private static readonly TimeSpan RunningWithin = TimeSpan.FromMinutes(2);

    private readonly string _directory = Directory.CreateTempSubdirectory("modbot-setup-").FullName;
    private readonly FakeClock _clock = new();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private VRChatLogSetupCheck Check() => new(_clock, RunningWithin);

    private static string Behaviour(int second)
        => $"2026.09.03 20:27:{second % 60:00} Debug      -  [Behaviour] OnPlayerJoined Someone (usr_1)";

    private static string Other(int second)
        => $"2026.09.03 20:27:{second % 60:00} Debug      -  [IK Debug Log] frame rate";

    private static string Lines(int count, Func<int, string> line)
        => string.Join('\n', Enumerable.Range(0, count).Select(line)) + "\n";

    private string Write(string name, string contents, TimeSpan? writtenAgo = null)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, contents, Encoding.UTF8);
        File.SetLastWriteTimeUtc(path, (_clock.UtcNow - (writtenAgo ?? TimeSpan.Zero)).UtcDateTime);
        return path;
    }

    [Fact]
    public void AFolderThatIsNotThereIsNotAFault()
    {
        var result = Check().Look(Path.Combine(_directory, "not-created"));

        Assert.Equal(LogSetupResult.NoFolder, result);
        Assert.False(result.IsProblem());
    }

    [Fact]
    public void AFolderWithNoLogInItIsNotAFault()
    {
        var result = Check().Look(_directory);

        Assert.Equal(LogSetupResult.NoLog, result);
        Assert.False(result.IsProblem());
    }

    [Fact]
    public void ALogThatHasNotBeenWrittenForAWhileIsVRChatNotRunning()
    {
        // Lines in the wrong shape, but nobody is writing them: nothing to tell the moderator.
        Write("output_log_a.txt", Lines(300, _ => "no timestamp here"), writtenAgo: RunningWithin + TimeSpan.FromMinutes(1));

        var result = Check().Look(_directory);

        Assert.Equal(LogSetupResult.NotRunning, result);
        Assert.False(result.IsProblem());
    }

    [Fact]
    public void ALogWithTheLinesModbotReadsIsFine()
    {
        Write("output_log_a.txt", Lines(10, Other) + Behaviour(1) + "\n");

        Assert.Equal(LogSetupResult.Fine, Check().Look(_directory));
    }

    [Fact]
    public void OnFirstStartALogWithNoLinesInVRChatsShapeIsSaidStraightAway()
    {
        // The clock has not moved: this is the first look, not ten minutes of waiting.
        Write("output_log_a.txt", Lines(VRChatLogSetupCheck.LinesNeededToJudge, _ => "not a line VRChat writes"));

        var result = Check().Look(_directory);

        Assert.Equal(LogSetupResult.LinesNotUnderstood, result);
        Assert.True(result.IsProblem());
    }

    [Fact]
    public void OnFirstStartALogWithoutTheLinesItReadsIsSaidStraightAway()
    {
        Write("output_log_a.txt", Lines(VRChatLogSetupCheck.LinesNeededToJudge, Other));

        var result = Check().Look(_directory);

        Assert.Equal(LogSetupResult.SettingsOff, result);
        Assert.True(result.IsProblem());
    }

    [Fact]
    public void ALongStartUpWithCorrectSettingsAndNoWorldYetGivesNoWarning()
    {
        // Real logs write their first Behaviour line at line 43; a log one line short of the limit
        // with none yet is a slow start-up, not a wrong setting.
        Write("output_log_a.txt", Lines(VRChatLogSetupCheck.LinesNeededToJudge - 1, Other));

        var result = Check().Look(_directory);

        Assert.Equal(LogSetupResult.TooEarly, result);
        Assert.False(result.IsProblem());
    }

    [Fact]
    public void ABehaviourLineAtTheRealPositionAfterAShortStartUpIsFine()
    {
        Write("output_log_a.txt", Lines(42, Other) + Behaviour(1) + "\n" + Lines(500, Other));

        Assert.Equal(LogSetupResult.Fine, Check().Look(_directory));
    }

    [Fact]
    public void ALogThatHasJustBegunIsNotJudged()
    {
        Write("output_log_a.txt", Lines(5, Other));

        var result = Check().Look(_directory);

        Assert.Equal(LogSetupResult.TooEarly, result);
        Assert.False(result.IsProblem());
    }

    [Fact]
    public void ALogThatHasBegunIsLookedAtAgainWhenItGrows()
    {
        var path = Write("output_log_a.txt", Lines(5, Other));
        var check = Check();
        Assert.Equal(LogSetupResult.TooEarly, check.Look(_directory));

        File.AppendAllText(path, Lines(VRChatLogSetupCheck.LinesNeededToJudge, Other));

        Assert.Equal(LogSetupResult.SettingsOff, check.Look(_directory));
    }

    [Fact]
    public void AHalfWrittenLastLineIsNotCounted()
    {
        Write("output_log_a.txt", Lines(5, Other) + Behaviour(9));

        Assert.Equal(LogSetupResult.TooEarly, Check().Look(_directory));
    }

    [Fact]
    public void VRChatStartedAgainIsLookedAtAfresh()
    {
        // The settings were off, the moderator fixed them and started VRChat again: the new log is
        // the newest, and the warning must be able to go without anybody asking.
        Write("output_log_a.txt", Lines(VRChatLogSetupCheck.LinesNeededToJudge, Other), writtenAgo: TimeSpan.FromSeconds(30));
        var check = Check();
        Assert.Equal(LogSetupResult.SettingsOff, check.Look(_directory));

        _clock.Advance(TimeSpan.FromSeconds(40));
        Write("output_log_b.txt", Lines(5, Other) + Behaviour(2) + "\n");

        Assert.Equal(LogSetupResult.Fine, check.Look(_directory));
    }

    [Fact]
    public void ALogThatGoesQuietClearsTheVerdictBecauseVRChatHasClosed()
    {
        Write("output_log_a.txt", Lines(VRChatLogSetupCheck.LinesNeededToJudge, Other));
        var check = Check();
        Assert.Equal(LogSetupResult.SettingsOff, check.Look(_directory));

        _clock.Advance(RunningWithin + TimeSpan.FromSeconds(1));

        Assert.Equal(LogSetupResult.NotRunning, check.Look(_directory));
    }

    [Fact]
    public void ALogHeldOpenByVRChatCanBeRead()
    {
        var path = Path.Combine(_directory, "output_log_a.txt");
        using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        var bytes = Encoding.UTF8.GetBytes(Lines(3, Other) + Behaviour(4) + "\n");
        writer.Write(bytes);
        writer.Flush();

        Assert.Equal(LogSetupResult.Fine, Check().Look(_directory));
    }
}
