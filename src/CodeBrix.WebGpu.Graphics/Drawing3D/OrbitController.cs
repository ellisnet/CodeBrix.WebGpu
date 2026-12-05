using System;
using System.Collections.Generic;
using System.Numerics;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>What a one-pointer drag does in an <see cref="OrbitController" />.</summary>
public enum OrbitDragMode
{
    /// <summary>Orbit the camera round the target (a drag with the left button, a pen's tip or one finger).</summary>
    Orbit,

    /// <summary>Pan: move the target in the screen plane (a drag with the right or middle button, or with Shift held); orbits instead while <see cref="OrbitController.PanEnabled" /> is false.</summary>
    Pan,
}

/// <summary>
/// The limits an <see cref="OrbitController" /> holds the camera to. The defaults (pitch 0.05..1.35, distance 3..30)
/// suit a pointer and a touch screen alike. The pitch limits may be NEGATIVE (a camera that may look up from below the
/// target); the orbit itself never goes beyond <see cref="OrbitCamera.MaxPitch" /> either way.
/// </summary>
public record struct OrbitLimits
{
    /// <summary>The default limits: pitch 0.05..1.35, distance 3..30.</summary>
    public OrbitLimits()
    {
    }

    /// <summary>Limits of your own.</summary>
    /// <param name="minPitch">The lowest pitch, in radians.</param>
    /// <param name="maxPitch">The highest pitch, in radians.</param>
    /// <param name="minDistance">The nearest distance.</param>
    /// <param name="maxDistance">The farthest distance.</param>
    public OrbitLimits(float minPitch, float maxPitch, float minDistance, float maxDistance)
    {
        MinPitch = minPitch;
        MaxPitch = maxPitch;
        MinDistance = minDistance;
        MaxDistance = maxDistance;
    }

    /// <summary>The lowest pitch, in radians (default 0.05: just above the ground).</summary>
    public float MinPitch { get; set; } = 0.05f;

    /// <summary>The highest pitch, in radians (default 1.35: not quite straight down).</summary>
    public float MaxPitch { get; set; } = 1.35f;

    /// <summary>The nearest distance (default 3).</summary>
    public float MinDistance { get; set; } = 3f;

    /// <summary>The farthest distance (default 30).</summary>
    public float MaxDistance { get; set; } = 30f;
}

