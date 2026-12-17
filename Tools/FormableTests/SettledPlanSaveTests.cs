using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

internal static class SettledPlanSaveTests
{
    [TestSuite("--settled-plan-save-only", Order = 3294, IncludeInDefaultRun = false,
        Description = "A settled weekly shortfall still affects historical taxes after a disk save.")]
    public static void Run()
    {
        var c = Campaign.CreateBootstrap(61117);
        var state = c.States.First(s => s.NationMapIndex == c.Player.MapIndex);
        c.AttachProvinceTopology(ProvinceTopology.Build(
            Enumerable.Repeat((ushort)state.MapIndex, 512).ToArray(),
            Enumerable.Repeat((ushort)c.Player.MapIndex, 512).ToArray(), 32, 16, _ => false));
        c.Armies.Clear();

        var n = c.Nations.First(x => !x.IsHuman && x.Id != c.Player.Id);
        var vat = BudgetCore.Find("value_added_tax");
        n.Gdp = 52f;
        n.Treasury = n.Gdp * c.Defines.AiTreasuryFloor;
        n.DebtIssuedWeekly = 0f;
        n.TaxRate = c.Defines.AiMaximumTaxRate;
        BudgetCore.SetRate(n, vat, 0f);
        n.SettledPlanKnown = true;
        n.SettledPlanBalance = .04f;
        n.WeeklyBalance = .01f;
        n.SettledRatesSignature = BudgetCore.RatesSignature(n);
        var signature = n.SettledRatesSignature;
        // A rate changed after settlement. Recomputing the signature on load would be wrong.
        BudgetCore.SetRate(n, vat, .02f);
        Check(signature != 0 && signature != BudgetCore.RatesSignature(n), "distinct historical rates");

        var player = c.Player;
        player.IsHuman = true;
        player.WeeklyBalance = -.021f;
        player.SettledPlanKnown = true;
        player.SettledPlanBalance = -.011f;
        player.SettledRatesSignature = 317;
        var dir = Directory.CreateTempSubdirectory("dof-settled-plan-");
        try
        {
            c.Defines.SaveTextFormat = false;
            SaveSystem.Save(dir.FullName, "binary", c, "tests");
            c.Defines.SaveTextFormat = true;
            SaveSystem.Save(dir.FullName, "text", c, "tests");

            // Make a genuine missing-field fixture, rather than saving three explicit zeros.
            var json = JsonNode.Parse(File.ReadAllBytes(Path.Combine(dir.FullName, "text" + SaveSystem.Extension)));
            foreach (var row in json["Nations"].AsArray())
            {
                var country = row.AsObject();
                country.Remove(nameof(Nation.SettledPlanKnown));
                country.Remove(nameof(Nation.SettledPlanBalance));
                country.Remove(nameof(Nation.SettledRatesSignature));
            }
            File.WriteAllText(Path.Combine(dir.FullName, "legacy" + SaveSystem.Extension), json.ToJsonString());

            Review(c, n, true, "unsaved");
            foreach (var slot in new[] { "binary", "text", "legacy" })
            {
                var load = SaveSystem.Load(dir.FullName, slot, "tests");
                Check(load.Success, slot + " disk load " + load.Warning);
                var restored = load.Campaign.NationById(n.Id);
                bool known = slot != "legacy";
                Check(restored.SettledPlanKnown == known &&
                      restored.SettledPlanBalance == (known ? .04f : 0f) &&
                      restored.SettledRatesSignature == (known ? signature : 0) &&
                      restored.WeeklyBalance == .01f, slot + " settled values and actual balance");
                if (known)
                {
                    var human = load.Campaign.NationById(player.Id);
                    Check(human.WeeklyBalance == -.021f && human.SettledPlanBalance == -.011f &&
                          human.SettledPlanKnown && human.SettledRatesSignature == 317,
                          slot + " rebuilding the player budget preserves the last settlement");
                }
                Review(load.Campaign, restored, known, slot);
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void Review(Campaign c, Nation n, bool known, string label)
    {
        // Hold the live forecast at break-even. Only the prior 0.03 shortfall should
        // put the treasury below its floor and prompt one consumption-tax rise.
        var fiscal = new AiFiscalAssessment(AiFiscalReason.Ready, n.Treasury, 0f, 0f, 0f, 0f, 0f);
        var vat = BudgetCore.Find("value_added_tax");
        Check(!n.IsHuman && BudgetCore.RateOf(n, vat) == .02f, label + " rates before review");
        AiStatecraft.ReviewHistoricalTaxes(c, n, fiscal, false, false, false);
        Check(BudgetCore.RateOf(n, vat) == .02f + (known ? c.Defines.AiTaxStep : 0f),
            label + " tax decision follows the known gap");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Settled plan: " + label);
        Console.WriteLine("PASS settled plan: " + label);
    }
}
