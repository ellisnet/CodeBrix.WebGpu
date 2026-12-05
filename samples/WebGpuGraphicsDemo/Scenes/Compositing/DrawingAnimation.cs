using System;
using System.IO;
using CodeBrix.Imaging;
using CodeBrix.Imaging.Drawing;
using CodeBrix.Imaging.Drawing.Animation;
using CodeBrix.Imaging.Drawing.Fills;
using CodeBrix.Imaging.Drawing.Models;
using CodeBrix.Imaging.Drawing.Shapes;

namespace WebGpuGraphicsDemo.Scenes.Compositing;

/// <summary>
/// A short CodeBrix.Imaging.Drawing animation, built ONCE with the published package's animation model and shown at
/// any moment by setting the session's Time: a title card (a group: gradient panel, accent bar, two lines of text)
/// that slides in and out along a keyframe track, a ring of dots rebuilt from the time (an AnimatedShape), a ball that
/// bounces along a PointTrack and a progress bar. Fonts are the sample's Roboto files, registered by path (the
/// Drawing package never uses a system font). It loops every <see cref="Loop" /> seconds.
/// </summary>
internal sealed class DrawingAnimation : IDisposable
{
    /// <summary>The loop length in seconds.</summary>
    public const double Loop = 6.0;

    private readonly float u;

    /// <summary>Builds the animation for a frame size (the drawing space is that size, in pixels).</summary>
    /// <param name="fontFolder">The folder of Roboto-Regular.ttf and Roboto-Bold.ttf.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <param name="background">The background fill (transparent for an overlay).</param>
    /// <param name="compact">True: the layout for a small panel (everything in the middle) instead of a full-frame overlay.</param>
    public DrawingAnimation(string fontFolder, int width, int height, Color background, bool compact)
    {
        Width = width;
        Height = height;
        u = compact ? width / 560f : height / 540f;
        Session = new DrawingSession(new DrawingSessionOptions
        {
            CalibrationSize = new Size(width, height),
            LayerOpacity = 255,
            BackgroundFillColor = background,
        });

        // Two faces of one family: each registered under a name of its own.
        Session.Fonts.RegisterFont(Path.Combine(fontFolder, "Roboto-Bold.ttf"), "Roboto Bold");
        Session.Fonts.RegisterFont(Path.Combine(fontFolder, "Roboto-Regular.ttf"), "Roboto");
        Session.AddLayer("animation", Color.White);

        float cardX = compact ? 20 * u : 40 * u;
        float cardY = compact ? 24 * u : 150 * u;
        DrawingGroup card = new DrawingGroup();
        card.Add(new RectangleShape(0, 0, 520 * u, 118 * u, new LinearGradientFill(new PointF(0, 0), new PointF(520 * u, 0), Color.FromRgba(20, 24, 44, 235), Color.FromRgba(70, 30, 100, 210)), 16 * u));
        card.Add(new RectangleShape(0, 0, 9 * u, 118 * u, 1, Color.FromRgb(255, 200, 87), isFilled: true));
        card.Add(new TextShape("CodeBrix.Imaging.Drawing", 28 * u, 56 * u, 38 * u, Session.Fonts, Color.White, familyName: "Roboto Bold"));
        card.Add(new TextShape("a 2D animation over the WebGPU picture", 30 * u, 96 * u, 22 * u, Session.Fonts, Color.FromRgb(255, 200, 87), familyName: "Roboto"));
        Session.DrawShape(card);
        Session.Animations.Bind(card, AnimatedProperty.Position, new PointTrack
        {
            { 0, new PointF(-560 * u, cardY) },
            { 0.9, new PointF(cardX, cardY), EasingKind.CubicOut },
            { 4.8, new PointF(cardX, cardY) },
            { 5.7, new PointF(-560 * u, cardY), EasingKind.CubicIn },
        });

        float ringX = compact ? 430 * u : width - (250 * u);
        float ringY = compact ? 230 * u : 340 * u;
        Session.DrawShape(new AnimatedShape(t => Ring(t, ringX, ringY)));

        DrawingShape ball = Session.DrawCircle(0, 0, 16 * u, thickness: 1, color: Color.FromRgb(255, 120, 60), filled: true);
        float ballY = compact ? 250 * u : 440 * u;
        float ballEnd = compact ? 300 * u : width - (420 * u);
        Session.Animations.Bind(ball, AnimatedProperty.Position, new PointTrack
        {
            { 0, new PointF(40 * u, ballY - (120 * u)) },
            { 3, new PointF(ballEnd, ballY), EasingKind.BounceOut },
            { 6, new PointF(40 * u, ballY - (120 * u)), EasingKind.CubicInOut },
        });

        float barY = compact ? 300 * u : 470 * u;
        Session.DrawShape(new AnimatedShape(t => new RectangleShape(cardX, barY, Math.Max(1f, (float)(t / Loop) * 260 * u), 8 * u, 1, Color.FromRgba(255, 200, 87, 220), isFilled: true, cornerRadius: 4 * u)));
    }

    /// <summary>The session (its Time picks the moment).</summary>
    public DrawingSession Session { get; }

    /// <summary>The width.</summary>
    public int Width { get; }

    /// <summary>The height.</summary>
    public int Height { get; }

    /// <summary>Shows the animation at a scene time (looping).</summary>
    /// <param name="seconds">The scene time.</param>
    public void SetTime(double seconds) => Session.Time = seconds % Loop;

    /// <summary>Releases the session.</summary>
    public void Dispose() => Session.Dispose();

    /// <summary>Eight dots on a turning ring, coloured along a ramp, the leading one larger.</summary>
    private DrawingShape Ring(double t, float x, float y)
    {
        ColorRamp ramp = new ColorRamp(Color.FromRgb(90, 200, 255), Color.FromRgb(255, 90, 200), Color.FromRgb(255, 220, 90));
        DrawingGroup group = new DrawingGroup();
        group.Add(new CircleShape(x, y, 78 * u, 3 * u, Color.FromRgba(255, 255, 255, 90)));
        for (int index = 0; index < 8; index++)
        {
            double angle = (index * Math.PI / 4) + (t * 1.3);
            float radius = (index == 0 ? 15 : 9) * u;
            group.Add(new CircleShape(x + (float)(Math.Cos(angle) * 78 * u), y + (float)(Math.Sin(angle) * 78 * u), radius, 1, ramp.At(index / 7.0), isFilled: true));
        }

        return group;
    }
}