/// <summary>
/// Drives an <see cref="OrbitCamera" /> from plain values the application reads from its own toolkit - drag deltas,
/// wheel steps, pinch spreads, pointer positions and the time - within <see cref="OrbitLimits" />: drag to orbit, pan
/// with the content following the pointer exactly, wheel and pinch to zoom (orthographic cameras too), an auto-orbit
/// until the user first drags, and <see cref="FrameBox" /> to aim at a model's bounds. This library has no windows or
/// input of its own: call the methods from your input handlers (pixels are the target's pixels, y down), and once per
/// frame <see cref="Update" /> (or <see cref="UpdateToTime" />), <see cref="SetViewport" /> and <see cref="Apply" />.
/// </summary>
/// <remarks>
/// <para>
/// DRAG (<see cref="DragBy" /> with <see cref="OrbitDragMode.Orbit" />, or one tracked pointer): THE CONTENT FOLLOWS THE
/// POINTER - a drag to the right swings the scene to the right under the pointer (the yaw falls by
/// <see cref="YawPerPixel" /> per pixel; the camera moves the other way), a drag down tips the scene's near side down
/// (the pitch grows by <see cref="PitchPerPixel" />).
/// </para>
/// <para>
/// PAN (<see cref="OrbitDragMode.Pan" />, <see cref="Pan" />; while <see cref="PanEnabled" />, the default): the target
/// moves in the screen plane, and the content at the target's depth follows the pointer exactly at any zoom - for that
/// the controller needs the camera and the view's height in pixels every frame (<see cref="SetViewport" />; until then
/// it assumes a default <see cref="Camera" /> on a view <see cref="AssumedViewportHeight" /> pixels high). With
/// <see cref="PanBounds" /> set, the target never leaves that box. Decide the mode at every move (for example the right
/// or middle button, or Shift, held at that move): switching in the middle of a drag goes on without a jump.
/// </para>
/// <para>
/// WHEEL (<see cref="Wheel" />): one step towards the user zooms out by <see cref="WheelZoomOut" />, away from the user
/// zooms in by <see cref="WheelZoomIn" />. PINCH (<see cref="Pinch" />, or two tracked pointers): the distance follows
/// the fingers' spread (apart zooms in) and, while panning is on, the target follows their midpoint. The zoom is about
/// the target, the middle of the view.
/// </para>
/// <para>
/// ORTHOGRAPHIC ZOOM: for an orthographic camera <see cref="Apply" /> also sets <see cref="Camera.OrthographicHeight" />
/// IN PROPORTION TO THE DISTANCE, so the wheel and the pinch scale the picture and the distance limits bound it. The
/// proportion is taken from the camera at the first Apply (no jump), set by <see cref="FrameBox" />, and taken again when
/// the application changed the height itself since the last Apply (its value wins, and the zoom goes on from it). Keep
/// the <see cref="Camera" /> between frames.
/// </para>
/// <para>
/// AUTO-ORBIT: until the user first drags or pans, the yaw is <c>AutoOrbitStartYaw + AutoOrbitSpeed * time</c> (0.7 +
/// 0.18 t), from the time given to <see cref="Update" /> / <see cref="UpdateToTime" /> - so it stops when that clock
/// stops. <see cref="SetAutoOrbit" />(true) starts it again from where the camera is. The pitch and the distance always
/// stay within <see cref="Limits" />, the target within <see cref="PanBounds" /> when it is set. The plain
/// <see cref="OrbitCamera" /> is unchanged by all this; the controller only drives one.
/// </para>
/// </remarks>
public sealed class OrbitController
{
    /// <summary>The view height (pixels) a pan assumes until <see cref="SetViewport" /> is called.</summary>
    public const float AssumedViewportHeight = 600f;

    /// <summary>The nearest distance <see cref="FrameBox" /> allows, as a multiple of the framing distance (0.3: the default limits' 3 for the default distance of 10).</summary>
    public const float FrameMinDistanceFactor = 0.3f;

    /// <summary>The farthest distance <see cref="FrameBox" /> allows, as a multiple of the framing distance (3: the default limits' 30 for the default distance of 10).</summary>
    public const float FrameMaxDistanceFactor = 3f;

    private readonly List<(int Id, Vector2 Position)> pointers = new List<(int, Vector2)>();
    private bool autoOrbit = true;
    private float userYaw;
    private ProjectionKind viewProjection = ProjectionKind.Perspective;
    private float viewFieldOfView = MathF.PI / 3f;
    private float viewOrthographicHeight = 10f;
    private float viewportHeight = AssumedViewportHeight;
    private float? heightPerDistance;
    private float? writtenHeight;

    /// <summary>A controller for a new <see cref="OrbitCamera" /> (pitch 0.4, distance 10) with the default limits, auto-orbiting, panning on; the orbit is brought within the limits.</summary>
    public OrbitController()
        : this(new OrbitCamera())
    {
    }

    /// <summary>A controller for <paramref name="orbit" /> with the default <see cref="OrbitLimits" />, auto-orbiting, panning on; the orbit's pitch and distance are brought within the limits at once.</summary>
    /// <param name="orbit">The orbit to drive.</param>
    public OrbitController(OrbitCamera orbit)
        : this(orbit, new OrbitLimits())
    {
    }

    /// <summary>A controller for <paramref name="orbit" /> held to <paramref name="limits" />; the orbit's pitch and distance are brought within them at once.</summary>
    /// <param name="orbit">The orbit to drive.</param>
    /// <param name="limits">The limits.</param>
    public OrbitController(OrbitCamera orbit, OrbitLimits limits)
    {
        ArgumentNullException.ThrowIfNull(orbit);
        Orbit = orbit;
        Limits = limits;
        Clamp();
    }

    /// <summary>The orbit it drives (its target, yaw, pitch and distance).</summary>
    public OrbitCamera Orbit { get; }

