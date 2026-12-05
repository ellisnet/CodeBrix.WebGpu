using System;
using System.Numerics;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>Camera and orbit maths (no GPU).</summary>
public class CameraTests
{
    private static void ShouldBeNear(Vector3 actual, Vector3 expected) =>
        Vector3.Distance(actual, expected).Should().BeLessThan(1e-4f, "expected " + expected + " but was " + actual);

    [Fact]
    public void OrbitPosition_follows_yaw_and_pitch()
    {
        //Arrange
        Vector3 target = new Vector3(1, 2, 3);

        //Act
        Vector3 front = OrbitCamera.OrbitPosition(target, 10, 0, 0);
        Vector3 right = OrbitCamera.OrbitPosition(target, 10, MathF.PI / 2, 0);
        Vector3 above = OrbitCamera.OrbitPosition(target, 10, 0, MathF.PI / 2);

        //Assert
        ShouldBeNear(front, new Vector3(1, 2, 13));
        ShouldBeNear(right, new Vector3(11, 2, 3));
        ShouldBeNear(above, new Vector3(1, 12, 3));
    }

    [Fact]
    public void OrbitCamera_clamps_pitch_and_distance_and_applies_to_a_camera()
    {
        //Arrange
        OrbitCamera orbit = new OrbitCamera { Target = Vector3.Zero, Distance = 5 };
        Camera camera = new Camera();

        //Act
        orbit.Rotate(MathF.PI, 10f);
        orbit.Zoom(0.5f);
        orbit.Distance = -3;
        orbit.Distance = 2;
        orbit.Apply(camera);

        //Assert
        orbit.Pitch.Should().Be(OrbitCamera.MaxPitch);
        orbit.Yaw.Should().BeApproximately(MathF.PI, 1e-6f);
        camera.Target.Should().Be(Vector3.Zero);
        Vector3.Distance(camera.Position, Vector3.Zero).Should().BeApproximately(2f, 1e-4f);
        camera.Position.Y.Should().BeGreaterThan(1.99f);
    }

    [Fact]
    public void WorldToScreen_puts_the_target_in_the_middle_and_depth_in_0_to_1()
    {
        //Arrange
        Camera camera = new Camera { Position = new Vector3(0, 0, 5), Target = Vector3.Zero, NearPlane = 1, FarPlane = 100 };

        //Act
        Vector3 center = camera.WorldToScreen(Vector3.Zero, 200, 100);
        Vector3 near = camera.WorldToScreen(new Vector3(0, 0, 3.999f), 200, 100);
        Vector3 up = camera.WorldToScreen(new Vector3(0, 1, 0), 200, 100);

        //Assert
        center.X.Should().BeApproximately(100f, 1e-3f);
        center.Y.Should().BeApproximately(50f, 1e-3f);
        center.Z.Should().BeInRange(0f, 1f);
        near.Z.Should().BeLessThan(center.Z);
        near.Z.Should().BeGreaterThanOrEqualTo(-1e-4f);
        up.Y.Should().BeLessThan(50f);
    }

    [Fact]
    public void Orthographic_projection_keeps_sizes_regardless_of_distance()
    {
        //Arrange
        Camera camera = new Camera { Projection = ProjectionKind.Orthographic, OrthographicHeight = 4, Position = new Vector3(0, 0, 10) };

        //Act
        Vector3 near = camera.WorldToScreen(new Vector3(1, 1, 5), 100, 100);
        Vector3 far = camera.WorldToScreen(new Vector3(1, 1, -5), 100, 100);

        //Assert
        near.X.Should().BeApproximately(75f, 1e-3f);
        far.X.Should().BeApproximately(75f, 1e-3f);
        near.Y.Should().BeApproximately(25f, 1e-3f);
    }

    [Fact]
    public void ViewMatrix_is_the_identity_for_a_degenerate_camera()
    {
        //Arrange
        Camera atTarget = new Camera { Position = Vector3.Zero };
        Camera straightDown = new Camera { Position = new Vector3(0, 5, 0) };
        Camera noUp = new Camera { Up = Vector3.Zero };

        //Assert
        atTarget.IsDegenerate.Should().BeTrue();
        atTarget.ViewMatrix.Should().Be(Matrix4x4.Identity);
        atTarget.Forward.Should().Be(Vector3.Zero);
        straightDown.IsDegenerate.Should().BeTrue();
        straightDown.ViewMatrix.Should().Be(Matrix4x4.Identity);
        ShouldBeNear(straightDown.Forward, -Vector3.UnitY);
        noUp.ViewMatrix.Should().Be(Matrix4x4.Identity);
        float.IsNaN(atTarget.GetViewProjectionMatrix(1.5f).M11).Should().BeFalse();
    }

