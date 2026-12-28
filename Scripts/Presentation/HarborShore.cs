using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Site = DealOrForce.Presentation.CityMiniatureLayout.Placement;

namespace DealOrForce.Presentation;

/// <summary>A berth is a visual offset from an unchanged town. Units are degrees on
/// the local tangent plane. The model's -Y points out to sea, X follows the quay.</summary>
public static class HarborShore
{
    public const float ModelScale = .57f;
    public const float FootprintScale = 1.35f;
    public readonly record struct Berth(float Latitude, float Longitude, float Bearing, int WetEnds, int DryPads);
    private readonly record struct Ray(float East, float North);
    private static readonly Ray[] Directions = MakeDirections();

    private static Ray[] MakeDirections()
    {
        var rays = new Ray[24];
        for (int i = 0; i < rays.Length; ++i)
        {
            float angle = MathF.Tau * i / rays.Length;
            rays[i] = new(MathF.Cos(angle), MathF.Sin(angle));
        }
        return rays;
    }

    // Compare against the same 3x3 [1 2 1] vote and centre-cell correction
    // as label_claim in globe_map.gdshader. The sub-texel decorative warp is omitted.
    // Only the original sea (cell id 0) counts. A flooded province is not a seaport.
    internal static float Land(ProvinceTopology map, float lat, float lon, bool smooth = true)
    {
        float x = (lon + 180f) * (map.Width / 360f) - .5f;
        float y = Math.Clamp((90f - lat) * (map.Height / 180f) - .5f, 0f, map.Height - 1f);
        int left = (int)MathF.Floor(x), top = (int)y;
        float fx = x - left, fy = y - top;
        left = (left % map.Width + map.Width) % map.Width;
        int right = left + 1 == map.Width ? 0 : left + 1;
        int bottom = Math.Min(map.Height - 1, top + 1);
        int west = left == 0 ? map.Width - 1 : left - 1;
        int east = right + 1 == map.Width ? 0 : right + 1;
        if (!smooth) return map.CellToProvince[(fy < .5f ? top : bottom) * map.Width + (fx < .5f ? left : right)] == 0 ? 0 : 1;
        (int A, int B, int C, int D) Row(int row)
        {
            var cells = map.CellToProvince;
            int k = row * map.Width;
            return (cells[k + west] == 0 ? 0 : 1, cells[k + left] == 0 ? 0 : 1,
                cells[k + right] == 0 ? 0 : 1, cells[k + east] == 0 ? 0 : 1);
        }
        var a = Row(Math.Max(0, top - 1));
        var b = Row(top);
        var c = Row(bottom);
        var d = Row(Math.Min(bottom + 1, map.Height - 1));
        static float Vote(int sum, int own)
        {
            float mean = sum * .0625f;
            float agreement = own != 0 ? mean : 1f - mean;
            float t = Math.Clamp((agreement - .22f) / .36f, 0, 1);
            return mean + (own - mean) * .5f * (1f - t * t * (3f - 2f * t));
        }
        static int West((int A, int B, int C, int D) v) => v.A + 2*v.B + v.C;
        static int East((int A, int B, int C, int D) v) => v.B + 2*v.C + v.D;
        float nw = Vote(West(a) + 2*West(b) + West(c), b.B);
        float ne = Vote(East(a) + 2*East(b) + East(c), b.C);
        float sw = Vote(West(b) + 2*West(c) + West(d), c.B);
        float se = Vote(East(b) + 2*East(c) + East(d), c.C);
        return (1f-fy) * (nw + fx*(ne-nw)) + fy * (sw + fx*(se-sw));
    }

