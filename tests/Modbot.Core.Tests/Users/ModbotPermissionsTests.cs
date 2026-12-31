using Modbot.Core.Data.Entities;

namespace Modbot.Core.Tests.Users;

public class ModbotPermissionsTests
{
    /// <summary>
    /// The bitfield is persisted, so a value changing meaning silently re-grants or revokes
    /// permissions on every existing account. This test is the reason nobody may renumber.
    /// </summary>
    [Fact]
    public void FlagValuesAreStable()
    {
        Assert.Equal(0L, (long)ModbotPermissions.None);
        Assert.Equal(1L << 0, (long)ModbotPermissions.ViewMembers);
        Assert.Equal(1L << 3, (long)ModbotPermissions.ViewAuditLog);
        Assert.Equal(1L << 4, (long)ModbotPermissions.ViewOperationalLog);
        Assert.Equal(1L << 6, (long)ModbotPermissions.ManageUsers);
        Assert.Equal(1L << 19, (long)ModbotPermissions.ManageRoles);
        Assert.Equal(1L << 20, (long)ModbotPermissions.ViewLiveInstances);
        Assert.Equal(1L << 21, (long)ModbotPermissions.UseAiChat);
        Assert.Equal(1L << 22, (long)ModbotPermissions.ManageDiscordLinks);
        Assert.Equal(1L << 23, (long)ModbotPermissions.UseAiPastLimits);
        Assert.Equal(1L << 24, (long)ModbotPermissions.ReadDiscordMessages);
        Assert.Equal(1L << 25, (long)ModbotPermissions.ViewCalendar);
        Assert.Equal(1L << 26, (long)ModbotPermissions.ManageCalendar);
        Assert.Equal(1L << 27, (long)ModbotPermissions.UseVRChatProxy);
        Assert.Equal(1L << 28, (long)ModbotPermissions.ViewGiveaways);
        Assert.Equal(1L << 29, (long)ModbotPermissions.RunGiveaways);
        Assert.Equal(1L << 30, (long)ModbotPermissions.ImportOldData);
        Assert.Equal(1L << 31, (long)ModbotPermissions.WriteNotes);
        Assert.Equal(1L << 32, (long)ModbotPermissions.ViewJoinRequests);
        Assert.Equal(1L << 33, (long)ModbotPermissions.AnswerJoinRequests);
        Assert.Equal(1L << 34, (long)ModbotPermissions.ReviewFeedback);
        Assert.Equal(1L << 35, (long)ModbotPermissions.ManageDiscordSync);
        Assert.Equal(1L << 36, (long)ModbotPermissions.RunDiscordSync);
        Assert.Equal(1L << 38, (long)ModbotPermissions.EditGroupProfile);
        Assert.Equal(1L << 39, (long)ModbotPermissions.ManageGroupPosts);
        Assert.Equal(1L << 40, (long)ModbotPermissions.ManageGroupRoles);
        Assert.Equal(1L << 41, (long)ModbotPermissions.ManageGroupInvites);
        Assert.Equal(1L << 42, (long)ModbotPermissions.ManageGroupGallery);
        Assert.Equal(1L << 43, (long)ModbotPermissions.PairCompanion);
        Assert.Equal(1L << 44, (long)ModbotPermissions.ManageLists);
        Assert.Equal(1L << 45, (long)ModbotPermissions.ManageDiscordChannels);
        Assert.Equal(1L << 51, (long)ModbotPermissions.ManageJoinGate);
        Assert.Equal(1L << 52, (long)ModbotPermissions.ViewPosts);
        Assert.Equal(1L << 53, (long)ModbotPermissions.ManagePosts);
        Assert.Equal(1L << 54, (long)ModbotPermissions.AnnounceInInstances);
        Assert.Equal(1L << 55, (long)ModbotPermissions.EnterAvailability);
        Assert.Equal(1L << 56, (long)ModbotPermissions.ViewAvailability);
        Assert.Equal(1L << 57, (long)ModbotPermissions.ViewReports);
        Assert.Equal(1L << 58, (long)ModbotPermissions.HandleReports);
        Assert.Equal(1L << 59, (long)ModbotPermissions.ManageTemplates);
        Assert.Equal(1L << 60, (long)ModbotPermissions.ManagePartners);
        Assert.Equal(1L << 61, (long)ModbotPermissions.SendFeedback);
        Assert.Equal(1L << 18, (long)ModbotPermissions.EditAgeVerification);
        Assert.Equal(1L << 62, (long)ModbotPermissions.Administrator);
    }