    /// <summary>The limits of the pitch and the distance (held after every motion).</summary>
    public OrbitLimits Limits { get; set; }

    /// <summary>Radians of yaw per pixel of a horizontal drag (default 0.008).</summary>
    public float YawPerPixel { get; set; } = 0.008f;

    /// <summary>Radians of pitch per pixel of a vertical drag (default 0.006).</summary>
    public float PitchPerPixel { get; set; } = 0.006f;

    /// <summary>The distance factor of one wheel step away from the user (default 0.9).</summary>
    public float WheelZoomIn { get; set; } = 0.9f;

    /// <summary>The distance factor of one wheel step towards the user (default 1.1).</summary>
    public float WheelZoomOut { get; set; } = 1.1f;

    /// <summary>The yaw of the auto-orbit at time 0 (default 0.7).</summary>
    public float AutoOrbitStartYaw { get; set; } = 0.7f;

    /// <summary>Radians of yaw per second of the auto-orbit (default 0.18).</summary>
    public float AutoOrbitSpeed { get; set; } = 0.18f;

    /// <summary>Whether the user can pan (default true). False: every drag orbits, <see cref="Pan" /> does nothing and a pinch only zooms.</summary>
    public bool PanEnabled { get; set; } = true;

    /// <summary>
    /// The box the target must stay inside, as its minimum and maximum corner (default null: anywhere).
    /// <see cref="FrameBox" /> sets it to the framed box. The target is held inside it after every motion and every
    /// framing; set it to null to pan freely.
    /// </summary>
    public (Vector3 Min, Vector3 Max)? PanBounds { get; set; }

    /// <summary>True while the camera orbits by itself.</summary>
    public bool IsAutoOrbiting => autoOrbit;

    /// <summary>The time of the last <see cref="Update" /> / <see cref="UpdateToTime" />, in seconds.</summary>
    public double Time { get; private set; }

    /// <summary>The pointers pressed now (tracked with <see cref="PointerDown" /> / <see cref="PointerUp" />).</summary>
    public int PressedPointerCount => pointers.Count;

    /// <summary>Starts (true) or stops (false) the auto-orbit. Starting goes on from the camera's present yaw (no jump), round the (possibly panned) target.</summary>
    /// <param name="on">True to orbit by itself.</param>
    public void SetAutoOrbit(bool on)
    {
        if (on && !autoOrbit) userYaw = Orbit.Yaw - AutoYaw(Time);
        autoOrbit = on;
    }

    /// <summary>
    /// Tells the controller how the scene is seen, so that a pan moves the content exactly with the pointer: the camera
    /// it drives (its projection, field of view or orthographic height - not its position) and the view's height in
    /// pixels (0 or less counts as 1). Call it once per frame, or whenever either changes.
    /// </summary>
    /// <param name="camera">The camera.</param>
    /// <param name="height">The view's height in pixels.</param>
    public void SetViewport(Camera camera, float height)
    {
        ArgumentNullException.ThrowIfNull(camera);
        RememberView(camera);
        viewportHeight = height > 0f ? height : 1f;
    }

