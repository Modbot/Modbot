using System.Text;
using Modbot.Companion.Instances;

namespace Modbot.Companion.Crash;

/// <summary>
/// The <c>vrchat://</c> link that starts VRChat straight into a group instance.
/// </summary>
/// <remarks>
/// <para><strong>Modbot starts nothing itself.</strong> The link is handed to Windows, which opens
/// it with whatever program VRChat registered for <c>vrchat://</c>. The client never runs a program
/// of its own; see <c>CompanionRestart</c> for the same arrangement.</para>
/// <para><strong>The form is not officially documented.</strong> <c>vrchat://launch?ref=…&amp;id=…</c>
/// is the one the community and VRChat's own website links use. Group instances carry no secret
/// (<c>nonce</c>), so the world, the instance and the qualifiers the companion kept are the whole
/// address.</para>
/// <para>Pure: no clock, no disk.</para>
/// </remarks>
public static class RejoinLink
{
    /// <summary>The link for one instance.</summary>
    public static Uri For(InstanceLocation instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return new Uri("vrchat://launch?ref=vrchat.com&id=" + Escape(CrashDetails.Location(instance)));
    }

    /// <summary>
    /// Keeps letters, digits and <c>-._~:()</c>; every other byte is written as <c>%XX</c>. The
    /// instance id is text somebody typed, so it may hold <c>&amp;</c>, <c>#</c> or a space, any of
    /// which would end the id early.
    /// </summary>
    private static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            var c = (char)b;
            if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || "-._~:()".Contains(c)))
                escaped.Append(c);
            else
                escaped.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return escaped.ToString();
    }
}
