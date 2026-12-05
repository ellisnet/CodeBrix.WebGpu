using System;
using System.Numerics;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The orbit controller driven by plain values (host tests ported from the WebPlatform graphics crate's
/// orbit_controller.rs; its browser-input cases - modifier keys, cancelled pointers, hover moves - belong to the
/// application's toolkit here and are not ported).
/// </summary>
public class OrbitControllerTests
{
    private static Camera Orthographic() => new Camera { Projection = ProjectionKind.Orthographic };

    private static bool Drag(OrbitController controller, int id, float x, float y, OrbitDragMode mode = OrbitDragMode.Orbit) => controller.PointerMove(id, new Vector2(x, y), mode);

    [Fact]
    public void UpdateToTime_auto_orbits_with_the_frame_time_until_a_drag()
    {
        //Arrange
        OrbitController controller = new OrbitController();

        //Act and Assert
        controller.UpdateToTime(10.0);
        controller.Orbit.Yaw.Should().BeApproximately(0.7f + 1.8f, 1e-5f);
        controller.UpdateToTime(10.0);
        controller.Orbit.Yaw.Should().BeApproximately(2.5f, 1e-5f, "a paused clock stands still");
        controller.PointerDown(1, new Vector2(100, 100));
        Drag(controller, 1, 110, 100).Should().BeTrue();
        controller.IsAutoOrbiting.Should().BeFalse();
        float yaw = controller.Orbit.Yaw;
        controller.UpdateToTime(20.0);
        controller.Orbit.Yaw.Should().Be(yaw, "after a drag the time no longer turns it");
        controller.SetAutoOrbit(true);
        controller.UpdateToTime(20.0);
        controller.Orbit.Yaw.Should().BeApproximately(yaw, 1e-5f, "it goes on from where it is");
        controller.UpdateToTime(21.0);
        controller.Orbit.Yaw.Should().BeApproximately(yaw + 0.18f, 1e-5f);
    }

    [Fact]
    public void Update_advances_the_clock_by_the_delta()
    {
        //Arrange
        OrbitController controller = new OrbitController();

        //Act
        controller.Update(4f);
        controller.Update(6f);

        //Assert
        controller.Time.Should().BeApproximately(10.0, 1e-9);
        controller.Orbit.Yaw.Should().BeApproximately(0.7f + 1.8f, 1e-5f);
    }

    [Fact]
    public void DragBy_to_the_right_swings_the_scene_right_and_down_raises_the_camera()
    {
        //Arrange
        OrbitController controller = new OrbitController();
        controller.UpdateToTime(0.0);
        float yaw = controller.Orbit.Yaw;
        float pitch = controller.Orbit.Pitch;
        Camera camera = new Camera();
        controller.Apply(camera);
        Vector3 before = camera.Position;

        //Act
        controller.DragBy(new Vector2(50, 0));
        controller.Apply(camera);
        float yawAfter = controller.Orbit.Yaw;
        controller.DragBy(new Vector2(0, 20));

        //Assert - the yaw falls (the camera moves the opposite way); seen from the target, the camera went clockwise
        yawAfter.Should().BeApproximately(yaw - (50f * 0.008f), 1e-5f);
        ((before.X * camera.Position.Z) - (before.Z * camera.Position.X)).Should().BeGreaterThan(0f);
        controller.Orbit.Pitch.Should().BeApproximately(pitch + (20f * 0.006f), 1e-5f);
    }

    [Fact]
    public void DragBy_keeps_the_pitch_within_the_limits()
    {
        //Arrange
        OrbitController controller = new OrbitController();

        //Act and Assert
        controller.DragBy(new Vector2(0, 10_000));
        controller.Orbit.Pitch.Should().Be(1.35f);
        controller.DragBy(new Vector2(0, -20_000));
        controller.Orbit.Pitch.Should().Be(0.05f);
    }

    [Fact]
    public void negative_pitch_limits_let_the_camera_look_up_from_below()
    {
        //Arrange
        OrbitLimits limits = new OrbitLimits(-0.8f, -0.1f, 1f, 5f);

        //Act
        OrbitController controller = new OrbitController(new OrbitCamera(), limits);
        Camera camera = new Camera();
        controller.Apply(camera);

        //Assert - the default orbit (pitch 0.4, distance 10) is brought within them at once
        controller.Limits.Should().Be(limits);
        (controller.Orbit.Pitch, controller.Orbit.Distance).Should().Be((-0.1f, 5f));
        camera.Position.Y.Should().BeLessThan(0f, "below the target");
        controller.DragBy(new Vector2(0, -100));
        controller.Orbit.Pitch.Should().BeApproximately(-0.1f - (100f * 0.006f), 1e-5f, "a drag up lowers it further");
        controller.DragBy(new Vector2(0, -10_000));
        controller.Orbit.Pitch.Should().Be(-0.8f);
        controller.DragBy(new Vector2(0, 20_000));
        controller.Orbit.Pitch.Should().Be(-0.1f);

        // Limits beyond straight down are still held to the orbit's own maximum.
        OrbitController steep = new OrbitController(new OrbitCamera(), limits with { MinPitch = -3f, MaxPitch = -2f });
        steep.Orbit.Pitch.Should().Be(-OrbitCamera.MaxPitch);
    }

    [Fact]
    public void Wheel_zooms_within_the_limits()
    {
        //Arrange
        OrbitController controller = new OrbitController();

        //Act and Assert
        controller.Orbit.Distance.Should().Be(10f);
        controller.Wheel(120f).Should().BeTrue();
        controller.Orbit.Distance.Should().BeApproximately(11f, 1e-5f, "towards the user: out");
        controller.Wheel(-120f);
        controller.Orbit.Distance.Should().BeApproximately(9.9f, 1e-4f, "away from the user: in");
        for (int step = 0; step < 100; step++) controller.Wheel(120f);
        controller.Orbit.Distance.Should().Be(30f);
        for (int step = 0; step < 100; step++) controller.Wheel(-120f);
        controller.Orbit.Distance.Should().Be(3f);
        controller.Wheel(0f).Should().BeFalse();
        controller.Zoom(0f).Should().BeFalse();
        controller.Zoom(2f).Should().BeTrue();
        controller.Orbit.Distance.Should().Be(6f);
    }

    [Fact]
    public void a_pinch_without_panning_zooms_and_does_not_orbit()
    {
        //Arrange
        OrbitController controller = new OrbitController { PanEnabled = false };
        controller.UpdateToTime(0.0);
        float yaw = controller.Orbit.Yaw;
        controller.PointerDown(1, new Vector2(100, 100));
        controller.PointerDown(2, new Vector2(200, 100));

        //Act and Assert - spread from 100 to 200 pixels: half the distance
        controller.PressedPointerCount.Should().Be(2);
        Drag(controller, 2, 300, 100).Should().BeTrue();
        controller.Orbit.Distance.Should().BeApproximately(5f, 1e-4f);
        controller.Orbit.Yaw.Should().Be(yaw);
        controller.Orbit.Target.Should().Be(Vector3.Zero);
        controller.IsAutoOrbiting.Should().BeTrue();

        // Pinched together: farther, up to the limit.
        Drag(controller, 2, 100.5f, 100);
        controller.Orbit.Distance.Should().Be(30f);
        controller.PointerUp(2);
        controller.PressedPointerCount.Should().Be(1);
        Drag(controller, 1, 90, 100).Should().BeTrue("one finger left: it orbits again");
    }

    [Fact]
    public void two_fingers_pan_by_their_midpoint_while_the_spread_zooms()
    {
        //Arrange
        OrbitController controller = new OrbitController();
        controller.UpdateToTime(0.0);
        float yaw = controller.Orbit.Yaw;
        controller.PointerDown(1, new Vector2(100, 100));
        controller.PointerDown(2, new Vector2(200, 100));

        //Act and Assert - both fingers move down 40 pixels, one after the other: the spread stays, no zoom
        Drag(controller, 1, 100, 140).Should().BeTrue();
        Drag(controller, 2, 200, 140).Should().BeTrue();
        controller.Orbit.Distance.Should().BeApproximately(10f, 1e-4f);
        controller.Orbit.Target.Y.Should().BeGreaterThan(0f, "content down: the target goes up");
        controller.Orbit.Yaw.Should().Be(yaw, "no orbit");
        controller.IsAutoOrbiting.Should().BeFalse("a pan stops the auto-orbit");

        // A spread with a moving midpoint does both.
        Vector3 target = controller.Orbit.Target;
        Drag(controller, 2, 300, 140).Should().BeTrue();
        controller.Orbit.Distance.Should().BeApproximately(5f, 1e-4f);
        controller.Orbit.Target.Should().NotBe(target);
    }

    [Fact]
    public void Pinch_with_plain_values_zooms_by_the_spread_and_pans_by_the_midpoint()
    {
        //Arrange
        OrbitController controller = new OrbitController();

        //Act
        bool changed = controller.Pinch(100f, 200f, new Vector2(0, 20));

        //Assert
        changed.Should().BeTrue();
        controller.Orbit.Distance.Should().BeApproximately(5f, 1e-4f);
        controller.Orbit.Target.Y.Should().BeGreaterThan(0f);
        controller.Pinch(0.005f, 200f).Should().BeFalse("a spread below 0.01 pixel is ignored");
    }

    [Fact]
    public void panning_drags_move_the_content_exactly_with_the_pointer()
    {
        foreach ((ProjectionKind projection, float height) in new[] { (ProjectionKind.Perspective, 480f), (ProjectionKind.Orthographic, 300f) })
        {
            //Arrange
            OrbitController controller = new OrbitController();
            controller.UpdateToTime(3.0);
            Camera camera = new Camera { Projection = projection };
            controller.Apply(camera);
            controller.SetViewport(camera, height);
            (float Yaw, float Pitch, float Distance) orbit = (controller.Orbit.Yaw, controller.Orbit.Pitch, controller.Orbit.Distance);
            Vector3 anchor = controller.Orbit.Target;
            float width = height * 1.5f;
            ScreenPoint before = camera.WorldToScreenPoint(anchor, width, height);

            //Act - a point at the target's depth: the old target itself
            controller.PointerDown(7, new Vector2(100, 100));
            bool changed = Drag(controller, 7, 130, 80, OrbitDragMode.Pan);
            controller.Apply(camera);
            ScreenPoint after = camera.WorldToScreenPoint(anchor, width, height);

            //Assert
            changed.Should().BeTrue();
            (after.X - before.X).Should().BeApproximately(30f, 1e-2f, projection.ToString());
            (after.Y - before.Y).Should().BeApproximately(-20f, 1e-2f, projection.ToString());
            (controller.Orbit.Yaw, controller.Orbit.Pitch, controller.Orbit.Distance).Should().Be(orbit, "a pan does not orbit or zoom");
            controller.IsAutoOrbiting.Should().BeFalse();
        }
    }

    [Fact]
    public void the_drag_mode_changed_mid_drag_switches_without_a_jump()
    {
        //Arrange
        OrbitController controller = new OrbitController();
        controller.UpdateToTime(0.0);
        controller.PointerDown(1, new Vector2(100, 100));
        Drag(controller, 1, 110, 100);
        float yaw = controller.Orbit.Yaw;

        //Act and Assert - the mode turns to pan at a move without movement: nothing happens
        Drag(controller, 1, 110, 100, OrbitDragMode.Pan);
        controller.Orbit.Target.Should().Be(Vector3.Zero, "no move, no jump");
        Drag(controller, 1, 120, 100, OrbitDragMode.Pan);
        controller.Orbit.Yaw.Should().Be(yaw, "it pans now");
        Vector3 target = controller.Orbit.Target;
        target.Should().NotBe(Vector3.Zero);

        // Back to orbiting, then panning again during the same drag.
        Drag(controller, 1, 130, 100);
        controller.Orbit.Yaw.Should().NotBe(yaw, "it orbits again");
        controller.Orbit.Target.Should().Be(target);
        yaw = controller.Orbit.Yaw;
        Drag(controller, 1, 140, 100, OrbitDragMode.Pan);
        controller.Orbit.Yaw.Should().Be(yaw);
        controller.Orbit.Target.Should().NotBe(target);
    }

    [Fact]
    public void with_panning_off_every_drag_orbits()
    {
        //Arrange
        OrbitController controller = new OrbitController { PanEnabled = false };
        float yaw = controller.Orbit.Yaw;

        //Act
        controller.DragBy(new Vector2(10, 0), OrbitDragMode.Pan);
        bool panned = controller.Pan(new Vector2(10, 0));

        //Assert
        controller.Orbit.Yaw.Should().NotBe(yaw);
        controller.Orbit.Target.Should().Be(Vector3.Zero);
        panned.Should().BeFalse();
    }

    [Fact]
    public void PanBounds_hold_the_target()
    {
        //Arrange
        OrbitController controller = new OrbitController { PanBounds = (new Vector3(-1, -1, -1), new Vector3(1, 2, 1)) };

        //Act
        controller.Pan(new Vector2(-100_000, 100_000));
        Vector3 target = controller.Orbit.Target;
        controller.PanBounds = null;
        controller.Pan(new Vector2(-100_000, 100_000));

        //Assert
        (target.X >= -1f && target.Y >= -1f && target.Z >= -1f && target.X <= 1f && target.Y <= 2f && target.Z <= 1f).Should().BeTrue(target.ToString());
        target.Y.Should().Be(2f);
        controller.Orbit.Target.Y.Should().BeGreaterThan(2f, "no bounds: anywhere");
    }

    [Fact]
    public void FrameBox_aims_at_the_box_and_scales_the_limits_to_it()
    {
        //Arrange - half-diagonal sqrt(4 + 2.25 + 4) = 3.2016
        OrbitController controller = new OrbitController();
        Camera camera = new Camera();
        Vector3 min = new Vector3(8, 0, -2);
        Vector3 max = new Vector3(12, 3, 2);
        float radius = ((max - min) * 0.5f).Length();
        float distance = camera.FitDistance(radius, 16f / 9f);

        //Act
        bool framed = controller.FrameBox(max, min, camera, 16f / 9f);

        //Assert - corners in either order; the pitch limits are kept
        framed.Should().BeTrue();
        distance.Should().BeApproximately(2f * radius, 1e-4f);
        controller.Orbit.Target.Should().Be(new Vector3(10, 1.5f, 0));
        controller.Orbit.Distance.Should().BeApproximately(distance, 1e-4f);
        controller.Limits.MinDistance.Should().BeApproximately(0.3f * distance, 1e-4f);
        controller.Limits.MaxDistance.Should().BeApproximately(3f * distance, 1e-4f);
        controller.PanBounds.Should().Be((min, max));
        (controller.Limits.MinPitch, controller.Limits.MaxPitch).Should().Be((0.05f, 1.35f));

        // Every corner is in view from the framed position, whatever the yaw.
        foreach (float yaw in new[] { 0f, 1f, 2.5f, 4f })
        {
            controller.Orbit.Yaw = yaw;
            Camera seen = new Camera();
            controller.Apply(seen);
            foreach (Vector3 corner in new[] { min, max, new Vector3(min.X, max.Y, min.Z), new Vector3(max.X, min.Y, max.Z) })
            {
                seen.WorldToScreenPoint(corner, 1600, 900).InView.Should().BeTrue("yaw " + yaw + ": " + corner);
            }
        }
    }

    [Fact]
    public void FrameBox_handles_tiny_boxes_refuses_non_finite_ones_and_fits_orthographic_cameras()
    {
        //Arrange
        OrbitController controller = new OrbitController();
        Camera camera = new Camera();
        Vector3 min = new Vector3(8, 0, -2);
        Vector3 max = new Vector3(12, 3, 2);
        float radius = ((max - min) * 0.5f).Length();

        //Act and Assert - a tiny model is framed just beyond the near plane
        controller.FrameBox(Vector3.Zero, new Vector3(0.001f), camera, 1f).Should().BeTrue();
        controller.Orbit.Distance.Should().BeApproximately((0.001f * MathF.Sqrt(3f) * 0.5f) + 0.1f, 1e-5f);

        // One below the orbit's own floor of 0.01 lowers that floor.
        Camera closeUp = new Camera { NearPlane = 0.0001f };
        controller.FrameBox(Vector3.Zero, new Vector3(0.001f), closeUp, 1f).Should().BeTrue();
        controller.Limits.MinDistance.Should().BeLessThan(0.01f);
        controller.Orbit.MinDistance.Should().BeApproximately(controller.Limits.MinDistance, 1e-7f);
        controller.Orbit.Distance.Should().BeApproximately(0.001f * MathF.Sqrt(3f), 1e-5f);

        // A non-finite box is refused and changes nothing.
        (Vector3 Target, float Distance, float MinDistance, OrbitLimits Limits, (Vector3, Vector3)? Bounds) before = (controller.Orbit.Target, controller.Orbit.Distance, controller.Orbit.MinDistance, controller.Limits, controller.PanBounds);
        controller.FrameBox(Vector3.Zero, new Vector3(float.PositiveInfinity), camera, 1f).Should().BeFalse();
        (controller.Orbit.Target, controller.Orbit.Distance, controller.Orbit.MinDistance, controller.Limits, controller.PanBounds).Should().Be(before);

        // Orthographic: the nearest limit keeps the box in front of the near plane.
        Camera ortho = new Camera { Projection = ProjectionKind.Orthographic };
        controller.FrameBox(min, max, ortho, 1f);
        controller.Limits.MinDistance.Should().BeApproximately(radius + ortho.NearPlane, 1e-4f);
    }

    [Fact]
    public void an_orthographic_wheel_zoom_scales_the_view_height_within_the_distance_limits()
    {
        //Arrange - distance 10, limits 3..30, height 10
        OrbitController controller = new OrbitController();
        Camera camera = Orthographic();

        //Act and Assert
        controller.Apply(camera);
        camera.OrthographicHeight.Should().Be(10f, "the first Apply takes the ratio: no jump");
        controller.Wheel(120f);
        controller.Apply(camera);
        camera.OrthographicHeight.Should().BeApproximately(11f, 1e-4f, "out: the view grows by the distance's factor");
        controller.Wheel(-120f);
        controller.Apply(camera);
        camera.OrthographicHeight.Should().BeApproximately(9.9f, 1e-4f);
        for (int step = 0; step < 100; step++) controller.Wheel(120f);
        controller.Apply(camera);
        camera.OrthographicHeight.Should().BeApproximately(30f, 1e-3f, "held by the maximum distance");
        for (int step = 0; step < 100; step++) controller.Wheel(-120f);
        controller.Apply(camera);
        camera.OrthographicHeight.Should().BeApproximately(3f, 1e-4f, "held by the minimum distance");
        Vector3.Distance(camera.Position, camera.Target).Should().BeApproximately(3f, 1e-4f, "the camera still moves with the distance");
    }

    [Fact]
    public void an_orthographic_pinch_scales_the_view_height()
    {
        //Arrange
        OrbitController controller = new OrbitController { PanEnabled = false };
        Camera camera = Orthographic();
        camera.OrthographicHeight = 6f;
        controller.Apply(camera);
        controller.PointerDown(1, new Vector2(100, 100));
        controller.PointerDown(2, new Vector2(200, 100));

        //Act and Assert - spread doubled: half; pinched together: up to the limit (distance 30)
        Drag(controller, 2, 300, 100);
        controller.Apply(camera);
        camera.OrthographicHeight.Should().BeApproximately(3f, 1e-4f);
        Drag(controller, 2, 100.5f, 100);
        controller.Apply(camera);
        camera.OrthographicHeight.Should().BeApproximately(18f, 1e-3f);
    }

    [Fact]
    public void the_application_s_own_orthographic_height_wins_and_the_zoom_goes_on_from_it()
    {
        //Arrange
        OrbitController controller = new OrbitController();
        Camera camera = Orthographic();
        controller.Apply(camera);

        //Act and Assert
        camera.OrthographicHeight = 4f;
        controller.Apply(camera);
        camera.OrthographicHeight.Should().Be(4f);
        controller.Wheel(120f);
        controller.Apply(camera);
        camera.OrthographicHeight.Should().BeApproximately(4.4f, 1e-4f);

        // Switching to perspective and back keeps the zoom made meanwhile.
        camera.Projection = ProjectionKind.Perspective;
        controller.Wheel(120f);
        controller.Apply(camera);
        camera.OrthographicHeight.Should().BeApproximately(4.4f, 1e-4f, "a perspective Apply leaves the height alone");
        camera.Projection = ProjectionKind.Orthographic;
        controller.Apply(camera);
        camera.OrthographicHeight.Should().BeApproximately(4.84f, 1e-4f);
    }

    [Fact]
    public void Apply_on_a_perspective_camera_is_exactly_OrbitCamera_Apply()
    {
        //Arrange
        OrbitController controller = new OrbitController();
        Camera camera = new Camera { OrthographicHeight = 7f };
        Camera expected = new Camera { OrthographicHeight = 7f };
        controller.UpdateToTime(2.0);
        controller.Wheel(120f);

        //Act
        controller.Apply(camera);
        controller.Orbit.Apply(expected);

        //Assert
        (camera.Position, camera.Target, camera.Up, camera.OrthographicHeight).Should().Be((expected.Position, expected.Target, expected.Up, expected.OrthographicHeight));
    }

    [Fact]
    public void a_pan_after_an_orthographic_zoom_still_follows_the_pointer()
    {
        //Arrange
        OrbitController controller = new OrbitController();
        Camera camera = Orthographic();
        controller.Apply(camera);
        controller.SetViewport(camera, 400f);

        // Zoom in twice and out once; no SetViewport since.
        controller.Wheel(-120f);
        controller.Wheel(-120f);
        controller.Wheel(120f);
        controller.Apply(camera);
        Vector3 anchor = controller.Orbit.Target;
        ScreenPoint before = camera.WorldToScreenPoint(anchor, 600, 400);

        //Act
        bool panned = controller.DragBy(new Vector2(40, 25), OrbitDragMode.Pan);
        controller.Apply(camera);
        ScreenPoint after = camera.WorldToScreenPoint(anchor, 600, 400);

        //Assert
        camera.OrthographicHeight.Should().BeApproximately(10f * 0.81f * 1.1f, 1e-4f);
        panned.Should().BeTrue();
        (after.X - before.X).Should().BeApproximately(40f, 1e-2f);
        (after.Y - before.Y).Should().BeApproximately(25f, 1e-2f);
    }

    [Fact]
    public void FrameBox_fits_a_box_for_an_orthographic_camera()
    {
        //Arrange
        OrbitController controller = new OrbitController();
        Vector3 min = new Vector3(-3, 0, -1);
        Vector3 max = new Vector3(5, 2, 1);
        float radius = ((max - min) * 0.5f).Length();
        foreach (float aspect in new[] { 16f / 9f, 0.5f })
        {
            Camera camera = Orthographic();
            camera.OrthographicHeight = 1f;

            //Act
            controller.FrameBox(min, max, camera, aspect).Should().BeTrue();
            controller.Apply(camera);
            float distance = (radius + camera.NearPlane) / 0.3f;

            //Assert - the framing height, not the camera's own
            camera.OrthographicHeight.Should().BeApproximately(2f * radius / MathF.Min(aspect, 1f), 1e-4f);
            controller.Orbit.Distance.Should().BeApproximately(distance, 1e-3f);
            controller.Limits.MinDistance.Should().BeApproximately(radius + camera.NearPlane, 1e-4f);
            controller.Limits.MaxDistance.Should().BeApproximately(3f * distance, 1e-3f);
            float width = aspect * 500f;
            foreach (float yaw in new[] { 0f, 1.3f, 3f })
            {
                controller.Orbit.Yaw = yaw;
                controller.Apply(camera);
                foreach (Vector3 corner in new[] { min, max, new Vector3(min.X, max.Y, max.Z), new Vector3(max.X, min.Y, min.Z) })
                {
                    camera.WorldToScreenPoint(corner, width, 500f).InView.Should().BeTrue("aspect " + aspect + " yaw " + yaw + ": " + corner);
                }
            }

            // Zoomed fully in: the height is the framing height times 0.3, and the box is still in front of the near plane.
            for (int step = 0; step < 100; step++) controller.Wheel(-120f);
            controller.Apply(camera);
            camera.OrthographicHeight.Should().BeApproximately(0.3f * 2f * radius / MathF.Min(aspect, 1f), 1e-3f);
            foreach (Vector3 corner in new[] { min, max }) camera.WorldToScreenPoint(corner, width, 500f).Depth.Should().BeGreaterThanOrEqualTo(0f);
        }
    }

    [Fact]
    public void PointerMove_of_an_untracked_pointer_only_starts_tracking_it()
    {
        //Arrange
        OrbitController controller = new OrbitController();
        float yaw = controller.Orbit.Yaw;

        //Act
        bool changed = Drag(controller, 1, 5, 5);

        //Assert
        changed.Should().BeFalse();
        controller.Orbit.Yaw.Should().Be(yaw);
        controller.PressedPointerCount.Should().Be(1);
        controller.PointerUp(1);
        controller.PressedPointerCount.Should().Be(0);
    }

    [Fact]
    public void a_new_controller_brings_the_orbit_within_the_limits()
    {
        //Arrange
        OrbitCamera orbit = new OrbitCamera { Distance = 100f, Pitch = -1f };

        //Act
        OrbitController controller = new OrbitController(orbit);

        //Assert
        (controller.Orbit.Distance, controller.Orbit.Pitch).Should().Be((30f, 0.05f));
        controller.Limits.Should().Be(new OrbitLimits(0.05f, 1.35f, 3f, 30f));
        controller.Limits.Should().Be(new OrbitLimits());
        controller.PanEnabled.Should().BeTrue();
        controller.PanBounds.HasValue.Should().BeFalse();
        controller.Orbit.Should().BeSameAs(orbit);
        (controller.YawPerPixel, controller.PitchPerPixel, controller.WheelZoomIn, controller.WheelZoomOut, controller.AutoOrbitStartYaw, controller.AutoOrbitSpeed).Should().Be((0.008f, 0.006f, 0.9f, 1.1f, 0.7f, 0.18f));
    }
}
