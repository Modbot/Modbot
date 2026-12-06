namespace Modbot.Companion.Updating;

/// <summary>What went wrong with an update.</summary>
public enum UpdateTroubleKind
{
    /// <summary>The new version was never installed; the client is still on the old one.</summary>
    InstallFailed,

    /// <summary>The new version was installed but did not run for a minute with its window open.</summary>
    DidNotStart,

    /// <summary>The moderator asked to go back to an older version and it was not installed.</summary>
    GoBackFailed,
}

/// <summary>A failed update, in the words the window and the pop-up show.</summary>
/// <param name="Kind">What went wrong.</param>
/// <param name="Version">The version the update or the go-back was for.</param>
/// <param name="Running">The version that is running now.</param>
public sealed record UpdateTrouble(UpdateTroubleKind Kind, string Version, string Running)
{
    /// <summary>True for a line made up by the Test menu, which must never start a real install.</summary>
    public bool IsTest { get; init; }

    /// <summary>The one line the sidebar and the pop-up show.</summary>
    public string Line => Kind switch
    {
        UpdateTroubleKind.InstallFailed => $"Update {Version} failed, still on {Running}",
        UpdateTroubleKind.DidNotStart => $"{Version} did not start properly",
        _ => $"Could not go back to {Version}",
    };
}
