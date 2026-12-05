using System;
using System.Collections.Generic;
using System.IO;
using CodeBrix.WebGpu.Graphics;

namespace WebGpuGraphicsDemo.Rendering;

/// <summary>
/// The kit models, loaded once on first use and shared by every scene (each scene places its own instances). The
/// kits' shared colour maps are decoded and uploaded once through one <see cref="ModelTextureCache" />.
/// </summary>
internal sealed class SceneAssets : IDisposable
{
    private readonly GraphicsContext context;
    private readonly Dictionary<string, Model> models = new Dictionary<string, Model>(StringComparer.Ordinal);
    private readonly ModelTextureCache textures = new ModelTextureCache();

    /// <summary>Creates the cache.</summary>
    /// <param name="context">The context.</param>
    /// <param name="folder">The Assets folder.</param>
    public SceneAssets(GraphicsContext context, string folder)
    {
        this.context = context;
        Folder = folder;
    }

    /// <summary>The Assets folder.</summary>
    public string Folder { get; }

    /// <summary>The fonts' folder.</summary>
    public string FontFolder => Path.Combine(Folder, "fonts-roboto");

    /// <summary>A Cube Pets animal ("fox", "dog", "cat", "panda", "bunny", "pig").</summary>
    /// <param name="name">The animal.</param>
    /// <returns>The model.</returns>
    public Model Animal(string name) => Load("cube-pets", "animal-" + name);

    /// <summary>A Survival Kit model ("tree", "tree-tall", "tree-autumn", "rock-a", "barrel", "chest", "campfire-pit", ...).</summary>
    /// <param name="name">The model.</param>
    /// <returns>The model.</returns>
    public Model Prop(string name) => Load("survival-kit", name);

    /// <summary>Releases the models, then the shared textures.</summary>
    public void Dispose()
    {
        foreach (Model model in models.Values) model.Dispose();
        textures.Dispose();
    }

    private Model Load(string pack, string name)
    {
        if (models.TryGetValue(name, out Model model)) return model;
        model = context.LoadModel(Path.Combine(Folder, pack, name + ".glb"), new ModelLoadOptions { TextureCache = textures });
        models[name] = model;
        return model;
    }
}
