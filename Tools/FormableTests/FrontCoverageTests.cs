using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Tools;

/// <summary>
/// Fronts run along the whole of the contact with the enemy, with every country on it (7 December
/// 2026, the owner's question). On the 2024 world and the real map: every (province, enemy) pair
/// where a country at war touches ground held by anybody it is fighting - the enemy leader, an ally
/// who joined, an ally's ally on our side - is on a front (FrontCoverageAudit), for the general
/// staff's war fronts and for a player's whole front; the fronts follow the line when it moves by a
/// capture and when it moves any other way (a peace, a transfer: FrontsBehind); no front faces a
/// country at peace; and a player who drew a front along one enemy's border is told what of the war
/// it leaves to nobody (BorderFronts.Unplanned).
/// </summary>
public static class FrontCoverageTests
{
    static int _passed;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL front coverage: " + text);
        _passed++;
        Console.WriteLine("PASS front coverage: " + text);
    }

    [TestSuite("--front-coverage-only", Order = 2920, IncludeInDefaultRun = true,
        Description = "Fronts cover the whole contact with every enemy, follow the line, and face nobody at peace")]
    public static void Run()
    {
        _passed = 0;
        GeneralStaff();
        Player();
        Console.WriteLine("front coverage: " + _passed + " checks");
    }

    /// <summary>The 2024 world on the real map, a fresh map for every campaign.</summary>
    static Campaign World(int seed)
    {
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var why))
            throw new Exception("FAIL front coverage: the world map: " + why);
        var c = Campaign.CreateBootstrap(seed);
        c.AttachProvinceTopology(map);
        c.Defines.HoursPerTick = 24;
        c.Battles.Clear();
        return c;
    }

    static Nation Tag(Campaign c, string tag) =>
        c.NationByTag(tag) ?? throw new Exception("FAIL front coverage: no " + tag + " in the bootstrap world");

    static string Gaps(Campaign c, FrontCoverageAudit.Result result, bool lines = false) =>
        string.Join("; ", result.Countries.SelectMany(row => lines ? row.LineGaps : row.WarGaps).Take(6)
            .Select(gap => FrontCoverageAudit.Describe(c, gap)));

    static FrontCoverageAudit.Country Row(FrontCoverageAudit.Result result, Nation nation) =>
        result.Countries.FirstOrDefault(row => row.NationId == nation.Id) ?? new FrontCoverageAudit.Country();

    /// <summary>Land provinces this country holds next to that one's.</summary>
    static HashSet<int> Touching(Campaign c, Nation own, Nation other)
    {
        var map = c.ProvinceMap;
        var control = c.ProvinceController;
        var result = new HashSet<int>();
        for (var p = 1; p <= map.ProvinceCount; p++)
            if (control[p] == own.MapIndex && !map.IsWater(p) &&
                map.Neighbors[p].Any(n => !map.IsWater(n) && control[n] == other.MapIndex)) result.Add(p);
        return result;
    }

    /// <summary>The computer's war fronts: the opening war, a coalition on both sides, a moving line.</summary>
    static void GeneralStaff()
    {
        var c = World(20261207);
        var (rus, ukr, blr, pol, mda) = (Tag(c, "RUS"), Tag(c, "UKR"), Tag(c, "BLR"), Tag(c, "POL"), Tag(c, "MDA"));
        var war = c.Wars.First(w => !w.Ended && w.Opposes(rus.Id, ukr.Id));
        Warfare.RebuildFronts(c);

        var opening = FrontCoverageAudit.Measure(c);
        Check(opening.Pairs > 0 && opening.WarPairs == opening.Pairs,
            $"the opening wars: {opening.WarPairs}/{opening.Pairs} contact pairs of {opening.Countries.Count} countries on a front {Gaps(c, opening)}");
        Check(Row(opening, ukr).Pairs > 0 && Row(opening, rus).Pairs > 0, "Ukraine and Russia both touch the enemy");

        // Belarus joins Russia's war. Ukraine's front now runs along two enemies.
        var blrBorder = Touching(c, ukr, blr);
        Check(blrBorder.Count > 0, $"Ukraine borders Belarus ({blrBorder.Count} provinces)");
        Check(!blrBorder.Any(war.DefenderFront.Contains) || blrBorder.All(p => Touching(c, ukr, rus).Contains(p) && war.DefenderFront.Contains(p)),
            "before Belarus is at war, its border is on no front of Ukraine's (but where it meets Russia's)");
        Check(CampaignDiplomacy.JoinWar(c, war, blr.Id, defending: false), "Belarus joins Russia's war");
        var coalition = FrontCoverageAudit.Measure(c);
        Check(coalition.WarPairs == coalition.Pairs, $"the moment it joins, every pair is on a front again {Gaps(c, coalition)}");
        Check(blrBorder.All(war.DefenderFront.Contains), $"Ukraine's side front takes in all {blrBorder.Count} provinces facing Belarus");
        var faced = new HashSet<int>();
        BorderFronts.EnemiesFacing(c, ukr.Id, war.FriendlyFront(ukr.Id).Where(p => c.ProvinceController[p] == ukr.MapIndex), faced);
        Check(faced.Contains(rus.Id) && faced.Contains(blr.Id), "one front of Ukraine's faces both Russia and Belarus");

        // Poland joins Ukraine's side: its borders with Belarus and with Kaliningrad are front too.
        Check(CampaignDiplomacy.JoinWar(c, war, pol.Id, defending: true), "Poland joins Ukraine's side");
        var allied = FrontCoverageAudit.Measure(c);
        var polRow = Row(allied, pol);
        Check(polRow.Pairs > 0 && polRow.WarPairs == polRow.Pairs,
            $"Poland's {polRow.Pairs} pairs facing Belarus and Russia are on its side's front {Gaps(c, allied)}");
        Check(allied.WarPairs == allied.Pairs, "and nobody else's coverage slipped");

        // Moldova is at peace with everybody here: no front faces it.
        var moldova = Touching(c, ukr, mda);
        var map = c.ProvinceMap;
        var onlyMoldova = moldova.Where(p => !map.Neighbors[p].Any(n => !map.IsWater(n) &&
            (c.ProvinceController[n] == rus.MapIndex || c.ProvinceController[n] == blr.MapIndex))).ToList();
        Check(onlyMoldova.Count > 0 && !onlyMoldova.Any(war.DefenderFront.Contains),
            $"none of the {onlyMoldova.Count} provinces that face only Moldova is on a war front");
        Check(!BorderFronts.WholeFront(c, ukr.Id).Overlaps(onlyMoldova), "nor on the whole front");

        // The line moves by a capture: the war is marked moved, the next step redraws it.
        var deep = Touching(c, ukr, rus).OrderBy(p => p).First();
        var behind = map.Neighbors[deep].First(n => !map.IsWater(n) && c.ProvinceController[n] == ukr.MapIndex && !war.DefenderFront.Contains(n));
        c.SetProvinceController(deep, (ushort)rus.MapIndex);
        war.FrontDirty = true;
        Check(Warfare.FrontsBehind(c), "a capture leaves the fronts behind the map");
        RunDay(c);
        var captured = FrontCoverageAudit.Measure(c);
        Check(captured.StalePairs == 0 && captured.WarPairs + captured.PendingPairs == captured.Pairs,
            $"a day after a capture every pair is on a front or about to be ({captured.PendingPairs} pending) {Gaps(c, captured)}");
        Check(c.ProvinceController[behind] != ukr.MapIndex || war.DefenderFront.Contains(behind),
            $"the province behind the captured one (#{behind}) is front now");

        // The line moves some other way - ground handed over, as a peace or a transfer between allies
        // does it - and nothing marks a war moved. The front still follows by the next day.
        Warfare.RebuildFronts(c);
        var quiet = Touching(c, ukr, blr).OrderByDescending(p => p).First();
        var inland = map.Neighbors[quiet].Where(n => !map.IsWater(n) && c.ProvinceController[n] == ukr.MapIndex &&
            !war.DefenderFront.Contains(n)).OrderBy(n => n).ToList();
        Check(inland.Count > 0, $"Ukraine holds ground behind #{quiet}, off the front");
        c.SetProvinceController(quiet, (ushort)blr.MapIndex);
        foreach (var w in Warfare.LiveWars(c)) w.FrontDirty = false;
        Check(Warfare.FrontsBehind(c), "ground handed over without a capture leaves the fronts behind the map");
        var handed = FrontCoverageAudit.Measure(c);
        Check(handed.WarPairs < handed.Pairs && handed.StalePairs == 0,
            $"until they are redrawn, {handed.Pairs - handed.WarPairs} pair(s) face Belarus on no front, and the next day's first step will redraw them");
        // Before 7 December nothing did until the five-day redraw: the switch puts that back.
        c.Defines.FrontsFollowTheMap = false;
        Check(FrontCoverageAudit.Measure(c).StalePairs > 0, "with the redraw switched off they would wait on no front");
        Warfare.Tick(c);
        Check(inland.Any(p => c.ProvinceController[p] == ukr.MapIndex && !war.DefenderFront.Contains(p)),
            "and a day's warfare pass would leave them there");
        c.Defines.FrontsFollowTheMap = true;
        // The warfare pass of a new day alone: nothing else in the day may happen to redraw them.
        Warfare.Tick(c);
        var followed = FrontCoverageAudit.Measure(c);
        Check(followed.StalePairs == 0 && followed.WarPairs + followed.PendingPairs == followed.Pairs,
            $"the next day's warfare pass redraws them before the staff looks: no pair left stale {Gaps(c, followed)}");
        Check(inland.All(p => c.ProvinceController[p] != ukr.MapIndex || war.DefenderFront.Contains(p)),
            $"the {inland.Count} province(s) behind the handed-over one are front now");
        Check(!Warfare.FrontsBehind(c) || Warfare.LiveWars(c).Any(w => w.FrontDirty),
            "and the fronts are as new as the map, unless today's fighting already moved it again");
    }

    /// <summary>Provinces reachable from one over land this country holds.</summary>
    static HashSet<int> OverOwnGround(Campaign c, Nation own, int start)
    {
        var map = c.ProvinceMap;
        var seen = new HashSet<int> { start };
        var queue = new Queue<int>();
        queue.Enqueue(start);
        while (queue.Count > 0)
            foreach (var n in map.Neighbors[queue.Dequeue()])
                if (!map.IsWater(n) && c.ProvinceController[n] == own.MapIndex && seen.Add(n)) queue.Enqueue(n);
        return seen;
    }

    static void RunDay(Campaign c)
    {
        c.IsPaused = false;
        c.TickDay();
    }

    /// <summary>A player's whole front, and a front drawn on one enemy's border.</summary>
    static void Player()
    {
        var c = World(20261208);
        var (rus, ukr, blr) = (Tag(c, "RUS"), Tag(c, "UKR"), Tag(c, "BLR"));
        c.ConfigureSinglePlayer(ukr.Id);
        var war = c.Wars.First(w => !w.Ended && w.Opposes(rus.Id, ukr.Id));
        Warfare.RebuildFronts(c);
        var group = c.Armies.Where(a => a.NationId == ukr.Id && a.TemplateId != MilitiaCore.TemplateId && a.EmbarkedFleetId < 0)
            .OrderBy(a => a.Id).ToList();
        foreach (var army in group) { army.BattleId = -1; army.DirectOrder = false; army.Route.Clear(); army.PlannedRoute.Clear(); }
        Check(group.Count >= 10, $"Ukraine fields {group.Count} divisions");

        // One border first: the obvious thing to draw against the enemy leader.
        var rusBorder = Touching(c, ukr, rus).OrderBy(p => p).ToList();
        var anchor = c.ProvinceMap.CenterOf(rusBorder[rusBorder.Count / 2]);
        var east = group.Take(group.Count / 2).Select(a => a.Id).ToList();
        new DrawFrontLineCommand
        {
            IssuerId = ukr.Id, Kind = FrontLineKind.Defence, Provinces = rusBorder, ArmyIds = east,
            BorderNationId = rus.Id, WholeBorder = true,
            StartLatitude = anchor.Latitude, StartLongitude = anchor.Longitude, EndLatitude = anchor.Latitude, EndLongitude = anchor.Longitude
        }.Apply(c);
        var border = c.FrontLines.Single(l => l.NationId == ukr.Id);
        Check(!border.AllEnemies && border.BorderNationId == rus.Id && border.Provinces.Count > 0, $"a front on the Russian border ({border.Provinces.Count} posts)");
        // The whole border is every stretch of it that can be walked to over Ukraine's ground: it
        // came out in three pieces, joined only through provinces touching Russia, and the front
        // took the middle one and left five provinces north of Chernihiv and one by Kherson.
        var reachable = OverOwnGround(c, ukr, border.Provinces.First());
        var missed = rusBorder.Where(p => reachable.Contains(p) && !border.Provinces.Contains(p)).ToList();
        Check(missed.Count == 0, $"it takes every stretch of the Russian border reachable over Ukraine's ground ({missed.Count} missed)");
        var cutOff = rusBorder.Where(p => !reachable.Contains(p)).ToList();
        Check(cutOff.All(p => !border.Provinces.Contains(p)), $"and not the {cutOff.Count} province(s) cut off from it");
        var facing = new HashSet<int>();
        var left = BorderFronts.Unplanned(c, ukr.Id, facing);
        var oneBorder = FrontCoverageAudit.Measure(c, ukr.Id).Countries.Single();
        Check(left == oneBorder.LineGaps.Sum(g => g.Provinces.Count) && left == cutOff.Count,
            $"the planning bar's count of provinces on no front ({left}) is the audit's: " +
            string.Join("; ", oneBorder.LineGaps.Select(g => FrontCoverageAudit.Describe(c, g))));

        // Belarus joins. The border front stays a front on Russia's border; the bar says so.
        Check(CampaignDiplomacy.JoinWar(c, war, blr.Id, defending: false), "Belarus joins Russia's war");
        var blrOnly = Touching(c, ukr, blr).Where(p => !border.Provinces.Contains(p)).ToList();
        left = BorderFronts.Unplanned(c, ukr.Id, facing);
        Check(left >= blrOnly.Count && blrOnly.Count > 0 && facing.Contains(blr.Id),
            $"a front on one border leaves {left} province(s) facing {string.Join("+", facing.Select(id => c.NationById(id).Tag))} to nobody, and says so");

        // The whole front: one press for the rest of the army takes every enemy.
        var west = group.Skip(group.Count / 2).Select(a => a.Id).ToList();
        new DrawFrontLineCommand { IssuerId = ukr.Id, Kind = FrontLineKind.Defence, AllEnemies = true, ArmyIds = west }.Apply(c);
        var whole = c.FrontLines.Single(l => l.NationId == ukr.Id && l.AllEnemies);
        var withWhole = FrontCoverageAudit.Measure(c, ukr.Id).Countries.Single();
        Check(withWhole.HasLines && withWhole.LineProvinces == withWhole.Provinces,
            $"the whole front holds all {withWhole.Provinces} of Ukraine's provinces facing the enemy " +
            string.Join("; ", withWhole.LineGaps.Take(4).Select(g => FrontCoverageAudit.Describe(c, g))));
        Check(BorderFronts.Unplanned(c, ukr.Id) == 0, "and the planning bar has nothing left to offer");
        BorderFronts.EnemiesFacing(c, ukr.Id, whole.Provinces, facing);
        Check(facing.SetEquals(new[] { rus.Id, blr.Id }), "it faces Russia and Belarus, and nobody at peace");

        // The line moves: Russia takes a province of the whole front, Belarus is handed one.
        var map = c.ProvinceMap;
        var taken = whole.Provinces.Where(p => c.ProvinceController[p] == ukr.MapIndex &&
            map.Neighbors[p].Any(n => c.ProvinceController[n] == rus.MapIndex)).OrderBy(p => p).First();
        var given = whole.Provinces.Where(p => c.ProvinceController[p] == ukr.MapIndex &&
            map.Neighbors[p].Any(n => c.ProvinceController[n] == blr.MapIndex)).OrderByDescending(p => p).First();
        c.SetProvinceController(taken, (ushort)rus.MapIndex);
        c.SetProvinceController(given, (ushort)blr.MapIndex);
        var moved = FrontCoverageAudit.Measure(c, ukr.Id).Countries.Single();
        Check(moved.LineProvinces == moved.Provinces && !whole.Provinces.Contains(taken) && !whole.Provinces.Contains(given),
            $"the whole front follows at once: {moved.LineProvinces}/{moved.Provinces}, the lost provinces off it");

        // The visible line: every post of a defensive line has an edge to draw - its holder next to
        // the enemy the post faces - including posts on an ally's ground once Poland joins.
        var pol = Tag(c, "POL");
        Check(CampaignDiplomacy.JoinWar(c, war, pol.Id, defending: true), "Poland joins Ukraine's side");
        BorderFronts.Refresh(c, whole);
        Check(whole.Provinces.Any(p => c.ProvinceController[p] == pol.MapIndex), "the whole front takes in Poland's ground facing the enemy");
        var renderSnap = CampaignRenderSnapshot.Capture(c, CampaignRenderSnapshot.Empty, CountryRankings.Weights.Default, 1);
        var snapshot = new WorldVisualState();
        snapshot.CaptureFrom(c, renderSnap);
        var control = c.ProvinceController;
        var drawable = 0;
        var posts = 0;
        for (var i = 0; i < snapshot.PlayerFrontProvinceCount; i++)
        {
            var entry = snapshot.PlayerFrontProvinces[i];
            if (entry.PlanCode != 64) continue;
            posts++;
            var p = entry.ProvinceId;
            if (control[p] == entry.OwnerMapIndex && map.Neighbors[p].Any(n => !map.IsWater(n) && control[n] == entry.ForeignMapIndex))
                drawable++;
        }
        Check(posts > 0 && drawable == posts, $"every one of the {posts} drawn posts has a border with the enemy to draw ({drawable})");
    }
}
