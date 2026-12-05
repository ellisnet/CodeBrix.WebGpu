using System;
using System.Numerics;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>How a <see cref="Camera" /> projects.</summary>
public enum ProjectionKind
{
    /// <summary>Perspective: far things look smaller.</summary>
    Perspective,

    /// <summary>Orthographic: no foreshortening.</summary>
    Orthographic,
}

/// <summary>
/// A right-handed camera (y up, looking down -z in view space) with a perspective or orthographic projection whose
/// depth range is WebGPU's 0..1. Matrices follow System.Numerics' row-vector convention
/// (<c>world * View * Projection</c>).
/// </summary>
public sealed class Camera
{
    /// <summary>The single-precision machine epsilon (2^-23), the tolerance of the degenerate-camera guard.</summary>
    private const float SingleEpsilon = 1.1920929E-07f;

    /// <summary>Where the camera is. Default (0, 0, 5).</summary>
    public Vector3 Position { get; set; } = new Vector3(0, 0, 5);

    /// <summary>The point it looks at. Default the origin.</summary>
    public Vector3 Target { get; set; } = Vector3.Zero;

    /// <summary>The up direction. Default +Y.</summary>
    public Vector3 Up { get; set; } = Vector3.UnitY;

    /// <summary>The projection. Default perspective.</summary>
    public ProjectionKind Projection { get; set; } = ProjectionKind.Perspective;

    /// <summary>The vertical field of view in radians (perspective). Default 60 degrees.</summary>
    public float FieldOfView { get; set; } = MathF.PI / 3f;

    /// <summary>The visible height in world units (orthographic). Default 10.</summary>
    public float OrthographicHeight { get; set; } = 10f;

    /// <summary>The near plane distance. Default 0.1.</summary>
    public float NearPlane { get; set; } = 0.1f;

    /// <summary>The far plane distance. Default 1000.</summary>
    public float FarPlane { get; set; } = 1000f;

    /// <summary>The view matrix; the identity for a camera with no view (<see cref="IsDegenerate" />).</summary>
    public Matrix4x4 ViewMatrix => IsDegenerate ? Matrix4x4.Identity : Matrix4x4.CreateLookAt(Position, Target, Up);

    /// <summary>The unit vector from <see cref="Position" /> towards <see cref="Target" />; zero when the two are the same point.</summary>
    public Vector3 Forward
    {
        get
        {
            Vector3 forward = Target - Position;
            if (!(forward.LengthSquared() > 0f)) return Vector3.Zero;
            Vector3 unit = Vector3.Normalize(forward);
            return float.IsFinite(unit.X) && float.IsFinite(unit.Y) && float.IsFinite(unit.Z) ? unit : Vector3.Zero;
        }
    }

    /// <summary>
    /// True when the camera has no view: its position is its target, its up vector is zero, or it looks along its up
    /// vector. <see cref="ViewMatrix" /> is then the identity and <see cref="Forward" /> may be zero, instead of NaN.
    /// </summary>
    public bool IsDegenerate
    {
        get
        {
            Vector3 forward = Target - Position;
            float upLengthSquared = Up.LengthSquared();
            if (forward.LengthSquared() <= SingleEpsilon || !(upLengthSquared > 0f) || !float.IsFinite(upLengthSquared)) return true;
            Vector3 side = Vector3.Cross(Vector3.Normalize(forward), Up / MathF.Sqrt(upLengthSquared));
            return side.LengthSquared() <= SingleEpsilon;
        }
    }

    /// <summary>The projection matrix for an aspect ratio (width / height).</summary>
    /// <param name="aspectRatio">The aspect ratio.</param>
    /// <returns>The matrix.</returns>
    public Matrix4x4 GetProjectionMatrix(float aspectRatio)
    {
        float aspect = aspectRatio > 0 ? aspectRatio : 1f;
        return Projection == ProjectionKind.Perspective
            ? Matrix4x4.CreatePerspectiveFieldOfView(FieldOfView, aspect, NearPlane, FarPlane)
            : Matrix4x4.CreateOrthographic(OrthographicHeight * aspect, OrthographicHeight, NearPlane, FarPlane);
    }

