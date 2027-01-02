using System;
using System.Collections.Generic;

namespace DealOrForce;

public enum MapLabelTier
{
    PlayerAndSelected = 0,
    CapitalOrMajorPower = 1,
    ProminentCity = 2,
    Settlement = 3,
    Region = 4,
    MajorRiver = 5
}

public readonly record struct LabelBox(float X, float Y, float Width, float Height)
{
    public bool Intersects(LabelBox other) =>
        X < other.X + other.Width && X + Width > other.X &&
        Y < other.Y + other.Height && Y + Height > other.Y;

    public LabelBox Grow(float padding) =>
        new(X - padding, Y - padding, Width + padding * 2f, Height + padding * 2f);
}

/// <summary>Screen space occupied by a city name, including its outline, relative to the mark.</summary>
internal readonly record struct CityNameLayout(float Radius, float HalfWidth, float HalfHeight)
{
    private static readonly (int X, int Y)[] Directions =
    {
        (1, 0), (-1, 0), (0, -1), (0, 1),
        (1, -1), (-1, -1), (1, 1), (-1, 1)
    };
    internal const int CardinalCount = 4;
    internal static int WithCorners => Directions.Length + 4;

    // Keep an unobstructed name on its side during a small pan. If it is
    // blocked, visit the other positions once each in normal reading order.
    internal static int Slot(int attempt, int previous, int count)
    {
        if (previous <= 0 || previous >= count) return attempt;
        if (attempt == 0) return previous;
        return attempt <= previous ? attempt - 1 : attempt;
    }

    // Keep the first or last few letters over the mark when the centre is busy.
    // A second row of clearance put Prague on the far side of the country name.
    internal LabelBox Candidate(int slot, float clearance)
    {
        var beside = Radius + HalfWidth + clearance;
        var above = Radius + HalfHeight + clearance;
        var lean = MathF.Max(0f, HalfWidth - HalfHeight * .65f);
        // A counter can fill the space just over the ring. Try its outer
        // corners as well, staying the same radial distance from the mark.
        var diagonal = slot >= Directions.Length;
        var (dx, dy) = Directions[diagonal ? slot - 4 : slot];
        var corner = (Radius + clearance) * .70710678f;
        var x = dx * (diagonal ? HalfWidth + corner : dy == 0 ? beside : lean);
        var y = dy * (diagonal ? HalfHeight + corner : above);
        return new LabelBox(x - HalfWidth, y - HalfHeight, 2f * HalfWidth, 2f * HalfHeight);
    }
}

public readonly record struct AtmospherePolishState(
    bool WarmLampRim,
    float RimWarmth,
    float VignetteStrength,
    float VignetteWarmth,
    bool RayleighMieHalo = false,
    bool MuteSpaceRim = false);

/// <summary>
/// Pure-C# cartographic label hierarchy, collision avoidance, zoom-band alpha ramps,
/// smooth fade stepping, and PC-only atmosphere gating for the atlas and realistic map looks.
/// </summary>
public static class MapLabelPriority
{
    public const float DefaultFadeSpeed = 6.5f;

    public static bool IsForwardPlusRenderer(string renderingMethod) =>
        string.Equals(renderingMethod?.Trim(), "forward_plus", StringComparison.OrdinalIgnoreCase);

    public static AtmospherePolishState AtmospherePolish(
        bool atlasLook, string renderingMethod, float baseVignetteStrength) =>
        AtmospherePolishForMood(atlasLook ? "atlas" : "classic", renderingMethod, baseVignetteStrength);

    public static AtmospherePolishState AtmospherePolishForMood(
        string mood, string renderingMethod, float baseVignetteStrength)
    {
        var clampedVignette = Math.Clamp(baseVignetteStrength, 0f, 1f);
        var forwardPlus = IsForwardPlusRenderer(renderingMethod);
        return (mood ?? "").Trim().ToLowerInvariant() switch
        {
            "paper" => new AtmospherePolishState(
                WarmLampRim: false,
                RimWarmth: 0f,
                VignetteStrength: Math.Clamp(clampedVignette * 0.94f, 0f, 1f),
                VignetteWarmth: 0.80f,
                RayleighMieHalo: false,
                MuteSpaceRim: true),
            "realistic" when forwardPlus => new AtmospherePolishState(
                WarmLampRim: false,
                RimWarmth: 0.18f,
                VignetteStrength: Math.Clamp(clampedVignette * 0.84f, 0f, 1f),
                VignetteWarmth: 0.35f,
                RayleighMieHalo: true,
                MuteSpaceRim: false),
            "atlas" when forwardPlus => new AtmospherePolishState(
                WarmLampRim: true,
                RimWarmth: 0.55f,
                VignetteStrength: Math.Clamp(clampedVignette * 0.90f, 0f, 1f),
                VignetteWarmth: 0.65f,
                RayleighMieHalo: false,
                MuteSpaceRim: false),
            _ => new AtmospherePolishState(false, 0f, clampedVignette, 0f)
        };
    }

