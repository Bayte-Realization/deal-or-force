using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>Where a camera stands: the point in the middle of the screen and how far it is from it.</summary>
public readonly record struct DirectorView(float Latitude, float Longitude, float Distance)
{
    /// <summary>The angle between two points of the globe, in degrees.</summary>
    public static float Degrees(float latitude1, float longitude1, float latitude2, float longitude2)
    {
        const float rad = MathF.PI / 180f;
        var sin = MathF.Sin(latitude1 * rad) * MathF.Sin(latitude2 * rad);
        var cos = MathF.Cos(latitude1 * rad) * MathF.Cos(latitude2 * rad) * MathF.Cos((longitude2 - longitude1) * rad);
        return MathF.Acos(Math.Clamp(sin + cos, -1f, 1f)) / rad;
    }
}

/// <summary>
/// Something in the world worth a look: what kind it is (the key its weight is written under in
/// common/attention), how big the countries in it are (0 to 1), where it is, and the sentence that
/// names it. The key says what happened to whom, so the same thing read twice is one event.
/// </summary>
public sealed record DirectorEvent(string Key, string Kind, float Size, int Day, float Latitude, float Longitude,
    float Distance, string Title);

/// <summary>The numbers the director decides by. A plain value, so a test can write its own.</summary>
public sealed class DirectorRules
{
    public float SizeFloor { get; init; } = 0.3f;
    public float FreshSeconds { get; init; } = 75f;
    public float DistanceCost { get; init; } = 0.25f;
    public float RevisitSeconds { get; init; } = 240f;
    public float PlaceDegrees { get; init; } = 6f;
    public float PlaceSeconds { get; init; } = 40f;
    public float PlaceCost { get; init; } = 0.7f;
    public float MinScore { get; init; } = 8f;
    public float InterruptRatio { get; init; } = 1.8f;
    public float MinHoldSeconds { get; init; } = 3f;
    public float HoldSeconds { get; init; } = 9f;
    public float HandsSeconds { get; init; } = 6f;
    public float GlideSecondsMin { get; init; } = 1.4f;
    public float GlideSecondsMax { get; init; } = 4.2f;
    public float GlideDegreesFull { get; init; } = 120f;
    public float GlideLift { get; init; } = 3.5f;
    public int MaxWaiting { get; init; } = 40;
    public IReadOnlyDictionary<string, float> Weights { get; init; } = new Dictionary<string, float>();

    public float WeightOf(string kind) => kind is not null && Weights.TryGetValue(kind, out var weight) ? MathF.Max(0f, weight) : 0f;

    public static DirectorRules FromTable(float holdSeconds)
    {
        static float N(string key, float fallback) => AttentionTable.Number("director", key, fallback);
        return new()
        {
            SizeFloor = Math.Clamp(N("size_floor", 0.3f), 0f, 1f),
            FreshSeconds = Math.Clamp(N("fresh_seconds", 75f), 5f, 3600f),
            DistanceCost = Math.Clamp(N("distance_cost", 0.25f), 0f, 1f),
            RevisitSeconds = Math.Clamp(N("revisit_seconds", 240f), 0f, 36000f),
            PlaceDegrees = Math.Clamp(N("place_degrees", 6f), 0f, 180f),
            PlaceSeconds = Math.Clamp(N("place_seconds", 40f), 0f, 36000f),
            PlaceCost = Math.Clamp(N("place_cost", 0.7f), 0f, 1f),
            MinScore = MathF.Max(0f, N("min_score", 8f)),
            InterruptRatio = MathF.Max(1f, N("interrupt_ratio", 1.8f)),
            MinHoldSeconds = Math.Clamp(N("min_hold_seconds", 3f), 0f, 60f),
            HoldSeconds = Math.Clamp(holdSeconds, 2f, 120f),
            HandsSeconds = Math.Clamp(N("hands_seconds", 6f), 0f, 600f),
            GlideSecondsMin = Math.Clamp(N("glide_seconds_min", 1.4f), 0.1f, 30f),
            GlideSecondsMax = Math.Clamp(N("glide_seconds_max", 4.2f), 0.1f, 30f),
            GlideDegreesFull = Math.Clamp(N("glide_degrees_full", 120f), 1f, 180f),
            GlideLift = Math.Clamp(N("glide_lift", 3.5f), 0f, 20f),
            MaxWaiting = Math.Clamp((int)N("max_waiting", 40f), 1, 500),
            Weights = AttentionTable.Numbers("director_weights")
        };
    }
}

