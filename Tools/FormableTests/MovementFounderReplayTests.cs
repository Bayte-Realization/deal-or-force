using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class MovementFounderReplayTests
{
    [TestSuite("--movement-founder-replay-only", Order = 3301, IncludeInDefaultRun = false,
        Description = "An underground government represents the same peoples before and after the load-time declaration.")]
    public static void Run()
    {
        var previous = DemographyCatalog.PrimaryCultures("OUD").ToArray();
        try
        {
            var c = new Campaign(20260830, new Defines()) { ScenarioId = "movement_founders_fixture" };
            var holder = c.AddNation(new Nation { Tag = "K01", Name = "Kashmir", MapIndex = 1242,
                Population = 1_359_703, Gdp = 10f, Treasury = 10f }, player: true);
            var oud = c.AddNation(new Nation { Tag = "OUD", Name = "Awadh", MapIndex = 1057,
                DeclaredCulture = "hindustani", Gdp = 1f, Treasury = 1f });
            var home = Region(871, "home", ("hindustani", 500_000), ("english", 200_000), ("kashmiri", 1_000));
            // Same two regional population mixes as the day-10652 checkpoint.
            var first = Region(866, "in_jk", ("kashmiri", 416_724), ("english", 76_873), ("hindustani", 692), ("han", 476));
            var second = Region(4011, "pk_jk_4011", ("kashmiri", 142_947), ("english", 20_804), ("hindustani", 143), ("han", 44));
            c.InvalidateStateIndex();
            DomesticCrisesTests.Day(c, 6892);
            var cells = Enumerable.Range(0, 24 * 8).Select(i => (ushort)c.States[i % 24 / 8].MapIndex).ToArray();
            var owners = cells.Select(_ => (ushort)holder.MapIndex).ToArray();
            c.AttachProvinceTopology(ProvinceTopology.Build(cells, owners, 24, 8, _ => false));
            DemographyCatalog.Declare(oud.Tag, new[] { "hindustani" });
            Check(oud.FoundedCultures.Count == 0 && !DemographyCatalog.IsPrimary(oud.Tag, "english"),
                "the bookmark has one declared people and no founded list");

            c.Homelands[oud.Id] = new() { home.MapIndex };
            MovementFall.GoUnderground(c, oud);
            Check(oud.Movement is { Landless: true } && oud.FoundedCultures.SequenceEqual(new[] { "hindustani", "english" }),
                "the underground movement remembers the two largest homeland groups");
            var declaredImmediately = DemographyCatalog.PrimaryCultures(oud.Tag).SequenceEqual(oud.FoundedCultures);

            DomesticCrisesTests.Day(c, 10649);
            var transferred = c.ProvinceMap.ProvincesOfState(first.MapIndex).ToArray()
                .Concat(c.ProvinceMap.ProvincesOfState(second.MapIndex).ToArray()).ToArray();
            StatePartition.Annex(c, transferred, oud, asConquest: false);
            Check(c.HasOwnedLand(oud) && c.StatesOf(oud).Length == 2 && oud.Movement is { Landless: false },
                "the returning government now holds both regions");
            DomesticCrisesTests.Day(c, 10652);
            var liveA = Read(first);
            var liveB = Read(second);
            var rng = c.Random.State;
            c.DeclareFoundedPeoples();
            Check(liveA == Read(first) && liveB == Read(second),
                $"load-time declaration preserves both shares, stability and radicalism ({liveA}, {liveB})");
            Check(declaredImmediately, "both peoples were declared on going underground, before reacquiring land");
            Check(liveA.Foreign == 417_200 / 494_765f && liveB.Foreign == 142_991 / 163_938f,
                "English and Hindustani residents are both counted as primary");
            c.DeclareFoundedPeoples();
            Check(liveA == Read(first) && liveB == Read(second) && rng == c.Random.State,
                "repeating the declaration changes no regional result or random state");

            (float Foreign, float Stability, float Radicalism) Read(ScenarioState s) =>
                (EconomySystem.ForeignShare(s, oud.Tag), StabilityCore.RegionStability(c, oud, s),
                 RadicalismCore.WeeklyChange(c, oud, s, false, 0f, 0f));

            ScenarioState Region(int index, string id, params (string Culture, long Size)[] groups)
            {
                var s = new ScenarioState { Id = id, Name = id, MapIndex = index, NationId = holder.Tag,
                    NationMapIndex = holder.MapIndex, Population = groups.Sum(g => g.Size),
                    StandardOfLiving = .24f, Radicalism = .23f, Literacy = .22f };
                foreach (var group in groups)
                    s.PopulationGroups.Add(new PopulationGroup { Culture = group.Culture, Size = group.Size });
                c.States.Add(s);
                return s;
            }
        }
        finally
        {
            if (previous.Length > 0) DemographyCatalog.Declare("OUD", previous);
            else DemographyCatalog.ResetCatalog();
        }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Movement founders: " + label);
        Console.WriteLine("PASS movement founders: " + label);
    }
}