    /// <summary>
    /// Aims the controller at the axis-aligned box from <paramref name="min" /> to <paramref name="max" /> (a model's
    /// bounds, in WORLD space), seen by <paramref name="camera" /> on a view of <paramref name="aspectRatio" /> (width /
    /// height). The target becomes the box's centre and <see cref="PanBounds" /> the box. PERSPECTIVE: the distance becomes
    /// the one at which the box's bounding sphere fits in view (<see cref="Camera.FitDistance" />), so the whole box stays in
    /// view from every direction the user can orbit to; the distance limits become that distance times
    /// <see cref="FrameMinDistanceFactor" /> and <see cref="FrameMaxDistanceFactor" />. ORTHOGRAPHIC: the next
    /// <see cref="Apply" /> sets the view's height to <see cref="Camera.FitOrthographicHeight" />, and the distance is
    /// <see cref="Camera.FitDistance" /> divided by <see cref="FrameMinDistanceFactor" /> (zooming in to the nearest limit
    /// still keeps the box in front of the near plane), with the limits at the same factors. The yaw, the pitch, the pitch
    /// limits and the auto-orbit are left as they are; the camera is remembered as by <see cref="SetViewport" /> (not the
    /// view height). The corners may come in either order; a box of zero size is framed as a sphere of the camera's
    /// near-plane radius; a model smaller than the orbit's own <see cref="OrbitCamera.MinDistance" /> lowers it. The
    /// camera's planes are not changed: keep <see cref="Camera.FarPlane" /> beyond the farthest distance plus the box's
    /// radius.
    /// </summary>
    /// <param name="min">One corner (world space).</param>
    /// <param name="max">The opposite corner.</param>
    /// <param name="camera">The camera that will show it.</param>
    /// <param name="aspectRatio">The view's aspect ratio (width / height).</param>
    /// <returns>False, changing nothing, when a corner is not finite.</returns>
    public bool FrameBox(Vector3 min, Vector3 max, Camera camera, float aspectRatio)
    {
        ArgumentNullException.ThrowIfNull(camera);
        if (!IsFinite(min) || !IsFinite(max)) return false;
        Vector3 low = Vector3.Min(min, max);
        Vector3 high = Vector3.Max(min, max);
        float radius = ((high - low) * 0.5f).Length();
        if (!(radius > 0f)) radius = MathF.Abs(camera.NearPlane);
        float distance;
        if (camera.Projection == ProjectionKind.Perspective)
        {
            distance = camera.FitDistance(radius, aspectRatio);
        }
        else
        {
            distance = camera.FitDistance(radius, aspectRatio) / FrameMinDistanceFactor;
            heightPerDistance = camera.FitOrthographicHeight(radius, aspectRatio) / distance;
            writtenHeight = null;
        }

        float nearest = distance * FrameMinDistanceFactor;
        Limits = Limits with { MinDistance = nearest, MaxDistance = distance * FrameMaxDistanceFactor };

        // A model smaller than the orbit's own floor (0.01 by default).
        if (nearest < Orbit.MinDistance) Orbit.MinDistance = nearest;
        Orbit.Target = (low + high) * 0.5f;
        Orbit.Distance = distance;
        PanBounds = (low, high);
        RememberView(camera);
        Clamp();
        return true;
    }

    /// <summary>One move of a one-pointer drag: orbits by <paramref name="delta" /> pixels, or pans with <see cref="OrbitDragMode.Pan" /> (while <see cref="PanEnabled" />). A drag stops the auto-orbit.</summary>
    /// <param name="delta">The pointer's move in pixels (y down).</param>
    /// <param name="mode">What the drag does at this move.</param>
    /// <returns>True when the camera changed.</returns>
    public bool DragBy(Vector2 delta, OrbitDragMode mode = OrbitDragMode.Orbit)
    {
        if (delta == Vector2.Zero) return false;
        if (mode == OrbitDragMode.Pan && PanEnabled) return PanBy(delta);
        autoOrbit = false;
        Orbit.Yaw -= delta.X * YawPerPixel;
        Orbit.Pitch += delta.Y * PitchPerPixel;
        Clamp();
        return true;
    }

    /// <summary>Pans by a pointer move of <paramref name="delta" /> pixels: the content at the target's depth follows it exactly. Stops the auto-orbit. Nothing while <see cref="PanEnabled" /> is false.</summary>
    /// <param name="delta">The pointer's move in pixels (y down).</param>
    /// <returns>True when the camera changed.</returns>
    public bool Pan(Vector2 delta) => PanEnabled && PanBy(delta);

    /// <summary>One wheel step: a positive amount (towards the user) zooms out by <see cref="WheelZoomOut" />, a negative one (away) zooms in by <see cref="WheelZoomIn" />; 0 does nothing. The size of the amount does not matter.</summary>
    /// <param name="amount">The wheel's vertical amount, in any unit.</param>
    /// <returns>True when the camera changed.</returns>
    public bool Wheel(float amount)
    {
        if (amount == 0f || float.IsNaN(amount)) return false;
        Orbit.Zoom(amount > 0f ? WheelZoomOut : WheelZoomIn);
        Clamp();
        return true;
    }

