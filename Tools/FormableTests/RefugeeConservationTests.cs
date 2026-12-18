using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class RefugeeConservationTests
{
    private static readonly string[] Cultures = { "serbian", "greek", "albanian", "bulgarian" };
    private readonly record struct Host(long Residents, long PerCulture, bool Abroad = false);

    [TestSuite("--refugee-conservation-only", Order = 3339, IncludeInDefaultRun = false,
        Description = "Four cultures flee to small, unequal and foreign hosts without creating people.")]
    public static void Run()
    {
        // Four groups send 2,000 each. Updating a numerator but keeping the old
        // denominator gave the single resident's region (1 + 2,000)^4 people.
        Replay("one resident", 1f, 2000, new Host(1, 2000));

        Replay("closed border", .75f, 1500, new Host(1, 1500));
        Replay("no safe region", .75f, 0);

        // Original weights 7:1:3. The two people left after flooring go to the
        // largest region, even though it comes first in the walk.
        Replay("unequal hosts", 1f, 2000, new Host(7, 1274), new Host(1, 181), new Host(3, 545));
        Replay("equal hosts", 1f, 2000, new Host(1, 668), new Host(1, 666), new Host(1, 666));

        // 1,500 at home (7:1:3), 500 across the border (5:2). Only those at home
        // are entered into the return ledger.
        Replay("peaceful neighbour", .75f, 1500,
            new Host(7, 955), new Host(1, 136), new Host(3, 409),
            new Host(5, 358, Abroad: true), new Host(2, 142, Abroad: true));
    }

    private static void Replay(string name, float stayHome, long perCultureAtHome, params Host[] hosts)
    {
        var first = Flee(name, stayHome, perCultureAtHome, hosts);
        var repeat = Flee(name, stayHome, perCultureAtHome, hosts);
        Check(first == repeat, name + " replay changed the fingerprint");
        Console.WriteLine($"PASS refugee conservation: {name}, four cultures, fingerprint {first:X16}");
    }

    private static ulong Flee(string name, float stayHome, long perCultureAtHome, Host[] hosts)
    {
        var c = new Campaign(20260830, new Defines
        {
            EconomyTickDays = 7, WarDamageFleePerWeek = .004f, WarDamageRefugeesStayHome = stayHome,
            WarDamageSafeBelow = .10f, WarDamageReturnPerWeek = .04f, WarDamageSafeDays = 14,
            WarDamageRecoveryPerWeek = 0f, WarDamageLivingPerWeek = 0f, WarDamageAiRebuildAbove = 2f
        });
        var owner = c.AddNation(new Nation
        {
            Tag = "R01", Name = "Origin", MapIndex = 1, Gdp = 1f,
            Population = 2_000_000 + hosts.Where(h => !h.Abroad).Sum(h => h.Residents)
        }, player: true);
        var foreignResidents = hosts.Where(h => h.Abroad).Sum(h => h.Residents);
        var neighbour = foreignResidents == 0 ? null : c.AddNation(new Nation
        {
            Tag = "R02", Name = "Neighbour", MapIndex = 2, Gdp = 1f, Population = foreignResidents
        });
        var origin = Region(1, owner, 2_000_000);
        origin.WarDamage = 1f;
        foreach (var culture in Cultures) origin.PopulationGroups.Add(Group(culture, 500_000));
        c.States.Add(origin);
        for (int i = 0; i < hosts.Length; i++)
        {
            var h = hosts[i];
            var host = Region(i + 2, h.Abroad ? neighbour : owner, h.Residents);
            host.PopulationGroups.Add(Group("local", h.Residents));
            c.States.Add(host);
        }
        c.InvalidateStateIndex();
        DomesticCrisesTests.Day(c, 7);
        if (neighbour is not null)
        {
            // One cell per region. Real border discovery supplies the foreign destinations.
            var states = c.States.Select(s => (ushort)s.MapIndex).ToArray();
            var owners = c.States.Select(s => (ushort)s.NationMapIndex).ToArray();
            c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, states.Length, 1, _ => false));
            Check(CampaignDiplomacy.SharesLandBorder(c, owner.MapIndex, neighbour.MapIndex), name + " border missing");
        }

        long initial = c.States.Sum(s => s.Population);
        var rng = c.Random.State;
        WarDamage.Tick(c);
        long total = c.States.Sum(s => s.Population);
        Check(total == initial, $"{name} population changed from {initial} to {total}");
        Check(c.Random.State == rng, name + " flight consumed RNG");
        Check(c.States.All(s => s.PopulationGroups.Sum(g => g.Size) == s.Population),
            name + " population differs from the sum of resident groups");
        var departed = hosts.Sum(x => x.PerCulture);
        Check(origin.Population == 2_000_000 - 4 * departed && origin.PopulationGroups.Count == 4 &&
              origin.PopulationGroups.All(g => g.Size == 500_000 - departed), name + " incorrect departures");
        Check(origin.DisplacedOwner == owner.MapIndex && origin.Displaced.Count == (perCultureAtHome == 0 ? 0 : 4) &&
              WarDamage.DisplacedTotal(origin) == 4 * perCultureAtHome, name + " incorrect domestic return ledger");
        foreach (var culture in Cultures)
        {
            origin.Displaced.TryGetValue(culture, out var waiting);
            Check(waiting == perCultureAtHome,
                $"{name} incorrect return ledger for {culture}");
            var people = c.States.SelectMany(s => s.PopulationGroups).Where(g => g.Culture == culture).Sum(g => g.Size);
            Check(people == 500_000, $"{name} {culture} grew or shrank to {people}");
        }
        for (int i = 0; i < hosts.Length; i++)
        {
            var h = hosts[i];
            var host = c.States.Single(s => s.MapIndex == i + 2);
            var groups = host.PopulationGroups;
            Check(host.Population == h.Residents + 4 * h.PerCulture && groups.Count == 5 &&
                  groups[0].Culture == "local" && groups[0].Size == h.Residents,
                $"{name} region {host.Id} expected {h.Residents + 4 * h.PerCulture}, got {host.Population}");
            for (int j = 0; j < Cultures.Length; j++)
            {
                var arrival = groups[j + 1];
                Check(arrival.Culture == Cultures[j] && arrival.Size == h.PerCulture &&
                      arrival.Profession == "subsistence_farmers" && arrival.Religion == "orthodox",
                    $"{name} region {host.Id} arrival {j} changed identity, order or share");
            }
        }
        return CampaignFingerprint.Of(c);
    }

    private static ScenarioState Region(int index, Nation nation, long residents) => new()
    {
        Id = $"r{index}", Name = $"Region {index}", MapIndex = index, Population = residents,
        NationId = nation.Tag, NationMapIndex = nation.MapIndex, WarDamage = 0f
    };

    private static PopulationGroup Group(string culture, long size) => new()
    {
        Culture = culture, Religion = "orthodox", Profession = "subsistence_farmers",
        Class = SocialClass.Lower, Sector = Sector.Agriculture, Size = size
    };

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Refugee conservation: " + message);
    }
}