/// <summary>
/// The way from one view to another: the great circle on the globe, the straight line on the flat
/// map (across the date line where that is shorter), easing out and in, and rising in the middle
/// the further it goes, so that a watcher sees where the camera went. Pure.
/// </summary>
public readonly struct DirectorPath
{
    private readonly DirectorView _from, _to;
    private readonly bool _flat;
    private readonly float _lift;
    public readonly float Seconds;
    public readonly float Degrees;

    public DirectorPath(DirectorView from, DirectorView to, bool flat, DirectorRules rules)
    {
        _from = from;
        _to = to;
        _flat = flat;
        Degrees = DirectorView.Degrees(from.Latitude, from.Longitude, to.Latitude, to.Longitude);
        var far = Math.Clamp(Degrees / MathF.Max(1f, rules.GlideDegreesFull), 0f, 1f);
        _lift = rules.GlideLift * far;
        Seconds = rules.GlideSecondsMin + MathF.Max(0f, rules.GlideSecondsMax - rules.GlideSecondsMin) * far;
    }

    public DirectorView At(float seconds)
    {
        if (seconds >= Seconds) return _to;
        var linear = Seconds <= 0f ? 1f : Math.Clamp(seconds / Seconds, 0f, 1f);
        var t = linear * linear * linear * (linear * (linear * 6f - 15f) + 10f);
        var distance = _from.Distance + (_to.Distance - _from.Distance) * t + _lift * MathF.Sin(MathF.PI * t);
        if (_flat)
        {
            var across = (float)Math.IEEERemainder(_to.Longitude - _from.Longitude, 360.0);
            return new(_from.Latitude + (_to.Latitude - _from.Latitude) * t, Wrap(_from.Longitude + across * t), distance);
        }
        var (latitude, longitude) = Along(t);
        return new(latitude, longitude, distance);
    }

    private (float Latitude, float Longitude) Along(float t)
    {
        const float rad = MathF.PI / 180f;
        var angle = Degrees * rad;
        // Beside each other, or exactly opposite where every way is as short: the straight line of the figures.
        if (angle < 1e-3f || angle > MathF.PI - 1e-3f)
        {
            var across = (float)Math.IEEERemainder(_to.Longitude - _from.Longitude, 360.0);
            return (_from.Latitude + (_to.Latitude - _from.Latitude) * t, Wrap(_from.Longitude + across * t));
        }
        var a = MathF.Sin((1f - t) * angle) / MathF.Sin(angle);
        var b = MathF.Sin(t * angle) / MathF.Sin(angle);
        var (x1, y1, z1) = Vector(_from);
        var (x2, y2, z2) = Vector(_to);
        var x = a * x1 + b * x2;
        var y = a * y1 + b * y2;
        var z = a * z1 + b * z2;
        return (MathF.Atan2(z, MathF.Sqrt(x * x + y * y)) / rad, Wrap(MathF.Atan2(y, x) / rad));
    }

    private static (float X, float Y, float Z) Vector(DirectorView view)
    {
        const float rad = MathF.PI / 180f;
        var flat = MathF.Cos(view.Latitude * rad);
        return (flat * MathF.Cos(view.Longitude * rad), flat * MathF.Sin(view.Longitude * rad), MathF.Sin(view.Latitude * rad));
    }

    private static float Wrap(float longitude) => (float)Math.IEEERemainder(longitude, 360.0);
}

public enum DirectorPhase { Idle, Gliding, Holding }

