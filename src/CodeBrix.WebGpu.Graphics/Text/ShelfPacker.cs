using System.Collections.Generic;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>
/// The glyph atlas's rectangle packer: SHELVES - rows of the atlas, each as tall as the first glyph that opened it -
/// filled from the left; a glyph goes on the shelf that wastes the least height, or on a new shelf below the last.
/// Packing never moves a placed rectangle, so the atlas can grow (taller, then wider) and keep every glyph where it was.
/// </summary>
internal sealed class ShelfPacker
{
    private readonly List<Shelf> shelves = new List<Shelf>();

    /// <summary>An empty atlas of that size.</summary>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    public ShelfPacker(int width, int height)
    {
        Width = width;
        Height = height;
    }

    /// <summary>The width.</summary>
    public int Width { get; private set; }

    /// <summary>The height.</summary>
    public int Height { get; private set; }

    /// <summary>
    /// Places a <paramref name="width" /> x <paramref name="height" /> rectangle (the caller adds the padding); its
    /// top-left corner, or null when it does not fit at the present size.
    /// </summary>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <returns>The corner, or null.</returns>
    public (int X, int Y)? Place(int width, int height)
    {
        if (width > Width || height > Height) return null;

        // The shelf that fits and wastes the least height; a shelf much taller than the glyph is passed over (within
        // half again its height), so that small glyphs do not fill tall rows.
        int best = BestShelf(width, height, true);
        if (best >= 0) return Take(best, width);
        int top = shelves.Count == 0 ? 0 : shelves[^1].Y + shelves[^1].Height;
        if (top + height > Height)
        {
            // Room left on a taller shelf is better than none.
            int fallback = BestShelf(width, height, false);
            return fallback < 0 ? null : Take(fallback, width);
        }

        shelves.Add(new Shelf { Y = top, Height = height, Used = width });
        return (0, top);
    }

    /// <summary>Grows the atlas to a new size (never smaller): placed rectangles stay where they are.</summary>
    /// <param name="width">The new width.</param>
    /// <param name="height">The new height.</param>
    public void Grow(int width, int height)
    {
        if (width > Width) Width = width;
        if (height > Height) Height = height;
    }

    /// <summary>Forgets every placed rectangle.</summary>
    public void Clear() => shelves.Clear();

    private int BestShelf(int width, int height, bool limitWaste)
    {
        int best = -1;
        int bestWaste = int.MaxValue;
        for (int index = 0; index < shelves.Count; index++)
        {
            Shelf shelf = shelves[index];
            if (shelf.Height < height || shelf.Used + width > Width) continue;
            if (limitWaste && shelf.Height > height + (height / 2) + 2) continue;
            int waste = shelf.Height - height;
            if (waste < bestWaste)
            {
                bestWaste = waste;
                best = index;
            }
        }

        return best;
    }

    private (int X, int Y) Take(int index, int width)
    {
        Shelf shelf = shelves[index];
        (int X, int Y) at = (shelf.Used, shelf.Y);
        shelf.Used += width;
        shelves[index] = shelf;
        return at;
    }

    private struct Shelf
    {
        public int Y;
        public int Height;
        public int Used;
    }
}
