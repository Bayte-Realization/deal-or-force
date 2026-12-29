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
        if (!smooth)
        {
            int row = fy < .5f ? top : bottom;
            int column = fx < .5f ? left : right;
            return map.CellToProvince[row * map.Width + column] == 0 ? 0 : 1;
        }
        int west = left == 0 ? map.Width - 1 : left - 1;
        int east = right + 1 == map.Width ? 0 : right + 1;
        var columns = new Columns(west, left, right, east);
        var a = ReadRow(map, Math.Max(0, top - 1), columns);
        var b = ReadRow(map, top, columns);
        var c = ReadRow(map, bottom, columns);
        var d = ReadRow(map, Math.Min(bottom + 1, map.Height - 1), columns);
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

    private readonly record struct Columns(int West, int Left, int Right, int East);

    private static (int A, int B, int C, int D) ReadRow(ProvinceTopology map, int row, Columns x)
    {
        var cells = map.CellToProvince;
        int k = row * map.Width;
        return (cells[k + x.West] == 0 ? 0 : 1, cells[k + x.Left] == 0 ? 0 : 1,
            cells[k + x.Right] == 0 ? 0 : 1, cells[k + x.East] == 0 ? 0 : 1);
    }

    private static bool Degenerate(ProvinceTopology map, Site site) =>
        site.LongitudeScale <= 0f || map.Width == 0 || map.Height == 0;

    public static Berth Fit(ProvinceTopology map, Site site, HashSet<int> destroyed, out Berth old, bool smooth = true)
    {
        if (Degenerate(map, site)) return old = new Berth(site.Latitude, site.Longitude, site.BearingRad, 0, 0);
        return new Survey(map, site, smooth).Best(destroyed, out old);
    }

    // A narrower quay must still reach the sea and keep its warehouses on land.
    // Neither its centre nor its heading moves.
    internal static float MinimumDetailScale(ProvinceTopology map, Site site, Berth berth, bool smooth) =>
        Degenerate(map, site) ? 1f : new Survey(map, site, smooth).Minimum(berth);

    private readonly record struct Centre(float Latitude, float Longitude);
    private readonly record struct Candidate(Berth Site, float Score);
    private readonly record struct Contact(int Wet, int Dry, float Score);

    private readonly struct Survey
    {
        private readonly ProvinceTopology _map;
        private readonly Site _site;
        private readonly bool _smooth;
        private readonly float _span;

        internal Survey(ProvinceTopology map, Site site, bool smooth)
        {
            _map = map;
            _site = site;
            _smooth = smooth;
            _span = site.FootprintDeg * FootprintScale * ModelScale;
        }

        internal Berth Best(HashSet<int> destroyed, out Berth old)
        {
            int pid = CityCatalog.ProvinceUnder(_map, _site.Latitude, _site.Longitude);
            var original = new Ray(MathF.Sin(_site.BearingRad), -MathF.Cos(_site.BearingRad));
            float distance = .17f * FootprintScale * _site.FootprintDeg;
            var best = Evaluate(original, new(distance * original.East, distance * original.North));
            old = best.Site;
            if (pid <= 0 || destroyed?.Contains(pid) == true) return old;
            if (_span <= 0) return old;

            // The original fixed offset could point across a channel.
            if (CityCatalog.ProvinceUnder(_map, old.Latitude, old.Longitude) != pid || old.DryPads != 5)
                best = Evaluate(original, default);
            if (Complete(best.Site)) return best.Site;
            foreach (var direction in Directions)
            {
                float water = FirstWater(direction, pid);
                if (water != 0f) TryBerths(direction, pid, water, ref best);
            }
            return best.Site;
        }

        // Search only the first shoreline from this town. A neighbouring
        // province blocks the search even if the coast beyond it is better.
        private float FirstWater(Ray dir, int pid)
        {
            float lo = 0f;
            for (int step = 1; step <= 16; ++step)
            {
                float t = .025f * step;
                float lat = _site.Latitude + t * dir.North;
                float lon = _site.Longitude + t * dir.East / _site.LongitudeScale;
                if (Land(_map, lat, lon, _smooth) < .5f) return Refine(dir, lo, t);
                int at = CityCatalog.ProvinceUnder(_map, lat, lon);
                if (at != 0 && at != pid) break;
                lo = t;
            }
            return 0f;
        }

        private float Refine(Ray dir, float lo, float hi)
        {
            for (int j = 0; j < 5; j++)
            {
                float t = (lo + hi) * .5f;
                float lat = _site.Latitude + dir.North * t;
                float lon = _site.Longitude + dir.East * t / _site.LongitudeScale;
                if (Land(_map, lat, lon, _smooth) < .5f) hi = t;
                else lo = t;
            }
            return hi;
        }

        private static bool Complete(Berth berth) => berth.WetEnds == 4 && berth.DryPads == 5;

        // Always compare the first three offsets on each ray, even when a
        // different heading has already placed every pad correctly.
        private void TryBerths(Ray dir, int pid, float water, ref Candidate best)
        {
            for (int attempt = 0; attempt < 9; ++attempt)
            {
                if (attempt >= 3 && Complete(best.Site)) break;
                Ray shift = Offset(dir, attempt, water);
                if (CityCatalog.ProvinceUnder(_map, _site.Latitude + shift.North,
                    _site.Longitude + shift.East / _site.LongitudeScale) != pid) continue;
                var trial = Evaluate(dir, shift);
                if (trial.Site.DryPads != 5 || trial.Score <= best.Score) continue;
                best = trial;
            }
        }

        private Ray Offset(Ray dir, int attempt, float water)
        {
            float outwards = water - _span * (attempt < 3 ? .32f : attempt < 6 ? .24f : .45f);
            float along = (attempt % 3 - 1) * _span * (attempt < 3 ? .30f : .50f);
            return new(dir.East * outwards - dir.North * along, dir.North * outwards + dir.East * along);
        }

        private Candidate Evaluate(Ray dir, Ray shift)
        {
            float lat = _site.Latitude + shift.North, lon = _site.Longitude + shift.East / _site.LongitudeScale;
            float offset = shift.East * shift.East + shift.North * shift.North;
            var contact = Contacts(dir, new(lat, lon), _span, offset);
            var berth = new Berth(lat, ((lon + 540f) % 360f) - 180f,
                MathF.Atan2(dir.North, dir.East) + MathF.PI * .5f, contact.Wet, contact.Dry);
            return new(berth, contact.Score);
        }

        internal float Minimum(Berth berth)
        {
            var dir = new Ray(MathF.Sin(berth.Bearing), -MathF.Cos(berth.Bearing));
            var centre = new Centre(berth.Latitude, berth.Longitude);
            float minimum = 1f;
            // A raw coast may change twice over a short diagonal near a corner.
            int steps = _smooth ? 9 : 45;
            for (int step = 1; step <= steps; ++step)
            {
                float scale = 1f - .45f * step / steps;
                var contact = Contacts(dir, centre, _span * scale, 0);
                if (contact.Wet < berth.WetEnds || contact.Dry < berth.DryPads) break;
                minimum = scale;
            }
            return minimum;
        }

        private Contact Contacts(Ray dir, Centre centre, float span, float offsetSquared)
        {
            var map = _map;
            bool smooth = _smooth;
            float lonScale = _site.LongitudeScale;
            float At(float x, float sea) => Land(map, centre.Latitude + span * (sea * dir.North + x * dir.East),
                centre.Longitude + span * (sea * dir.East - x * dir.North) / lonScale, smooth);
            static int Wet(float land) => land < .5f ? 1 : 0;
            static int Dry(float land) => land >= .5f ? 1 : 0;
            float a = At(-.39f, .67f), b = At(-.33f, .76f), c = At(.315f, .64f), d = At(.29f, .65f);
            int wet = Wet(a) + Wet(b) + Wet(c) + Wet(d);
            int dry = Dry(At(-.48f, -.2f)) + Dry(At(.48f, -.2f))
                + Dry(At(-.48f, .16f)) + Dry(At(.48f, .16f)) + Dry(At(0, 0));
            float merit = 40 * dry + 8 * wet - a - b - c - d - 2f * MathF.Sqrt(offsetSquared)
                - MathF.Abs(At(0, .32f) - .5f);
            return new(wet, dry, merit);
        }
    }
}
