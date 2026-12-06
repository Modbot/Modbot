namespace Modbot.Companion.Talk;

/// <summary>VRChat's chat box, as far as Modbot can reach it.</summary>
public interface IVRChatChatBox
{
    /// <summary>
    /// Puts text in VRChat's chat box without sending it, so the person can read it, change it and send it
    /// themselves. False when VRChat could not be reached.
    /// </summary>
    Task<bool> PutAsync(string text, CancellationToken cancellationToken);
}
