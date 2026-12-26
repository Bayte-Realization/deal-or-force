using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DealOrForce.Simulation;

internal static class PeaceProvinceTextTests
{
    [TestSuite("--peace-province-text-only", Order = 2702,
        Description = "Treaty preview and result counts in English, Russian and partial language packs.")]
    public static void Run()
    {
        var saved = Loc.Language;
        try
        {
            foreach (var (count, nominative, accusative) in new[]
            {
                (1, "провинция", "провинцию"), (2, "провинции", "провинции"),
                (5, "провинций", "провинций"), (11, "провинций", "провинций"),
                (14, "провинций", "провинций"), (21, "провинция", "провинцию"),
                (32, "провинции", "провинции"), (111, "провинций", "провинций")
            })
            {
                Loc.Language = "english";
                string english = count == 1 ? "province" : "provinces";
                CheckForms(count, english, english);
                Loc.Language = "russian";
                CheckForms(count, nominative, accusative);
            }

            var errors = new List<string>();
            Loc.Merge("treaty_test", """
                {
                  "language.plural": "slavic",
                  "{0} received {1} provinces in {2}": "legacy {0} {1} {2}",
                  "peace.transfer.received": "one {0} {1} {2}",
                  "peace.transfer.received|few": "few {0} {1} {2}"
                }
                """, errors);
            Loc.Language = "treaty_test";
            Check(errors.Count == 0 &&
                  PeaceProvinceText.Received("A", 21, "B") == "one A 21 B" &&
                  PeaceProvinceText.Received("A", 22, "B") == "few A 22 B" &&
                  PeaceProvinceText.Received("A", 11, "B") == "legacy A 11 B" &&
                  PeaceProvinceText.Took("A", 21, "B") == "A took 21 provinces in B",
                "a mod can replace one form, keep its earlier wording, and fall back to English grammar");
        }
        finally
        {
            Loc.Language = saved;
            Loc.ResetCatalog();
        }
    }

    private static void CheckForms(int count, string nominative, string accusative)
    {
        bool ContainsCount(string line, string noun) =>
            Regex.IsMatch(line, $@"\b{count}\s+{Regex.Escape(noun)}\b");
        var results = new[]
        {
            PeaceProvinceText.Received("North", count, "Delta"), PeaceProvinceText.Took("North", count, "Delta"),
            PeaceProvinceText.Takes("North", count, "Delta"), PeaceProvinceText.Receives("North", count)
        };
        var border = PeaceProvinceText.Border(count, 7, 9);
        Check(results.All(line => line.Contains("North") && ContainsCount(line, accusative)) &&
              results.Take(3).All(line => line.Contains("Delta")) &&
              ContainsCount(PeaceProvinceText.Border(count, 0, 0), nominative) &&
              ContainsCount(border, nominative) && border.Contains('7') && border.Contains('9'),
              $"{Loc.Language} treaty clauses for {count}");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Treaty counts " + label);
        Console.WriteLine("PASS treaty counts " + label);
    }
}
