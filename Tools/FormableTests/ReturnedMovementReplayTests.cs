using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class ReturnedMovementReplayTests
{
    [TestSuite("--returned-movement-replay-only", Order = 3299, IncludeInDefaultRun = false,
        Description = "A return clears old ties once. A later disk load keeps new designations and recognitions.")]
    public static void Run()
    {
        Exercise(0);
        Exercise(4);
    }

    private static void Exercise(int recognisers)
    {
        var c = new Campaign(20260830, new Defines { EconomyTickDays = 7 }) { ScenarioId = "returned_movement_fixture" };
        for (var i = 0; i < 6; i++)
        {
            var n = c.AddNation(new Nation
            {
                Tag = i == 0 ? "E61" : $"P{i:D2}", Name = $"Country {i}", MapIndex = 501 + i,
                Population = 500_000, Gdp = 10f, Treasury = 10f, Government = "parliamentary_republic"
            });
            var state = new ScenarioState
            {
                Id = $"returned_{i}", Name = $"Region {i}", MapIndex = 3001 + i,
                NationId = n.Tag, NationMapIndex = n.MapIndex, Population = n.Population
            };
            state.PopulationGroups.Add(new PopulationGroup { Culture = "testish", Size = state.Population });
            c.States.Add(state);
        }
        c.InvalidateStateIndex();
        DomesticCrisesTests.Day(c, 27_329);
        var cells = Enumerable.Range(0, 48 * 8).Select(i => (ushort)(3001 + i % 48 / 8)).ToArray();
        var owners = cells.Select(index => (ushort)(index - 3001 + 501)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(cells, owners, 48, 8, _ => false));
        c.ConfigureSinglePlayer(1);
        SovereignFinance.NormalizeAccounts(c);

        var returned = c.Nations[0];
        returned.Movement = new MovementState
        {
            Id = "underground_e61", Exile = true, Landless = true, Legitimacy = .6f, Cadres = 4000
        };
        var m = returned.Movement;
        m.Homeland.Add("returned_0");
        m.DesignatedBy.Add(1);
        m.RecognisedBy.Add(5);
        c.Fallen.Add(returned.Id);
        MovementRules.SynchroniseTerritory(c, returned);
        Check(c.HasOwnedLand(returned) && !m.Landless && m.Exile && !c.Fallen.Contains(returned.Id) &&
            m.DesignatedBy.Count == 0 && m.RecognisedBy.Count == 0, "a genuine return clears the old ties");

        // New diplomatic acts are later than the return. The designating country is distinct
        // from all four recognisers. Exercise the same cabinet path as the century save.
        DomesticCrisesTests.Day(c, 36_282);
        var expected = Enumerable.Range(1, recognisers).ToArray();
        foreach (var id in expected)
            new MovementDealingCommand { IssuerId = id, MovementId = returned.Id, Action = "recognise" }.Apply(c);
        DomesticCrisesTests.Day(c, 36_283);
        var cabinet = c.Nations[5];
        CampaignDiplomacy.Get(c, cabinet.Id, returned.Id).Opinion = -80f;
        Check(MovementRules.OnItsDay(c, cabinet.Id, 28) &&
            MovementRules.Roll(c.Seed, cabinet.Id, c.ElapsedDays, returned.Id) < .08f, "the cabinet decision is due");
        MovementDealings.Ai(c);
        Check(m.DesignatedBy.SetEquals(new[] { cabinet.Id }) && m.RecognisedBy.SetEquals(expected),
            $"fresh designation and {recognisers} post-return recognitions");

        var folder = Directory.CreateTempSubdirectory("dof-returned-movement-");
        var path = Path.Combine(folder.FullName, "returned" + SaveSystem.Extension);
        try
        {
            using (var file = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite))
                SaveSystem.WriteBinary(file, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
            var loaded = SaveSystem.Load(folder.FullName, "returned", "");
            Check(loaded.Success, "disk load " + loaded.Warning);
            var back = loaded.Campaign;
            var nation = back.NationById(returned.Id);
            CheckTies("before map attachment");
            back.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
            Check(back.HasOwnedLand(nation) && back.StatesOf(nation).Length == 1, "the saved owner remains on its land");
            CheckTies("after map attachment");

            void CheckTies(string stage)
            {
                Check(nation.Movement is { Exile: true, Landless: false } restored &&
                    !back.Fallen.Contains(nation.Id) && restored.DesignatedBy.SetEquals(new[] { cabinet.Id }) &&
                    restored.RecognisedBy.SetEquals(expected) && restored.Legitimacy == m.Legitimacy,
                    $"{stage}: the same designation and {recognisers} recognitions survive");
            }
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Returned movement: " + label);
        Console.WriteLine("PASS returned movement: " + label);
    }
}
