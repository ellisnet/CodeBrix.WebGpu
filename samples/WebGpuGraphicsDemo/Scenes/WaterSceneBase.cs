using System.Collections.Generic;
using CodeBrix.WebGpu.Graphics;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// What the water scenes share: the water's frame order. The water surface reads the scene behind it, so the frame is
/// pass A (the models' opaque half and the sky, clearing), the scene capture (outside any pass), then pass B LOADING
/// colour and depth: the water, then the models' blended half in that later pass. Bloom and tone mapping follow as in
/// every scene.
/// </summary>
internal abstract class WaterSceneBase : DemoScene
{
    /// <summary>The models of the scene (the terrain included).</summary>
    protected List<ModelInstance> Instances { get; } = new List<ModelInstance>();

    /// <summary>The camera.</summary>
    protected Camera Camera { get; } = new Camera { FieldOfView = 0.9f, NearPlane = 0.1f, FarPlane = 400f };

    /// <summary>The scene's model renderer.</summary>
    protected ModelRenderer Models { get; private set; }

    /// <summary>The water renderer.</summary>
    protected WaterRenderer Water { get; private set; }

    /// <summary>The lighting (made by the scene).</summary>
    protected SceneLighting Lighting { get; set; }

    /// <inheritdoc />
    public override bool UsesBloom => true;

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        BeforePasses(frame);
        using (RenderPass pass = frame.BeginScenePass("scene", Color4.Black))
        {
            Models.Begin(pass, Camera, Lighting);
            foreach (ModelInstance instance in Instances) Models.Draw(instance);
            Models.EndOpaque();
            Demo.Sky.Draw(pass, Camera, Lighting);
        }

        Water.CaptureScene(frame.Frame, frame.Hdr);
        using (RenderPass pass = frame.BeginScenePass("water", null))
        {
            WaterFrame view = new WaterFrame(Camera, Lighting, frame.Time, Models.SunShadowMap);
            foreach (WaterSurface surface in Surfaces()) Water.Draw(pass, view, surface);
            Models.EndBlended(pass);
        }
    }

    /// <inheritdoc />
    public override void AddStats(List<string> lines)
    {
        WaterRenderStats stats = Water.LastStats;
        lines.Add("water: surfaces " + stats.Surfaces + "   vertices " + stats.Vertices + "   capture " + stats.CaptureWidth + "x" + stats.CaptureHeight);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        Water?.Dispose();
        Models?.Dispose();
    }

    /// <summary>The surfaces to draw this frame.</summary>
    /// <returns>The surfaces.</returns>
    protected abstract IEnumerable<WaterSurface> Surfaces();

    /// <summary>Work before the passes, outside them (a wave field's update).</summary>
    /// <param name="frame">The frame.</param>
    protected virtual void BeforePasses(SceneFrame frame)
    {
    }

    /// <summary>Makes the renderers; call first in Setup.</summary>
    protected void CreateRenderers()
    {
        Models = Gpu.CreateModelRenderer();
        Water = Gpu.CreateWaterRenderer();
    }

    /// <summary>Daylight with the sun's shadow over a region.</summary>
    /// <param name="min">The region's lower corner.</param>
    /// <param name="max">Its upper corner.</param>
    /// <returns>The lighting.</returns>
    protected SceneLighting Day(System.Numerics.Vector3 min, System.Numerics.Vector3 max)
    {
        SceneLighting lighting = Demo.DayLighting();
        lighting.LightIntensity = 2.1f;
        lighting.EnvironmentIntensity = 0.8f;
        lighting.SunShadows = SunShadowSettings.Covering(min, max);
        return lighting;
    }
}
