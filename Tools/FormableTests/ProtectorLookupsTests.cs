using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;

static class ProtectorLookupsTests
{
    [TestSuite("--protector-lookups-only", Order = 2601,
        Description = "Shelter lookup order, stale index rebuilds and cache-neutral previews.")]
    public static void Run()
    {
        var c = new Campaign(73, new Defines { IntelEstimateError = 0, AiEconomicWeight = 1 });
        Nation Add(string tag, int gdp) => c.AddNation(new Nation
            { Tag = tag, Name = tag, MapIndex = c.Nations.Count + 11, Population = 1_000_000, Gdp = gdp });
        var later = Add("END", 200);
        var rival = Add("RIV", 50);
        var target = Add("ASK", 10);
        var strong = Add("BIG", 100);
        var weak = Add("SML", 5);

        var index = c.Caches.Protectors;
        // Observe cache publication without warming the index from the test itself.
        var field = typeof(ProtectorIndex).GetField("_snapshot", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new Exception("Missing protector snapshot");
        var preview = new List<int>();
        void Preview(params int[] expected)
        {
            var before = field.GetValue(index);
            index.FillProtectorIdsReadOnly(c, target.Id, preview);
            if (!ReferenceEquals(before, field.GetValue(index)) || !preview.SequenceEqual(expected))
                throw new Exception("Protector preview changed its index or returned the wrong ordered IDs");
        }

        // Deliberately duplicate a row and include a missing country. The ally with
        // a guarantee is still one edge per row. Insertion order differs from ID order.
        c.Relations[1] = new DiplomaticRelation { A = target.Id, B = 90000, GuaranteeByB = true };
        var first = new DiplomaticRelation { A = target.Id, B = weak.Id, Stance = DiplomaticStance.Allied, GuaranteeByB = true };
        c.Relations[2] = first;
        c.Relations[3] = first;
        var decisive = new DiplomaticRelation { A = target.Id, B = strong.Id };
        c.Relations[4] = decisive;
        c.Relations[5] = new DiplomaticRelation { A = later.Id, B = target.Id, GuaranteeByA = true };
        Preview(90000, weak.Id, weak.Id, later.Id);
        var old = index.ProtectorsOf(c, target.Id);
        var oldSnapshot = field.GetValue(index);
        decisive.GuaranteeByB = true;
        Preview(90000, weak.Id, weak.Id, strong.Id, later.Id);

        if (AiStatecraft.AskForShelter(c, target, rival) || weak.AssessedDay != c.ElapsedDays ||
            strong.AssessedDay != c.ElapsedDays || later.AssessedDay != -1)
            throw new Exception("AI must stop assessing patrons at the first adequate guarantee");
        if (ReferenceEquals(oldSnapshot, field.GetValue(index)) || old.Length != 4 || old[3].ProtectorId != later.Id)
            throw new Exception("AI must publish a fresh index without mutating earlier readers");
        Preview(90000, weak.Id, weak.Id, strong.Id, later.Id);
        decisive.GuaranteeByB = false;
        first.Stance = DiplomaticStance.Neutral;
        first.GuaranteeByB = false;
        Preview(90000, later.Id);
        var current = index.ProtectorsOf(c, target.Id);
        if (current.Length != 2 || current[0].ProtectorId != 90000 || current[1].ProtectorId != later.Id)
            throw new Exception("Revoked guarantees or alliances remained in the rebuilt index");
        Console.WriteLine("PASS protector lookups");
    }
}
