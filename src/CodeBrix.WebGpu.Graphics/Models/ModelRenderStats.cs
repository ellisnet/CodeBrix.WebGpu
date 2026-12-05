namespace CodeBrix.WebGpu.Graphics;

/// <summary>
/// What a <see cref="ModelRenderer" /> drew in one frame, summed over every Begin/End pair of the frame
/// (<see cref="ModelRenderer.FrameStats" />). Read it after the frame's last pair; the next frame's first Begin starts
/// again from zero.
/// </summary>
public struct ModelRenderStats
{
    /// <summary>Draw calls issued (both halves of every pair; a blended double-sided part drawn in two passes counts two): <see cref="OpaqueDrawCalls" /> + <see cref="BlendedDrawCalls" />.</summary>
    public int DrawCalls { get; internal set; }

    /// <summary>The draw calls of the opaque half (<see cref="ModelRenderer.EndOpaque" />: opaque and alpha-tested parts).</summary>
    public int OpaqueDrawCalls { get; internal set; }

    /// <summary>The draw calls of the blended half (<see cref="ModelRenderer.EndBlended()" />: blended parts and every part of an instance whose alpha is below 1).</summary>
    public int BlendedDrawCalls { get; internal set; }

    /// <summary>Primitive instances drawn (one per part and instance drawn, however many draws it took): <see cref="OpaqueInstances" /> + <see cref="BlendedInstances" />.</summary>
    public int Instances { get; internal set; }

    /// <summary>The primitive instances the opaque half drew.</summary>
    public int OpaqueInstances { get; internal set; }

    /// <summary>The primitive instances the blended half drew.</summary>
    public int BlendedInstances { get; internal set; }

    /// <summary>Instances culled because they were entirely outside the camera's view (<see cref="ModelRenderer.FrustumCulling" />; 0 while it is off).</summary>
    public int CulledInstances { get; internal set; }

    /// <summary>Shadow passes drawn: one per sun cascade and per shadow-casting spotlight of every pair with shadows (0 without shadows).</summary>
    public int ShadowPasses { get; internal set; }

    /// <summary>Draw calls issued in the shadow passes (0 without shadows); not part of <see cref="DrawCalls" />.</summary>
    public int ShadowDrawCalls { get; internal set; }

    /// <summary>Level-of-detail objects left out whole by culling (0 while the renderer has no level of detail).</summary>
    public int CulledLods { get; internal set; }

    /// <summary>Level-of-detail objects drawn inside a fade band (0 while the renderer has no level of detail).</summary>
    public int FadingLods { get; internal set; }

    /// <summary>The most local lights (point lights and spotlights, <see cref="SceneLighting.LocalLights" />) any pair of the frame shaded - at most <see cref="SceneLighting.MaxLocalLights" />; a later pair with fewer does not lower it.</summary>
    public int LocalLights { get; internal set; }

    /// <summary>The most shadow-casting spotlights any pair of the frame had (at most <see cref="SceneLighting.MaxShadowedSpotlights" />; 0 without spotlight shadows).</summary>
    public int ShadowedSpotlights { get; internal set; }

    /// <summary>Adds what one half of a pair recorded since <paramref name="drawCallsBefore" /> and <paramref name="instancesBefore" /> (the two totals when the half began) to that half's figures.</summary>
    /// <param name="blended">True for the blended half.</param>
    /// <param name="drawCallsBefore">The draw calls when the half began.</param>
    /// <param name="instancesBefore">The instances when the half began.</param>
    internal void CountHalf(bool blended, int drawCallsBefore, int instancesBefore)
    {
        int drawCalls = DrawCalls - drawCallsBefore;
        int instances = Instances - instancesBefore;
        if (blended)
        {
            BlendedDrawCalls += drawCalls;
            BlendedInstances += instances;
        }
        else
        {
            OpaqueDrawCalls += drawCalls;
            OpaqueInstances += instances;
        }
    }

    /// <summary>Adds a pair's local lights and shadow-casting spotlights: the frame keeps the most any pair chose.</summary>
    /// <param name="localLights">The pair's local lights.</param>
    /// <param name="shadowedSpotlights">The pair's shadow-casting spotlights.</param>
    internal void CountLights(int localLights, int shadowedSpotlights)
    {
        if (localLights > LocalLights) LocalLights = localLights;
        if (shadowedSpotlights > ShadowedSpotlights) ShadowedSpotlights = shadowedSpotlights;
    }
}
