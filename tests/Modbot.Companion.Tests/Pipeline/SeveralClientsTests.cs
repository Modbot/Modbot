using Modbot.Companion.Instances;
using Modbot.Companion.LogReading;
using Modbot.Companion.Pipeline;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.Pipeline;

/// <summary>
/// Several VRChat clients running at once, each writing its own log. The logs take turns being the
/// most recently written one, and nothing may be read twice or told twice because of it.
/// </summary>
public sealed class SeveralClientsTests : IDisposable
{
    private const string First = "wrld_w:111~group(grp_cats)~groupAccessType(plus)~region(use)";
    private const string Second = "wrld_v:222~group(grp_cats)~groupAccessType(plus)~region(use)";

    private readonly string _directory = Directory.CreateTempSubdirectory("modbot-clients-").FullName;
    private readonly FakeClock _clock = new();
    private DateTime _writeTime = DateTime.UtcNow;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string LogA => Path.Combine(_directory, "output_log_2026-09-03_20-26-45.txt");

    private string LogB => Path.Combine(_directory, "output_log_2026-09-03_20-40-00.txt");

    /// <summary>
    /// Whether a writer holds a log open is given by the test, so the answer is the same on every
    /// system. True is what Windows says while both clients run.
    /// </summary>
    private PresenceObserver Observer() => new(new VRChatLogTail(_directory, heldByWriter: _ => true), _clock);

    /// <summary>Appends, and makes this the most recently written log, as a running client would.</summary>
    private void Write(string path, params string[] lines)
    {
        File.AppendAllLines(path, lines);
        _writeTime = _writeTime.AddMilliseconds(100);
        File.SetLastWriteTimeUtc(path, _writeTime);
    }

    private static string Line(string time, string text) => $"2026.09.03 {time} Debug      -  {text}";

    private static string Joining(string time, string instance) => Line(time, $"[Behaviour] Joining {instance}");

    private static string Joined(string time, string name) => Line(time, $"[Behaviour] OnPlayerJoined {name} (usr_{name})");

    private static string Left(string time, string name) => Line(time, $"[Behaviour] OnPlayerLeft {name} (usr_{name})");

    private static string IsLocal(string time, string name) => Line(time, $"[Behaviour] Initialized PlayerAPI \"{name}\" is local");

    private static string Frame(string time) => Line(time, "[VRCTrackingSteam] [IK Debug Log] FPS: 89.86 Quality: 3");

    private static string[] FirstArrival => [Joining("21:00:00", First), Joined("21:00:10", "ada"), Joined("21:00:10", "mod"), IsLocal("21:00:10", "mod")];

    private static string[] ElsewhereArrival => [Joining("21:00:30", Second), Joined("21:00:35", "cy"), Joined("21:00:35", "alt"), IsLocal("21:00:35", "alt")];

    private static string[] SameArrival =>
        [Joining("21:01:00", First), Joined("21:01:05", "ada"), Joined("21:01:05", "mod"), Joined("21:01:05", "alt"), IsLocal("21:01:05", "alt")];

    private static (PresenceKind, string)[] Told(IEnumerable<ObservedPresence> observations) =>
        [.. observations.Select(o => (o.Kind, o.SubjectId))];

    private static string[] RosterOf(PresenceObserver observer, string instanceId) =>
        [.. observer.Clients.Single(c => c.Instance?.InstanceId == instanceId).Roster.Order(StringComparer.Ordinal)];

    /// <summary>Everything except the clients saying they are here themselves.</summary>
    private static ObservedPresence[] Seen(IEnumerable<ObservedPresence> observations) =>
        [.. observations.Where(o => o.Kind is not PresenceKind.ClientHere)];

    /// <summary>
    /// Exactly these accounts say, each for itself and quietly, that they are in these instances.
    /// </summary>
    private static void AssertSaysHere(IEnumerable<ObservedPresence> observations, params (string Account, string Instance)[] expected)
    {
        var said = observations.Where(o => o.Kind is PresenceKind.ClientHere).ToArray();

        Assert.All(said, o =>
        {
            Assert.True(o.Quiet);
            Assert.Equal(o.SubjectId, o.SignedInAs);
        });
        Assert.Equal(
            expected.OrderBy(e => e.Account, StringComparer.Ordinal),
            said.Select(o => (Account: o.SubjectId, Instance: o.Instance.InstanceId)).OrderBy(e => e.Account, StringComparer.Ordinal));
    }