    // Letter shapes are already fitted to the country's usable span. Keep the
    // regional set on the world map, including the small countries between it.
    public static float CountryMinimumCells(bool flat, float distanceOrZoom) =>
        flat && distanceOrZoom <= 2.6f ? 40f : 150f;

    /// <summary>
    /// Smooth zoom-band target opacity for country names (countries mid+far).
    /// Classic keeps binary threshold behaviour; Atlas adds smooth boundary ramps and slightly
    /// preserves the player/selected nation further into strategic zoom.
    /// </summary>
    public static float CountryTargetAlpha(
        bool atlasLook, bool flat, float distanceOrZoom, int cells, bool isPlayerOrSelected, bool horizonVisible)
    {
        if (!horizonVisible || cells <= 0) return 0f;
        var minCells = CountryMinimumCells(flat, distanceOrZoom);
        if (!atlasLook) return ClassicCountryAlpha(flat, distanceOrZoom, cells, minCells);
        var bandAlpha = flat
            ? SmoothStep(0.76f, 0.98f, distanceOrZoom)
            : SmoothStep(7.5f, 8.3f, distanceOrZoom);
        if (bandAlpha <= 0f) return 0f;
        var effectiveMin = isPlayerOrSelected ? minCells * 0.55f : minCells;
        var sizeAlpha = SmoothStep(effectiveMin * 0.68f, effectiveMin * 1.18f, cells);
        return bandAlpha * sizeAlpha * 0.90f;
    }

    private static float ClassicCountryAlpha(bool flat, float distanceOrZoom, int cells, float minCells)
    {
        var inBand = flat ? distanceOrZoom >= 0.85f : distanceOrZoom >= 7.9f;
        return inBand && cells >= minCells ? 1f : 0f;
    }

    /// <summary>
    /// Smooth mid-zoom band for regional labels (atlas-only; regions yield to continental
    /// countries far out and to cities/tactical counters up close).
    /// </summary>
    public static float RegionTargetAlpha(
        bool atlasLook, bool flat, float distanceOrZoom, int cells, bool horizonVisible)
    {
        if (!atlasLook || !horizonVisible) return 0f;
        if (cells < 180) return 0f;
        float band;
        if (flat)
        {
            var enter = SmoothStep(0.55f, 0.95f, distanceOrZoom);
            var leave = 1f - SmoothStep(2.2f, 3.2f, distanceOrZoom);
            band = enter * leave;
        }
        else
        {
            var enter = SmoothStep(6.0f, 7.1f, distanceOrZoom);
            var leave = 1f - SmoothStep(9.4f, 11.0f, distanceOrZoom);
            band = enter * leave;
        }
        var areaWeight = SmoothStep(180f, 1600f, cells);
        return band * areaWeight * 0.70f;
    }

    /// <summary>
    /// Smooth near+mid zoom band for named major rivers (atlas-only; yielded on collision).
    /// </summary>
    public static float RiverTargetAlpha(
        bool atlasLook, bool flat, float distanceOrZoom, int rank, bool horizonVisible)
    {
        if (!atlasLook || !horizonVisible) return 0f;
        if (rank > 4) return 0f;
        var band = flat
            ? 1f - SmoothStep(2.6f, 4.0f, distanceOrZoom)
            : 1f - SmoothStep(9.6f, 12.2f, distanceOrZoom);
        return band * RiverRankCeiling(rank);
    }

    private static float RiverRankCeiling(int rank) =>
        rank switch { <= 1 => 0.86f, 2 => 0.82f, 3 => 0.76f, _ => 0.70f };

