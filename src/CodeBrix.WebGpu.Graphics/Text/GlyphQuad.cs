namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>
/// One glyph to draw (<see cref="TextQuads" />): the atlas rectangle to take (in texels) and the rectangle to draw it
/// into, in pixels from the text's ORIGIN (the first line's pen start, on its baseline; x right, y down). At the size
/// it was laid out at, Width and Height equal the source rectangle's: draw it 1:1 for crisp text, or scale every quad's
/// place and size about the origin.
/// </summary>
/// <param name="Source">The glyph's bitmap in the atlas, texels.</param>
/// <param name="X">The left edge to draw at, pixels right of the origin (a whole number).</param>
/// <param name="Y">The top edge to draw at, pixels DOWN from the origin (a whole number; negative above the first baseline).</param>
/// <param name="Width">The width to draw, pixels (the source's width).</param>
/// <param name="Height">The height to draw, pixels (the source's height).</param>
/// <param name="GlyphId">The glyph in the font (0 = <c>.notdef</c>).</param>
/// <param name="TextIndex">The UTF-16 index in the whole text of the cluster the glyph belongs to.</param>
/// <param name="Line">The line it is on (0 = the first).</param>
/// <param name="IsMissing">True for the <c>.notdef</c> glyph of a character the font lacks.</param>
public readonly record struct GlyphQuad(AtlasRect Source, float X, float Y, float Width, float Height, int GlyphId, int TextIndex, int Line, bool IsMissing);

/// <summary>
/// One line of laid-out text (<see cref="TextQuads" />). Align a line by moving its quads: for centred text, shift
/// quads <c>[FirstQuad, FirstQuad + QuadCount)</c> by <c>-Width / 2</c>; for right-aligned, by <c>-Width</c>.
/// </summary>
/// <param name="TextStart">The line's first UTF-16 index in the whole text.</param>
/// <param name="TextEnd">One past its last index (a <c>\r</c> before the line break excluded).</param>
/// <param name="Width">Its advance width, pixels.</param>
/// <param name="Baseline">Its baseline, pixels DOWN from the first line's (a whole number: <c>line * LineHeight</c> rounded).</param>
/// <param name="FirstQuad">Its first quad in <see cref="TextQuads.Quads" />.</param>
/// <param name="QuadCount">How many quads it has (glyphs without ink - spaces - have none).</param>
/// <param name="RightToLeft">True when the line was laid out right to left.</param>
public readonly record struct TextLine(int TextStart, int TextEnd, float Width, float Baseline, int FirstQuad, int QuadCount, bool RightToLeft);