    /// <summary>Two clients started while Modbot watched, each in an instance of its own.</summary>
    private PresenceObserver InTwoInstances()
    {
        var observer = Observer();
        Assert.Empty(observer.Poll());

        Write(LogA, FirstArrival);
        Assert.Equal(2, observer.Poll().Count);

        Write(LogB, ElsewhereArrival);
        var second = observer.Poll();
        Assert.Equal(2, Seen(second).Length);

        // Now that there are two, each says where it is itself.
        AssertSaysHere(second, ("usr_mod", "111"), ("usr_alt", "222"));

        return observer;
    }

    /// <summary>The second client, another account, walks into the instance the first is in.</summary>
    private PresenceObserver BothInOneInstance()
    {
        var observer = Observer();
        Assert.Empty(observer.Poll());

        Write(LogA, FirstArrival);
        Assert.Equal(2, observer.Poll().Count);

        Write(LogA, Joined("21:01:05", "alt"));
        Write(LogB, SameArrival);

        // Ada and the first account were already told. The one new thing is the second arriving.
        var both = observer.Poll();
        Assert.Equal([(PresenceKind.Joined, "usr_alt")], Told(Seen(both)));
        AssertSaysHere(both, ("usr_mod", "111"), ("usr_alt", "111"));

        return observer;
    }

    [Fact]
    public void LogsWrittenInTurn_AreNeverReadAgain_AndEachKeepsItsOwnRoster()
    {
        var observer = InTwoInstances();

        for (var turn = 0; turn < 10; turn++)
        {
            _clock.Advance(TimeSpan.FromSeconds(5));
            Write(turn % 2 == 0 ? LogA : LogB, Frame("21:02:00"));
            Assert.Empty(observer.Poll());
        }

        Write(LogA, Joined("21:03:00", "bo"));
        var joined = Assert.Single(observer.Poll());
        Assert.Equal((PresenceKind.Joined, "usr_bo"), (joined.Kind, joined.SubjectId));
        Assert.Equal("111", joined.Instance.InstanceId);

        Write(LogB, Left("21:03:10", "cy"));
        var left = Assert.Single(observer.Poll());
        Assert.Equal((PresenceKind.Left, "usr_cy"), (left.Kind, left.SubjectId));
        Assert.Equal("222", left.Instance.InstanceId);

        Assert.Equal(["usr_ada", "usr_bo", "usr_mod"], RosterOf(observer, "111"));
        Assert.Equal(["usr_alt"], RosterOf(observer, "222"));
    }

    [Fact]
    public void LogsAlreadyThereAtStart_AreHistory_EachOnItsOwn()
    {
        Write(LogA, FirstArrival);
        Write(LogB, ElsewhereArrival);
        var observer = Observer();

        Assert.Empty(observer.Poll());
        Assert.Equal(["usr_ada", "usr_mod"], RosterOf(observer, "111"));
        Assert.Equal(["usr_alt", "usr_cy"], RosterOf(observer, "222"));

        Write(LogA, Frame("21:30:00"));
        var first = observer.Poll();
        Assert.All(first, o => Assert.Equal(PresenceKind.PresenceObserved, o.Kind));
        Assert.Equal(["usr_ada", "usr_mod"], first.Select(o => o.SubjectId).Order(StringComparer.Ordinal));

        Write(LogB, Frame("21:30:05"));
        var second = observer.Poll();
        Assert.All(Seen(second), o => Assert.Equal(PresenceKind.PresenceObserved, o.Kind));
        Assert.Equal(["usr_alt", "usr_cy"], Seen(second).Select(o => o.SubjectId).Order(StringComparer.Ordinal));

        // The second client running is what makes each say where it is; one alone said nothing.
        AssertSaysHere(second, ("usr_mod", "111"), ("usr_alt", "222"));
    }

    [Fact]
    public void ADroppedLogThatGrowsAgain_CarriesOnFromWhereItWas()
    {
        var observer = InTwoInstances();
        var told = new List<ObservedPresence>();

        for (var minute = 0; minute < 3; minute++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            Write(LogB, Frame("21:05:00"));
            told.AddRange(observer.Poll());
        }

        var stopped = Assert.Single(told);
        Assert.Equal((PresenceKind.LogStopped, "usr_mod"), (stopped.Kind, stopped.SubjectId));
        Assert.Equal("111", stopped.Instance.InstanceId);
        Assert.Equal("222", Assert.Single(observer.Clients).Instance?.InstanceId);

        Write(LogA, Left("21:10:00", "ada"));
        var resumed = observer.Poll();

        // The restatement and the new line. None of the old arrivals is read a second time.
        Assert.Equal(
            [(PresenceKind.PresenceObserved, "usr_ada"), (PresenceKind.PresenceObserved, "usr_mod"), (PresenceKind.Left, "usr_ada")],
            Told(Seen(resumed)).OrderBy(t => t.Item1 == PresenceKind.Left).ThenBy(t => t.Item2, StringComparer.Ordinal));

        // Back after a stop, it says again that it is here. The other client does not repeat itself.
        AssertSaysHere(resumed, ("usr_mod", "111"));
        Assert.Equal(["usr_mod"], RosterOf(observer, "111"));
        Assert.Equal(2, observer.Clients.Count);
    }