    public static float StepOpacity(float current, float target, float deltaSeconds, float speed = DefaultFadeSpeed)
    {
        if (deltaSeconds <= 0f || speed <= 0f) return Math.Clamp(current, 0f, 1f);
        var clampedTarget = Math.Clamp(target, 0f, 1f);
        var clampedCurrent = Math.Clamp(current, 0f, 1f);
        var maxStep = speed * deltaSeconds;
        var diff = clampedTarget - clampedCurrent;
        if (MathF.Abs(diff) <= maxStep) return clampedTarget;
        return clampedCurrent + MathF.Sign(diff) * maxStep;
    }

    /// <summary>
    /// Deterministic placement priority order:
    /// 1. Player capital + selected country capital
    /// 2. Other national capitals (prominence order)
    /// 3. Player / selected country cities (in current band)
    /// 4. Remaining cities in prominence order
    /// (Major rivers sit in Tier 5 afterwards so they never displace settlements or capitals.)
    /// </summary>
    public static List<int> OrderCityCandidates(
        IReadOnlyList<int> capitals,
        int playerCapital,
        int selectedCapital,
        int candidateLimit,
        Func<int, bool> isPlayerOrSelectedCity)
    {
        var seen = new HashSet<int>();
        var ordered = new List<int>(Math.Max(16, capitals.Count + candidateLimit));

        void AddIfValid(int index)
        {
            if (index >= 0 && seen.Add(index)) ordered.Add(index);
        }

        AddIfValid(playerCapital);
        AddIfValid(selectedCapital);
        for (var i = 0; i < capitals.Count; i++) AddIfValid(capitals[i]);

        if (isPlayerOrSelectedCity is not null)
        {
            for (var i = 0; i < candidateLimit; i++)
                if (isPlayerOrSelectedCity(i)) AddIfValid(i);
        }
        for (var i = 0; i < candidateLimit; i++) AddIfValid(i);
        return ordered;
    }

    /// <summary>
    /// Finds a non-overlapping label side around a map mark (1 right, -1 left, 2 above, -2 below)
    /// or 0 if every side collides with a previously placed higher-priority label or star.
    /// </summary>
    public static int SolveSide(
        float screenX, float screenY, float mark, float textWidth, float textHeight,
        IReadOnlyList<LabelBox> taken,
        IReadOnlyList<(float X, float Y, int Key)> stars,
        int selfKey,
        out LabelBox room)
    {
        room = default;
        var width = mark + 5f + textWidth + 4f;
        var top = screenY - textHeight * 0.62f;
        var right = new LabelBox(screenX - mark * 0.5f - 2f, top, width, textHeight * 1.24f);
        var left = new LabelBox(screenX + mark * 0.5f + 2f - width, top, width, textHeight * 1.24f);
        if (IsFree(right)) { room = right; return 1; }
        if (IsFree(left)) { room = left; return -1; }

        var half = MathF.Max(textWidth * 0.5f + 4f, mark * 0.5f + 2f);
        var tall = textHeight * 1.24f + mark * 0.5f + 2f;
        var above = new LabelBox(screenX - half, screenY + mark * 0.5f + 2f - tall - textHeight * 0.1f, half * 2f, tall + textHeight * 0.1f);
        if (IsFree(above)) { room = above; return 2; }
        var below = new LabelBox(screenX - half, screenY - mark * 0.5f - 2f, half * 2f, tall + textHeight * 0.1f);
        if (IsFree(below)) { room = below; return -2; }
        return 0;

        bool IsFree(LabelBox box)
        {
            if (CollidesWithAny(box, taken)) return false;
            for (var i = 0; i < stars.Count; i++)
            {
                var star = stars[i];
                if (SameMark(star)) continue;
                if (new LabelBox(star.X - 6f, star.Y - 6f, 12f, 12f).Intersects(box)) return false;
            }
            return true;
        }

        bool SameMark((float X, float Y, int Key) star)
        {
            var dx = star.X - screenX;
            var dy = star.Y - screenY;
            if (selfKey >= 0 && star.Key == selfKey) return true;
            return dx * dx + dy * dy < 4f;
        }
    }

    public static bool CollidesWithAny(LabelBox candidate, IReadOnlyList<LabelBox> taken)
    {
        for (var i = 0; i < taken.Count; i++)
            if (taken[i].Intersects(candidate)) return true;
        return false;
    }

    // At continental scale a large territory can still have a very short
    // usable chord. Keep its full name, with less ink below readable size.
    // Never push a visible label through the renderer's .01 cutoff.
    internal static float RegionalCountryInk(float target, float emPixels, int lines, bool priority)
    {
        if (priority || target <= .02f) return target;
        var legible = SmoothStep(3f, lines > 1 ? 9f : 8f, emPixels);
        return MathF.Max(.02f, target * (.30f + .70f * legible));
    }

