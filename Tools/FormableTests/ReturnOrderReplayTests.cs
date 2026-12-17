using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class ReturnOrderReplayTests
{
    [TestSuite("--return-order-replay-only", Order = 3319, IncludeInDefaultRun = false,
        Description = "Displaced cultures return in the same order regardless of dictionary insertion history.")]
    public static void Run()
    {
        // The day-9905 divergence in Liplyan involved these two previously absent groups.
        // Keep the host's group list fixed and vary only the order of the home ledger.
        var first = ReturnHome("serbian", "greek");
        var second = ReturnHome("greek", "serbian");
        Check(first.SequenceEqual(second),
            $"same groups in arrival order ({string.Join(", ", first)} vs {string.Join(", ", second)})");
        Check(first.SequenceEqual(new[]
        {
            ("albanian", "sunni", "subsistence_farmers", 500L),
            ("greek", "orthodox", "professionals", 8L),
            ("serbian", "protestant", "subsistence_farmers", 4L)
        }), "existing residents keep their place and each new group retains its identity and size");
    }

    private static (string Culture, string Religion, string Profession, long Size)[] ReturnHome(
        string first, string second)
    {
        var c = new Campaign(20260830, new Defines { EconomyTickDays = 7, WarDamageReturnPerWeek = .04f });
        var owner = c.AddNation(new Nation { Tag = "K01", Name = "Fixture", MapIndex = 1,
            Population = 3_500, Gdp = 1f, Treasury = 1f }, player: true);
        var home = new ScenarioState { Id = "liplyan", Name = "Liplyan", MapIndex = 1,
            NationId = owner.Tag, NationMapIndex = owner.MapIndex, DisplacedOwner = owner.MapIndex, Population = 500 };
        var host = new ScenarioState { Id = "host", Name = "Host", MapIndex = 2,
            NationId = owner.Tag, NationMapIndex = owner.MapIndex, Population = 3_000 };
        home.PopulationGroups.Add(new PopulationGroup { Culture = "albanian", Religion = "sunni",
            Profession = "subsistence_farmers", Class = SocialClass.Lower, Sector = Sector.Agriculture, Size = 500 });
        host.PopulationGroups.Add(new PopulationGroup { Culture = "serbian", Religion = "protestant",
            Profession = "subsistence_farmers", Class = SocialClass.Lower, Sector = Sector.Agriculture, Size = 1_000 });
        host.PopulationGroups.Add(new PopulationGroup { Culture = "greek", Religion = "orthodox",
            Profession = "professionals", Class = SocialClass.Middle, Sector = Sector.Services, Size = 2_000 });
        foreach (var culture in new[] { first, second })
            home.Displaced.Add(culture, culture == "serbian" ? 100 : 200);
        c.States.Add(home);
        c.States.Add(host);
        c.InvalidateStateIndex();
        DomesticCrisesTests.Day(c, 9905);
        WarDamage.Tick(c);

        Check(home.Displaced.Count == 2 && home.Displaced["serbian"] == 96 && home.Displaced["greek"] == 192,
            $"{first} first, only the twelve returnees leave the waiting list");
        Check(home.Population == 512 && host.Population == 2_988 && owner.Population == 3_500 &&
              home.Population + host.Population == owner.Population &&
              c.States.All(s => s.PopulationGroups.Sum(g => g.Size) == s.Population),
            $"{first} first, all residents accounted for in each region and across the country");
        Check(host.PopulationGroups.Count == 2 && host.PopulationGroups[0].Size == 996 &&
              host.PopulationGroups[1].Size == 1_992, $"{first} first, the host loses exactly four Serbs and eight Greeks");
        return home.PopulationGroups.Select(g => (g.Culture, g.Religion, g.Profession, g.Size)).ToArray();
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Return order: " + label);
        Console.WriteLine("PASS return order: " + label);
    }
}