    [Fact]
    public void TwoClientsInOneInstance_TellEachArrivalAndDepartureOnce_AndARealReturnAgain()
    {
        var observer = BothInOneInstance();

        Write(LogA, Joined("21:02:00", "bo"));
        Write(LogB, Joined("21:02:00", "bo"));
        Assert.Equal([(PresenceKind.Joined, "usr_bo")], Told(observer.Poll()));

        // The same happening read in two different passes.
        Write(LogA, Left("21:02:10", "bo"));
        Assert.Equal([(PresenceKind.Left, "usr_bo")], Told(observer.Poll()));
        Write(LogB, Left("21:02:10", "bo"));
        Assert.Empty(observer.Poll());

        Write(LogA, Joined("21:02:15", "bo"));
        Write(LogB, Joined("21:02:15", "bo"));
        Assert.Equal([(PresenceKind.Joined, "usr_bo")], Told(observer.Poll()));
    }

    [Fact]
    public void OneClientLeavingASharedInstance_DoesNotMakeTheOthersLookGone()
    {
        var observer = BothInOneInstance();

        Write(LogB, Line("21:05:00", "[Behaviour] OnLeftRoom"), Left("21:05:00", "ada"), Left("21:05:00", "mod"), Left("21:05:00", "alt"));
        Write(LogA, Left("21:05:00", "alt"));

        Assert.Equal([(PresenceKind.Left, "usr_alt")], Told(observer.Poll()));
        Assert.Equal(["usr_ada", "usr_mod"], RosterOf(observer, "111"));
    }

    [Fact]
    public void PeopleLeftStandingByTwoHistories_AreRestatedOnce()
    {
        Write(LogA, FirstArrival);
        Write(LogA, Joined("21:01:05", "alt"));
        Write(LogB, SameArrival);
        var observer = Observer();
        Assert.Empty(observer.Poll());

        Write(LogA, Frame("21:30:00"));
        Write(LogB, Frame("21:30:00"));
        var restated = observer.Poll();

        Assert.All(Seen(restated), o => Assert.Equal(PresenceKind.PresenceObserved, o.Kind));
        Assert.Equal(["usr_ada", "usr_alt", "usr_mod"], Seen(restated).Select(o => o.SubjectId).Order(StringComparer.Ordinal));
        AssertSaysHere(restated, ("usr_mod", "111"), ("usr_alt", "111"));
    }

    [Fact]
    public void AClientThatStopsWhileAnotherStaysInTheInstance_ReportsNothing()
    {
        var observer = BothInOneInstance();

        for (var minute = 0; minute < 5; minute++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            Write(LogA, Frame("21:10:00"));
            Assert.Empty(observer.Poll());
        }
    }

    [Fact]
    public void TheOtherClientLeavingLater_EndsTheCrashedClientsWatch_QuietlyAndOnce()
    {
        var observer = BothInOneInstance();

        // The second client has crashed. The first stays for an hour, and then leaves.
        for (var minute = 0; minute < 60; minute++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            Write(LogA, Frame("21:10:00"));
            Assert.Empty(observer.Poll());
        }

        Write(LogA, Line("22:10:00", "[Behaviour] OnLeftRoom"), Left("22:10:00", "ada"), Left("22:10:00", "mod"));
        var told = observer.Poll();

        // The crashed one had said it was here, so its watch is still open and only this can end it.
        // Quietly: nothing about it is news to the user.
        Assert.Equal([(PresenceKind.Left, "usr_mod"), (PresenceKind.LogStopped, "usr_alt")], Told(told));
        var stopped = told[1];
        Assert.True(stopped.Quiet);
        Assert.Equal("usr_alt", stopped.SignedInAs);
        Assert.Equal("111", stopped.Instance.InstanceId);
        Assert.Equal(new DateTime(2026, 9, 3, 22, 10, 0), stopped.OccurredAtLocal);

        _clock.Advance(PresenceObserver.InstanceStaleAfter + TimeSpan.FromSeconds(1));
        Assert.Empty(observer.Poll());
    }