    public static Berth Fit(ProvinceTopology map, Site site, HashSet<int> destroyed, out Berth old, bool smooth = true)
    {
        if (site.LongitudeScale <= 0f || map.Width == 0 || map.Height == 0)
            return old = new Berth(site.Latitude,site.Longitude,site.BearingRad,0,0);
        float span = site.FootprintDeg * FootprintScale * ModelScale;
        float lonScale = site.LongitudeScale;
        int pid = CityCatalog.ProvinceUnder(map, site.Latitude, site.Longitude);
        var original = new Ray(MathF.Sin(site.BearingRad), -MathF.Cos(site.BearingRad));
        var distance = .17f * FootprintScale * site.FootprintDeg;
        old = Evaluate(original, distance * original.East, distance * original.North, out float score);
        var best = old;
        if (pid <= 0 || destroyed?.Contains(pid) == true || span <= 0) return old;
        // The legacy fixed offset could point across a channel. It may win only
        // if its centre still belongs to this town and all warehouse pads are dry.
        if (CityCatalog.ProvinceUnder(map, best.Latitude, best.Longitude) != pid || best.DryPads != 5)
            best = Evaluate(original, 0, 0, out score);
        if (best.WetEnds == 4 && best.DryPads == 5) return best;

        // Only consider the first shoreline from this town. Never leap across a
        // channel or move a town into a neighbouring province to obtain a better quay.
        foreach (var dir in Directions)
        {
            float lo = 0f, hi = 0f;
            for (int step = 1; step <= 16; ++step)
            {
                float t = .025f * step;
                float lat = site.Latitude + t * dir.North;
                float lon = site.Longitude + t * dir.East / lonScale;
                if (Land(map, lat, lon, smooth) < .5f) { hi = t; break; }
                int at = CityCatalog.ProvinceUnder(map, lat, lon);
                if (at != 0 && at != pid) break;
                lo = t;
            }
            if (hi == 0f) continue;
            for (int j = 0; j < 5; j++)
            {
                float t = (lo + hi) * .5f;
                if (Land(map,site.Latitude + dir.North * t,site.Longitude + dir.East * t / lonScale, smooth) < .5f)
                    hi = t;
                else lo = t;
            }
            // Place the edge of the apron at the water, leaving the pier over it.
            // Tangential alternatives help on an inlet, headland or estuary.
            for (int attempt = 0; attempt < 9; ++attempt)
            {
                if (attempt >= 3 && best.WetEnds == 4 && best.DryPads == 5) break;
                float outwards = hi - span * (attempt < 3 ? .32f : attempt < 6 ? .24f : .45f);
                float along = (attempt % 3 - 1) * span * (attempt < 3 ? .30f : .50f);
                float east = dir.East * outwards - dir.North * along;
                float north = dir.North * outwards + dir.East * along;
                if (CityCatalog.ProvinceUnder(map, site.Latitude + north, site.Longitude + east / lonScale) != pid) continue;
                var trial = Evaluate(dir, east, north, out float merit);
                if (trial.DryPads != 5 || merit <= score) continue;
                best = trial;
                score = merit;
            }
        }
        return best;

        Berth Evaluate(Ray dir, float east, float north, out float merit)
        {
            float lat = site.Latitude + north, lon = site.Longitude + east / lonScale;
            var (wet, dry) = Contacts(map, smooth, dir, lat, lon, span, lonScale, east * east + north * north, out merit);
            return new(lat, ((lon + 540f) % 360f) - 180f, MathF.Atan2(dir.North, dir.East) + MathF.PI * .5f, wet, dry);
        }
    }

    // Reuse the berth tests on the worker. A narrower quay must still reach the sea
    // and keep its warehouses on land. Neither its centre nor its heading moves.
    internal static float MinimumDetailScale(ProvinceTopology map, Site site, Berth berth, bool smooth)
    {
        if (site.LongitudeScale <= 0f || map.Width == 0 || map.Height == 0) return 1f;
        var dir = new Ray(MathF.Sin(berth.Bearing), -MathF.Cos(berth.Bearing));
        float span = site.FootprintDeg * FootprintScale * ModelScale;
        float minimum = 1f;
        // A raw coast is a cheap cell lookup but may change twice over a short
        // diagonal near a corner. Sample every 1% there and every 5% on smooth shores.
        int steps = smooth ? 9 : 45;
        for (int step = 1; step <= steps; ++step)
        {
            float scale = 1f - .45f * step / steps;
            var (wet, dry) = Contacts(map, smooth, dir, berth.Latitude, berth.Longitude, span * scale,
                site.LongitudeScale, 0, out _);
            if (wet < berth.WetEnds || dry < berth.DryPads) break;
            minimum = scale;
        }
        return minimum;
    }

    private static (int Wet, int Dry) Contacts(ProvinceTopology map, bool smooth, Ray dir, float lat, float lon,
        float span, float lonScale, float offsetSquared, out float merit)
    {
        float At(float x, float sea) => Land(map, lat + span * (sea * dir.North + x * dir.East),
            lon + span * (sea * dir.East - x * dir.North) / lonScale, smooth);
        float a = At(-.39f, .67f), b = At(-.33f, .76f), c = At(.315f,.64f), d = At(.29f,.65f);
        int wet = (a < .5f ? 1 : 0) + (b < .5f ? 1 : 0) + (c < .5f ? 1 : 0) + (d < .5f ? 1 : 0);
        int dry = (At(-.48f,-.2f) >= .5f ? 1 : 0) + (At(.48f,-.2f) >= .5f ? 1 : 0)
            + (At(-.48f,.16f) >= .5f ? 1 : 0) + (At(.48f,.16f) >= .5f ? 1 : 0) + (At(0,0) >= .5f ? 1 : 0);
        merit = 40 * dry + 8 * wet - a - b - c - d - 2f * MathF.Sqrt(offsetSquared)
            - MathF.Abs(At(0,.32f) - .5f);
        return (wet, dry);
    }
}