    [Fact]
    public void EveryFlagIsADistinctSingleBit()
    {
        var seen = new HashSet<long>();

        foreach (var value in Enum.GetValues<ModbotPermissions>())
        {
            var bits = (long)value;
            if (bits == 0)
                continue;

            Assert.True(long.PopCount(bits) == 1, $"{value} is not a single bit.");
            Assert.True(seen.Add(bits), $"{value} reuses a bit already assigned to another flag.");
        }
    }

    /// <summary>
    /// Chat sends group data to the operator's AI provider, so the permission is granted on
    /// purpose rather than arriving with a built-in role (AI chat design §4).
    /// </summary>
    [Fact]
    public void TheAiPermissions_AreNotInTheEditableBuiltInRoles()
    {
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.UseAiChat));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.UseAiChat));
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.UseAiPastLimits));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.UseAiPastLimits));
    }

    /// <summary>Reading somebody's messages, deleted ones included, is granted on purpose.</summary>
    [Fact]
    public void ReadDiscordMessages_IsNotInTheEditableBuiltInRoles()
    {
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.ReadDiscordMessages));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.ReadDiscordMessages));
    }

    /// <summary>
    /// Every moderator may send feedback; reading what was sent is for admins, so it is in no
    /// built-in role (feedback design §5).
    /// </summary>
    [Fact]
    public void Feedback_ModeratorsSend_AndNoBuiltInRoleReviews()
    {
        Assert.True(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.SendFeedback));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.SendFeedback));
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.ReviewFeedback));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.ReviewFeedback));
    }

    /// <summary>An event can open an instance and post in the group's name, so managing it is granted on purpose.</summary>
    [Fact]
    public void TheCalendarPermissions_AreNotInTheEditableBuiltInRoles()
    {
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.ManageCalendar));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.ManageCalendar));
    }

    /// <summary>
    /// An entrant list names people and says how long each spends here, and a draw decides who
    /// gets something, so both are granted on purpose (giveaways design §8.2).
    /// </summary>
    [Fact]
    public void TheGiveawayPermissions_AreNotInTheEditableBuiltInRoles()
    {
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.ViewGiveaways));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.ViewGiveaways));
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.RunGiveaways));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.RunGiveaways));
    }

    /// <summary>
    /// A team's weekly habits are about named people, and entering them puts the person on the
    /// team's list, so both are granted on purpose (availability design §3).
    /// </summary>
    [Fact]
    public void TheAvailabilityPermissions_AreNotInTheEditableBuiltInRoles()
    {
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.EnterAvailability));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.EnterAvailability));
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.ViewAvailability));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.ViewAvailability));
    }

    /// <summary>
    /// An import writes history that did not happen inside Modbot, which is a larger power than
    /// changing a setting (import design §4). It rides on nothing else and is in no built-in role.
    /// </summary>
    [Fact]
    public void ImportOldData_StandsAlone_AndIsNotInTheEditableBuiltInRoles()
    {
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.ImportOldData));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.ImportOldData));
        Assert.False(ModbotPermissions.ManageSettings.HasFlag(ModbotPermissions.ImportOldData));
    }

    /// <summary>
    /// Approving a join request puts a stranger inside the group, which is a different decision
    /// from removing somebody already in it (join requests design §6). Neither flag rides on any
    /// other, and neither is in a built-in role.
    /// </summary>
    [Fact]
    public void TheJoinRequestPermissions_StandAlone_AndAreNotInTheEditableBuiltInRoles()
    {
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.ViewJoinRequests));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.ViewJoinRequests));
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.AnswerJoinRequests));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.AnswerJoinRequests));

        Assert.False(ModbotPermissions.ViewMembers.HasFlag(ModbotPermissions.ViewJoinRequests));
        Assert.False(ModbotPermissions.Ban.HasFlag(ModbotPermissions.AnswerJoinRequests));
        Assert.False(ModbotPermissions.ViewJoinRequests.HasFlag(ModbotPermissions.AnswerJoinRequests));
    }

    /// <summary>
    /// Setting role and ban sync up is one decision; running it against a server that is already
    /// full of people is another, and the first run can ban or move hundreds of them in one press
    /// (Discord sync design §8). Neither rides on changing settings, and neither is in a built-in
    /// role.
    /// </summary>
    [Fact]
    public void RunningTheSyncIsNotImpliedByManagingIt()
    {
        Assert.False(ModbotPermissions.ManageDiscordSync.HasFlag(ModbotPermissions.RunDiscordSync));
        Assert.False(ModbotPermissions.ManageSettings.HasFlag(ModbotPermissions.ManageDiscordSync));

        foreach (var permission in new[] { ModbotPermissions.ManageDiscordSync, ModbotPermissions.RunDiscordSync })
        {
            Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(permission));
            Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(permission));
        }
    }

    /// <summary>
    /// Pairing a companion is its own permission, held by moderators and not by viewers: a viewer
    /// changes nothing, and a companion reports what its moderator sees.
    /// </summary>
    [Fact]
    public void PairingACompanionIsAModeratorsPermissionAndNotAViewers()
    {
        Assert.True(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.PairCompanion));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.PairCompanion));
        Assert.False(ModbotPermissions.ManageUsers.HasFlag(ModbotPermissions.PairCompanion));
    }

    /// <summary>
    /// Reading reports and closing them are two permissions, both in the built-in Moderator role and
    /// neither in the Viewer's, and neither implies Review tickets, which a report about a staff
    /// account also needs (Discord commands design §3.4).
    /// </summary>
    [Fact]
    public void TheReportPermissionsAreAModeratorsAndNotAViewers_AndDoNotImplyReviewTickets()
    {
        Assert.True(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.ViewReports));
        Assert.True(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.HandleReports));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.ViewReports));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.HandleReports));
        Assert.False(ModbotPermissions.ViewReports.HasFlag(ModbotPermissions.HandleReports));
        Assert.False(ModbotPermissions.HandleReports.HasFlag(ModbotPermissions.ViewReports));
        Assert.False((ModbotPermissions.ViewReports | ModbotPermissions.HandleReports).HasFlag(ModbotPermissions.ReviewTickets));
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.ReviewTickets));
    }

    /// <summary>
    /// Changing event templates is its own permission, apart from Manage calendar and in no built-in
    /// role; Administrator still holds it.
    /// </summary>
    [Fact]
    public void ManageTemplatesIsItsOwnPermission_InNoBuiltInRole()
    {
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.ManageTemplates));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.ManageTemplates));
        Assert.False(ModbotPermissions.ManageCalendar.HasFlag(ModbotPermissions.ManageTemplates));
        Assert.False(ModbotPermissions.ManageTemplates.HasFlag(ModbotPermissions.ManageCalendar));
    }

    /// <summary>
    /// Keeping the partner tracker is its own permission and in no built-in role; Administrator
    /// still holds it.
    /// </summary>
    [Fact]
    public void ManagePartnersIsInNoBuiltInRole()
    {
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.ManagePartners));
        Assert.False(BuiltInRoles.ViewerPermissions.HasFlag(ModbotPermissions.ManagePartners));
    }
}
