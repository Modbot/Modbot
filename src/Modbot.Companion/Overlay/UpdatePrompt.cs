using Modbot.Core.Time;

namespace Modbot.Companion.Overlay;

/// <summary>
/// The pop-up that asks, in the headset or over the game, whether to install a newer version that
/// has finished downloading, so nobody has to leave VRChat to do it (update checking design §10).
/// </summary>
/// <remarks>
/// <para><strong>Once per version.</strong> A version is put to the moderator once. Later, or an
/// install that could not start, does not bring it back; a newer version downloaded after that is
/// a new question. Modbot starting again forgets, and a version that is still waiting is asked
/// about again then, which is also when it would install anyway.</para>
/// <para><strong>Update asks twice, like the sidebar's button.</strong> The first press turns it
/// into <b>Restart now</b> for five seconds; the second does the restart that installs the update,
/// through the same function the sidebar's button calls, so there is one way to restart into an
/// update. Later takes the card away, and the update installs the next time Modbot starts, as it
/// always has.</para>
/// <para>Nothing is sent and nothing is read: the card is made from the version the updater already
/// holds.</para>
/// </remarks>
public sealed class UpdatePrompt
{
    /// <summary>The card's id: there is only ever one.</summary>
    public const string CardId = "update";

    /// <summary>The id of the card that says an update or a go-back went wrong. It has no buttons.</summary>
    public const string FailedCardId = "update-failed";

    public const string UpdateWords = "Update";
    public const string LaterWords = "Later";
    public const string RestartNowWords = "Restart now";

    /// <summary>How long Restart now waits for the second press before it asks again.</summary>
    public static readonly TimeSpan ArmedFor = TimeSpan.FromSeconds(5);

    private readonly PopUps _popUps;
    private readonly IModbotClock _clock;
    private readonly Func<Task<bool>> _restart;

    private string? _asked;
    private string? _toldFailed;
    private string? _testVersion;
    private bool _realCardWasUp;
    private DateTimeOffset? _armedAt;
    private bool _restarting;

    /// <param name="restart">
    /// Starts a fresh copy and stops this one, true once it has; the Settings page's and the
    /// sidebar's own restart.
    /// </param>
    public UpdatePrompt(PopUps popUps, IModbotClock clock, Func<Task<bool>> restart)
    {
        ArgumentNullException.ThrowIfNull(popUps);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(restart);

        _popUps = popUps;
        _clock = clock;
        _restart = restart;
    }

    /// <summary>
    /// Called often with the version that has finished downloading, or null: puts the card up for
    /// a version it has not asked about, and takes Restart now back to Update when five seconds go.
    /// </summary>
    public void Tick(string? ready)
    {
        if (ready is { Length: > 0 } version && !string.Equals(version, _asked, StringComparison.Ordinal))
        {
            _asked = version;
            _testVersion = null;
            _realCardWasUp = false;
            _armedAt = null;
            Put(null);
            return;
        }

        if (_armedAt is { } armed && Math.Abs((_clock.UtcNow - armed).Ticks) >= ArmedFor.Ticks)
        {
            _armedAt = null;
            Put(null);
        }
    }

    /// <summary>
    /// Called often with the line the sidebar shows for a failed update, or null: puts the card up
    /// for a line it has not told yet. A line that stays is told once; null forgets it, so the same
    /// line coming back later is told again.
    /// </summary>
    public void TellFailed(string? line)
    {
        if (string.IsNullOrEmpty(line))
        {
            _toldFailed = null;
            return;
        }

        if (string.Equals(line, _toldFailed, StringComparison.Ordinal))
            return;

        ShowFailed(line);
    }

    /// <summary>
    /// Puts the failure card up now, whatever was told before: the Debug page's test, and what
    /// <see cref="TellFailed"/> does for a new line.
    /// </summary>
    public void ShowFailed(string line)
    {
        ArgumentException.ThrowIfNullOrEmpty(line);

        _toldFailed = line;
        _popUps.Show(new PopUp(FailedCardId, "Modbot", line, null, PopUpTone.Problem));
    }

    /// <summary>
    /// The Debug page's test card: the same card with a made-up version. It does not touch the
    /// version asked about, so a real update is still put to the moderator as usual; on this card
    /// the second press of Update only takes the card away, and nothing restarts. If a real
    /// question was still up when the test card replaced it, closing the test card puts it back.
    /// </summary>
    public void ShowTest(string version)
    {
        ArgumentException.ThrowIfNullOrEmpty(version);

        if (_testVersion is null)
            _realCardWasUp = _asked is not null && _popUps.Current().Any(p => p.Id == CardId);

        _testVersion = version;
        _armedAt = null;
        Put(null);
    }

    /// <summary>One of the card's buttons was pressed.</summary>
    /// <param name="yes">True for Update (or Restart now), false for Later.</param>
    public async Task AnsweredAsync(string id, bool yes)
    {
        if (!string.Equals(id, CardId, StringComparison.Ordinal) || (_testVersion ?? _asked) is null || _restarting)
            return;

        if (!yes)
        {
            _armedAt = null;
            if (_testVersion is not null)
                CloseTest();
            else
                _popUps.Clear(CardId);
            return;
        }

        if (_armedAt is null)
        {
            _armedAt = _clock.UtcNow;
            Put(null);
            return;
        }

        _armedAt = null;

        if (_testVersion is not null)
        {
            CloseTest();
            return;
        }

        _restarting = true;
        try
        {
            if (await _restart())
                return;
        }
        finally
        {
            _restarting = false;
        }

        // Nothing was stopped, so the card stays, and says why the restart did not happen.
        Put("Could not start another copy of Modbot.");
    }

    /// <summary>Takes the test card away, and puts the real question back if the test card had replaced it.</summary>
    private void CloseTest()
    {
        _testVersion = null;

        if (_realCardWasUp)
        {
            _realCardWasUp = false;
            Put(null);
        }
        else
        {
            _popUps.Clear(CardId);
        }
    }

    private void Put(string? problem)
        => _popUps.Show(new PopUp(
            CardId,
            "Modbot",
            $"Update {_testVersion ?? _asked} is ready",
            problem,
            problem is null ? PopUpTone.Plain : PopUpTone.Problem,
            Ask: new PopUpAsk(_armedAt is null ? UpdateWords : RestartNowWords, LaterWords)));
}
