using System;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private void OrientSurfaceArmyCard(ArmyStackMarker marker)
    {
        if (_flatMap) ApplyArmyCounterScale(marker);
        else SizeSurfaceArmyCounter(marker);
    }

    // A counter may have been pooled, teleported or snapped while hidden.
    // Set the entire frame on its parent so the plate, glyphs, bars, glow
    // and picking quad all agree even if the previous scale was tiny.
    private void ApplyArmyCounterFrame(ArmyStackMarker marker, float width)
    {
        var node = marker.Node;
        var pose = node.Transform;
        var position = pose.Origin;
        if (marker.OrientedFlat != _flatMap || marker.OrientedAt != position)
        {
            marker.OrientedFlat = _flatMap;
            marker.OrientedAt = position;
            marker.SurfaceFrame = _flatMap || position == Vector3.Zero
                ? Basis.Identity : new Basis(SurfaceCounterQuaternion(position.Normalized()));
        }
        var frame = marker.SurfaceFrame;
        var desired = new Basis(frame.X * width, frame.Y * width, frame.Z * width);
        if (pose.Basis != desired)
            node.Transform = new Transform3D(desired, position);
    }

    private void OrientSurfaceCounter(Node3D node, Vector3 normal)
    {
        node.Quaternion = SurfaceCounterQuaternion(normal);
    }

    private Quaternion SurfaceCounterQuaternion(Vector3 normal)
    {
        if (_flatMap) return Quaternion.Identity;
        var geo = GeographicFromNormal(normal);
        return CountryLabelSurfaceBasis(geo.Latitude, geo.Longitude, 1f, 0f).GetRotationQuaternion();
    }

    private void SizeSurfaceArmyCounter(ArmyStackMarker marker)
    {
        ApplyArmyCounterFrame(marker, SurfaceCounterWidth(marker.Node));
    }

    private ulong _surfaceCamFrame = ulong.MaxValue;
    private float _surfaceCamFov = -1f;
    private float _surfaceCamViewportH = -1f;
    private Vector3 _surfaceCamOrigin;
    private Vector3 _surfaceCamForward;
    private float _surfaceUnitsPerPixelScale;
    private ulong _surfaceMetricCacheMsec;
    private bool _surfaceMetricsCached;
    private (float Pixel, float World) _surfaceMapLimits;
    private (float Pixel, float World) _surfaceFleetLimits;
    private (float Pixel, float World) _surfaceSupportLimits;
    private (float Pixel, float World) _surfaceBattleLimits;

    private (float Pixel, float World, float Factor) SurfaceLimitsForPrefix(string prefix)
    {
        var nowMs = Time.GetTicksMsec();
        if (!_surfaceMetricsCached || nowMs - _surfaceMetricCacheMsec >= 250UL)
        {
            _surfaceMetricsCached = true;
            _surfaceMetricCacheMsec = nowMs;
            var defaultPixels = Ui.Metric("map.globe_counter_pixels", 56f);
            var defaultWorld = Ui.Metric("map.globe_counter_world_width", .06f);
            _surfaceMapLimits = (Math.Clamp(defaultPixels, 28f, 80f), Math.Clamp(defaultWorld, .012f, .3f));
            _surfaceFleetLimits = (Math.Clamp(Ui.Metric("fleet.globe_counter_pixels", defaultPixels), 28f, 80f),
                Math.Clamp(Ui.Metric("fleet.globe_counter_world_width", defaultWorld), .012f, .3f));
            _surfaceSupportLimits = (Math.Clamp(Ui.Metric("support.globe_counter_pixels", defaultPixels), 28f, 80f),
                Math.Clamp(Ui.Metric("support.globe_counter_world_width", defaultWorld), .012f, .3f));
            _surfaceBattleLimits = (Math.Clamp(Ui.Metric("combat.map_marker_pixels", defaultPixels), 28f, 80f),
                _surfaceMapLimits.World);
        }
        return prefix switch
        {
            "fleet" => (_surfaceFleetLimits.Pixel, _surfaceFleetLimits.World, _counterSizes.Fleet),
            "support" => (_surfaceSupportLimits.Pixel, _surfaceSupportLimits.World, _counterSizes.Support),
            "battle" => (_surfaceBattleLimits.Pixel, _surfaceBattleLimits.World, _counterSizes.Shared),
            _ => (_surfaceMapLimits.Pixel, _surfaceMapLimits.World, _counterSizes.Army)
        };
    }

    // One world footprint and one screen ceiling for all military cards. Individual
    // arms may override these limits in gui without adding another billboard shader.
    private float SurfaceCounterWidth(Node3D node, string prefix = "map")
        => SurfaceCounterWidthAt(node.IsInsideTree() ? node.GlobalPosition : node.Position, prefix);

    private void ReadSurfaceLens()
    {
        var frame = Engine.GetProcessFrames();
        var viewportH = Math.Max(1f, Size.Y);
        var fov = _camera.Fov;
        var lensChanged = MathF.Abs(fov - _surfaceCamFov) > .001f ||
                          MathF.Abs(viewportH - _surfaceCamViewportH) > .5f;
        if (frame != _surfaceCamFrame || lensChanged)
        {
            var camTransform = _camera.GlobalTransform;
            ReadCounterScreenScale();
            _surfaceCamFrame = frame;
            _surfaceCamFov = fov;
            _surfaceCamViewportH = viewportH;
            _surfaceCamOrigin = camTransform.Origin;
            _surfaceCamForward = camTransform.Basis.Z;
            _surfaceUnitsPerPixelScale = 2f * MathF.Tan(Mathf.DegToRad(fov * 0.5f)) / viewportH;
        }
    }

    private float SurfaceCounterWidthAt(Vector3 globalPos, string prefix = "map", bool unscaled = false)
    {
        if (!IsInstanceValid(_camera)) return .06f;
        ReadSurfaceLens();
        var rel = globalPos - _surfaceCamOrigin;
        var depth = Math.Max(.001f, -rel.Dot(_surfaceCamForward));
        var unitsPerPixel = depth * _surfaceUnitsPerPixelScale;
        var (pixelLimit, worldLimit, factor) = SurfaceLimitsForPrefix(prefix);
        // Close cards remain readable but never balloon with altitude to cover a
        // country. Foreshortening is intentional: the card lies on the ground.
        var width = Math.Min(worldLimit, pixelLimit * unitsPerPixel);
        if (unscaled) return width; // touch detail hysteresis follows the camera only
        if (_touchArmyProfile && factor < 1f)
            factor = Simulation.CounterSizes.TouchFactor(factor, width / unitsPerPixel * _counterScreenScale);
        return width * factor;
    }

    private bool TryHitSurfaceArmyCard(ArmyStackMarker marker, Vector2 pixel, out float distance)
    {
        if (!_touchArmyOverview) return TryHitSurfaceCounter(marker.Plate, pixel, out distance);
        distance = 0f;
        return marker.Plate.IsVisibleInTree() && _touchCardForPlate.TryGetValue(marker.Plate, out var card) &&
            card.Room.HasPoint(pixel);
    }

    private static bool VisibleCounterPlate(Sprite3D plate) =>
        IsInstanceValid(plate) && plate.IsVisibleInTree();

    private bool TryHitSurfaceCounter(Sprite3D plate, Vector2 pixel, out float distance)
    {
        distance = float.MaxValue;
        if (!VisibleCounterPlate(plate) || plate.Texture is null) return false;
        // Match TryCounterScreenRoom, including an offset sprite or one frame of an atlas.
        var rect = plate.GetItemRect();
        if (!rect.HasArea()) return false;
        var transform = plate.GlobalTransform;
        var scale = plate.PixelSize;
        var centre = rect.GetCenter() * scale;
        if (centre != Vector2.Zero) transform.Origin = transform * new Vector3(centre.X, centre.Y, 0f);
        return TryHitSurfaceQuad(transform, rect.Size * scale * .5f, pixel, out distance);
    }

    private bool TryHitSurfaceQuad(Transform3D globalTransform, Vector2 half, Vector2 pixel, out float distance)
    {
        distance = float.MaxValue;
        if (!IsInstanceValid(_camera)) return false;
        // Intersect the actual tilted quad in its own local plane. A circular
        // billboard hit target would steal clicks on the ground beside the card.
        var inverse = globalTransform.AffineInverse();
        var origin = _camera.ProjectRayOrigin(pixel);
        var localOrigin = inverse * origin;
        var localDirection = inverse.Basis * _camera.ProjectRayNormal(pixel);
        if (Math.Abs(localDirection.Z) < .00001f) return false;
        var travel = -localOrigin.Z / localDirection.Z;
        if (travel < 0f) return false;
        var hit = localOrigin + localDirection * travel;
        if (Math.Abs(hit.X) > half.X || Math.Abs(hit.Y) > half.Y) return false;
        distance = origin.DistanceSquaredTo(globalTransform * hit);
        return true;
    }
}