    /// <summary>Multiplies the distance (below 1 zooms in), within the limits.</summary>
    /// <param name="factor">The factor (positive, finite).</param>
    /// <returns>True when the camera changed (false for a factor that is not a positive number).</returns>
    public bool Zoom(float factor)
    {
        if (!(factor > 0f) || !float.IsFinite(factor)) return false;
        Orbit.Zoom(factor);
        Clamp();
        return true;
    }

    /// <summary>
    /// One move of a two-finger gesture: the distance follows the fingers' spread - from <paramref name="previousSpread" />
    /// to <paramref name="spread" /> pixels (apart zooms in; ignored below 0.01 pixel) - and, while <see cref="PanEnabled" />,
    /// the target follows their midpoint's move (which stops the auto-orbit). Both at once.
    /// </summary>
    /// <param name="previousSpread">The distance between the fingers before the move, in pixels.</param>
    /// <param name="spread">The distance between them after it.</param>
    /// <param name="midpointDelta">How far their midpoint moved, in pixels (y down).</param>
    /// <returns>True when the camera changed.</returns>
    public bool Pinch(float previousSpread, float spread, Vector2 midpointDelta = default)
    {
        bool changed = false;
        if (previousSpread > 0.01f && spread > 0.01f && previousSpread != spread)
        {
            Orbit.Zoom(previousSpread / spread);
            Clamp();
            changed = true;
        }

        if (PanEnabled) changed |= PanBy(midpointDelta);
        return changed;
    }

    /// <summary>A pointer (button or finger) went down at <paramref name="position" /> (pixels); track it with <see cref="PointerMove" /> until <see cref="PointerUp" />.</summary>
    /// <param name="pointerId">The toolkit's pointer id.</param>
    /// <param name="position">Where, in pixels.</param>
    public void PointerDown(int pointerId, Vector2 position)
    {
        RemovePointer(pointerId);
        pointers.Add((pointerId, position));
    }

    /// <summary>
    /// A pressed pointer moved to <paramref name="position" />: with one pointer pressed it drags (<see cref="DragBy" /> in
    /// <paramref name="mode" />), with two it pinches and pans by their midpoint (<see cref="Pinch" />); with more, nothing.
    /// A pointer not seen going down is tracked from here on.
    /// </summary>
    /// <param name="pointerId">The toolkit's pointer id.</param>
    /// <param name="position">Where it is now, in pixels.</param>
    /// <param name="mode">What a one-pointer drag does at this move.</param>
    /// <returns>True when the camera changed.</returns>
    public bool PointerMove(int pointerId, Vector2 position, OrbitDragMode mode = OrbitDragMode.Orbit)
    {
        int index = pointers.FindIndex(pointer => pointer.Id == pointerId);
        if (index < 0)
        {
            pointers.Add((pointerId, position));
            return false;
        }

        Vector2 previous = pointers[index].Position;
        pointers[index] = (pointerId, position);
        if (pointers.Count == 1) return DragBy(position - previous, mode);
        if (pointers.Count != 2) return false;
        Vector2 other = pointers[1 - index].Position;

        // The midpoint of the two fingers moves by half of this finger's move.
        return Pinch(Vector2.Distance(previous, other), Vector2.Distance(position, other), (position - previous) * 0.5f);
    }

    /// <summary>A pointer went up (or was lost): it is no longer tracked.</summary>
    /// <param name="pointerId">The toolkit's pointer id.</param>
    public void PointerUp(int pointerId) => RemovePointer(pointerId);

    /// <summary>Advances the controller's clock by <paramref name="deltaSeconds" /> and moves the auto-orbit to it (call once per frame, before <see cref="Apply" />).</summary>
    /// <param name="deltaSeconds">The seconds since the last update (0 holds the auto-orbit still).</param>
    public void Update(float deltaSeconds) => UpdateToTime(Time + deltaSeconds);

