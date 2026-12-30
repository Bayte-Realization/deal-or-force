using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>How much of the world a country is, 0 to 1: the share of its output and its people that counts as big.</summary>
public sealed class WorldSizes
{
    private readonly double _gdp, _people;
    private readonly float _bigShare;

    public WorldSizes(Campaign c, float bigShare)
    {
        _bigShare = MathF.Max(0.0005f, bigShare);
        var nations = c.ActiveNations;
        for (var i = 0; i < nations.Count; i++)
        {
            if (nations[i].Population <= 0) continue;
            _gdp += Math.Max(0f, nations[i].Gdp);
            _people += nations[i].Population;
        }
    }

    public float Of(Nation n) => n is null ? 0f : Share(Math.Max(0f, n.Gdp), Math.Max(0L, n.Population));

    public float Of(Campaign c, StrategicWar war)
    {
        if (war is null) return 0f;
        double gdp = 0, people = 0;
        for (var side = 0; side < 2; side++)
            foreach (var id in war.Side(side == 0))
                if (c.NationById(id) is { } n) { gdp += Math.Max(0f, n.Gdp); people += Math.Max(0L, n.Population); }
        return Share(gdp, people);
    }

    /// <summary>The root of the share, so a country a tenth of the biggest still shows.</summary>
    private float Share(double gdp, double people)
    {
        var share = 0.5 * (_gdp > 0 ? gdp / _gdp : 0) + 0.5 * (_people > 0 ? people / _people : 0);
        return (float)Math.Clamp(Math.Sqrt(share / _bigShare), 0.0, 1.0);
    }
}

/// <summary>
/// What a watcher of the world should look at: wars, capitals about to fall, the nuclear alarm,
/// unions, collapses, countries founded. Nobody's country is the watcher's, so nothing here reads
/// a player, and nothing a played country would be told is here. Reads the campaign only.
/// </summary>
public static class WorldMatters
{
    /// <param name="Route">Where a press goes: "Wars", "Defcon", "Movements" or "Place" (a country on the map).</param>
    public sealed record Entry(Matter Matter, string Title, string Why, string Route, int TargetId)
    {
        internal CapitalPeril.Notice Capital { get; init; }
        internal WarScoreBadge Score { get; init; }
    }

    /// <summary>Every matter of the world today, what counts most first.</summary>
    public static List<Entry> Read(Campaign c)
    {
        var entries = new List<Entry>();
        if (c is null) return entries;
        var sizes = new WorldSizes(c, AttentionTable.Number("world", "big_share", 0.06f));
        var freshDays = Math.Max(1f, AttentionTable.Number("world", "fresh_days", 45f));
        NuclearAlarm(c, entries);
        Wars(c, sizes, freshDays, entries);
        Capitals(c, sizes, entries);
        Events(c, sizes, freshDays, entries);
        return MatterRanking.Rank(entries, e => e.Matter, MatterWeights.World);
    }

    private static void NuclearAlarm(Campaign c, List<Entry> entries)
    {
        var alarmFrom = (int)AttentionTable.Number("world", "nuclear_alarm_level", 3f);
        if (!DefconSystem.Enabled(c) || DefconSystem.CurrentLevel(c) > alarmFrom) return;
        var level = DefconSystem.CurrentLevel(c);
        DefconSystem.EvaluateTarget(c, out var hotspot);
        entries.Add(new(new("obs_defcon", "nuclear_alert", (5 - level) / 4f), Loc.Get(DefconSystem.LevelBadge(level)),
            string.IsNullOrEmpty(hotspot) ? Loc.Get(DefconSystem.LevelDescription(level)) : hotspot, "Defcon", -1));
    }

