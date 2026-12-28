// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;

internal static class FactionRosterTests
{
    [TestSuite("--faction-roster-only", IncludeInDefaultRun = false,
        Description = "Fighters of a faction, its parent or an ally fit into real formations without creating or losing people.")]
    public static void Run()
    {
        var standUp = typeof(Factions).GetMethod("StandUp", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<Campaign, Nation, int, int>>();
        void Check(int fighters, params int[] expected)
        {
            var c = new Campaign(359);
            var nation = new Nation { Id = 13, MapIndex = 99, Tag = "FTX", ManpowerReserve = 2817 };
            c.Nations.Add(nation);
            var original = new Army { Id = 71, NationId = 12 };
            c.Armies.Add(original);
            var created = standUp(c, nation, fighters);
            var units = c.Armies.Skip(1).ToArray();
            if (created != expected.Length || !units.Select(a => a.Personnel).SequenceEqual(expected) ||
                units.Sum(a => a.Personnel) != fighters || units.Where((a, i) => a.Id != 72 + i).Any() ||
                units.Any(a => a.NationId != nation.Id || a.Personnel <= 0 || a.Personnel > a.MaxPersonnel ||
                    a.Divisions != 1f || a.MaxPersonnel != MilitaryBootstrap.DivisionSize ||
                    a.Strength != a.Personnel / MilitaryBootstrap.DivisionSize) ||
                c.Armies[0] != original || original.NationId != 12 || nation.ManpowerReserve != 2817)
                throw new Exception($"Faction fighters {fighters} gave [{string.Join(", ", units.Select(a => a.Personnel))}]");
            Console.WriteLine($"PASS faction fighters {fighters} in {created} formations");
        }

        Check(0);
        Check(500, 500);
        Check(1000, 1000);
        Check(14_999, 14_999);
        Check(15_000, 15_000);
        Check(15_001, 14_001, 1000);
        Check(20_000, 15_000, 5000);
        Check(22_500, 15_000, 7500);
        Check(22_501, 15_000, 7501);
        Check(30_000, 15_000, 15_000);
        Check(30_900, 15_000, 14_900, 1000);
        Check(50_000, 15_000, 15_000, 15_000, 5000);
        Check(65_000, 15_000, 15_000, 15_000, 15_000, 5000);
    }
}