    /// <summary>View times projection for an aspect ratio.</summary>
    /// <param name="aspectRatio">The aspect ratio.</param>
    /// <returns>The matrix.</returns>
    public Matrix4x4 GetViewProjectionMatrix(float aspectRatio) => ViewMatrix * GetProjectionMatrix(aspectRatio);

    /// <summary>Projects a world position to pixel coordinates (top-left origin, y down) and depth (0..1).</summary>
    /// <param name="world">The world position.</param>
    /// <param name="width">The target width in pixels.</param>
    /// <param name="height">The target height in pixels.</param>
    /// <returns>x, y in pixels and z the depth; z outside 0..1 means clipped.</returns>
    public Vector3 WorldToScreen(Vector3 world, int width, int height)
    {
        Vector4 clip = Vector4.Transform(new Vector4(world, 1), GetViewProjectionMatrix((float)width / Math.Max(1, height)));
        Vector3 ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
        return new Vector3((ndc.X + 1) * 0.5f * width, (1 - ndc.Y) * 0.5f * height, ndc.Z);
    }

    /// <summary>
    /// Projects a world position onto a target of <paramref name="width" /> x <paramref name="height" /> pixels - for a
    /// label or a marker placed over the scene - and says whether the point is in front of the camera and inside the
    /// view (<see cref="WorldToScreen" /> gives only the position and the depth). The size is the one the scene is drawn
    /// at (its aspect ratio is the projection's); a size of 0 or less counts as 1. There is NO occlusion test: the point
    /// of a thing behind a wall is still "in view".
    /// </summary>
    /// <param name="world">The world position.</param>
    /// <param name="width">The target width in pixels.</param>
    /// <param name="height">The target height in pixels.</param>
    /// <returns>Where the point lands (pixels from the top-left corner, y down), its depth and view distance, and whether it is in front and in view.</returns>
    public ScreenPoint WorldToScreenPoint(Vector3 world, float width, float height)
    {
        float w = PositiveOrOne(width);
        float h = PositiveOrOne(height);
        Vector3 view = Vector3.Transform(world, ViewMatrix);
        Vector4 clip = Vector4.Transform(new Vector4(view, 1f), GetProjectionMatrix(w / h));
        Vector3 ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
        float viewDistance = -view.Z;
        bool inFront = viewDistance > 0f;
        bool inView = inFront && ndc.X >= -1f && ndc.X <= 1f && ndc.Y >= -1f && ndc.Y <= 1f && ndc.Z >= 0f && ndc.Z <= 1f;
        return new ScreenPoint((ndc.X + 1f) * 0.5f * w, (1f - ndc.Y) * 0.5f * h, ndc.Z, viewDistance, inFront, inView);
    }