    /// <summary>Moves the auto-orbit to an absolute time in seconds (an application or frame clock); the same time twice stands still.</summary>
    /// <param name="time">The time in seconds.</param>
    public void UpdateToTime(double time)
    {
        Time = time;
        if (autoOrbit) Orbit.Yaw = AutoYaw(time) + userYaw;
    }

    /// <summary>
    /// Points the camera from the orbit (<see cref="OrbitCamera.Apply" />); for an orthographic camera it also sets
    /// <see cref="Camera.OrthographicHeight" /> in proportion to the distance, so the zoom shows (a perspective camera's
    /// orthographic height is never touched).
    /// </summary>
    /// <param name="camera">The camera.</param>
    public void Apply(Camera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        Orbit.Apply(camera);
        if (camera.Projection != ProjectionKind.Orthographic) return;
        float distance = Orbit.Distance;
        bool takeFromCamera = !heightPerDistance.HasValue || (writtenHeight.HasValue && camera.OrthographicHeight != writtenHeight.Value);
        if (takeFromCamera)
        {
            float height = camera.OrthographicHeight;
            heightPerDistance = height > 0f && float.IsFinite(height) && distance > 0f ? height / distance : null;
        }

        if (heightPerDistance.HasValue)
        {
            float height = heightPerDistance.Value * distance;
            camera.OrthographicHeight = height;
            writtenHeight = height;
        }
        else
        {
            writtenHeight = null;
        }
    }

    private static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private float AutoYaw(double time) => AutoOrbitStartYaw + (AutoOrbitSpeed * (float)time);

    private void RememberView(Camera camera)
    {
        viewProjection = camera.Projection;
        viewFieldOfView = camera.FieldOfView;
        viewOrthographicHeight = camera.OrthographicHeight;
    }

    private void RemovePointer(int pointerId) => pointers.RemoveAll(pointer => pointer.Id == pointerId);

    /// <summary>Moves the target so the content at its depth follows a pointer move of <paramref name="delta" /> pixels.</summary>
    private bool PanBy(Vector2 delta)
    {
        if (delta == Vector2.Zero) return false;

        // Orthographic: the height the next Apply gives the camera (the zoom has moved it since).
        float perPixel = viewProjection == ProjectionKind.Perspective
            ? 2f * Orbit.Distance * MathF.Tan(viewFieldOfView * 0.5f) / viewportHeight
            : (heightPerDistance.HasValue ? heightPerDistance.Value * Orbit.Distance : viewOrthographicHeight) / viewportHeight;
        if (!float.IsFinite(perPixel)) return false;
        (Vector3 right, Vector3 up) = ScreenAxes();

        // The content follows the pointer, so the target (the middle of the view) moves the other way: left for a move to
        // the right, up for a move down (y grows downwards).
        Orbit.Target += ((up * delta.Y) - (right * delta.X)) * perPixel;
        autoOrbit = false;
        Clamp();
        return true;
    }

    /// <summary>The world directions of the screen's right and up for the orbit's yaw and pitch.</summary>
    private (Vector3 Right, Vector3 Up) ScreenAxes()
    {
        (float sinYaw, float cosYaw) = MathF.SinCos(Orbit.Yaw);
        (float sinPitch, float cosPitch) = MathF.SinCos(Orbit.Pitch);
        Vector3 right = new Vector3(cosYaw, 0f, -sinYaw);
        Vector3 back = new Vector3(cosPitch * sinYaw, sinPitch, cosPitch * cosYaw);
        return (right, Vector3.Cross(back, right));
    }

    private void Clamp()
    {
        OrbitLimits limits = Limits;
        Orbit.Pitch = MathF.Min(MathF.Max(Orbit.Pitch, limits.MinPitch), limits.MaxPitch);
        Orbit.Distance = MathF.Min(MathF.Max(Orbit.Distance, limits.MinDistance), limits.MaxDistance);
        if (PanBounds is (Vector3 min, Vector3 max)) Orbit.Target = Vector3.Clamp(Orbit.Target, Vector3.Min(min, max), Vector3.Max(min, max));
    }
}