    private static void Wars(Campaign c, WorldSizes sizes, float freshDays, List<Entry> entries)
    {
        var open = Warfare.OpenWars(c);
        for (var i = 0; i < open.Count; i++)
        {
            var war = open[i];
            if (war.Ended) continue;
            var days = Math.Max(0, c.ElapsedDays - war.StartedDay);
            var size = sizes.Of(c, war);
            var fresh = 1f - days / freshDays;
            var losses = war.AttackerLosses + war.DefenderLosses;
            string key, why;
            if (war.WorldWarDay >= 0)
            {
                key = "war.world";
                why = Loc.Format("matter.world.why_world_war", war.BelligerentCount, Fmt.People(losses));
            }
            else if (fresh > 0f)
            {
                key = "war.new";
                why = Loc.Format("matter.world.why_war_new", days, war.BelligerentCount);
            }
            else
            {
                key = "war.old";
                why = Loc.Format("matter.world.why_war_old", days, Fmt.People(losses), war.WarScore.ToString("+0;−0;0", Loc.Culture));
            }
            // A war's weight is whose it is and what it has cost: ten million lost is as bad as they get.
            var toll = MathF.Min(1f, MathF.Sqrt(MathF.Max(0f, losses) / 10_000_000f));
            var severity = MathF.Min(1f, size * 0.7f + toll * 0.3f);
            entries.Add(new(new("obs_war:" + war.Id, key, severity, -1, MathF.Max(0f, fresh)),
                WarNames.Of(c, war), why, "Wars", war.Id) { Score = WarScoreBadge.Read(c, war) });
        }
    }

    private static void Capitals(Campaign c, WorldSizes sizes, List<Entry> entries)
    {
        var rings = (int)AttentionTable.Number("world", "capital_rings", CapitalPeril.DefaultRings);
        HashSet<int> asked = null;
        var open = Warfare.OpenWars(c);
        for (var i = 0; i < open.Count; i++)
        {
            var war = open[i];
            if (war.Ended) continue;
            for (var side = 0; side < 2; side++)
                foreach (var id in war.Side(side == 0))
                {
                    if (!(asked ??= new()).Add(id) || c.NationById(id) is not { Landless: false } n) continue;
                    var peril = CapitalPeril.Of(c, n, rings);
                    if (peril.Danger <= 0f) continue;
                    var enemy = c.NationById(peril.EnemyId)?.DisplayName ?? "";
                    var size = sizes.Of(n);
                    var capital = CountryNames.Capital(n);
                    var notice = new CapitalPeril.Notice(id, n.CapitalProvinceId, peril.EnemyId, peril.Provinces);
                    entries.Add(peril.Fallen
                        ? new(new("obs_capital:" + id, "capital_lost", size),
                            Loc.Format("matter.world.capital_lost", capital, n.DisplayName),
                            Loc.Format("matter.world.why_capital_lost", enemy), "Place", id) { Capital = notice }
                        : new(new("obs_capital:" + id, "capital_danger", MathF.Min(1f, peril.Danger * 0.5f + size * 0.5f), -1, peril.Danger),
                            Loc.Format("matter.world.capital_danger", capital, n.DisplayName),
                            Loc.Format("matter.world.why_capital_danger", enemy, peril.Provinces), "Place", id) { Capital = notice });
                }
        }
    }

    /// <summary>Unions, collapses, countries founded and the like, off the chronicle's public lines of the last weeks.</summary>
    private static void Events(Campaign c, WorldSizes sizes, float freshDays, List<Entry> entries)
    {
        var kinds = AttentionTable.Words("world_events");
        if (kinds.Count == 0) return;
        var limit = (int)AttentionTable.Number("world", "max_events", 24f);
        var told = new HashSet<(string, int)>();
        var lines = c.Chronicle.Entries;
        for (var i = lines.Count - 1; i >= 0 && limit > 0; i--)
        {
            var line = lines[i];
            var age = c.ElapsedDays - line.Day;
            if (age > freshDays) break;
            if (!line.Public || !kinds.TryGetValue(line.Kind, out var kind) || kind.Length == 0) continue;
            var subject = SubjectOf(c, line, kind);
            if (subject is null || !told.Add((kind, subject.Id))) continue;
            limit--;
            entries.Add(new(new("obs_event:" + line.Sequence, kind, sizes.Of(subject), -1, 1f - age / freshDays),
                Loc.Format("matter.world.title", Loc.Get("matter.world.kind." + kind), subject.DisplayName),
                NewsFeed.TextFor(c, line), "Place", subject.Id));
        }
    }

    /// <summary>Whose country the line is about: the one it happened to, where that is not the one who did it.</summary>
    private static Nation SubjectOf(Campaign c, ChronicleEntry line, string kind)
    {
        var actor = c.NationById(line.ActorId);
        var target = c.NationById(line.TargetId);
        return kind is "civil_war" or "nuclear_strike" ? target ?? actor : actor ?? target;
    }
}