    /// <summary>
    /// The ray a pixel sees: from the camera through the point (<paramref name="x" />, <paramref name="y" />), in pixels
    /// from the top-left corner of a target of <paramref name="width" /> x <paramref name="height" /> pixels (the inverse
    /// of <see cref="WorldToScreenPoint" />, for picking: <see cref="Ray.NearestBoxHit(System.Collections.Generic.IEnumerable{ValueTuple{Vector3, Vector3, Matrix4x4}})" />).
    /// A perspective camera's ray starts AT the camera's position and spreads with the field of view; an orthographic
    /// camera's rays are parallel to its view direction and start in the plane through the camera's position across that
    /// direction. Either way the direction is a unit vector and a hit's distance is in world units from the camera (a hit
    /// closer than the near plane is not drawn: compare with <see cref="NearPlane" /> if that matters). A degenerate camera
    /// (<see cref="IsDegenerate" />) gives the ray of the identity view, which is what it draws. A size of 0 or less counts
    /// as 1.
    /// </summary>
    /// <param name="x">Pixels from the left edge.</param>
    /// <param name="y">Pixels from the top edge (y down).</param>
    /// <param name="width">The target width in pixels.</param>
    /// <param name="height">The target height in pixels.</param>
    /// <returns>The ray.</returns>
    public Ray ScreenToRay(float x, float y, float width, float height)
    {
        float w = PositiveOrOne(width);
        float h = PositiveOrOne(height);
        float aspect = w / h;
        float ndcX = (2f * x / w) - 1f;
        float ndcY = 1f - (2f * y / h);

        // In view space (looking down -z), matching GetProjectionMatrix exactly.
        Vector3 origin;
        Vector3 direction;
        if (Projection == ProjectionKind.Perspective)
        {
            float tanHalf = MathF.Tan(FieldOfView * 0.5f);
            origin = Vector3.Zero;
            direction = new Vector3(ndcX * tanHalf * aspect, ndcY * tanHalf, -1f);
        }
        else
        {
            float halfHeight = OrthographicHeight / 2f;
            origin = new Vector3(ndcX * halfHeight * aspect, ndcY * halfHeight, 0f);
            direction = -Vector3.UnitZ;
        }

        Matrix4x4.Invert(ViewMatrix, out Matrix4x4 toWorld);
        return new Ray(Vector3.Transform(origin, toWorld), Vector3.TransformNormal(direction, toWorld));
    }

    /// <summary>
    /// The distance from a sphere's centre at which this camera sees the whole sphere of <paramref name="radius" /> on a
    /// view of <paramref name="aspectRatio" /> (width / height; 0 or less counts as 1) - the distance that frames a model of
    /// that bounding radius from ANY direction. Perspective: the sphere just touches the narrower of the vertical and the
    /// horizontal field of view, <c>radius / sin(half angle)</c> (twice the radius for the default 60 degrees on a
    /// landscape view), and at least <c>radius + NearPlane</c> so the near plane never cuts it. Orthographic: the size on
    /// screen does not depend on the distance (it is <see cref="OrthographicHeight" />'s:
    /// <see cref="FitOrthographicHeight" />); the distance is <c>radius + NearPlane</c>, which keeps the sphere in front of
    /// the near plane. Keep <see cref="FarPlane" /> beyond the distance plus the radius.
    /// </summary>
    /// <param name="radius">The sphere's radius (its sign is ignored).</param>
    /// <param name="aspectRatio">The view's aspect ratio.</param>
    /// <returns>The distance.</returns>
    public float FitDistance(float radius, float aspectRatio)
    {
        radius = MathF.Abs(radius);
        float inFront = radius + NearPlane;
        if (Projection != ProjectionKind.Perspective) return inFront;
        float aspect = aspectRatio > 0f ? aspectRatio : 1f;
        float halfVertical = FieldOfView * 0.5f;
        float halfHorizontal = MathF.Atan(MathF.Tan(halfVertical) * aspect);
        float sine = MathF.Sin(MathF.Min(halfVertical, halfHorizontal));
        return sine > SingleEpsilon && float.IsFinite(sine) ? MathF.Max(radius / sine, inFront) : inFront;
    }

    /// <summary>
    /// The <see cref="OrthographicHeight" /> at which an orthographic view of <paramref name="aspectRatio" /> (width /
    /// height; 0 or less counts as 1) shows the whole sphere of <paramref name="radius" />: <c>2 * radius</c>, divided by
    /// the aspect ratio when the view is narrower than it is high.
    /// </summary>
    /// <param name="radius">The sphere's radius (its sign is ignored).</param>
    /// <param name="aspectRatio">The view's aspect ratio.</param>
    /// <returns>The height.</returns>
    public float FitOrthographicHeight(float radius, float aspectRatio)
    {
        float aspect = aspectRatio > 0f ? aspectRatio : 1f;
        return 2f * MathF.Abs(radius) / MathF.Min(aspect, 1f);
    }

    /// <summary>A target dimension, 1 when it is not above 0 (or not a number).</summary>
    private static float PositiveOrOne(float value) => value > 0f ? value : 1f;
}