    [Fact]
    public void AHitchingClientThatOwedNoStop_RestatesNothing_AndReportsItsOwnStopLaterOn()
    {
        var observer = BothInOneInstance();

        for (var minute = 0; minute < 3; minute++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            Write(LogA, Frame("21:10:00"));
            Assert.Empty(observer.Poll());
        }

        // Back while the first is still there: nobody was told of a stop, so nobody is listed
        // again. All it says is that it is here itself.
        Write(LogB, Frame("21:12:00"));
        var resumed = observer.Poll();
        Assert.Empty(Seen(resumed));
        AssertSaysHere(resumed, ("usr_alt", "111"));

        Write(LogA, Line("21:13:00", "[Behaviour] OnLeftRoom"), Left("21:13:00", "ada"), Left("21:13:00", "mod"));
        Assert.Equal([(PresenceKind.Left, "usr_mod")], Told(observer.Poll()));

        // Alone in the instance now, it owes a stop like any other client.
        _clock.Advance(PresenceObserver.InstanceStaleAfter + TimeSpan.FromSeconds(1));

        var stopped = Assert.Single(observer.Poll());
        Assert.Equal((PresenceKind.LogStopped, "usr_alt"), (stopped.Kind, stopped.SubjectId));
        Assert.False(stopped.Quiet);
        Assert.Equal("111", stopped.Instance.InstanceId);
    }

    [Fact]
    public void TheOtherLeavingWhileOneIsSilent_StopsQuietly_AndTheSilentOneRestatesWhenItReturns()
    {
        var observer = BothInOneInstance();

        for (var minute = 0; minute < 3; minute++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            Write(LogA, Frame("21:10:00"));
            Assert.Empty(observer.Poll());
        }

        // The first leaves while the second is still silent: no client is left that is known to be
        // there, and the second's watch is still open.
        Write(LogA, Line("21:13:00", "[Behaviour] OnLeftRoom"), Left("21:13:00", "ada"), Left("21:13:00", "mod"));
        var told = observer.Poll();
        Assert.Equal([(PresenceKind.Left, "usr_mod"), (PresenceKind.LogStopped, "usr_alt")], Told(told));
        Assert.True(told[1].Quiet);

        // It was only hitching. Its watch was ended, so it says again who is there, and that it is.
        Write(LogB, Frame("21:14:00"));
        var restated = observer.Poll();
        Assert.All(Seen(restated), o => Assert.Equal((PresenceKind.PresenceObserved, "usr_alt"), (o.Kind, o.SignedInAs)));
        Assert.Contains(Seen(restated), o => o.SubjectId == "usr_alt");
        AssertSaysHere(restated, ("usr_alt", "111"));

        // And it owes a stop like any other client.
        _clock.Advance(PresenceObserver.InstanceStaleAfter + TimeSpan.FromSeconds(1));

        var stopped = Assert.Single(observer.Poll());
        Assert.Equal((PresenceKind.LogStopped, "usr_alt"), (stopped.Kind, stopped.SubjectId));
        Assert.False(stopped.Quiet);
        Assert.Equal("111", stopped.Instance.InstanceId);
    }

