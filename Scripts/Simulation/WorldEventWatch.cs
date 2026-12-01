using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>Where something between two countries stands on the map.</summary>
public static class WorldPlaces
{
    /// <summary>
    /// Between two neighbouring capitals, else at the capital it concerns: where the blow fell for
    /// a war, where it was done for the rest. A movement has no capital worth marking, so its
    /// host's is the place.
    /// </summary>
    public static bool TryOf(Campaign c, int actorId, int targetId, string kind, out float latitude, out float longitude)
    {
        latitude = longitude = 0f;
        if (c is null) return false;
        var actor = c.NationById(actorId);
        var target = c.NationById(targetId);
        if (actor?.Movement is not null && target is not null) (actor, target) = (target, null);
        if (actor is null && target is null) return false;
        if (actor is not null && target is not null && target.Movement is null)
        {
            var dLon = target.CapitalLongitude - actor.CapitalLongitude;
            while (dLon > 180f) dLon -= 360f;
            while (dLon < -180f) dLon += 360f;
            if (MathF.Abs(target.CapitalLatitude - actor.CapitalLatitude) + MathF.Abs(dLon) < 18f)
            {
                latitude = (actor.CapitalLatitude + target.CapitalLatitude) * 0.5f;
                longitude = actor.CapitalLongitude + dLon * 0.5f;
                return true;
            }
            if (kind is "war_started" or "border_war" or "world_war_began" or
                "nuclear_strike" or "nuclear_retaliation" or "nuclear_devastation") actor = target;
        }
        var at = actor ?? target;
        if (at.CapitalLatitude == 0f && at.CapitalLongitude == 0f) return false;
        latitude = at.CapitalLatitude;
        longitude = at.CapitalLongitude;
        return true;
    }
}

/// <summary>
/// What has happened in the world since it was last asked, as places for the director's camera:
/// the chronicle's lines, and what the map itself shows and no line says - a capital that fell, a
/// country that has no land any more, one that has appeared. Only reads the campaign, and remembers
/// nothing the save should carry. Ask it under the campaign's read lock.
/// </summary>
public sealed class WorldEventWatch
{
    private const int ToldDays = 12;

    private Campaign _world;
    private long _seen;
    private int _day = int.MinValue;
    private readonly Dictionary<int, (int Province, bool Held)> _capitals = new();
    private readonly HashSet<int> _landed = new();
    private readonly Dictionary<int, int> _toldOn = new();

    /// <summary>Forget the world: the next question meets it for the first time.</summary>
    public void Reset()
    {
        _world = null;
        _day = int.MinValue;
        _capitals.Clear();
        _landed.Clear();
        _toldOn.Clear();
    }

    /// <summary>Whether asking now could find anything: a line has been written or a day has passed.</summary>
    public bool Due(Campaign c) =>
        c is not null && (!ReferenceEquals(c, _world) || c.ElapsedDays != _day || Latest(c) > _seen);

    /// <summary>
    /// News since the last call, oldest first. A world met for the first time tells what its
    /// chronicle has of the last weeks, so a watcher who has just sat down has something to see.
    /// </summary>
    public IReadOnlyList<DirectorEvent> Fresh(Campaign c)
    {
        if (c is null) return Array.Empty<DirectorEvent>();
        var met = !ReferenceEquals(c, _world);
        if (met)
        {
            Reset();
            _world = c;
            _seen = 0;
        }
        if (!met && c.ElapsedDays == _day && Latest(c) <= _seen) return Array.Empty<DirectorEvent>();

        var news = new List<DirectorEvent>();
        WorldSizes sizes = null;
        WorldSizes Sizes() => sizes ??= new WorldSizes(c, AttentionTable.Number("world", "big_share", 0.06f));
        Lines(c, Sizes, news);
        if (met || c.ElapsedDays != _day) TheMap(c, Sizes, news, silent: met);
        _day = c.ElapsedDays;
        return news;
    }

    private static long Latest(Campaign c) => c.Chronicle.Entries.Count > 0 ? c.Chronicle.Entries[^1].Sequence : 0;

