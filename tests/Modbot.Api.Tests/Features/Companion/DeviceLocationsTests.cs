using System.Text.Json.Nodes;
using Modbot.Analytics.Facts;
using Modbot.Api.Features.Companion.Alerts;
using Modbot.Api.Features.Companion.Events;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Tests.Features.Companion;

/// <summary>
/// Where a PC that runs several VRChat clients is believed to be, from single reports and from the
/// batches its app sends. No database: the store is in memory.
/// </summary>
public class DeviceLocationsTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid Pc = Guid.Parse("00000000-0000-0000-0000-00000000000a");

    private const string World = "wrld_a";
    private const string X = "1001";
    private const string Y = "2002";
    private const string Z = "3003";

    private const string One = "usr_one";
    private const string Two = "usr_two";
    private const string Three = "usr_three";

    private readonly DeviceLocations _locations = new();

    private void Report(string account, string instance, double minutes = 0)
        => _locations.RecordReport(Pc, instance, Noon.AddMinutes(minutes), World, account);

    private void Leave(string subject, string instance, string reportedBy, double minutes = 0)
        => _locations.RecordLeave(Pc, instance, Noon.AddMinutes(minutes), World, subject, reportedBy);

    private void AssertIn(double minutes, params string[] instances)
    {
        var now = Noon.AddMinutes(minutes);

        Assert.Equal(instances.Order(), _locations.Where(Pc, now).Select(place => place.InstanceId).Order());

        foreach (var instance in new[] { X, Y, Z })
        {
            var expected = instances.Contains(instance);
            Assert.Equal(expected, _locations.IsIn(Pc, instance, now, World));
            Assert.Equal(expected, _locations.DevicesIn(instance, now, World).Contains(Pc));
        }
    }

    [Fact]
    public void ARecordWithNoAccount_AddsAndDropsNothing()
    {
        _locations.Record(Pc, X, Noon, World);
        _locations.Record(Pc, Y, Noon, World);
        _locations.Record(Pc, Z, Noon, World);

        AssertIn(0, X, Y, Z);
    }

    [Fact]
    public void ThreeClientsInThreeInstances_AreAllRemembered()
    {
        Report(One, X);
        Report(Two, Y);
        Report(Three, Z);

        AssertIn(0, X, Y, Z);
    }

    [Fact]
    public void AClientThatMovesWithoutALeave_DropsOnlyAnInstanceItWasAloneIn()
    {
        Report(One, X);
        Report(Two, X);
        Report(Three, Y);

        // Two moves out of X, where One stays.
        Report(Two, Z);
        AssertIn(0, X, Y, Z);

        // Three was alone in Y.
        Report(Three, X);
        AssertIn(0, X, Z);
    }

    [Fact]
    public void ThreeClients_TwoInOneInstance_OneLeaves_BothInstancesStay()
    {
        Report(One, X);
        Report(Two, X);
        Report(Three, Y);

        Leave(Two, X, reportedBy: Two);

        AssertIn(0, X, Y);
    }

    [Fact]
    public void ThreeClientsInOneInstance_AllLeave_ItStaysTenMinutesFromTheLastLeave()
    {
        Report(One, X);
        Report(Two, X);
        Report(Three, X);

        Leave(One, X, reportedBy: One);
        Leave(Two, X, reportedBy: Two);
        AssertIn(0, X);

        Leave(Three, X, reportedBy: Three, minutes: 2);
        AssertIn(12, X);
        AssertIn(12.5);
    }

    [Fact]
    public void ThreeClientsInOneInstance_TwoMoveOn_ItStaysForTheThird()
    {
        Report(One, X);
        Report(Two, X);
        Report(Three, X);

        Leave(One, X, reportedBy: One);
        Report(One, Y);
        Leave(Two, X, reportedBy: Two);
        Report(Two, Z);

        AssertIn(0, X, Y, Z);
    }

    /// <summary>Two reports of one leave are stored once, so the one sent may be another client's.</summary>
    [Fact]
    public void ALeaveReportedByAClientThatStays_RemovesTheOneWhoLeft()
    {
        Report(One, X);
        Report(Two, X);

        Leave(Two, X, reportedBy: One);
        AssertIn(0, X);

        // Two is no longer counted in X, so One moving on drops it.
        Report(One, Y);
        AssertIn(0, Y);
    }

    [Fact]
    public void ALeaveAboutAnotherPerson_ShowsTheReporterIsThere()
    {
        Leave("usr_stranger", X, reportedBy: One);

        AssertIn(0, X);
    }

    /// <summary>A home world reports nothing, and a ban made just after leaving still asks for a clip.</summary>
    [Fact]
    public void OneClientLeavingForAnUnreportedPlace_TheInstanceStaysTenMinutesFromTheLeave()
    {
        Report(One, X);
        Report(Two, Y);
        Report(Three, Y);

        Leave(One, X, reportedBy: One, minutes: 3);
        AssertIn(3, X, Y);

        Report(Two, Y, 8);
        AssertIn(13, X, Y);
        AssertIn(13.5, Y);
    }

    [Fact]
    public void APcWithOneClient_IsStillCountedJustAfterLeaving()
    {
        Report(One, X);

        Leave(One, X, reportedBy: One, minutes: 1);

        AssertIn(4, X);
    }

    [Fact]
    public void AClientThatLeftAndIsThenReportedElsewhere_DropsTheOldInstance()
    {
        Report(One, X);
        Report(Two, Y);

        Leave(One, X, reportedBy: One, minutes: 1);
        Report(One, Z, 2);

        AssertIn(2, Y, Z);
    }

    [Fact]
    public void AClientsOwnLeave_OfAnInstanceNeverRecorded_PutsItThereUntilThatClientMovesOn()
    {
        Report(One, X);

        Leave(Two, Y, reportedBy: Two);
        AssertIn(0, X, Y);

        Report(Two, Z);
        AssertIn(0, X, Z);
    }

    [Fact]
    public void AClientsOwnLeave_TakesNothingOutOfAnotherInstance()
    {
        Report(One, Y);

        // A leave that arrives after the report of where the client went.
        Leave(One, X, reportedBy: One);
        AssertIn(0, X, Y);

        Report(One, Y);
        AssertIn(0, Y);
    }

    /// <summary>The client closed some time after it left, and said so late.</summary>
    [Fact]
    public void ALateQuietLogStop_AfterAClientsOwnLeave_DropsTheInstanceAtOnce()
    {
        Apply(Joins(One, X, 0), Joins(Two, Y, 1));
        Apply(Leaves(One, X, 10));
        AssertIn(0, X, Y);

        Apply(Stops(One, X, 10));

        AssertIn(0, Y);
    }

    [Fact]
    public void ForgettingOneInstance_KeepsTheOthers_AndForgettingTheDeviceDropsAll()
    {
        Report(One, X);
        Report(Two, Y);
        Report(Three, Z);

        _locations.Forget(Pc, Y, World);
        AssertIn(0, X, Z);

        _locations.Forget(Pc);
        AssertIn(0);
    }

    [Fact]
    public void EachInstanceExpiresTenMinutesAfterItsOwnLastReport()
    {
        Report(One, X, 0);
        Report(Two, Y, 4);
        Report(Three, Z, 8);

        AssertIn(10, X, Y, Z);
        AssertIn(11, Y, Z);
        AssertIn(15, Z);
        AssertIn(19);
    }

    [Fact]
    public void AReportWithNoAccount_FromAnOldApp_ReplacesTheSet()
    {
        Report(One, X);
        Report(Two, Y);

        _locations.RecordReport(Pc, Z, Noon, World, signedInAs: null);

        AssertIn(0, Z);
    }

    [Fact]
    public void ALeaveWithNoAccount_IsAReportFromTheOneClient()
    {
        _locations.RecordReport(Pc, X, Noon, World, signedInAs: null);

        _locations.RecordLeave(Pc, Y, Noon, World, "usr_stranger", signedInAs: null);

        AssertIn(0, Y);
    }

    [Fact]
    public void ADeviceKeepsAtMostSoManyInstances_AndTheOldestReportMakesWay()
    {
        for (var i = 0; i < DeviceLocations.MaxInstancesPerDevice; i++)
            _locations.Record(Pc, $"n{i}", Noon.AddSeconds(i), World);

        var now = Noon.AddSeconds(100);

        // The first one added is reported again, which leaves the second as the oldest.
        _locations.Record(Pc, "n0", now, World);
        Assert.Equal(DeviceLocations.MaxInstancesPerDevice, _locations.Where(Pc, now).Count);

        _locations.Record(Pc, "extra", now, World);

        Assert.Equal(DeviceLocations.MaxInstancesPerDevice, _locations.Where(Pc, now).Count);
        Assert.False(_locations.IsIn(Pc, "n1", now, World));
        Assert.True(_locations.IsIn(Pc, "n0", now, World));
        Assert.True(_locations.IsIn(Pc, "n2", now, World));
        Assert.True(_locations.IsIn(Pc, "extra", now, World));
    }

    [Fact]
    public void AnInstanceRemembersAtMostSoManyAccounts()
    {
        for (var i = 0; i <= DeviceLocations.MaxAccountsPerInstance; i++)
            Report($"usr_{i}", X);

        // The one past the cap was never remembered, so it does not hold the instance once
        // all the others have moved on.
        for (var i = 0; i < DeviceLocations.MaxAccountsPerInstance; i++)
            Report($"usr_{i}", Y);

        AssertIn(0, Y);
    }

    [Fact]
    public void TheCapHoldsForReportsThatNameAnAccountToo()
    {
        // A new account each time, so no report moves a client out of an earlier instance.
        for (var i = 0; i <= DeviceLocations.MaxInstancesPerDevice; i++)
            _locations.RecordReport(Pc, $"n{i}", Noon.AddSeconds(i), World, $"usr_{i}");

        var now = Noon.AddSeconds(100);

        Assert.Equal(DeviceLocations.MaxInstancesPerDevice, _locations.Where(Pc, now).Count);
        Assert.False(_locations.IsIn(Pc, "n0", now, World));
        Assert.True(_locations.IsIn(Pc, $"n{DeviceLocations.MaxInstancesPerDevice}", now, World));
    }

    // ---- Batches, as the ingest endpoint applies them.

    private static FactRecord Fact(string type, string account, string subject, string instance, double seconds)
        => new()
        {
            Type = type,
            OccurredAt = Noon.AddSeconds(seconds),
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = subject,
            WorldId = World,
            InstanceId = instance,
            Source = FactSource.Companion,
            Data = new JsonObject { [ClientReport.SignedInAsKey] = account },
        };

    private static FactRecord Joins(string account, string instance, double seconds)
        => Fact(FactType.InstanceJoined, account, account, instance, seconds);

    private static FactRecord Leaves(string account, string instance, double seconds)
        => Fact(FactType.InstanceLeft, account, account, instance, seconds);

    private static FactRecord Stops(string account, string instance, double seconds)
        => Fact(FactType.InstanceLogStopped, account, account, instance, seconds);

    private void Apply(params FactRecord[] batch)
        => EventsHandler.NoteWhere(_locations, Pc, batch, Noon);

    [Fact]
    public void ABatchFromTwoClients_PlacesBoth()
    {
        Apply(Joins(One, X, 0), Joins(Two, Y, 1));

        AssertIn(0, X, Y);
    }

    [Fact]
    public void ABatchIsAppliedOldestFirst_NotInTheOrderListed()
    {
        // One walked from X to Y while Two stayed in Z. Listed newest first.
        Apply(Joins(One, Y, 20), Leaves(One, X, 10), Joins(Two, Z, 5), Joins(One, X, 0));

        AssertIn(0, Y, Z);
    }

    [Fact]
    public void ABatchFromThreeClients_TwoInOneInstance_OneMovesOn()
    {
        Apply(
            Joins(One, X, 0),
            Joins(Two, X, 1),
            Joins(Three, Y, 2),
            Leaves(Two, X, 10),
            Joins(Two, Z, 11));

        AssertIn(0, X, Y, Z);
    }

    [Fact]
    public void ABatchWhereAllThreeShareAnInstance_AndTwoLeave_KeepsIt()
    {
        Apply(
            Joins(One, X, 0),
            Fact(FactType.InstanceClientHere, Two, Two, X, 1),
            Fact(FactType.InstanceClientHere, Three, Three, X, 2),
            Leaves(One, X, 10),
            Leaves(Two, X, 11));

        AssertIn(0, X);
    }

    /// <summary>
    /// A closed client's stop is sent late and dated when it left. The clients that moved on stay
    /// where they are.
    /// </summary>
    [Fact]
    public void ALateQuietLogStop_DropsOnlyTheInstanceItNames()
    {
        Apply(Joins(One, Y, 20), Joins(Two, Z, 21), Joins(Three, X, 0));
        Apply(Stops(Three, X, 5));

        AssertIn(0, Y, Z);

        // Also when it arrives in the batch that names where the others are.
        Apply(Joins(One, Y, 30), Stops(Three, X, 5), Joins(Two, Z, 31));

        AssertIn(0, Y, Z);
    }

    [Fact]
    public void ALogStopNamingNoAccount_ForgetsTheWholeDevice()
    {
        Apply(Joins(One, X, 0), Joins(Two, Y, 1));

        var stop = Stops(One, X, 2);
        stop.Data!.Remove(ClientReport.SignedInAsKey);
        Apply(stop);

        AssertIn(0);
    }

    /// <summary>
    /// A clip can be sent long after its client moved on. It must not move that account back, which
    /// would drop the instance the client is in now.
    /// </summary>
    [Fact]
    public void ALateSavedClip_MovesNoClient()
    {
        Apply(Joins(One, X, 0), Leaves(One, X, 10), Joins(One, Y, 11));

        Apply(Fact(FactType.InstanceClipSaved, One, One, X, 5));

        // The clip's instance is added back without an account, and nothing is dropped.
        AssertIn(0, X, Y);

        // One is still counted in Y and nowhere else: moving on drops Y.
        Apply(Joins(One, Z, 20));

        AssertIn(0, X, Z);
    }

    /// <summary>The same from an app that names no account, whose other reports replace the set.</summary>
    [Fact]
    public void ASavedClipWithNoAccount_DropsNothing()
    {
        _locations.RecordReport(Pc, Y, Noon, World, signedInAs: null);

        var clip = Fact(FactType.InstanceClipSaved, One, One, X, 5);
        clip.Data!.Remove(ClientReport.SignedInAsKey);
        Apply(clip);

        AssertIn(0, X, Y);
    }

    // ---- Away: a device whose moderators have all been away for five minutes is not attending.

    private bool Attending(double minutes, string instance = X)
        => _locations.DevicesAttending(instance, Noon.AddMinutes(minutes), World).Contains(Pc);

    [Fact]
    public void ADeviceAwayForFiveMinutes_IsStillInTheInstance_ButNotAttending()
    {
        Report(One, X);
        _locations.RecordAway(Pc, X, Noon, World, One, away: true, since: Noon);

        Assert.True(Attending(4.9));
        Assert.False(Attending(5));
        Assert.True(_locations.IsIn(Pc, X, Noon.AddMinutes(5), World));
        Assert.Contains(Pc, _locations.DevicesIn(X, Noon.AddMinutes(5), World));
    }

    [Fact]
    public void BackEndsTheAway()
    {
        Report(One, X);
        _locations.RecordAway(Pc, X, Noon, World, One, away: true, since: Noon);
        _locations.RecordAway(Pc, X, Noon.AddMinutes(6), World, One, away: false, since: Noon.AddMinutes(6));

        Assert.True(Attending(7));
    }

    [Fact]
    public void AnotherClientThatIsNotAway_KeepsTheDeviceAttending()
    {
        Report(One, X);
        Report(Two, X);
        _locations.RecordAway(Pc, X, Noon, World, One, away: true, since: Noon);

        Assert.True(Attending(8));

        _locations.RecordAway(Pc, X, Noon.AddMinutes(1), World, Two, away: true, since: Noon.AddMinutes(1));

        Assert.True(Attending(5.5));
        Assert.False(Attending(6));
    }

    [Fact]
    public void AClientThatMovesOnOrLeaves_IsNoLongerAwayInTheOldInstance()
    {
        Report(One, X);
        _locations.RecordAway(Pc, X, Noon, World, One, away: true, since: Noon);
        Report(One, Y, 1);

        // Where it went is attending: nothing was said about it there.
        Assert.True(Attending(8, Y));

        Report(One, X, 2);
        Assert.True(Attending(8));
    }

    [Fact]
    public void ADeviceThatNeverSaidItIsAway_IsAttending()
    {
        _locations.Record(Pc, X, Noon, World);

        Assert.True(Attending(9));
    }

    [Fact]
    public void ADeviceNotInTheInstance_IsNeverAttending()
    {
        Report(One, X);

        Assert.False(Attending(0, Y));
    }

    [Fact]
    public void AnAwayFactInABatch_IsNotedWithItsOwnTime()
    {
        Apply(Joins(One, X, 0), Fact(FactType.InstanceAway, One, One, X, 0));

        Assert.True(Attending(4.9));
        Assert.False(Attending(5));

        Apply(Fact(FactType.InstanceBack, One, One, X, 30));

        Assert.True(Attending(5));
    }

    [Fact]
    public void AnAwayFactWithNoAccount_IsJustAReport()
    {
        var away = Fact(FactType.InstanceAway, One, One, X, 0);
        away.Data!.Remove(ClientReport.SignedInAsKey);
        Apply(away);

        AssertIn(0, X);
        Assert.True(Attending(9));
    }
}
