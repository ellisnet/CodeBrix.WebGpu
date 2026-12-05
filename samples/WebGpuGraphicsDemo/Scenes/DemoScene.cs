using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using WebGpuGraphicsDemo.Hud;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// One scene of the tour. The renderer calls, per frame: <see cref="Update" /> (the scene's own state, from the scene
/// time and the time step - never a clock), <see cref="Render" /> (the 3D picture into the HDR target), bloom when
/// <see cref="UsesBloom" />, <see cref="Compose" /> (tone mapping into the final target), <see cref="AfterScene" />
/// (work between the 3D frame and the overlay) and <see cref="DrawOverlay" /> (2D on top, before the HUD). Input comes
/// as plain values from the host (the live window's events); a scene that wants input in a headless run plays a
/// script of its own until the user does something.
/// </summary>
internal abstract class DemoScene : IDisposable
{
    /// <summary>The key used on the command line and as the output folder's name.</summary>
    public abstract string Key { get; }

    /// <summary>The title in the HUD.</summary>
    public abstract string Title { get; }

    /// <summary>What to look at (the HUD's legend lines).</summary>
    public abstract string[] Legend { get; }

    /// <summary>The scene's own keys and pointer use, or null.</summary>
    public virtual string Controls => null;

    /// <summary>Samples per pixel of the HDR scene target (1 or 4).</summary>
    public virtual int SampleCount => 4;

    /// <summary>True: bloom is applied to the scene before tone mapping.</summary>
    public virtual bool UsesBloom => false;

    /// <summary>The headless still times (seconds) when the command line gives none.</summary>
    public virtual double[] DefaultStills => new[] { 1.0, 4.0 };

    /// <summary>True once the user pressed a key or used the pointer in this scene (scripted input then stops).</summary>
    public bool HasUserInput { get; private set; }

    /// <summary>The renderer (device, shared renderers, targets, assets).</summary>
    protected DemoRenderer Demo { get; private set; }

    /// <summary>The graphics context.</summary>
    protected GraphicsContext Gpu => Demo.Context;

    /// <summary>Loads what the scene needs.</summary>
    /// <param name="demo">The renderer.</param>
    public void Load(DemoRenderer demo)
    {
        Demo = demo;
        Setup();
    }

    /// <summary>Moves the scene to a time.</summary>
    /// <param name="time">Scene seconds since the scene started.</param>
    /// <param name="delta">The step since the last update (0 when paused).</param>
    public abstract void Update(double time, double delta);

    /// <summary>Draws the 3D picture into <see cref="SceneFrame.Hdr" />.</summary>
    /// <param name="frame">The frame.</param>
    public abstract void Render(SceneFrame frame);

    /// <summary>Tone maps the HDR picture into the final target (a pass the renderer opened on it).</summary>
    /// <param name="pass">The pass on the final target.</param>
    /// <param name="frame">The frame.</param>
    public virtual void Compose(RenderPass pass, SceneFrame frame) => Demo.ToneMapper.Apply(pass, frame.Hdr.Color);

    /// <summary>Runs after the 3D frame was submitted and before the overlay frame begins (the final target holds the tone-mapped picture).</summary>
    /// <param name="frame">The frame (its GraphicsFrame is already submitted).</param>
    public virtual void AfterScene(SceneFrame frame)
    {
    }

    /// <summary>Draws 2D on top of the picture (labels, insets), before the HUD.</summary>
    /// <param name="batch">A sprite batch between Begin and End, in final-target pixels.</param>
    /// <param name="text">The HUD's text (fonts, atlas).</param>
    /// <param name="frame">The frame.</param>
    public virtual void DrawOverlay(SpriteBatch batch, HudText text, SceneFrame frame)
    {
    }

    /// <summary>Adds the scene's figures to the HUD's statistics lines.</summary>
    /// <param name="lines">The lines.</param>
    public virtual void AddStats(List<string> lines)
    {
    }

    /// <summary>A key (a lower-case letter) the host did not use.</summary>
    /// <param name="key">The key.</param>
    public void KeyPress(char key)
    {
        HasUserInput = true;
        OnKey(key);
    }

    /// <summary>A pointer button went down.</summary>
    /// <param name="button">1 left, 2 middle, 3 right.</param>
    /// <param name="position">Final-target pixels.</param>
    /// <param name="shift">Shift is held.</param>
    public void PointerDown(int button, Vector2 position, bool shift)
    {
        HasUserInput = true;
        OnPointerDown(button, position, shift);
    }

