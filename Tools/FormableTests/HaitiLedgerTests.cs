using System;
using DealOrForce.Simulation;

internal static class HaitiLedgerTests
{
    private const string Audit = "h1854_haiti_audit";
    private const string Reserve = "h1854_haiti_reserve";
    private const string Works = "h1854_haiti_works";

    [TestSuite("--haiti-ledger-only", Order = 3322, IncludeInDefaultRun = false,
        Description = "1854 Haiti: audit, 90-day wait, exclusive uses of revenue and replay without debt write-off.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
            var n = c.NationByTag("HTI");
            Check(n is not null && n.PublicDebt > 0, "Haiti starts with debt");
            c.ConfigureSinglePlayer(n.Id);
            Check(ScenarioWorldCheck.AttachMap(c, out _), "1854 map attached");
            var debt = n.PublicDebt;
            var credit = n.CreditConfidence;
            var capacity = n.ConstructionCapacity;
            foreach (var id in new[] { Audit, Reserve, Works })
            {
                var d = Def(id);
                Check(d.Chapter is not null && d.AiWillDo == "ai_" + id && ScriptLibrary.HasScore(d.AiWillDo) &&
                    !DecisionCatalog.Visible(c, c.NationByTag("FRA"), d), id + " has a score and is unavailable to France");
            }
            Check(!DecisionCatalog.Visible(c, n, Def(Reserve)) && !DecisionCatalog.Visible(c, n, Def(Works)),
                "both choices require the audit");
            Commit(c, n, Audit, .002f);
            Check(n.PublicDebt == debt && n.CreditConfidence == credit && n.ConstructionCapacity == capacity,
                "audit alone grants neither outcome");
            Later(c, 89);
            var cash = n.Treasury;
            foreach (var id in new[] { Reserve, Works })
            {
                Check(Def(id).Chapter.Wait(c, n) == 1 && DecisionCatalog.IsBlocked(c, n, Def(id)), id + " waits through day 89");
                Take(c, n, id);
                Check(n.Treasury == cash && n.PublicDebt == debt && !n.DecisionAvailableDay.ContainsKey(id),
                    id + " rejects an early command without charge");
            }

            var fork = SaveSystem.ExportNetworkSnapshot(c, "");
            foreach (var choice in new[] { Reserve, Works })
            {
                var world = Load(fork);
                var haiti = world.NationByTag("HTI");
                Check(haiti.PublicDebt == debt && haiti.Treasury == cash && Def(choice).Chapter.Wait(world, haiti) == 1,
                    "audit and wait survive reload");
                Later(world, 1);
                Check(!DecisionCatalog.IsBlocked(world, haiti, Def(Reserve)) &&
                    !DecisionCatalog.IsBlocked(world, haiti, Def(Works)), "both choices open on day 90");
                var reserve = choice == Reserve;
                var other = reserve ? Works : Reserve;
                Commit(world, haiti, choice, reserve ? .008f : .012f);
                var balance = haiti.Treasury;
                Closed(world);
                Closed(Load(SaveSystem.ExportNetworkSnapshot(world, "")));

                void Closed(Campaign result)
                {
                    var country = result.NationByTag("HTI");
                    Check(!DecisionCatalog.Visible(result, country, Def(other)), choice + " excludes " + other);
                    foreach (var id in new[] { Audit, choice, other }) Take(result, country, id);
                    Check(country.DecisionAvailableDay.ContainsKey(Audit) && country.DecisionAvailableDay.ContainsKey(choice) &&
                        !country.DecisionAvailableDay.ContainsKey(other) && country.Treasury == balance &&
                        country.PublicDebt == debt &&
                        MathF.Abs(country.CreditConfidence - (credit + (reserve ? .025f : 0f))) < .00001f &&
                        MathF.Abs(country.ConstructionCapacity - (capacity + (reserve ? 0f : .02f))) < .00001f,
                        choice + " grants exactly one effect and keeps the debt");
                }
            }
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static DecisionDefinition Def(string id) =>
        DecisionCatalog.Find(id) ?? throw new Exception("Missing decision " + id);

    private static void Take(Campaign c, Nation n, string id) =>
        new TakeDecisionCommand { IssuerId = n.Id, DecisionId = id }.Apply(c);

    private static void Commit(Campaign c, Nation n, string id, float share)
    {
        var cash = n.Treasury;
        var cost = n.Gdp * share;
        Check(DecisionCatalog.Cost(n, Def(id)) == cost && DecisionCatalog.BlockReason(c, n, Def(id)).Length == 0,
            id + " is available at its stated price");
        Take(c, n, id);
        Check(n.DecisionAvailableDay.TryGetValue(id, out var end) && end == c.ElapsedDays + 1461 &&
            n.Treasury == cash - cost, id + " booked");
    }

    private static Campaign Load(byte[] data)
    {
        var loaded = SaveSystem.ImportNetworkSnapshot(data, "");
        Check(loaded.Success && ScenarioWorldCheck.AttachMap(loaded.Campaign, out _), "snapshot loaded " + loaded.Warning);
        return loaded.Campaign;
    }

    // Only the decision clock advances. No weekly budget pass can obscure a debt mutation.
    private static void Later(Campaign c, int days)
    {
        var date = c.Date;
        date.Advance(days * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.ElapsedHours + days * 24L);
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Haiti ledger: " + label);
        Console.WriteLine("PASS Haiti ledger " + label);
    }
}
