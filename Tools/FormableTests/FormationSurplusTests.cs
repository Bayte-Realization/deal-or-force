// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class FormationSurplusTests
{
    [TestSuite("--formation-surplus-only", IncludeInDefaultRun = false,
        Description = "A replacement or returning casualty must never displace a serving soldier.")]
    public static void Run()
    {
        var c = World(19_997, .9998f);
        var a = c.Armies.Single();
        var n = c.Nations[0];
        var rng = c.Random.State;
        MilitaryOperations.Tick(c);
        Check(a.Personnel == 19_997 && a.MaxPersonnel == 15_000 && a.LastReinforced == 0 &&
            n.ReinforcedLastWeek == 0 && n.ManpowerReserve == 12_000 && c.Random.State == rng,
            "old overstrength brigade after a replacement pass");

        c = World(8_980, 8_980f / 9000, 9000);
        c.Armies[0].TemplateId = "militia";
        MilitaryOperations.Tick(c);
        Check(c.Armies[0].Personnel == 9000 && Near(c.Armies[0].Strength, 1) &&
            Near(c.Armies[0].LastReinforced, 20) && Near(c.Nations[0].ReinforcedLastWeek, 20) &&
            Near(c.Nations[0].ManpowerReserve, 11_980), "militia pays for twenty places");

        c = World(7_500, .5f);
        for (int i = 0; i < 20; i++) MilitaryOperations.Tick(c);
        Check(c.Armies[0].Personnel == 15_000 && Near(c.Armies[0].Strength, 1) &&
            Near(c.Nations[0].ManpowerReserve, 4500), "standard formation and normal replacement pace");

        c = World(3000, .5f, 6000);
        c.Armies[0].Divisions = .4f;
        for (int i = 0; i < 8; i++) MilitaryOperations.Tick(c);
        Check(c.Armies[0].Personnel == 6000 && Near(c.Armies[0].Strength, 1) &&
            Near(c.Nations[0].ManpowerReserve, 9000), "historical fractional weight");

        Wounded("old surplus", 19_997, 19_997, 10, 0);
        Wounded("one empty place", 14_999, 15_000, 9, 0);
        Wounded("enough room", 14_500, 14_510, 0, 0);
        Wounded("loan comes from its lender", 19_997, 19_997, 0, 10, a => a.LentById = 1);
        Wounded("no evacuation from a pocket", 19_997, 19_997, 0, 0, a => a.CutOff = true, 20);
        Wounded("no national reserve for contractors", 19_997, 19_997, 0, 0, a => a.ContractUntilDay = 60, 20);
        c = World(19_997, .9f);
        c.Defines.WoundedReturnPerDay = 2f;
        c.Armies[0].Recovering = 20;
        c.Nations[0].ReinforcementCapacity = 0;
        MilitaryOperations.Tick(c);
        Check(c.Armies[0].Recovering == 0 && c.Nations[0].ManpowerReserve == 12_020,
            "a mod cannot return the same casualty twice in a long step");
        Saved();
    }

    private static Campaign World(int soldiers, float strength, int size = 15_000)
    {
        var c = new Campaign(61130, new Defines { HoursPerTick = 24, WoundedReturnPerDay = .5f });
        for (int i = 0; i < 2; i++)
            c.Nations.Add(new Nation { Id = i, MapIndex = 601 + i, Tag = "QA" + i, Name = "QA" + i,
                Population = 1_000_000, Gdp = 100, ManpowerReserve = 12_000, ReinforcementCapacity = 375 });
        c.Armies.Add(new Army { Id = 11, NationId = 0, Personnel = soldiers, Strength = strength,
            MaxPersonnel = size, Divisions = 1, SupplyLevel = 1 });
        return c;
    }

    private static void Wounded(string label, int start, int end, int own, int lender,
        Action<Army> prepare = null, int remaining = 10)
    {
        var c = World(start, .9f);
        var a = c.Armies[0];
        a.Recovering = 20;
        c.Nations[0].ReinforcementCapacity = 0;
        prepare?.Invoke(a);
        MilitaryOperations.Tick(c);
        Check(a.Personnel == end && Near(a.Recovering, remaining) &&
            Near(c.Nations[0].ManpowerReserve, 12_000 + own) && Near(c.Nations[1].ManpowerReserve, 12_000 + lender) &&
            Near(a.Strength, .9f + (end - start) / 15_000f), label);
    }

    private static void Saved()
    {
        var c = World(19_997, .9998f);
        var original = c.Armies.Single();
        ushort[] states = { 10, 11, 12, 13 };
        ushort[] owners = { 601, 601, 602, 602 };
        for (int i = 0; i < states.Length; i++)
            c.States.Add(new ScenarioState { Id = "A" + i, Name = "A" + i,
                NationId = i < 2 ? "QA0" : "QA1", MapIndex = states[i], NationMapIndex = owners[i], Population = 500_000 });
        c.ConfigureSinglePlayer(0);
        c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, states.Length, 1, _ => false));
        c.Armies.Clear();
        original.ProvinceId = 1;
        c.Armies.Add(original);
        c.Wars.Clear();
        c.MarkWarsChanged();
        c.Nations[0].ManpowerReserve = 12_000;
        c.Nations[0].ReinforcementCapacity = 375;
        var folder = Path.Combine(Path.GetTempPath(), "dof-surplus-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            SaveSystem.Save(folder, "old", c, "");
            var disk = SaveSystem.Load(folder, "old", "");
            var snapshot = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
            Check(disk.Success && snapshot.Success, "disk and snapshot open");
            var first = disk.Campaign;
            var second = snapshot.Campaign;
            foreach (var copy in new[] { first, second })
            {
                var old = copy.Armies.Single(a => a.Id == 11);
                Check(old.Personnel == 19_997 && old.MaxPersonnel == 15_000 &&
                    old.Strength == .9998f && copy.Nations[0].ManpowerReserve == 12_000 &&
                    c.Random.State == copy.Random.State, "load preserves surplus and random stream");
            }
            Check(CampaignFingerprint.Of(first) == CampaignFingerprint.Of(second), "same state after load");
            for (int day = 0; day < 7; day++)
            {
                MilitaryOperations.Tick(first);
                MilitaryOperations.Tick(second);
            }
            Check(first.Armies.Single().Personnel == 19_997 && first.Nations[0].ManpowerReserve == 12_000 &&
                CampaignFingerprint.Of(first) == CampaignFingerprint.Of(second) &&
                first.Random.State == second.Random.State, "seven replacement passes after load");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static bool Near(float left, float right) => MathF.Abs(left - right) <= .002f;

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Formation surplus failed for " + detail);
        Console.WriteLine("PASS formation surplus " + detail);
    }
}
