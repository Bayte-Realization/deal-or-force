using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class MovementSupportReplayTests
{
    // JUN at day 8020. The two returning regions occupied earlier slots in the uninterrupted world.
    private static readonly (int Region, float Support, float Radicalism)[] Rows =
    {
        (850, .3490018f, .32405287f), (1107, .4442958f, .4723384f),
        (1108, .41917753f, .266351f), (1109, .3008261f, .04989602f),
        (1110, .46988407f, .4152174f), (1334, .115912415f, .32864562f),
        (4374, .2811609f, .16372539f), (848, .32643607f, .25815603f),
        (4432, .38316885f, .22598888f), (4512, .15132041f, .050554547f),
        (4463, .28190455f, .16722716f), (4470, .28457475f, .17421575f),
        (4430, .27783105f, .049854413f)
    };

    [TestSuite("--movement-support-replay-only", Order = 3300, IncludeInDefaultRun = false,
        Description = "A sparse movement regains support after a save with the same weekly militancy bits.")]
    public static void Run()
    {
        var live = new Campaign(20260830);
        live.SetFeature("movements", true);
        live.SetFeature("movement_lifecycle", true);
        var host = live.AddNation(new Nation { Tag = "HST", Name = "Host", MapIndex = 11,
            Population = 13_000, Gdp = 10f, Stability = .7f }, player: true);
        var jun = live.AddNation(new Nation { Tag = "JUN", Name = "JUN", MapIndex = 12,
            Movement = new MovementState { Id = "exile_jun", Exile = true, Landless = true,
                Legitimacy = .4193912f, Militancy = .1814366132f } });
        foreach (var row in Rows)
        {
            var region = new ScenarioState { Id = "region_" + row.Region, MapIndex = row.Region,
                NationId = host.Tag, NationMapIndex = host.MapIndex, Population = 1000, Radicalism = row.Radicalism };
            region.PopulationGroups.Add(new PopulationGroup { Culture = "testish", Size = 1000 });
            live.States.Add(region);
            jun.Movement.Support[row.Region] = row.Support;
        }
        live.InvalidateStateIndex();
        DomesticCrisesTests.Day(live, 8020);
        jun.Movement.Support.Remove(1334);
        jun.Movement.Support.Remove(4512);

        using var buffer = new MemoryStream();
        SaveSystem.WriteBinary(buffer, SaveSystem.CampaignSave.Capture(live, ""), null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        var loaded = SaveSystem.ReadBinary(buffer).Restore();
        var back = loaded.NationById(jun.Id);
        foreach (var n in new[] { jun, back })
        {
            n.Movement.Support[4512] = .15132041f;
            n.Movement.Support[1334] = .115912415f;
            Check(n.Movement.Support.Count == Rows.Length && Rows.All(row =>
                n.Movement.Support.TryGetValue(row.Region, out var value) && value == row.Support),
                "all thirteen support values are present");
        }
        Check(Rows.All(row => live.StateByMapIndex(row.Region).Radicalism == loaded.StateByMapIndex(row.Region).Radicalism),
            "identical regional inputs");
        var firstOrder = jun.Movement.Support.Keys.ToArray();
        var secondOrder = back.Movement.Support.Keys.ToArray();
        var firstTarget = MovementMethods.Target(live, jun, Movements.DefinitionOf(jun));
        var secondTarget = MovementMethods.Target(loaded, back, Movements.DefinitionOf(back));
        Check(firstOrder.SequenceEqual(jun.Movement.Support.Keys) && secondOrder.SequenceEqual(back.Movement.Support.Keys),
            "reading the target does not rearrange either table");
        var before = jun.Movement.Militancy;
        MovementMethods.Tick(live);
        MovementMethods.Tick(loaded);
        var first = jun.Movement.Militancy;
        var second = back.Movement.Militancy;
        Check(first != before && second != before, "the weekly pass updated both movements");
        Check(BitConverter.SingleToInt32Bits(first) == BitConverter.SingleToInt32Bits(second),
            $"same militancy bits on day 8020 ({first:R} vs {second:R}, targets {firstTarget:R} vs {secondTarget:R})");
        Check(BitConverter.SingleToInt32Bits(firstTarget) == BitConverter.SingleToInt32Bits(secondTarget),
            "the displayed weekly target also agrees");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Movement support replay: " + label);
        Console.WriteLine("PASS movement support replay: " + label);
    }
}