    [Fact]
    public void ViewMatrix_of_a_valid_camera_is_CreateLookAt_exactly()
    {
        //Arrange
        Camera camera = new Camera { Position = new Vector3(3, 2, 4), Target = new Vector3(0.5f, 0, -1), Up = new Vector3(0, 2, 0) };

        //Assert
        camera.IsDegenerate.Should().BeFalse();
        camera.ViewMatrix.Should().Be(Matrix4x4.CreateLookAt(camera.Position, camera.Target, camera.Up));
        camera.Forward.Should().Be(Vector3.Normalize(camera.Target - camera.Position));
    }

    private static bool Close(float a, float b) => MathF.Abs(a - b) < 1e-3f;

    private static Camera SeenCamera(ProjectionKind projection) => new Camera { Position = new Vector3(3, 4, 8), Target = new Vector3(0.5f, 0, -1), Projection = projection, NearPlane = 0.5f, FarPlane = 50f };

    [Fact]
    public void WorldToScreenPoint_agrees_with_WorldToScreen_in_pixels()
    {
        //Arrange
        Camera camera = SeenCamera(ProjectionKind.Perspective);
        Vector3 point = new Vector3(1, 0.5f, 0);

        //Act
        Vector3 screen = camera.WorldToScreen(point, 800, 400);
        ScreenPoint projected = camera.WorldToScreenPoint(point, 800, 400);
        ScreenPoint target = camera.WorldToScreenPoint(camera.Target, 800, 400);
        ScreenPoint tiny = camera.WorldToScreenPoint(camera.Target, 0, 0);

        //Assert - a target of 0 x 0 counts as 1 x 1 (no division by zero)
        (Close(projected.X, screen.X) && Close(projected.Y, screen.Y) && Close(projected.Depth, screen.Z)).Should().BeTrue();
        (projected.InFront && projected.InView).Should().BeTrue();
        (Close(target.X, 400) && Close(target.Y, 200)).Should().BeTrue();
        target.ViewDistance.Should().BeApproximately((camera.Target - camera.Position).Length(), 1e-3f);
        (Close(tiny.X, 0.5f) && Close(tiny.Y, 0.5f)).Should().BeTrue();
    }

    [Fact]
    public void WorldToScreenPoint_says_behind_outside_and_clipped()
    {
        //Arrange - at z = 5, looking down -z
        Camera camera = new Camera { NearPlane = 1f, FarPlane = 20f };

        //Act
        ScreenPoint behind = camera.WorldToScreenPoint(new Vector3(0, 0, 9), 400, 300);
        ScreenPoint left = camera.WorldToScreenPoint(new Vector3(-50, 0, 0), 400, 300);
        ScreenPoint tooNear = camera.WorldToScreenPoint(new Vector3(0, 0, 4.5f), 400, 300);
        ScreenPoint tooFar = camera.WorldToScreenPoint(new Vector3(0, 0, -30), 400, 300);

        //Assert
        (behind.InFront || behind.InView).Should().BeFalse();
        behind.ViewDistance.Should().BeApproximately(-4f, 1e-3f);
        (left.InFront && !left.InView && left.X < 0f).Should().BeTrue();
        (tooNear.InFront && !tooNear.InView && tooNear.Depth < 0f).Should().BeTrue("closer than the near plane");
        (tooFar.InFront && !tooFar.InView && tooFar.Depth > 1f).Should().BeTrue();
        camera.WorldToScreenPoint(Vector3.Zero, 400, 300).InView.Should().BeTrue();
    }