    private void Lines(Campaign c, Func<WorldSizes> sizes, List<DirectorEvent> news)
    {
        var kinds = AttentionTable.Words("director_events");
        var maxAge = (int)AttentionTable.Number("director", "max_age_days", 60f);
        var lines = c.Chronicle.Entries;
        var first = lines.Count;
        while (first > 0 && lines[first - 1].Sequence > _seen && c.ElapsedDays - lines[first - 1].Day <= maxAge) first--;
        for (var i = first; i < lines.Count; i++)
        {
            var line = lines[i];
            if (!line.Public || !kinds.TryGetValue(line.Kind, out var kind) || kind.Length == 0) continue;
            if (!Place(c, line, kind, out var latitude, out var longitude)) continue;
            var actor = c.NationById(line.ActorId);
            var target = c.NationById(line.TargetId);
            if (kind is "union" or "founded" or "secession" or "civil_war" or "collapse")
            {
                if (actor is not null) _toldOn[actor.Id] = c.ElapsedDays;
                if (target is not null && kind is "union") _toldOn[target.Id] = c.ElapsedDays;
            }
            var size = MathF.Max(sizes().Of(actor), sizes().Of(target));
            news.Add(new(kind + ":" + line.ActorId + ":" + line.TargetId + ":" + line.Day, kind, size, line.Day,
                latitude, longitude, DistanceFor(size), NewsFeed.TextFor(c, line)));
        }
        _seen = Latest(c);
    }

    /// <summary>What the map says by itself: capitals fallen, countries gone and countries come.</summary>
    private void TheMap(Campaign c, Func<WorldSizes> sizes, List<DirectorEvent> news, bool silent)
    {
        var control = c.ProvinceController;
        var nations = c.ActiveNations;
        var standing = new HashSet<int>();
        for (var i = 0; i < nations.Count; i++)
        {
            var n = nations[i];
            if (n.Landless || IsRising(n) || !c.HasOwnedLand(n)) continue;
            standing.Add(n.Id);
            if (!silent && !_landed.Contains(n.Id) && !WasTold(n.Id, c.ElapsedDays))
                Add(c, news, "founded:" + n.Id, "founded", sizes().Of(n), n, Loc.Format("director.title.founded", n.DisplayName));

            var capital = n.CapitalProvinceId;
            if (capital <= 0 || control is null || capital >= control.Length) { _capitals.Remove(n.Id); continue; }
            var held = control[capital] == n.MapIndex;
            var fell = !silent && !held && _capitals.TryGetValue(n.Id, out var before) && before.Province == capital && before.Held;
            _capitals[n.Id] = (capital, held);
            if (!fell || c.NationByMapIndex(control[capital]) is not { } taker || !CampaignDiplomacy.AtWar(c, n.Id, taker.Id)) continue;
            Add(c, news, "capital:" + n.Id + ":" + c.ElapsedDays, "capital", MathF.Max(sizes().Of(n), sizes().Of(taker) * 0.7f), n,
                Loc.Format("director.title.capital", CountryNames.Capital(n), n.DisplayName, taker.DisplayName));
        }
        if (!silent)
            foreach (var id in _landed)
                if (!standing.Contains(id) && c.NationById(id) is { } gone && !WasTold(id, c.ElapsedDays))
                    Add(c, news, "gone:" + id, "gone", MathF.Max(0.25f, sizes().Of(gone)), gone,
                        Loc.Format("director.title.gone", gone.DisplayName));
        _landed.Clear();
        _landed.UnionWith(standing);
    }

    /// <summary>A rising is a side in somebody's civil war, not a country on the map.</summary>
    private static bool IsRising(Nation n) => n.Movement is not null || n.Name.StartsWith("rising:", StringComparison.Ordinal);

    private bool WasTold(int nationId, int today) => _toldOn.TryGetValue(nationId, out var day) && today - day <= ToldDays;

    private static void Add(Campaign c, List<DirectorEvent> news, string key, string kind, float size, Nation at, string title)
    {
        var latitude = at.CapitalLatitude;
        var longitude = at.CapitalLongitude;
        if (latitude == 0f && longitude == 0f) return;
        news.Add(new(key, kind, size, c.ElapsedDays, latitude, longitude, DistanceFor(size), title));
    }

    private static bool Place(Campaign c, ChronicleEntry line, string kind, out float latitude, out float longitude)
    {
        // A weapon is looked at where it fell: the line names the region, as it was called then.
        if (kind == "nuclear" && line.Place.Length > 0)
        {
            var region = c.States.Find(s => s.Name == line.Place || s.DisplayName == line.Place);
            if (region is not null)
            {
                (latitude, longitude) = Movements.CentreOf(c, region);
                if (latitude != 0f || longitude != 0f) return true;
            }
        }
        return WorldPlaces.TryOf(c, line.ActorId, line.TargetId, line.Kind, out latitude, out longitude);
    }

    /// <summary>A small country is looked at from near, a great one from far enough to see it.</summary>
    private static float DistanceFor(float size)
    {
        var close = AttentionTable.Number("director", "view_close", 6.2f);
        var far = AttentionTable.Number("director", "view_far", 10.5f);
        return close + MathF.Max(0f, far - close) * Math.Clamp(size, 0f, 1f);
    }
}
