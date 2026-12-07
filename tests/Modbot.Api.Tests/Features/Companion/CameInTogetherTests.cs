using Modbot.Api.Features.Companion.Context;

namespace Modbot.Api.Tests.Features.Companion;

/// <summary>
/// Who arrived at about the same time: the letters on the list (<see cref="CameInTogether.Marks"/>) and the two
/// lines on a person's card (<see cref="CameInTogether.Count"/>). Pure: no database.
/// </summary>
public class CameInTogetherTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 12, 12, 0, 0, TimeSpan.Zero);

    private static (string UserId, DateTimeOffset At) Arrived(string id, int seconds) => (id, Noon.AddSeconds(seconds));

    private static CameInTogether.JoinNear Row(long visit, int visitDaysAgo, string? other = null, string? name = null, int otherSeconds = 0)
        => new(
            visit,
            Noon.AddDays(-visitDaysAgo),
            other,
            name,
            other is null ? null : Noon.AddDays(-visitDaysAgo).AddSeconds(otherSeconds));

    private static readonly DateTimeOffset Since = Noon.AddDays(-90);

    [Fact]
    public void TenSecondsApartIsTogether_ElevenIsNot()
    {
        var marks = CameInTogether.Marks([Arrived("a", 0), Arrived("b", 10), Arrived("c", 100), Arrived("d", 111)]);

        Assert.Equal(1, marks["a"]);
        Assert.Equal(1, marks["b"]);
        Assert.DoesNotContain("c", marks.Keys);
        Assert.DoesNotContain("d", marks.Keys);
    }

    [Fact]
    public void ALineOfPeopleEachWithinTenSecondsOfTheLastIsOneGroup()
    {
        var marks = CameInTogether.Marks([Arrived("a", 0), Arrived("b", 8), Arrived("c", 16), Arrived("d", 24)]);

        Assert.Equal(4, marks.Count);
        Assert.All(marks.Values, group => Assert.Equal(1, group));
    }

    [Fact]
    public void GroupsAreNumberedFromOneInOrderOfArrival_WhateverOrderTheyAreGivenIn()
    {
        var marks = CameInTogether.Marks(
        [
            Arrived("d", 205),
            Arrived("a", 0),
            Arrived("lone", 100),
            Arrived("c", 200),
            Arrived("b", 5),
        ]);

        Assert.Equal(1, marks["a"]);
        Assert.Equal(1, marks["b"]);
        Assert.Equal(2, marks["c"]);
        Assert.Equal(2, marks["d"]);
        Assert.DoesNotContain("lone", marks.Keys);
    }

    [Fact]
    public void NobodyOrOnePersonMakesNoGroup()
    {
        Assert.Empty(CameInTogether.Marks([]));
        Assert.Empty(CameInTogether.Marks([Arrived("a", 0)]));
    }

    [Fact]
    public void ACardWithNoJoinsInRangeHasNothingOnIt()
    {
        var (cameInWith, often) = CameInTogether.Count([], Since);
        Assert.Empty(cameInWith);
        Assert.Empty(often);

        (cameInWith, often) = CameInTogether.Count([Row(1, 120, "usr_old", "Old")], Since);
        Assert.Empty(cameInWith);
        Assert.Empty(often);
    }

    [Fact]
    public void ALatestVisitWithNobodyNearIsCameInWithNobody()
    {
        var (cameInWith, _) = CameInTogether.Count([Row(1, 5, "usr_a", "Rin"), Row(2, 1)], Since);

        Assert.Empty(cameInWith);
    }

    [Fact]
    public void CameInWithIsOnlyTheLatestVisit_InOrderOfArrival()
    {
        var (cameInWith, _) = CameInTogether.Count(
        [
            Row(1, 5, "usr_old", "Old"),
            Row(2, 1, "usr_late", "Late", otherSeconds: 7),
            Row(2, 1, "usr_early", "Early", otherSeconds: -3),
        ],
            Since);

        Assert.Equal(["usr_early", "usr_late"], cameInWith.Select(n => n.SubjectId));
        Assert.Equal("Early", cameInWith[0].DisplayName);
    }

    [Fact]
    public void CameInWithIsKeptToFive()
    {
        var rows = Enumerable.Range(0, 8).Select(i => Row(1, 1, $"usr_{i}", $"P{i}", otherSeconds: i)).ToList();

        var (cameInWith, _) = CameInTogether.Count(rows, Since);

        Assert.Equal(5, cameInWith.Count);
        Assert.Equal("usr_0", cameInWith[0].SubjectId);
    }

    [Fact]
    public void OftenNeedsThreeSeparateVisits_TwoIsNot()
    {
        var (_, often) = CameInTogether.Count(
        [
            Row(1, 30, "usr_two", "Two"),
            Row(2, 20, "usr_two", "Two"),
            Row(3, 30, "usr_three", "Three"),
            Row(4, 20, "usr_three", "Three"),
            Row(5, 10, "usr_three", "Three"),
        ],
            Since);

        var named = Assert.Single(often);
        Assert.Equal("usr_three", named.SubjectId);
        Assert.Equal(3, named.Visits);
    }

    [Fact]
    public void TheSameVisitCountedTwiceIsOneVisit()
    {
        var (_, often) = CameInTogether.Count(
        [
            Row(1, 30, "usr_x", "X", 1),
            Row(1, 30, "usr_x", "X", 2),
            Row(2, 20, "usr_x", "X"),
            Row(2, 20, "usr_x", "X", 4),
        ],
            Since);

        Assert.Empty(often);
    }

    [Fact]
    public void OftenIsMostVisitsFirst_KeptToFive()
    {
        List<CameInTogether.JoinNear> rows = [];
        for (var person = 0; person < 7; person++)
        {
            // Person 0 shared 3 visits, person 1 shared 4, and so on.
            for (var visit = 0; visit < 3 + person; visit++)
                rows.Add(Row(visit + 1, 10 + visit, $"usr_{person}", $"P{person}"));
        }

        var (_, often) = CameInTogether.Count(rows, Since);

        Assert.Equal(5, often.Count);
        Assert.Equal(["usr_6", "usr_5", "usr_4", "usr_3", "usr_2"], often.Select(n => n.SubjectId));
        Assert.Equal(9, often[0].Visits);
    }

    [Fact]
    public void VisitsBeforeTheLookBackAreNotCounted()
    {
        var (_, often) = CameInTogether.Count(
        [
            Row(1, 100, "usr_x", "X"),
            Row(2, 95, "usr_x", "X"),
            Row(3, 20, "usr_x", "X"),
            Row(4, 10, "usr_x", "X"),
        ],
            Since);

        Assert.Empty(often);
    }
}