    [Fact]
    public void WhenTheInstancesStopIsSaid_AClientThatOwedNoneRestatesWhenItWritesAgain()
    {
        var observer = BothInOneInstance();

        for (var minute = 0; minute < 3; minute++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            Write(LogA, Frame("21:10:00"));
            Assert.Empty(observer.Poll());
        }

        _clock.Advance(PresenceObserver.InstanceStaleAfter + TimeSpan.FromSeconds(1));
        var stopped = Assert.Single(observer.Poll());
        Assert.Equal((PresenceKind.LogStopped, "usr_mod"), (stopped.Kind, stopped.SubjectId));

        // The watch that stop ended was the second client's too.
        Write(LogB, Frame("21:20:00"));
        var restated = observer.Poll();

        Assert.All(restated, o => Assert.Equal(PresenceKind.PresenceObserved, o.Kind));
        Assert.Equal(["usr_ada", "usr_alt", "usr_mod"], restated.Select(o => o.SubjectId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void WhenEveryClientInAnInstanceStops_OneStopIsReported_FromTheOneThatWroteLast()
    {
        var observer = BothInOneInstance();
        Write(LogA, Frame("21:06:00"));
        Write(LogB, Frame("21:06:05"));
        Assert.Empty(observer.Poll());

        _clock.Advance(PresenceObserver.InstanceStaleAfter + TimeSpan.FromSeconds(1));

        var stopped = Assert.Single(observer.Poll());
        Assert.Equal((PresenceKind.LogStopped, "usr_alt"), (stopped.Kind, stopped.SubjectId));
        Assert.Equal("111", stopped.Instance.InstanceId);

        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Empty(observer.Poll());
    }

    [Fact]
    public void ClientsStoppingMomentsApart_GiveOneStop_FromTheOneThatWroteLast()
    {
        var observer = BothInOneInstance();
        Write(LogA, Frame("21:06:00"));
        Assert.Empty(observer.Poll());
        _clock.Advance(TimeSpan.FromSeconds(10));
        Write(LogB, Frame("21:06:10"));
        Assert.Empty(observer.Poll());

        // The first has now been silent long enough, the second not yet.
        _clock.Advance(PresenceObserver.InstanceStaleAfter - TimeSpan.FromSeconds(5));
        Assert.Empty(observer.Poll());

        _clock.Advance(TimeSpan.FromSeconds(10));

        var stopped = Assert.Single(observer.Poll());
        Assert.Equal((PresenceKind.LogStopped, "usr_alt"), (stopped.Kind, stopped.SubjectId));
        Assert.Equal(new DateTime(2026, 9, 3, 21, 6, 10), stopped.OccurredAtLocal);

        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Empty(observer.Poll());
    }

    /// <summary>
    /// No program holds the old log, which is what Windows says of a client that has closed, so the
    /// new log is that client started again.
    /// </summary>
    [Fact]
    public void ARelaunchSetsTheClosedClientsLogAside_AndOneThatReturnsIsNotReadFromTheStart()
    {
        var observer = new PresenceObserver(new VRChatLogTail(_directory, heldByWriter: _ => false), _clock);
        Assert.Empty(observer.Poll());

        Write(LogA, FirstArrival);
        Assert.Equal(2, observer.Poll().Count);

        Write(LogB, Frame("21:05:00"));
        Assert.Empty(observer.Poll());
        Assert.Null(observer.CurrentInstance);
        Assert.Equal([LogB], observer.Clients.Select(c => c.LogFile));

        // The old file goes out of the folder for a pass and comes back, then is written again.
        var away = LogA + ".away";
        File.Move(LogA, away);
        Assert.Empty(observer.Poll());
        File.Move(away, LogA);
        Assert.Empty(observer.Poll());

        Write(LogA, Joined("21:06:00", "bo"));
        var back = observer.Poll();
        Assert.Equal([(PresenceKind.Joined, "usr_bo")], Told(Seen(back)));
        Assert.Equal(["usr_ada", "usr_bo", "usr_mod"], RosterOf(observer, "111"));

        // Both are running after all. The new one has not said who it is, so only this one says.
        AssertSaysHere(back, ("usr_mod", "111"));
    }

    [Fact]
    public void WithoutADesktopOnlyClient_TheOneStartedFirstIsMain_WhicheverWroteLast()
    {
        var observer = InTwoInstances();

        for (var turn = 0; turn < 4; turn++)
        {
            Write(turn % 2 == 0 ? LogB : LogA, Frame("21:02:00"));
            observer.Poll();

            Assert.Equal("111", observer.CurrentInstance?.InstanceId);
            Assert.Equal("usr_mod", observer.ModeratorId);
            Assert.True(observer.Clients[0].IsMain);
            Assert.Equal(["111", "222"], observer.Clients.Select(c => c.Instance?.InstanceId));
        }

        // Both accounts are the moderator's own.
        Assert.Equal(["usr_alt", "usr_mod"], observer.OwnIds.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ADesktopOnlyClientIsNotMain_EvenWhenItStartedFirst()
    {
        var observer = Observer();
        observer.Poll();

        Write(LogA, Line("20:59:00", "Arg: --no-vr"));
        Write(LogA, FirstArrival);
        observer.Poll();
        Write(LogB, ElsewhereArrival);
        observer.Poll();

        for (var turn = 0; turn < 4; turn++)
        {
            Write(turn % 2 == 0 ? LogA : LogB, Frame("21:02:00"));
            observer.Poll();

            Assert.Equal("222", observer.CurrentInstance?.InstanceId);
            Assert.Equal("usr_alt", observer.ModeratorId);
            Assert.Equal("222", observer.Clients[0].Instance?.InstanceId);
        }
    }
}
