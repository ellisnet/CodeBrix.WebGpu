using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>
/// What a render pipeline must agree with to draw into a target: the colour format, the depth format and the sample
/// count - WebGPU's "attachment state" for the one colour attachment this library's passes have. Every built-in
/// renderer keys its pipelines by it (<see cref="RenderTargetView.Formats" />), so a renderer used on a multisampled
/// target picks (or makes) the multisampled pipeline by itself; a pipeline of your own that may draw into targets of
/// different sample counts needs one per <see cref="TargetFormats" /> too.
/// </summary>
/// <param name="Color">The colour format.</param>
/// <param name="Depth">The depth format, or <see cref="TextureFormat.Undefined" /> for a target without depth.</param>
/// <param name="SampleCount">The samples per pixel: 1, or 4 for a multisampled target.</param>
public readonly record struct TargetFormats(TextureFormat Color, TextureFormat Depth, int SampleCount)
{
    /// <summary>True for more than one sample per pixel.</summary>
    public bool IsMultisampled => SampleCount > 1;

    /// <summary>True when the target has a depth format.</summary>
    public bool HasDepth => Depth != TextureFormat.Undefined;

    /// <summary>Describes the formats.</summary>
    /// <returns>For example <c>BGRA8UnormSrgb + Depth32Float, 4 samples</c>.</returns>
    public override string ToString() => Color + (HasDepth ? " + " + Depth : string.Empty) + ", " + SampleCount + (SampleCount == 1 ? " sample" : " samples");
}
