using Avalonia.Media.Imaging;

namespace Modbot.UiBoard;

/// <summary>What draws the board: each tile by its id, and each switch position by its <see cref="TileState.Key"/>.</summary>
internal sealed record Draws(
    IReadOnlyDictionary<string, Func<RenderTargetBitmap>> Tiles,
    IReadOnlyDictionary<string, Func<RenderTargetBitmap>> States);

/// <summary>
/// What draws each tile of <see cref="Names"/>, by the tile's id. One file per side adds its own
/// (<c>Surfaces.Vr.cs</c>, and so on); every tile in the list must have one, and so must every switch
/// position of <see cref="UiBoard.States"/>. A position changes only made-up things held in memory.
/// </summary>
internal static partial class Surfaces
{
    public static Draws All()
    {
        var draws = new Dictionary<string, Func<RenderTargetBitmap>>();
        var states = new Dictionary<string, Func<RenderTargetBitmap>>();

        AddVr(draws, states);
        AddDesktop(draws, states);
        AddCompanion(draws, states);
        AddWindows(draws, states);

        foreach (var tile in Names.Tiles)
        {
            if (!draws.ContainsKey(tile.Id))
                throw new InvalidOperationException($"The tile '{tile.Id}' is in Names.cs but nothing draws it.");
        }

        UiBoard.States.Check(Names.Tabs, states.Keys);

        return new Draws(draws, states);
    }
}
