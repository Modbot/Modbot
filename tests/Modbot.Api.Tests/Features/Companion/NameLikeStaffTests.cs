using Modbot.Api.Features.Companion.Context;

namespace Modbot.Api.Tests.Features.Companion;

/// <summary>
/// Which staff member a joining name is nearly the name of, with no database: the comparison alone.
/// </summary>
public class NameLikeStaffTests
{
    private static KeyValuePair<string, string> Staff(string id, string name) => new(id, name);

    [Theory]
    [InlineData("Alice.", "Alice")]
    [InlineData("Alicf", "Alice")]
    [InlineData("Alcie", "Alice")]
    [InlineData("alice", "Alice")]
    [InlineData("Charlotxx", "Charlotte")]
    public void ANameUpToTheAllowedLettersOff_IsLikeTheStaffMember(string joining, string staffName)
    {
        Assert.Equal(staffName, NameLikeStaff.Find(joining, "usr_other", [Staff("usr_staff", staffName)]));
    }

    [Theory]
    [InlineData("Alic", "Alice.")]
    [InlineData("Charlxxxe", "Charlotte")]
    [InlineData("Bob", "Alice")]
    public void ANameFurtherOffThanThat_IsLikeNobody(string joining, string staffName)
    {
        Assert.Null(NameLikeStaff.Find(joining, "usr_other", [Staff("usr_staff", staffName)]));
    }

    [Theory]
    [InlineData("Al", "Al", true)]
    [InlineData("Bo", "Al", false)]
    [InlineData("Alf", "Al", false)]
    [InlineData("A.", "Al", false)]
    [InlineData("Anna", "Ann", true)]
    [InlineData("Anne.", "Ann", false)]
    public void AShortStaffName_MustBeMatchedExactlyOrByOneLetter(string joining, string staffName, bool expected)
    {
        Assert.Equal(expected, NameLikeStaff.Find(joining, "usr_other", [Staff("usr_staff", staffName)]) is not null);
    }

    [Fact]
    public void AStaffMembersOwnAccount_NeverMatchesItself()
    {
        Assert.Null(NameLikeStaff.Find("Alice", "usr_staff", [Staff("usr_staff", "Alice")]));
    }

    [Fact]
    public void TheClosestStaffMemberWins_AndATieGoesToTheFirstInTheAlphabet()
    {
        var team = new[] { Staff("usr_1", "Marcus"), Staff("usr_2", "Marcos"), Staff("usr_3", "Marcus.") };

        Assert.Equal("Marcus", NameLikeStaff.Find("Marcus", "usr_other", team));

        // One letter from "Marcos" and from "Marcus" alike: the earlier name in the alphabet.
        Assert.Equal("Marcos", NameLikeStaff.Find("Marcis", "usr_other", team));
    }

    [Fact]
    public void ABlankNameOrBlankStaffName_MatchesNothing()
    {
        Assert.Null(NameLikeStaff.Find(null, "usr_other", [Staff("usr_staff", "Alice")]));
        Assert.Null(NameLikeStaff.Find("   ", "usr_other", [Staff("usr_staff", "Alice")]));
        Assert.Null(NameLikeStaff.Find("Alice", "usr_other", [Staff("usr_staff", "")]));
    }
}