/// <summary>
/// Where a world position lands on a target (<see cref="Camera.WorldToScreenPoint" />): for a label or a marker over the
/// scene.
/// </summary>
/// <param name="X">Pixels from the target's left edge (meaningful only when <paramref name="InFront" />; outside 0..width when the point is left or right of the view).</param>
/// <param name="Y">Pixels from the target's top edge, y down (meaningful only when <paramref name="InFront" />).</param>
/// <param name="Depth">The depth the point would have in the depth buffer: 0 at the near plane, 1 at the far plane, outside 0..1 when the planes clip it.</param>
/// <param name="ViewDistance">How far in front of the camera the point is, along the view direction, in world units (negative behind the camera): sort labels by it, or scale them with it.</param>
/// <param name="InFront">True when the point is in front of the camera (<paramref name="ViewDistance" /> above 0); a point behind the camera has no place on the target - hide its label.</param>
/// <param name="InView">True when the point is drawn: in front, between the near and the far plane, and inside the target (its edges included). It says nothing about other things in front of it (no depth test).</param>
public readonly record struct ScreenPoint(float X, float Y, float Depth, float ViewDistance, bool InFront, bool InView);

/// <summary>
/// An orbit (turntable) controller: a target point, a distance and two angles. Apply it to a <see cref="Camera" />
/// each frame; drive it from mouse drags, a timer or keys.
/// </summary>
public sealed class OrbitCamera
{
    private float pitch = 0.4f;
    private float distance = 10f;

    /// <summary>The point orbited. Default the origin.</summary>
    public Vector3 Target { get; set; } = Vector3.Zero;

    /// <summary>The angle around the vertical axis, in radians; 0 puts the camera on +Z looking towards -Z.</summary>
    public float Yaw { get; set; }

    /// <summary>The elevation angle in radians, clamped to just short of straight up or down. Default 0.4.</summary>
    public float Pitch
    {
        get => pitch;
        set => pitch = Math.Clamp(value, -MaxPitch, MaxPitch);
    }

    /// <summary>The distance from the target, at least <see cref="MinDistance" />. Default 10.</summary>
    public float Distance
    {
        get => distance;
        set => distance = Math.Max(MinDistance, value);
    }

    /// <summary>The smallest distance allowed. Default 0.01.</summary>
    public float MinDistance { get; set; } = 0.01f;

    /// <summary>The largest pitch magnitude: just under 90 degrees.</summary>
    public static float MaxPitch => (MathF.PI / 2f) - 0.001f;

    /// <summary>The camera position the controller describes.</summary>
    public Vector3 Position => OrbitPosition(Target, Distance, Yaw, Pitch);

    /// <summary>Turns the camera around the target.</summary>
    /// <param name="deltaYaw">Added to <see cref="Yaw" />.</param>
    /// <param name="deltaPitch">Added to <see cref="Pitch" />.</param>
    public void Rotate(float deltaYaw, float deltaPitch)
    {
        Yaw += deltaYaw;
        Pitch += deltaPitch;
    }

    /// <summary>Multiplies the distance (below 1 zooms in).</summary>
    /// <param name="factor">The factor.</param>
    public void Zoom(float factor) => Distance *= factor;

    /// <summary>Points a camera at the target from the orbit position (up = +Y).</summary>
    /// <param name="camera">The camera.</param>
    public void Apply(Camera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        camera.Target = Target;
        camera.Position = Position;
        camera.Up = Vector3.UnitY;
    }

    /// <summary>The position on a sphere around a target: <c>target + distance * (cos p sin y, sin p, cos p cos y)</c>.</summary>
    /// <param name="target">The centre.</param>
    /// <param name="distance">The radius.</param>
    /// <param name="yaw">The angle around +Y in radians (0 = on +Z).</param>
    /// <param name="pitch">The elevation in radians.</param>
    /// <returns>The position.</returns>
    public static Vector3 OrbitPosition(Vector3 target, float distance, float yaw, float pitch) =>
        target + (distance * new Vector3(MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch), MathF.Cos(pitch) * MathF.Cos(yaw)));
}