    /// <summary>The pointer moved.</summary>
    /// <param name="position">Final-target pixels.</param>
    /// <param name="delta">The move in final-target pixels.</param>
    /// <param name="buttons">Bit 0 left, bit 1 middle, bit 2 right.</param>
    /// <param name="shift">Shift is held.</param>
    public void PointerMove(Vector2 position, Vector2 delta, int buttons, bool shift)
    {
        if (buttons != 0) HasUserInput = true;
        OnPointerMove(position, delta, buttons, shift);
    }

    /// <summary>A pointer button went up.</summary>
    /// <param name="button">1 left, 2 middle, 3 right.</param>
    /// <param name="position">Final-target pixels.</param>
    public void PointerUp(int button, Vector2 position)
    {
        HasUserInput = true;
        OnPointerUp(button, position);
    }

    /// <summary>The wheel turned (positive towards the user).</summary>
    /// <param name="amount">The amount.</param>
    public void Wheel(float amount)
    {
        HasUserInput = true;
        OnWheel(amount);
    }

    /// <summary>Releases what the scene made.</summary>
    public virtual void Dispose()
    {
    }

    /// <summary>Loads the scene's resources (models come from <see cref="DemoRenderer.Assets" />, shared by every scene).</summary>
    protected abstract void Setup();

    /// <summary>A key; see <see cref="KeyPress(char)" />.</summary>
    /// <param name="key">The key.</param>
    protected virtual void OnKey(char key)
    {
    }

    /// <summary>See <see cref="PointerDown" />.</summary>
    /// <param name="button">The button.</param>
    /// <param name="position">The position.</param>
    /// <param name="shift">Shift is held.</param>
    protected virtual void OnPointerDown(int button, Vector2 position, bool shift)
    {
    }

    /// <summary>See <see cref="PointerMove" />.</summary>
    /// <param name="position">The position.</param>
    /// <param name="delta">The move.</param>
    /// <param name="buttons">The buttons held.</param>
    /// <param name="shift">Shift is held.</param>
    protected virtual void OnPointerMove(Vector2 position, Vector2 delta, int buttons, bool shift)
    {
    }

    /// <summary>See <see cref="PointerUp" />.</summary>
    /// <param name="button">The button.</param>
    /// <param name="position">The position.</param>
    protected virtual void OnPointerUp(int button, Vector2 position)
    {
    }

    /// <summary>See <see cref="Wheel" />.</summary>
    /// <param name="amount">The amount.</param>
    protected virtual void OnWheel(float amount)
    {
    }

    /// <summary>
    /// The common 3D frame: one pass on the HDR target (cleared), the models (opaque half), the sky, the scene's
    /// effects (glows, particles), then the blended half - the drawing order that keeps translucent parts in front
    /// of the sky.
    /// </summary>
    /// <param name="frame">The frame.</param>
    /// <param name="models">The scene's model renderer.</param>
    /// <param name="camera">The camera.</param>
    /// <param name="lighting">The lighting.</param>
    /// <param name="draw">Queues the instances (Draw / DrawLod) between Begin and EndOpaque.</param>
    /// <param name="effects">Draws into the same pass after the sky, or null.</param>
    protected void DrawModelsAndSky(SceneFrame frame, ModelRenderer models, Camera camera, SceneLighting lighting, Action<ModelRenderer> draw, Action<RenderPass> effects = null)
    {
        using RenderPass pass = frame.BeginScenePass("scene", Color4.Black);
        models.Begin(pass, camera, lighting);
        draw(models);
        models.EndOpaque();
        Demo.Sky.Draw(pass, camera, lighting);
        effects?.Invoke(pass);
        models.EndBlended();
    }

    /// <summary>Advances the animation players of a list of instances by the time step.</summary>
    /// <param name="instances">The instances.</param>
    /// <param name="delta">The time step.</param>
    protected static void Animate(List<ModelInstance> instances, double delta) => AnimationPlayer.UpdateAll(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(instances), (float)delta);

    /// <summary>The automatic mode of a scene that cycles through modes: a new one every <paramref name="seconds" /> of scene time.</summary>
    /// <param name="time">The scene time.</param>
    /// <param name="count">How many modes.</param>
    /// <param name="seconds">How long each lasts.</param>
    /// <returns>The mode.</returns>
    protected static int CycledMode(double time, int count, double seconds = 3.0) => (int)Math.Floor(time / seconds) % count;
}