/// <param name="Move">The camera belongs at <paramref name="View"/> this frame. False: it is left where it is.</param>
/// <param name="Subject">What is being shown, or null. The caption names it.</param>
public readonly record struct DirectorFrame(DirectorPhase Phase, bool Move, DirectorView View, DirectorEvent Subject);

/// <summary>
/// The camera that chooses for itself where to look while the world is watched. It keeps the news
/// it has not shown yet, goes to the weightiest, holds there and then goes on; while a hand is on
/// the map, and for some seconds after, it does not move at all. It knows nothing of the engine or
/// of the campaign: it is given events and a clock, and says where the camera should stand.
/// </summary>
public sealed class DirectorCamera
{
    private readonly record struct Waiting(DirectorEvent Event, double SeenAt);

    private readonly List<Waiting> _waiting = new();
    private readonly Dictionary<string, double> _shownAt = new(StringComparer.Ordinal);
    private readonly List<(float Latitude, float Longitude, double At)> _places = new();
    private DirectorRules _rules = new();
    private DirectorEvent _subject;
    private DirectorPath _path;
    private DirectorPhase _phase;
    private double _phaseStarted;
    private double _handsUntil = double.NegativeInfinity;

    public DirectorPhase Phase => _phase;
    public DirectorEvent Subject => _subject;
    public int WaitingCount => _waiting.Count;

    public DirectorRules Rules { get => _rules; set => _rules = value ?? new(); }

    /// <summary>Another world is on screen, or the director was switched off: nothing of the old one is news.</summary>
    public void Reset()
    {
        _waiting.Clear();
        _shownAt.Clear();
        _places.Clear();
        _handsUntil = double.NegativeInfinity;
        Stop();
    }

    /// <summary>News. The same event told again is the same event; the least of them give way past the limit.</summary>
    public void Offer(DirectorEvent news, double now)
    {
        if (news is null || _rules.WeightOf(news.Kind) <= 0f) return;
        if (!float.IsFinite(news.Latitude) || !float.IsFinite(news.Longitude)) return;
        for (var i = 0; i < _waiting.Count; i++)
            if (string.Equals(_waiting[i].Event.Key, news.Key, StringComparison.Ordinal)) return;
        _waiting.Add(new(news, now));
        while (_waiting.Count > _rules.MaxWaiting)
        {
            var least = 0;
            for (var i = 1; i < _waiting.Count; i++)
                if (Weight(_waiting[i].Event, _rules) < Weight(_waiting[least].Event, _rules)) least = i;
            _waiting.RemoveAt(least);
        }
    }

    /// <summary>A hand is on the map: the camera is the hand's now, and for a while after.</summary>
    public void Hands(double now)
    {
        _handsUntil = Math.Max(_handsUntil, now + _rules.HandsSeconds);
        Stop();
    }

    public bool HandsOn(double now) => now < _handsUntil;

    /// <param name="view">Where the camera is.</param>
    /// <param name="blocked">Something covers the map, or another camera owns it: stand still.</param>
    public DirectorFrame Tick(double now, DirectorView view, bool flat, bool blocked)
    {
        Forget(now);
        if (blocked || HandsOn(now)) { Stop(); return new(DirectorPhase.Idle, false, view, null); }

        var elapsed = now - _phaseStarted;
        if (_phase == DirectorPhase.Gliding)
        {
            if (elapsed < _path.Seconds) return new(_phase, true, _path.At((float)elapsed), _subject);
            _phase = DirectorPhase.Holding;
            _phaseStarted = now;
            return new(_phase, true, _path.At(_path.Seconds), _subject);
        }
        if (_phase == DirectorPhase.Holding)
        {
            if (elapsed < _rules.HoldSeconds)
            {
                var louder = elapsed >= _rules.MinHoldSeconds ? Choose(now, view) : null;
                if (louder is null || Weight(louder, _rules) < Weight(_subject, _rules) * _rules.InterruptRatio)
                    return new(_phase, false, view, _subject);
                return Go(louder, now, view, flat);
            }
            Stop();
        }
        return Choose(now, view) is { } next ? Go(next, now, view, flat) : new(DirectorPhase.Idle, false, view, null);
    }

