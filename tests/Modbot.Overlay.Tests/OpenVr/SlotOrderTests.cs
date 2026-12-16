using System.Reflection;
using System.Text.RegularExpressions;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Tests.OpenVr.StandIn;

namespace Modbot.Overlay.Tests.OpenVr;

/// <summary>
/// The slot numbers the runtime calls through, checked against Valve's own header. SteamVR hands
/// out a table of function addresses and the runtime picks one by its position; a position that
/// is one off calls the wrong function with the wrong arguments and corrupts memory instead of
/// failing. The header copy next to these tests is the one the numbers were counted from, so a
/// wrong number, or a header bump that moves a slot, fails here and not on a headset.
/// </summary>
public class SlotOrderTests
{
    private static readonly Regex MemberName = new(@"\*(\w+)\)\(", RegexOptions.Compiled);

    private static readonly string HeaderPath = Path.Combine(AppContext.BaseDirectory, "OpenVr", "Header", "openvr_capi.h");

    /// <summary>The member names of one function table in the header, in order: the index is the slot.</summary>
    private static string[] SlotsOf(string tableName)
    {
        var lines = File.ReadAllLines(HeaderPath);
        var start = Array.FindIndex(lines, line => line.StartsWith("struct " + tableName, StringComparison.Ordinal));
        Assert.True(start >= 0, $"{tableName} is not in the header.");

        var names = new List<string>();
        for (var index = start + 1; index < lines.Length && !lines[index].StartsWith("};", StringComparison.Ordinal); index++)
        {
            var match = MemberName.Match(lines[index]);
            if (match.Success)
            {
                names.Add(match.Groups[1].Value);
            }
        }

        return [.. names];
    }

    [Fact]
    public void EveryOverlaySlotTheRuntimeCallsIsWhereTheHeaderPutsIt()
    {
        var header = SlotsOf("VR_IVROverlay_FnTable");
        var used = typeof(OverlaySlot)
            .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(field => field.IsLiteral && field.FieldType == typeof(int))
            .ToArray();
        Assert.NotEmpty(used);

        foreach (var field in used)
        {
            var slot = (int)field.GetRawConstantValue()!;
            Assert.True(slot >= 0 && slot < header.Length, $"{field.Name} is slot {slot}; the header's table has {header.Length}.");
            Assert.Equal(field.Name, header[slot]);
        }
    }

    [Fact]
    public void EveryApplicationSlotTheRuntimeCallsIsWhereTheHeaderPutsIt()
    {
        var header = SlotsOf("VR_IVRApplications_FnTable");
        var used = typeof(ApplicationSlot)
            .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(field => field.IsLiteral && field.FieldType == typeof(int))
            .ToArray();
        Assert.NotEmpty(used);

        foreach (var field in used)
        {
            var slot = (int)field.GetRawConstantValue()!;
            Assert.True(slot >= 0 && slot < header.Length, $"{field.Name} is slot {slot}; the header's table has {header.Length}.");
            Assert.True(slot < StandInSteamVr.ApplicationSlots, $"The stand-in's table stops short of slot {slot}.");
            Assert.Equal(field.Name, header[slot]);
        }
    }

    [Fact]
    public void EverySystemSlotTheRuntimeCallsIsWhereTheHeaderPutsIt()
    {
        var header = SlotsOf("VR_IVRSystem_FnTable");
        (string Name, int Real, int StandIn)[] used =
        [
            ("GetOutputDevice", OpenVrSystem.GetOutputDevice, StandInSteamVr.GetOutputDeviceSlot),
            ("GetDeviceToAbsoluteTrackingPose", OpenVrSystem.GetDeviceToAbsoluteTrackingPose, StandInSteamVr.GetDeviceToAbsoluteTrackingPoseSlot),
            ("GetTrackedDeviceIndexForControllerRole", OpenVrSystem.GetTrackedDeviceIndexForControllerRole, StandInSteamVr.GetTrackedDeviceIndexForControllerRoleSlot),
            ("GetControllerState", OpenVrSystem.GetControllerState, StandInSteamVr.GetControllerStateSlot),
        ];

        foreach (var (name, real, standIn) in used)
        {
            Assert.True(real >= 0 && real < header.Length, $"{name} is slot {real}; the header's table has {header.Length}.");
            Assert.Equal(name, header[real]);
            Assert.Equal(real, standIn);
        }
    }

    [Fact]
    public void TheStandInsTableReachesPastTheHighestOverlaySlotTheRuntimeUses()
    {
        var highest = typeof(OverlaySlot)
            .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(field => field.IsLiteral && field.FieldType == typeof(int))
            .Max(field => (int)field.GetRawConstantValue()!);

        Assert.True(highest < StandInSteamVr.OverlaySlots, $"The stand-in's table has {StandInSteamVr.OverlaySlots} slots; slot {highest} is used.");
    }
}
