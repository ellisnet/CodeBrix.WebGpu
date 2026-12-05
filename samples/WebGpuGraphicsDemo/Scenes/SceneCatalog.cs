using System;
using System.Collections.Generic;
using WebGpuGraphicsDemo.Scenes.Compositing;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>A scene's key, title and factory.</summary>
/// <param name="Key">The key (command line, output folder).</param>
/// <param name="Title">The title.</param>
/// <param name="Create">Makes the scene.</param>
internal sealed record SceneInfo(string Key, string Title, Func<DemoScene> Create);

/// <summary>The scenes, in the order the tour shows them.</summary>
internal static class SceneCatalog
{
    /// <summary>Every scene.</summary>
    public static readonly IReadOnlyList<SceneInfo> All = new List<SceneInfo>
    {
        new SceneInfo("antialiasing", "Multisampling: 1 or 4 samples", () => new AntialiasingScene()),
        new SceneInfo("models", "Model renderer: looks, nodes, drawing order", () => new ModelFeaturesScene()),
        new SceneInfo("culling", "Frustum culling", () => new CullingScene()),
        new SceneInfo("picking", "Picking and the orbit controller", () => new PickingScene()),
        new SceneInfo("lights", "Point lights and spotlights", () => new LightsScene()),
        new SceneInfo("shadows", "Shadows: sun, cascades, spotlights", () => new ShadowsScene()),
        new SceneInfo("lod", "Level of detail", () => new LodScene()),
        new SceneInfo("glow-bloom", "Glow layer and bloom", () => new GlowBloomScene()),
        new SceneInfo("particles", "GPU particles", () => new ParticlesScene()),
        new SceneInfo("timings", "Frame timer", () => new TimingsScene()),
        new SceneInfo("pond", "Water: a pond stirred by the pointer", () => new PondScene()),
        new SceneInfo("lake", "Water: open water, a floating barrel", () => new LakeScene()),
        new SceneInfo("river", "Water: flowing and shaped water", () => new RiverScene()),
        new SceneInfo("text", "Text: HUD, labels, paragraphs, a sign", () => new TextScene()),
        new SceneInfo("compose-readback", "Drawing over 3D: read back, background", () => new ReadbackCompositeScene()),
#if !DRAWING_NOSKIA
        new SceneInfo("compose-skia", "Drawing over 3D: on the Skia canvas", () => new SkiaCanvasCompositeScene()),
#endif
        new SceneInfo("compose-texture", "Drawing over 3D: as a texture", () => new TextureCompositeScene()),
    };

    /// <summary>The index of a scene by key, or -1.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The index.</returns>
    public static int IndexOf(string key)
    {
        for (int index = 0; index < All.Count; index++)
        {
            if (string.Equals(All[index].Key, key, StringComparison.OrdinalIgnoreCase)) return index;
        }

        return -1;
    }
}
