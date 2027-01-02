using System;
using System.Numerics;

namespace DealOrForce.Simulation;

/// <summary>
/// Pure-C# camera-locked map overlay horizon culling, relayout trigger, and 2D redraw rules.
/// </summary>
public static class MapOverlaySyncRules
{
    public const float DefaultHorizonExtraMargin = 0.014f;
    public const float RapidSweepAngleRad = 0.065f;
    public const float RapidZoomRatioDelta = 0.07f;

    internal static double PhaseInterval(bool mobile) => mobile ? 0.045 : 0.030;
    internal static double CombatInterval(bool mobile, bool paused) => paused ? 0 : mobile ? 0.045 : 0.033;

    // Leave room for the rest of the frame when capitals alone used half the
    // mobile budget. A second expensive rebuild cannot postpone the same phase.
    internal static bool DeferAfterCapitals(int speed, SmoothTimeMode mode, double capitalMs, bool alreadyDeferred)
    {
        if (alreadyDeferred) return false;
        if (speed < 7 || mode != SmoothTimeMode.Adaptive) return false;
        return capitalMs >= SmoothTimePacer.MainThreadPolicy(mode, speed, mobileRuntime: true).FrameShieldBudgetMs * 0.5;
    }

    // Orders can replace a route in place while the clock and formation stay still.
    // The projected trail and the arrival estimate need the same ordered itinerary.
    internal static int SupportRouteKey(SupportFormation formation)
    {
        if (formation.Route.Count == 0) return 0;
        var key = new HashCode();
        key.Add(formation.ProvinceId);
        key.Add(formation.SeaCourseMask);
        key.Add(formation.Route.Count);
        foreach (var province in formation.Route) key.Add(province);
        foreach (var mode in formation.RouteModes) key.Add(mode);
        return key.ToHashCode();
    }

    public static float GlobeHorizonCosine(float globeRadius, float cameraDistance, float extraMargin)
    {
        if (!float.IsFinite(globeRadius) || globeRadius <= 0f) return 0f;
        var safeDistance = float.IsFinite(cameraDistance)
            ? MathF.Max(globeRadius, cameraDistance)
            : globeRadius;
        var margin = float.IsFinite(extraMargin) ? extraMargin : 0f;
        return Math.Clamp(globeRadius / safeDistance + margin, 0f, 0.999f);
    }

    public static bool IsBeyondGlobeHorizon(Vector3 worldSurfaceNormal, Vector3 cameraNormal, float horizonCos)
    {
        if (!float.IsFinite(horizonCos)) return true;
        var lenSqA = worldSurfaceNormal.LengthSquared();
        var lenSqB = cameraNormal.LengthSquared();
        if (!float.IsFinite(lenSqA) || !float.IsFinite(lenSqB) || lenSqA < 1e-10f || lenSqB < 1e-10f)
            return true;
        var dot = Vector3.Dot(worldSurfaceNormal, cameraNormal) / MathF.Sqrt(lenSqA * lenSqB);
        return !float.IsFinite(dot) || dot < horizonCos;
    }

    public static bool IsBeyondGlobeHorizon(float dotProduct, float horizonCos) =>
        !float.IsFinite(dotProduct) || !float.IsFinite(horizonCos) || dotProduct < horizonCos;

    public static bool ShouldRelayoutCitiesNow(
        float angleDeltaRad,
        float zoomRatioDelta,
        double elapsedSec,
        double intervalSec,
        bool forceDirty)
    {
        if (forceDirty) return true;
        if (float.IsFinite(angleDeltaRad) && MathF.Abs(angleDeltaRad) >= RapidSweepAngleRad) return true;
        if (float.IsFinite(zoomRatioDelta) && MathF.Abs(zoomRatioDelta) >= RapidZoomRatioDelta) return true;
        return double.IsFinite(elapsedSec) && double.IsFinite(intervalSec) && elapsedSec >= intervalSec;
    }

    public static bool ShouldQueueOverlayRedraw(bool cameraMoved, bool animating, bool hasActive2DOverlays) =>
        animating || (cameraMoved && hasActive2DOverlays);

    /// <summary>Unit surface normal matching GlobePresentation.SurfacePoint spherical coordinates.</summary>
    public static Vector3 SurfaceNormalFromGeo(float latitudeDeg, float longitudeDeg)
    {
        var lat = latitudeDeg * (MathF.PI / 180f);
        var lon = (longitudeDeg + 180f) * (MathF.PI / 180f);
        var cosLat = MathF.Cos(lat);
        return new Vector3(cosLat * MathF.Sin(lon), MathF.Sin(lat), cosLat * MathF.Cos(lon));
    }
}