    // Retain a small country's name for the short interval where approaching it
    // finally makes it legible. Large country letters still give way to cities.
    internal static float NearbyCountryAlpha(bool flat, float zoom, float emPixels, bool priority)
    {
        var approach = flat ? SmoothStep(.34f, .61f, zoom) : SmoothStep(5.82f, 6.46f, zoom);
        var detail = flat ? 1f - SmoothStep(1.6f, 2.6f, zoom) : 1f - SmoothStep(8.5f, 10.1f, zoom);
        var readable = SmoothStep(4f, 8f, emPixels);
        var room = 1f - SmoothStep(priority ? 23f : 18f, priority ? 34f : 28f, emPixels);
        return .90f * approach * detail * readable * room;
    }

    internal static float CityLetterScale(bool flat, float zoom, float body)
    {
        var far = flat ? SmoothStep(1.3f, 4.7f, zoom) : SmoothStep(8.1f, 12.6f, zoom);
        return 1f - far * Math.Clamp(1f - 10f / MathF.Max(body, 1f), 0f, .22f);
    }

    internal static bool FitsViewport(LabelBox ink, int width, int height) =>
        ink.X >= 2 && ink.Y >= 2 && ink.X + ink.Width <= width - 2 && ink.Y + ink.Height <= height - 2;

    // The camera is aimed at the centre of the globe. The tangent at
    // the limb, rather than a diameter at the equator, bounds the image.
    internal static float GlobeScreenRadius(float radius, float distance, float pixelAtUnitDepth)
    {
        if (radius <= 0 || distance <= radius) return float.PositiveInfinity;
        if (pixelAtUnitDepth <= 0) return float.PositiveInfinity;
        return radius / (MathF.Sqrt((distance - radius) * (distance + radius)) * pixelAtUnitDepth);
    }

    internal static bool FitsGlobe(LabelBox ink, int width, int height, float radius)
    {
        // The farthest vertex suffices for the entire padded rectangle.
        float x = MathF.Abs(ink.X + (ink.Width - width) * .5f) + ink.Width * .5f;
        float y = MathF.Abs(ink.Y + (ink.Height - height) * .5f) + ink.Height * .5f;
        return x * x + y * y <= radius * radius;
    }

