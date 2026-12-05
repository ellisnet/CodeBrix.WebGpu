using System;
using System.Collections.Generic;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>
/// Multisampling (MSAA): the sample counts a target accepts. A target draws with 1 sample per pixel (the default
/// everywhere) or 4 (4x MSAA) - the two counts every WebGPU implementation supports for every renderable format this
/// library uses; any other count is refused with a message. With 4 samples the passes draw into a multisampled colour
/// texture (and a multisampled depth texture) and every pass ends by RESOLVING the colour into an ordinary
/// single-sampled texture: <see cref="HeadlessRenderTarget.SetSampleCount" />, <see cref="WindowSurface.SetSampleCount" />,
/// <see cref="GraphicsContext.BeginMultisampledFrame" /> and <see cref="RenderTargetView.WithResolve" />.
/// </summary>
public static class Multisampling
{
    private static readonly int[] Counts = { 1, 4 };

    /// <summary>The sample counts a target accepts: 1 (no multisampling, the default) and 4.</summary>
    public static IReadOnlyList<int> SampleCounts => Counts;

    /// <summary>True for a sample count a target accepts (1 or 4).</summary>
    /// <param name="sampleCount">The count.</param>
    /// <returns>True for 1 and 4.</returns>
    public static bool IsSupported(int sampleCount) => sampleCount == 1 || sampleCount == 4;

    /// <summary>Throws unless <paramref name="sampleCount" /> is 1 or 4; the message names <paramref name="what" />.</summary>
    /// <param name="sampleCount">The count.</param>
    /// <param name="what">What uses it, for the message ("a headless render target").</param>
    /// <param name="parameterName">The parameter to name in the exception.</param>
    /// <exception cref="ArgumentOutOfRangeException">The count is not 1 or 4.</exception>
    internal static void CheckSampleCount(int sampleCount, string what, string parameterName)
    {
        if (IsSupported(sampleCount)) return;
        throw new ArgumentOutOfRangeException(parameterName, sampleCount, SampleCountMessage(sampleCount, what));
    }

    /// <summary>The message for a refused sample count.</summary>
    /// <param name="sampleCount">The count.</param>
    /// <param name="what">What uses it ("a headless render target").</param>
    /// <returns>The message.</returns>
    internal static string SampleCountMessage(int sampleCount, string what) =>
        char.ToUpperInvariant(what[0]) + what.Substring(1) + " cannot use a sample count of " + sampleCount + ": the counts are 1 (no multisampling) and 4 (4x MSAA), the two every WebGPU implementation supports.";

    /// <summary>
    /// The usage of a multisampled texture of <paramref name="format" />: a render attachment, and for a DEPTH format
    /// also a texture binding (bound as <c>texture_depth_multisampled_2d</c> and read with <c>textureLoad</c>, for
    /// example by a water surface's scene capture; WebGPU forbids only storage on a multisampled texture). A
    /// multisampled colour texture stays a render attachment only: what its passes resolve into is the readable one.
    /// </summary>
    /// <param name="format">The format.</param>
    /// <returns>The usage.</returns>
    internal static TextureUsage MultisampledUsage(TextureFormat format) =>
        TextureFormats.IsDepth(format) ? TextureUsage.RenderAttachment | TextureUsage.TextureBinding : TextureUsage.RenderAttachment;

    /// <summary>
    /// The plan for a target that has <paramref name="have" />, made for <paramref name="madeFor" /> (size and format;
    /// null before its first buffers), about to draw at <paramref name="wanted" /> with <paramref name="sampleCount" />
    /// samples: drop every buffer when the size or format changed, then make the set the current count needs if it is
    /// missing. The other count's set, once made, is KEPT while the size and format stay (switching the setting back
    /// and forth makes nothing new). <paramref name="needsSingle" /> is false when a 1-sample frame needs no buffer of
    /// the target's own (a target without depth: its own colour is all it draws into).
    /// </summary>
    /// <param name="have">The sets the target has.</param>
    /// <param name="madeFor">The size and format they were made for, or null.</param>
    /// <param name="wanted">The size and format of the next frame.</param>
    /// <param name="sampleCount">The sample count of the next frame.</param>
    /// <param name="needsSingle">True when a 1-sample frame needs a buffer of the target's own (its depth).</param>
    /// <returns>The plan.</returns>
    internal static BufferPlan PlanBuffers(BufferSets have, (int Width, int Height, TextureFormat Format)? madeFor, (int Width, int Height, TextureFormat Format) wanted, int sampleCount, bool needsSingle)
    {
        bool same = madeFor.HasValue && madeFor.Value == wanted;
        bool dropAll = !same && (have.Single || have.Multi);
        BufferSets kept = same ? have : default;
        if (sampleCount > 1) return new BufferPlan(dropAll, false, !kept.Multi);
        return new BufferPlan(dropAll, needsSingle && !kept.Single, false);
    }
}

/// <summary>
/// Which of a target's two buffer sets exist: the SINGLE-sampled set (what a 1-sample frame needs beyond the target's
/// own colour - its depth) and the MULTISAMPLED set (multisampled colour and depth).
/// </summary>
/// <param name="Single">The single-sampled set exists.</param>
/// <param name="Multi">The multisampled set exists.</param>
internal readonly record struct BufferSets(bool Single, bool Multi);

/// <summary>What a target does before drawing: drop both sets first, then make the single or the multisampled set.</summary>
/// <param name="DropAll">Drop both sets first (a resize or a new format).</param>
/// <param name="CreateSingle">Make the single-sampled set.</param>
/// <param name="CreateMulti">Make the multisampled set.</param>
internal readonly record struct BufferPlan(bool DropAll, bool CreateSingle, bool CreateMulti);
