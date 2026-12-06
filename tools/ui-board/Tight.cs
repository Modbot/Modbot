using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;

namespace Modbot.UiBoard;

/// <summary>
/// Where inside a Changed card its pixels differ, so the mark sits on the part that changed (one pill of a card) and not on the
/// whole card. Only the card rectangles are looked at, so a change in the sidebar's column is never found here.
/// </summary>
internal static class Tight
{
    /// <summary>How many unchanged rows may lie between two changed ones that still count as one band.</summary>
    private const int RowGap = 6;

    /// <summary>How many unchanged columns may lie between two changed ones in a band that still count as one piece.</summary>
    private const int ColumnGap = 12;

    /// <summary>How far a mark reaches past the pixels that differ, kept inside the card.</summary>
    private const int Pad = 3;

    /// <summary>
    /// For each card that is Changed and as big on both sides, the rectangles (in the card's own pixels) that hold what differs.
    /// A card of another size, or one whose pictures cannot be read, is left out: its mark covers the whole card.
    /// </summary>
    public static Dictionary<string, List<(int X, int Y, int Width, int Height)>> Within(
        string nowPicture, IReadOnlyList<CardSpot> now, string oldPicture, IReadOnlyList<CardSpot> old)
    {
        var found = new Dictionary<string, List<(int X, int Y, int Width, int Height)>>();
        var pairs = now
            .Select(card => (Card: card, Other: old.FirstOrDefault(c => c.Name == card.Name)))
            .Where(p => p.Other is { } other && other.Hash != p.Card.Hash && other.Width == p.Card.Width && other.Height == p.Card.Height
                && p.Card.Width > 0 && p.Card.Height > 0)
            .ToList();

        if (pairs.Count == 0)
            return found;

        try
        {
            var here = Pixels.Read(nowPicture);
            var there = Pixels.Read(oldPicture);

            foreach (var (card, other) in pairs)
            {
                var boxes = Boxes(here, card, there, other!);

                if (boxes.Count > 0)
                    found[card.Name] = boxes;
            }
        }
        catch (Exception ex)
        {
            // Whatever a picture file does when it is not as expected: the marks then cover whole cards, as they did.
            Console.Error.WriteLine($"Could not look inside the cards of {nowPicture}: {ex.Message}");
            found.Clear();
        }

        return found;
    }

    /// <summary>The padded rectangles round what differs between <paramref name="card"/> in <paramref name="here"/> and <paramref name="other"/> in <paramref name="there"/>.</summary>
    private static List<(int X, int Y, int Width, int Height)> Boxes(Pixels here, CardSpot card, Pixels there, CardSpot other)
    {
        var width = card.Width;
        var height = card.Height;
        var rows = new bool[height];
        var differs = new bool[width * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (here.At(card.X + x, card.Y + y) != there.At(other.X + x, other.Y + y))
                {
                    differs[y * width + x] = true;
                    rows[y] = true;
                }
            }
        }

        var boxes = new List<(int X, int Y, int Width, int Height)>();

        foreach (var (top, bottom) in Runs(rows, RowGap))
        {
            // The columns that differ inside this band of rows, split where there is a wide gap.
            var columns = new bool[width];

            for (var y = top; y <= bottom; y++)
            {
                for (var x = 0; x < width; x++)
                    columns[x] |= differs[y * width + x];
            }

            foreach (var (left, right) in Runs(columns, ColumnGap))
            {
                // Rows of just this piece, so a short piece beside a tall one is not as tall as it.
                int first = bottom, last = top;

                for (var y = top; y <= bottom; y++)
                {
                    for (var x = left; x <= right; x++)
                    {
                        if (differs[y * width + x])
                        {
                            first = Math.Min(first, y);
                            last = Math.Max(last, y);
                            break;
                        }
                    }
                }

                var x0 = Math.Max(0, left - Pad);
                var y0 = Math.Max(0, first - Pad);
                var x1 = Math.Min(width, right + 1 + Pad);
                var y1 = Math.Min(height, last + 1 + Pad);
                boxes.Add((x0, y0, x1 - x0, y1 - y0));
            }
        }

        return boxes;
    }

    /// <summary>The first and last index of each run of true values, joining runs that are no more than <paramref name="gap"/> false values apart.</summary>
    private static List<(int First, int Last)> Runs(bool[] flags, int gap)
    {
        var runs = new List<(int First, int Last)>();

        for (var i = 0; i < flags.Length; i++)
        {
            if (!flags[i])
                continue;

            if (runs.Count > 0 && i - runs[^1].Last - 1 <= gap)
                runs[^1] = (runs[^1].First, i);
            else
                runs.Add((i, i));
        }

        return runs;
    }

    /// <summary>A decoded picture's pixels, four bytes each, as one number apiece.</summary>
    private sealed class Pixels
    {
        private readonly uint[] _pixels;
        private readonly int _width;
        private readonly int _height;

        private Pixels(uint[] pixels, int width, int height)
        {
            _pixels = pixels;
            _width = width;
            _height = height;
        }

        /// <summary>The pixel at (<paramref name="x"/>, <paramref name="y"/>); one outside the picture is its own colour no picture has.</summary>
        public uint At(int x, int y) => x >= 0 && y >= 0 && x < _width && y < _height ? _pixels[y * _width + x] : 0xDEADBEEF;

        public static Pixels Read(string path)
        {
            using var file = File.OpenRead(path);
            using var bitmap = WriteableBitmap.Decode(file);
            using var frame = bitmap.Lock();
            var width = frame.Size.Width;
            var height = frame.Size.Height;
            var pixels = new uint[width * height];

            // The rows may be padded, so each is copied on its own.
            var row = new byte[width * 4];

            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(frame.Address + y * frame.RowBytes, row, 0, row.Length);
                MemoryMarshal.Cast<byte, uint>(row).CopyTo(pixels.AsSpan(y * width, width));
            }

            return new Pixels(pixels, width, height);
        }

    }
}
