using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;

internal static class AiNeighbourReviewTests
{
    [TestSuite("--ai-neighbours-only", IncludeInDefaultRun = false,
        Description = "AI neighbour order, invasion shortlist and serial/worker state parity.")]
    public static void Run()
    {
        var serial = DeterministicParallel.ForceSerial;
        var threads = DeterministicParallel.MaxThreadsOverride;
        try
        {
            DeterministicParallel.ForceSerial = true;
            CheckSpatialReuse();
            var single = Review();
            DeterministicParallel.ForceSerial = false;
            DeterministicParallel.MaxThreadsOverride = 4;
            int workersBefore = DeterministicParallel.ParallelRuns;
            var parallel = Review();
            if (single != parallel) throw new Exception($"AI neighbour review differs: {single} vs {parallel}");
            Console.WriteLine($"PASS AI neighbours: land, fleet origin, shortlist, cache and serial parity " +
                $"(fingerprint {single.Fingerprint:X16}, RNG {single.Random}, parallel runs {DeterministicParallel.ParallelRuns - workersBefore})");
        }
        finally
        {
            DeterministicParallel.MaxThreadsOverride = threads;
            DeterministicParallel.ForceSerial = serial;
        }
    }

    private static (ulong Fingerprint, uint Random) Review()
    {
        var c = World();
        AiStatecraft.Tick(c);
        var cache = c.AiStatecraftTables.Overseas;
        // Day zero reviews every eleventh country. The second fleet contributes
        // hulls, but its home port must not move the origin of the search.
        foreach (var actor in c.Nations.Where(n => n.Id % 11 == 0))
        {
            if (actor.Id == 22)
            {
                if (cache.ContainsKey(actor.Id)) throw new Exception("Invasion below minimum hulls");
                continue;
            }
            if (!cache.TryGetValue(actor.Id, out var item) || item.Hulls != 30 ||
                !item.Targets.SequenceEqual(Overseas(c, actor, 179f)))
                throw new Exception($"Wrong overseas candidates for {actor.Id}");
        }

        // Force the live fallback that a changed border or budget uses after
        // the worker review. A land neighbour in the shortlist uses a place.
        var reach = typeof(AiStatecraft).GetMethod("Reachable", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<Campaign, Nation, IReadOnlyList<int>>>();
        var nation = c.Nations[11];
        var land = AiStatecraft.NeighboursOf(c, nation.MapIndex);
        var expected = Overseas(c, nation, 179f);
        if (!land.Intersect(expected).Any() || !reach(c, nation).SequenceEqual(land.Union(expected)))
            throw new Exception("A shared land and sea target was duplicated, replaced or moved");
        if (!reach(c, c.Nations[22]).SequenceEqual(AiStatecraft.NeighboursOf(c, c.Nations[22].MapIndex)))
            throw new Exception("Live search ignored the hull threshold");

        var first = c.Fleets.First(f => f.NationId == nation.Id && f.Hulls > 0);
        first.Hulls++;
        first.HomeLongitude = 0f;
        if (!reach(c, nation).SequenceEqual(land.Union(Overseas(c, nation, 0f))) || cache[nation.Id].Hulls != 31)
            throw new Exception("Live search kept a stale fleet origin or shortlist");
        var result = (Fingerprint: CampaignFingerprint.Of(c), Random: c.Random.State);
        foreach (int wanted in new[] { 0, c.Nations.Count })
        {
            c.Defines.AiOverseasTargetsConsidered = wanted;
            first.Hulls++;
            if (!reach(c, nation).SequenceEqual(land.Union(Overseas(c, nation, 0f))))
                throw new Exception($"Overseas cap {wanted} changed land order or equal-distance ties");
        }
        if (result.Random != c.Random.State) throw new Exception("Reachability consumed RNG");
        return result;
    }

    private static int[] Overseas(Campaign c, Nation actor, float longitude) =>
        c.ActiveNations.Where(n => n.Id != actor.Id)
            .Select(n => (n.MapIndex, Distance: NavalOperations.Distance(0f, longitude, n.CapitalLatitude, n.CapitalLongitude)))
            .Where(n => n.Distance <= c.Defines.AiInvasionSearchDegrees)
            .OrderBy(n => n.Distance).ThenBy(n => n.MapIndex)
            .Take(Math.Max(1, c.Defines.AiOverseasTargetsConsidered)).Select(n => n.MapIndex).ToArray();

    private static void CheckSpatialReuse()
    {
        var c = World();
        var tables = new AiStatecraft.DailyTables();
        var active = c.ActiveNations;
        var capital = c.Nations[10];
        var first = AiStatecraft.EnsureNationSpatialTree(tables, active, 0);
        capital.CapitalLongitude -= 360f;
        var same = AiStatecraft.EnsureNationSpatialTree(tables, active, 1);
        if (!ReferenceEquals(first, same)) throw new Exception("Equivalent wrapped longitude rebuilt the spatial index");
        capital.CapitalLatitude = BitConverter.Int32BitsToSingle(int.MinValue);
        var moved = AiStatecraft.EnsureNationSpatialTree(tables, active, 2);
        if (ReferenceEquals(same, moved)) throw new Exception("Spatial reuse missed a bitwise coordinate change");
        capital.Population = 0;
        var smaller = AiStatecraft.EnsureNationSpatialTree(tables, active, 3);
        if (smaller.Count != moved.Count - 1) throw new Exception("Spatial reuse kept a depopulated capital");
        capital.Population = 100;
        capital.CapitalLongitude = float.MaxValue;
        var restored = AiStatecraft.EnsureNationSpatialTree(tables, active, 4);
        if (restored.Count != first.Count) throw new Exception("The spatial index dropped a finite longitude");
        capital.CapitalLongitude = -179f;
        var parallel = new object[32];
        System.Threading.Tasks.Parallel.For(0, parallel.Length, i =>
            parallel[i] = AiStatecraft.EnsureNationSpatialTree(tables, active, 5));
        if (ReferenceEquals(restored, parallel[0]) || parallel.Any(t => !ReferenceEquals(t, parallel[0])))
            throw new Exception("Readers of the same day saw different capital indexes");
    }

    private static Campaign World()
    {
        var c = new Campaign(71264);
        c.Defines.AiCalmCadenceDays = 1;
        c.Defines.AiWarChance = 0f;
        c.Defines.AiInvasionMinimumHulls = 30;
        c.Defines.AiInvasionSearchDegrees = 15f;
        c.Defines.AiOverseasTargetsConsidered = 4;
        c.Defines.ParallelRegions = true;
        const int count = 88;
        var regions = new ushort[count * 2];
        var owners = new ushort[count * 2];
        for (int i = 0; i < count; i++)
        {
            var n = c.AddNation(new Nation
            {
                Tag = $"N{i:D2}", MapIndex = count - i, Population = 1_000_000,
                Gdp = 100, Treasury = 100, Stability = .9f, WarSupport = .8f,
                CapitalLongitude = i switch { 10 => 179f, < 9 => -179f, _ => 0f }
            });
            int region = i + 101;
            c.States.Add(new ScenarioState { Id = $"r{i}", MapIndex = region, NationMapIndex = n.MapIndex,
                NationId = n.Tag, Population = n.Population });
            regions[i * 2] = regions[i * 2 + 1] = (ushort)region;
            owners[i * 2] = owners[i * 2 + 1] = (ushort)n.MapIndex;
            if (i % 11 != 0) continue;
            c.Fleets.Add(new Fleet { Id = 3 * i + 1, NationId = i, Hulls = 0 });
            c.Fleets.Add(new Fleet { Id = 3 * i + 2, NationId = i, Hulls = 16, HomeLongitude = 179f });
            c.Fleets.Add(new Fleet { Id = 3 * i + 3, NationId = i, Hulls = i == 22 ? 13 : 14 });
        }
        c.AttachProvinceTopology(ProvinceTopology.Build(regions, owners, regions.Length, 1, _ => false));
        return c;
    }
}
