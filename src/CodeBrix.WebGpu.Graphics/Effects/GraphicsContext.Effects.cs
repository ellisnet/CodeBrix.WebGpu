namespace CodeBrix.WebGpu.Graphics;

public sealed partial class GraphicsContext
{
    /// <summary>Creates a <see cref="GlowLayer" /> with room for <see cref="GlowLayer.DefaultCapacity" /> glows per frame before its buffer grows.</summary>
    /// <returns>The glow layer.</returns>
    public GlowLayer CreateGlowLayer() => new GlowLayer(this);

    /// <summary>Creates a <see cref="BloomRenderer" /> with <see cref="BloomSettings" /> defaults.</summary>
    /// <returns>The bloom renderer.</returns>
    public BloomRenderer CreateBloomRenderer() => new BloomRenderer(this);

    /// <summary>Creates a <see cref="ParticleSystem" /> of <see cref="ParticleSystemOptions.Capacity" /> particles with the default emitter and settings.</summary>
    /// <param name="options">The options, or null for the defaults.</param>
    /// <returns>The particle system.</returns>
    /// <exception cref="System.ArgumentOutOfRangeException">The capacity is outside 1 to <see cref="ParticleSystem.MaxCapacity" />.</exception>
    public ParticleSystem CreateParticleSystem(ParticleSystemOptions options = null) => new ParticleSystem(this, options);
}