    private static float SmoothStep(float edge0, float edge1, float value)
    {
        if (edge1 <= edge0) return value >= edge0 ? 1f : 0f;
        var t = Math.Clamp((value - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}

/// <summary>One chord in the ownership raster. Whole words can share up to three lines.</summary>
internal readonly record struct CountryLetterPlan(int Break, int LastBreak, float Height, float Step, float Rise)
{
    internal int Lines => Break < 0 ? 1 : LastBreak < 0 ? 2 : 3;

    internal static CountryLetterPlan Fit(string name, float span, float thickness, float halfSpanCells,
        float thicknessCells, float normalPerCell, float tracking, float scale, int fontSize, int maxLines)
    {
        var count = Math.Max(1, name.Length);
        var widest = span / count;
        var natural = MathF.Min(thickness * .42f, widest / tracking) * scale;
        var height = MathF.Min(Math.Clamp(natural, .010f, .340f), widest / tracking);
        var step = MathF.Min(1f, height * tracking / MathF.Max(.0001f, span)) * 2f * halfSpanCells;
        var best = new CountryLetterPlan(-1, -1, height, step, 0);
        if (maxLines < 2 || best.KeepSingleLine(count, normalPerCell, scale)) return best;

        // Only break at real spaces. Keep the optional tag with the last word.
        // Leave the two narrow ends clear and space the lines for both projections.
        var normalRoom = thicknessCells * normalPerCell;
        for (int lines = 2; lines <= maxLines; lines++)
        {
            if (lines == 3 && best.SkipThirdLine(count, scale)) break;
            ConsiderWrap(lines);
        }
        return best;

        void ConsiderWrap(int lines)
        {
            var (first, last, longest) = Split(name, lines);
            if (first < 0) return;
            var fit = MathF.Min(span * .82f / (longest * tracking), normalRoom * (lines == 2 ? .30f : .19f));
            var larger = MathF.Min(fontSize * .00260f, fit * MathF.Min(scale, 1f));
            if (larger < MathF.Max(fontSize * .00016f, best.Height) * 1.22f) return;
            best = new(first, last, larger, larger * tracking * 2f * halfSpanCells / span,
                larger * .86f / normalPerCell);
        }
    }

    private bool KeepSingleLine(int count, float normalPerCell, float scale)
    {
        if (count < 10 || normalPerCell <= 0) return true;
        return Step <= 0 || Height >= .09f * scale;
    }

    private bool SkipThirdLine(int count, float scale) =>
        count is < 21 or > 96 || Height >= .055f * scale;

    private static bool CanBreakAt(string name, int i)
    {
        if (name[i] != ' ') return false;
        return name[i - 1] != ' ' && name[i + 1] is not (' ' or '(');
    }

    private readonly record struct WordBreaks(int First, int Last, int Longest)
    {
        // Keep the first arrangement when several have the same maximum width.
        internal WordBreaks Consider(int first, int last, int width) =>
            width < Longest ? new(first, last, width) : this;
    }

    private static WordBreaks Split(string name, int lines)
    {
        var best = new WordBreaks(-1, -1, name.Length);
        for (int i = 3; i < name.Length - 3; i++)
        {
            if (!CanBreakAt(name, i)) continue;
            if (lines == 2) best = best.Consider(i, -1, Math.Max(i, name.Length - i - 1));
            else FindLastBreak(name, i, ref best);
        }
        return best;
    }

    private static void FindLastBreak(string name, int first, ref WordBreaks best)
    {
        for (int j = first + 4; j < name.Length - 3; j++)
        {
            if (!CanBreakAt(name, j)) continue;
            var width = Math.Max(first, Math.Max(j - first - 1, name.Length - j - 1));
            best = best.Consider(first, j, width);
        }
    }

    internal (int First, int Last) Line(int i, int count)
    {
        if (Break < 0) return (0, count - 1);
        if (i <= Break) return (0, Break - 1);
        if (LastBreak < 0) return (Break + 1, count - 1);
        return i <= LastBreak ? (Break + 1, LastBreak - 1) : (LastBreak + 1, count - 1);
    }

    internal (float X, float Y) Centre(int i, int count, float x, float y, float axisX, float axisY)
    {
        var (first, last) = Line(i, count);
        var along = (i - (first + last) * .5f) * Step;
        var across = BaselineOffset(first, last, count);
        return (x + axisX * along - axisY * across, y + axisY * along + axisX * across);
    }

    private float BaselineOffset(int first, int last, int count)
    {
        var across = first == 0 ? -Rise : last == count - 1 ? Rise : 0f;
        if (Lines == 3) across *= 2f;
        return across;
    }

    // The survey samples the thickness of the country at five points. A bay or
    // frontier can still cross a row. Reject the layout as a whole in that case.
    internal bool FitsGround(string name, int nation, int width, int height, ushort[] provinces,
        ushort[] owners, float x, float y, float axisX, float axisY)
    {
        if (Break < 0) return true;
        if (!ValidRaster(width, height, provinces, owners)) return false;
        var plan = this;
        for (int i = 0; i < name.Length; i++)
            if (name[i] != ' ' && !FitsLetter(i)) return false;
        return true;

        bool FitsLetter(int i)
        {
            var (cx, cy) = plan.Centre(i, name.Length, x, y, axisX, axisY);
            if (!Ours(cx, cy)) return false;
            var outwards = i < plan.Break ? -.83f * plan.Rise : .83f * plan.Rise;
            var outerX = cx - axisY * outwards;
            var outerY = cy + axisX * outwards;
            return Ours(outerX - axisX * plan.Step * .57f, outerY - axisY * plan.Step * .57f) &&
                   Ours(outerX + axisX * plan.Step * .57f, outerY + axisY * plan.Step * .57f);
        }

        bool Ours(float px, float py)
        {
            int row = (int)MathF.Round(py), col = (int)MathF.Round(px) % width;
            if (col < 0) col += width;
            if ((uint)row >= (uint)height) return false;
            var province = provinces[row * width + col];
            if (province == 0 || province >= owners.Length) return false;
            return owners[province] == nation;
        }
    }

    private static bool ValidRaster(int width, int height, ushort[] provinces, ushort[] owners)
    {
        if (width <= 0 || height <= 0) return false;
        if (provinces is null || owners is null) return false;
        return provinces.Length == (long)width * height;
    }
}
