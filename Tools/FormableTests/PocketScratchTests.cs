using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

/// <summary>
/// The morning way home is searched on the campaign's own buffers. A second campaign
/// does not clear them, and a cut-off formation still gets the same road.
/// </summary>
static class PocketScratchTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("pocket scratch: " + label);
        Console.WriteLine("PASS pocket scratch: " + label);
    }

    public static void Run()
    {
        CheckBreakoutKernels();
        var first = World(61113, enemyOn: new[] { 1, 2, 4, 5, 6 }, home: 3, stand: 1);
        var second = World(61114, enemyOn: new[] { 2, 3, 5, 6 }, home: 1, stand: 2);
        Check(first.Nations[0].Id == 0 && first.NationById(0) == first.Nations[0] &&
              second.NationById(1) == second.Nations[1],
            "nation id is the list index");
        Check(first.Defines.SupplyCutoffDays == 14 && second.Defines.SupplyCutoffDays == 14,
            "the cutoff span is unchanged");

        var nation = first.Nations[0];
        var once = PocketBreakout.WayHome(first, nation, 1, first.Wars[0]);
        var again = PocketBreakout.WayHome(first, nation, 1, first.Wars[0]);
        Check(once is { Count: >= 2 } && again is not null && once.SequenceEqual(again) && once[0] == 1 &&
              first.ProvinceController[once[^1]] == 10,
            "the same pocket finds the same way home: " + (once is null ? "none" : string.Join(",", once)));

        var came = PocketBreakout.SearchCameFrom(first);
        var depth = PocketBreakout.SearchDepth(first);
        var neighbours = PocketBreakout.SearchNeighbours(first);
        var frontier = PocketBreakout.SearchFrontier(first);
        Check(came is not null && depth is not null && neighbours is not null && frontier is not null &&
              came.TryGetValue(once[1], out var previous) && previous == once[0],
            "the first campaign keeps the step it just searched");

        var other = PocketBreakout.WayHome(second, second.Nations[0], 2, second.Wars[0]);
        Check(other is { Count: >= 2 } && other[0] == 2, "the second campaign finds its own way home");
        Check(!ReferenceEquals(came, PocketBreakout.SearchCameFrom(second)) &&
              !ReferenceEquals(depth, PocketBreakout.SearchDepth(second)) &&
              !ReferenceEquals(neighbours, PocketBreakout.SearchNeighbours(second)) &&
              !ReferenceEquals(frontier, PocketBreakout.SearchFrontier(second)) &&
              ReferenceEquals(came, PocketBreakout.SearchCameFrom(first)) &&
              came.TryGetValue(once[1], out var still) && still == once[0],
            "two campaigns do not share or clear the scratch");

        var army = first.Armies[0];
        var divisions = army.Divisions;
        var days = army.DaysCutOff;
        PocketBreakout.Tick(first);
        Check(first.Armies.Contains(army) && army.Divisions == divisions && army.DaysCutOff == days &&
              army.ReliefDistance == once.Count - 1 && first.Defines.SupplyCutoffDays == 14,
            "a cut-off army still finds that way home and is not disbanded");

        var after = PocketBreakout.SearchCameFrom(first);
        var step = after[once[1]];
        PocketBreakout.Tick(second);
        Check(ReferenceEquals(after, PocketBreakout.SearchCameFrom(first)) &&
              !ReferenceEquals(after, PocketBreakout.SearchCameFrom(second)) &&
              after.TryGetValue(once[1], out var kept) && kept == step &&
              second.Armies.Count == 1 && second.Defines.SupplyCutoffDays == 14,
            "the second morning does not clear the first campaign's way home");
    }

    static void CheckPassageAfterDeal()
    {
        var c = World(61004, new[] { 1, 2, 4, 5, 6 }, home: 3, stand: 1);
        c.Armies.Clear();
        for (int i = 2; i < 520; ++i)
            c.Nations.Add(new Nation { Id = i, MapIndex = 10 + i, Tag = "P" + i, Name = "P" + i, Population = 10000 });
        var guest = c.Nations[0];
        var host = c.Nations[2];
        c.ProvinceMap.ProvinceToNation[2] = 12;
        c.ProvinceController[2] = 12;
        for (int i = 4; i <= 6; ++i) c.ProvinceController[i] = 13;
        var relation = CampaignDiplomacy.Get(c, guest.Id, host.Id);
        List<int> Route() => PocketBreakout.WayHome(c, guest, 1, c.Wars[0]);
        Check(Route() is null, "a neutral host closes the only corridor");
        var deal = new Ultimatum.Deal(new Ultimatum.Side { BaseAccessLease = true }, new Ultimatum.Side());
        var outcome = Ultimatum.ResolveAgreedDeal(c, host, guest, deal);
        Check(outcome.Accepted && relation.GrantsMilitaryAccess(host.Id) && !relation.GrantsMilitaryAccess(guest.Id),
              "a base lease gives directional access to the guest: " + outcome.Note);
        Check(Route()?.SequenceEqual(new[] { 1, 2 }) == true, "a new lease opens the shortest way home immediately");
        c.ProvinceController[2] = 13;
        Check(Route() is null, "a new controller does not inherit the previous host's agreement");
        c.ProvinceController[2] = 12;
        Check(Route()?.Last() == 2, "the host can return to the controller map in the same day");
        MilitaryAccess.Set(c, relation, host.Id, false);
        Check(Route() is null, "revoking access closes the way home again");
    }

    static void CheckBreakoutKernels()
    {
        var old = NativeKernelsLoader.EnablePocketBreakout;
        var unavailable = NativeKernelsLoader.SimulateUnavailableForTests;
        var comparisons = 0;
        try
        {
            // Compare both the actual corridor and the partial BFS tree used for diagnostics.
            void Compare(Campaign c, int start)
            {
                var who = c.Nations[0];
                var war = c.Wars[0];
                NativeKernelsLoader.EnablePocketBreakout = false;
                var path = PocketBreakout.WayHome(c, who, start, war);
                var large = PocketBreakout.LastPocketTooLarge;
                var parents = PocketBreakout.SearchCameFrom(c)?.ToArray();
                var depths = PocketBreakout.SearchDepth(c)?.ToArray();
                var frontier = PocketBreakout.SearchFrontier(c)?.ToArray();

                NativeKernelsLoader.EnablePocketBreakout = true;
                var other = PocketBreakout.WayHome(c, who, start, war);
                if (large != PocketBreakout.LastPocketTooLarge || (path is null) != (other is null) ||
                    path is not null && !path.SequenceEqual(other) ||
                    parents is not null && !parents.SequenceEqual(PocketBreakout.SearchCameFrom(c)) ||
                    depths is not null && !depths.SequenceEqual(PocketBreakout.SearchDepth(c)) ||
                    frontier is not null && !frontier.SequenceEqual(PocketBreakout.SearchFrontier(c)))
                    throw new Exception($"pocket search differs at example {comparisons}, province {start}");
                ++comparisons;
            }

            NativeKernelsLoader.EnablePocketBreakout = true;
            CheckPassageAfterDeal();

            var shortMap = World(61001, new[] { 1, 2, 4, 5, 6 }, home: 3, stand: 1);
            Compare(shortMap, 1);
            shortMap.ProvinceMap.AttachCrossings(new[] { new ResolvedCrossing { Id = "pocket-bridge", From = 1, To = 3 } });
            Compare(shortMap, 1);
            shortMap.ProvinceMap.AttachCrossings(Array.Empty<ResolvedCrossing>());
            Compare(shortMap, 1);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Compare(shortMap, 1);
            NativeKernelsLoader.SimulateUnavailableForTests = unavailable;

            var wide = World(61002, Array.Empty<int>(), home: 1, stand: 1, width: 212);
            Compare(wide, 1);
            Check(PocketBreakout.LastPocketTooLarge, "a large detached component is not a surrender pocket");
            for (int k = 201; k <= 212; ++k) wide.ProvinceController[k] = 11;
            Compare(wide, 1);
            Check(!PocketBreakout.LastPocketTooLarge, "the component limit includes exactly 200 provinces");

            var c = World(61003, Array.Empty<int>(), home: 1, stand: 1, width: 61);
            // Unsorted graph with duplicate edges, equal-length routes and a zero sentinel.
            c.ProvinceMap.Neighbors[1] = new[] { 7, 4, 4, 0, 2 };
            c.ProvinceController[1] = 11;
            Compare(c, 1);
            Check(PocketBreakout.WayHome(c, c.Nations[0], 1, c.Wars[0])?.Last() == 2,
                "equally close friendly provinces break ties by ascending id");
            c.ProvinceMap.DestroyedByProvince[2] = true;
            c.ProvinceMap.WaterByProvince[4] = true;
            Compare(c, 1);
            Check(PocketBreakout.WayHome(c, c.Nations[0], 1, c.Wars[0])?.Last() == 7,
                "water and destruction are live after graph creation");

            var random = new Random(28047);
            ushort[] codes = { 0, 10, 10, 11, 11, 11, 12, ushort.MaxValue };
            for (int i = 0; i < 768; ++i)
            {
                for (int p = 1; p < c.ProvinceController.Length; ++p)
                {
                    c.ProvinceController[p] = codes[random.Next(codes.Length)];
                    c.ProvinceMap.WaterByProvince[p] = random.Next(12) == 0;
                    c.ProvinceMap.DestroyedByProvince[p] = random.Next(16) == 0;
                }
                c.Defines.BreakoutSearchDepth = random.Next(-2, 90);
                c.Wars[0].Ended = (i & 3) == 0;
                Compare(c, random.Next(1, c.ProvinceController.Length));
            }
            Check(comparisons == 776, $"managed and selected paths agree ({comparisons} cases, " +
                $"native available: {NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapPocketBreakout)})");
        }
        finally
        {
            NativeKernelsLoader.EnablePocketBreakout = old;
            NativeKernelsLoader.SimulateUnavailableForTests = unavailable;
        }
    }

    static Campaign World(int seed, int[] enemyOn, int home, int stand, int width = 6)
    {
        const int height = 1;
        var states = new ushort[width];
        var owners = new ushort[width];
        var rgb = new byte[width * 3];
        var enemy = new HashSet<int>(enemyOn);
        for (var x = 0; x < width; x++)
        {
            var province = x + 1;
            states[x] = (ushort)(1000 + province);
            owners[x] = (ushort)(province == home || !enemy.Contains(province) ? 10 : 11);
            rgb[x * 3 + 2] = (byte)province;
        }
        var map = ProvinceTopology.FromColorRaster(states, owners, width, height,
            new RgbDataMap(width, height, rgb), Enumerable.Range(1, width).ToDictionary(p => p, p => p));
        var controllers = (ushort[])map.ProvinceToNation.Clone();
        var campaign = new Campaign(seed);
        campaign.Nations.Add(new Nation { Id = 0, MapIndex = 10, Tag = "HOM", Name = "Home", Population = 2_000_000 });
        campaign.Nations.Add(new Nation { Id = 1, MapIndex = 11, Tag = "CAP", Name = "Captor", Population = 2_000_000 });
        var flags = BindingFlags.Instance | BindingFlags.Public;
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap), flags)!.SetValue(campaign, map);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController), flags)!.SetValue(campaign, controllers);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceOccupation), flags)!.SetValue(campaign, new float[map.ProvinceCount + 1]);
        campaign.Wars.Add(new StrategicWar { Id = 1, AttackerId = 0, DefenderId = 1 });
        campaign.Armies.Add(new Army
        {
            Id = 1, NationId = 0, ProvinceId = stand, AssignedWarId = 1, CutOff = true,
            Divisions = 2f, Strength = 1f, OrderKind = ArmyOrder.DefendFront
        });
        return campaign;
    }
}