    private DirectorFrame Go(DirectorEvent next, double now, DirectorView view, bool flat)
    {
        _subject = next;
        _path = new(view, new(next.Latitude, next.Longitude, next.Distance), flat, _rules);
        _phase = DirectorPhase.Gliding;
        _phaseStarted = now;
        _shownAt[next.Key] = now;
        _places.Add((next.Latitude, next.Longitude, now));
        return new(_phase, true, _path.At(0f), _subject);
    }

    private void Stop()
    {
        _phase = DirectorPhase.Idle;
        _subject = null;
    }

    private void Forget(double now)
    {
        _waiting.RemoveAll(w => now - w.SeenAt >= _rules.FreshSeconds);
        _places.RemoveAll(p => now - p.At >= _rules.PlaceSeconds);
        if (_shownAt.Count <= 512) return;
        var old = new List<string>();
        foreach (var (key, at) in _shownAt)
            if (now - at >= _rules.RevisitSeconds) old.Add(key);
        foreach (var key in old) _shownAt.Remove(key);
    }

    private DirectorEvent Choose(double now, DirectorView view)
    {
        DirectorEvent best = null;
        var bestScore = _rules.MinScore;
        foreach (var waiting in _waiting)
        {
            var lastShown = _shownAt.TryGetValue(waiting.Event.Key, out var at) ? now - at : double.PositiveInfinity;
            var score = Score(waiting.Event, now - waiting.SeenAt, lastShown, SecondsSincePlace(waiting.Event, now), view, _rules);
            if (score < bestScore) continue;
            if (best is not null && score == bestScore && string.CompareOrdinal(waiting.Event.Key, best.Key) >= 0) continue;
            best = waiting.Event;
            bestScore = score;
        }
        return best;
    }

    private double SecondsSincePlace(DirectorEvent news, double now)
    {
        var since = double.PositiveInfinity;
        foreach (var place in _places)
            if (DirectorView.Degrees(place.Latitude, place.Longitude, news.Latitude, news.Longitude) <= _rules.PlaceDegrees)
                since = Math.Min(since, now - place.At);
        return since;
    }

    /// <summary>What an event weighs by itself: its kind and the size of the countries in it.</summary>
    public static float Weight(DirectorEvent news, DirectorRules rules)
    {
        if (news is null) return 0f;
        var size = float.IsFinite(news.Size) ? Math.Clamp(news.Size, 0f, 1f) : 0f;
        return rules.WeightOf(news.Kind) * (rules.SizeFloor + (1f - rules.SizeFloor) * size);
    }

    /// <summary>
    /// What a place is worth a look right now: its weight, less for being old news, for lying far
    /// from where the camera is, and for having been shown - it, or the ground it stands on - lately.
    /// </summary>
    public static float Score(DirectorEvent news, double secondsKnown, double secondsSinceShown, double secondsSincePlace,
        DirectorView view, DirectorRules rules)
    {
        var fresh = (float)Math.Clamp(1.0 - secondsKnown / Math.Max(0.001, rules.FreshSeconds), 0.0, 1.0);
        var way = DirectorView.Degrees(view.Latitude, view.Longitude, news.Latitude, news.Longitude) / 180f;
        var near = 1f - rules.DistanceCost * way;
        var rested = rules.RevisitSeconds <= 0f || double.IsPositiveInfinity(secondsSinceShown) ? 1f
            : (float)Math.Clamp(secondsSinceShown / rules.RevisitSeconds, 0.0, 1.0);
        var ground = rules.PlaceSeconds <= 0f || double.IsPositiveInfinity(secondsSincePlace) ? 1f
            : 1f - rules.PlaceCost * (float)Math.Clamp(1.0 - secondsSincePlace / rules.PlaceSeconds, 0.0, 1.0);
        // Squared: what was shown a minute ago must not slip back in while it is still half fresh.
        return Weight(news, rules) * fresh * near * rested * rested * ground;
    }
}
