using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class RelationReplayTests
{
    [TestSuite("--relation-replay-only", Order = 3295, IncludeInDefaultRun = false,
        Description = "A loaded campaign visits active and sleeping relations in the same order after later writes.")]
    public static void Run()
    {
        Replay(includeRelations: true);
        Replay(includeRelations: false);
    }

    private static void Replay(bool includeRelations)
    {
        var mode = includeRelations ? "immediate" : "deferred";
        var uninterrupted = Fixture();
        var source = Fixture();
        var snapshot = SaveSystem.CampaignSave.Capture(source, "", includeRelations);
        snapshot.Isolate(source);

        // A background writer may serialize only after the simulation has reused every hole.
        InsertAndWake(source);
        SleepMore(source);
        using var buffer = new MemoryStream();
        SaveSystem.WriteBinary(buffer, snapshot, null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        var loaded = SaveSystem.ReadBinary(buffer).Restore();
        Compare(uninterrupted, loaded, mode + " at load");

        // The visible keys at load alone cannot distinguish a compact table from a sparse one.
        InsertAndWake(uninterrupted);
        InsertAndWake(loaded);
        Compare(uninterrupted, loaded, mode + " after new pairs and waking");
        SleepMore(uninterrupted);
        SleepMore(loaded);
        Compare(uninterrupted, loaded, mode + " after sleeping more pairs");
        Compare(uninterrupted, source, mode + " live world after capture");
        Console.WriteLine("PASS relation replay: " + mode);
    }

    private static Campaign Fixture()
    {
        var c = new Campaign(20260830, new Defines { RelationDormancyEnabled = true });
        for (var id = 0; id <= 16; id++)
            c.AddNation(new Nation
            {
                Tag = $"R{id:D2}", Name = $"Country {id}", MapIndex = (ushort)(id + 1),
                Population = 1_000_000, Gdp = 10, Stability = .7f, Ideology = "liberalism"
            }, player: id == 0);

        // All pairs have country zero on the left. The packed pair key is therefore the right id.
        // A pact makes a row worth retaining when its partner loses all population.
        for (var id = 1; id <= 13; id++)
            CampaignDiplomacy.Get(c, 0, id).NonAggressionPact = true;
        for (var id = 1; id <= 11; id += 2) c.Nations[id].Population = 0;
        RelationDormancy.Sweep(c);
        Wake(c, 7);
        Wake(c, 3);

        // Six non-terminal removals, then two wakes in a different order.
        Expect(c, "fixture active", false, 2, 4, 6, 8, 3, 10, 7, 12, 13);
        Expect(c, "fixture dormant", true, 1, 5, 9, 11);
        return c;
    }

    private static void Wake(Campaign c, int id)
    {
        c.Nations[id].Population = 1_000_000;
        if (RelationDormancy.Wake(c, id) is not { Dormant: false, NonAggressionPact: true })
            throw new InvalidOperationException($"Relation replay: pair 0/{id} did not wake with its pact.");
    }

    private static void InsertAndWake(Campaign c)
    {
        CampaignDiplomacy.Get(c, 0, 14);
        Wake(c, 9);
        c.Nations[5].Population = 1_000_000;
        if (!CampaignDiplomacy.Get(c, 5, 0).NonAggressionPact)
            throw new InvalidOperationException("Relation replay: Get lost the sleeping pact.");
        CampaignDiplomacy.Get(c, 0, 15);
        CampaignDiplomacy.Get(c, 0, 16);
    }

    private static void SleepMore(Campaign c)
    {
        for (var id = 2; id <= 8; id += 2) c.Nations[id].Population = 0;
        RelationDormancy.Sweep(c);
        if (c.DormantRelations.Count != 6)
            throw new InvalidOperationException("Relation replay: four further pairs must sleep.");
    }

    private static void Compare(Campaign expected, Campaign actual, string stage)
    {
        Expect(actual, stage + " active", false, expected.Relations.Keys.ToArray());
        Expect(actual, stage + " dormant", true, expected.DormantRelations.Keys.ToArray());
    }

    private static void Expect(Campaign c, string stage, bool dormant, params long[] expected)
    {
        var table = dormant ? c.DormantRelations : c.Relations;
        if (!table.Keys.SequenceEqual(expected) || table.Values.Any(r => r.Dormant != dormant))
            throw new InvalidOperationException($"Relation replay {stage}: expected [{string.Join(",", expected)}], got [{string.Join(",", table.Keys)}].");
    }
}