    [Fact]
    public void ScreenToRay_goes_back_through_the_projected_point()
    {
        foreach (ProjectionKind projection in new[] { ProjectionKind.Perspective, ProjectionKind.Orthographic })
        {
            //Arrange
            Camera camera = SeenCamera(projection);
            foreach (Vector3 point in new[] { new Vector3(1, 0.5f, 0), new Vector3(-2, 1.5f, -3), camera.Target })
            {
                //Act
                ScreenPoint projected = camera.WorldToScreenPoint(point, 640, 360);
                Ray ray = camera.ScreenToRay(projected.X, projected.Y, 640, 360);
                float along = Vector3.Dot(point - ray.Origin, ray.Direction);

                //Assert - the point lies on the ray, at its distance along it
                ray.Direction.Length().Should().BeApproximately(1f, 1e-5f);
                along.Should().BeGreaterThan(0f, projection.ToString());
                Vector3.Distance(ray.At(along), point).Should().BeLessThan(1e-3f, projection + " " + point);
            }
        }

        // The perspective ray starts at the camera; the middle of the view looks at the target.
        Camera perspective = SeenCamera(ProjectionKind.Perspective);
        Ray middle = perspective.ScreenToRay(320, 180, 640, 360);
        Vector3.Distance(middle.Origin, perspective.Position).Should().BeLessThan(1e-4f);
        Vector3.Distance(middle.Direction, perspective.Forward).Should().BeLessThan(1e-5f);

        // Orthographic rays are parallel to the view direction and start in the camera's plane.
        Camera ortho = SeenCamera(ProjectionKind.Orthographic);
        Ray corner = ortho.ScreenToRay(0, 0, 640, 360);
        Vector3.Distance(corner.Direction, ortho.Forward).Should().BeLessThan(1e-5f);
        MathF.Abs(Vector3.Dot(corner.Origin - ortho.Position, ortho.Forward)).Should().BeLessThan(1e-4f);
        Vector3.Distance(corner.Origin, ortho.Position).Should().BeGreaterThan(1f);
    }

    [Fact]
    public void ScreenToRay_picks_the_box_under_the_pointer()
    {
        //Arrange - at z = 5 looking at the origin
        Camera camera = new Camera();
        Vector3 min = new Vector3(-0.5f);
        Vector3 max = new Vector3(0.5f);
        (Vector3, Vector3, Matrix4x4)[] boxes = { (min, max, Matrix4x4.CreateTranslation(-1.5f, 0, 0)), (min, max, Matrix4x4.CreateTranslation(1.5f, 0, 0)) };
        ScreenPoint overRight = camera.WorldToScreenPoint(new Vector3(1.5f, 0, 0.5f), 500, 500);

        //Act
        (int Index, float Distance)? hit = camera.ScreenToRay(overRight.X, overRight.Y, 500, 500).NearestBoxHit(boxes);
        (int Index, float Distance)? between = camera.ScreenToRay(250, 250, 500, 500).NearestBoxHit(boxes);

        //Assert
        hit.HasValue.Should().BeTrue();
        hit.Value.Index.Should().Be(1);
        hit.Value.Distance.Should().BeApproximately(Vector3.Distance(new Vector3(1.5f, 0, 0.5f), camera.Position), 1e-3f);
        between.HasValue.Should().BeFalse();
    }

    [Fact]
    public void FitDistance_frames_a_sphere_in_the_narrower_field_of_view()
    {
        //Arrange - 60 degrees vertically
        Camera camera = new Camera();
        float half = MathF.Atan(MathF.Tan(MathF.PI / 6f) * 0.5f);

        //Act
        float landscape = camera.FitDistance(1f, 2f);
        float square = camera.FitDistance(1f, 1f);
        float portrait = camera.FitDistance(1f, 0.5f);
        float nothing = camera.FitDistance(0f, 1f);
        Camera fitted = new Camera { Position = new Vector3(0, 0, square) };
        Vector3 top = new Vector3(0, 1f / MathF.Cos(MathF.PI / 6f), 0); // where the tangent line crosses y
        Camera ortho = new Camera { Projection = ProjectionKind.Orthographic };

        //Assert - landscape: the vertical angle decides; portrait 1:2: the horizontal half angle; never closer than the near plane
        landscape.Should().BeApproximately(2f, 1e-3f);
        square.Should().BeApproximately(2f, 1e-3f);
        portrait.Should().BeApproximately(1f / MathF.Sin(half), 1e-3f);
        nothing.Should().BeApproximately(camera.NearPlane, 1e-3f);
        fitted.WorldToScreenPoint(top, 100, 100).Y.Should().BeApproximately(0f, 1e-3f, "at the fitted distance the sphere's top touches the top edge");
        ortho.FitDistance(2f, 1f).Should().BeApproximately(2f + ortho.NearPlane, 1e-3f);
        ortho.FitOrthographicHeight(2f, 0f).Should().BeApproximately(4f, 1e-6f, "an aspect of 0 counts as 1");
        ortho.FitOrthographicHeight(2f, 0.5f).Should().BeApproximately(8f, 1e-6f, "narrower than high: divided by the aspect");
    }
}
