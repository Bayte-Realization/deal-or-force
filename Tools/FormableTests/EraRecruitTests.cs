using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;
using DealOrForce.Simulation.Eras;

internal static class EraRecruitTests
{
    private static readonly (string Unit, string Technology, int FirstStage)[] Vehicles =
    {
        ("motorized_corps", "motorized_supply_lorries", 4),
        ("mechanized_corps", "mechanized_blitz_doctrine", 5),
        ("armored_corps", "tracked_armour", 5)
    };

    [TestSuite("--era-recruit-only", Order = 3217, IncludeInDefaultRun = false,
        Description = "Historical recruitment, national technology gates, treasury conversion and modern prices")]
    public static void Run()
    {
        try
        {
            var c = Start("1619", "BOH");
            c.Date = new GameDate(1630, 1, 1);
            Require(c.HistoricalEra?.Id == "confessional", "1630 opening stage");
            var ai = c.NationByTag("FRA");
            ai.IsHuman = false;
            BlockedOrders(c, c.Player);
            BlockedOrders(c, ai);
            CheckPrice(c, historical: true);
            CheckStages(c, ai);
            CheckFreeTransition(Start("1619", "BOH"), 1720, "estates_fiscal_compact", "absolutism");

            var industrial = Start("1854", "FRA");
            Require(industrial.HistoricalEra?.Id == "industrial", "1854 opening stage");
            BlockedOrders(industrial, industrial.Player);
            CheckPrice(industrial, historical: true);
            CheckRegions(industrial);
            CheckFreeTransition(industrial, 1905, "railways", "imperialism");

            foreach (var year in new[] { "1986", "2024" })
            {
                var current = Start(year, "FRA");
                Require(UnitTypeCatalog.All.All(t => RecruitmentSystem.IsTemplateAvailable(current, current.Player, t.Id)),
                    year + " original roster of available templates");
                CheckPrice(current, historical: false);
            }
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            Availability.ResetCatalog();
            EraSets.ResetCatalog();
        }
    }

    private static Campaign Start(string year, string tag)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(c);
        Require(c.HistoryFolder == year && ScenarioWorldCheck.AttachMap(c, out _), year + " map");
        var n = c.NationByTag(tag) ?? throw new InvalidDataException(year + " missing " + tag);
        c.SetPlayer(n.Id);
        n.IsHuman = true;
        n.Treasury = 100f;
        n.ManpowerReserve = 2_000_000;
        return c;
    }

    private static void CheckFreeTransition(Campaign world, int deadline, string technology, string next)
    {
        var era = world.HistoricalEra;
        var opening = era.Id;
        Require(era.Continuous && LateModernEra.TrySetFreeProgression(world, true),
            opening + " can use free progression");
        var hours = typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.GetSetMethod(true)!;
        world.Date = new GameDate(deadline, 1, 1);
        hours.Invoke(world, new object[] { 7L * 24 });
        foreach (var n in world.Nations)
        {
            n.Literacy = 0;
            n.Technologies.Remove(technology);
        }
        LateModernEra.Tick(world);
        Require(era.Id == opening && era.ForcedCount == 0, opening + " waits beyond the calendar deadline");
        foreach (var n in world.Nations)
        {
            n.Literacy = 1;
            n.Technologies.Add(technology);
        }
        hours.Invoke(world, new object[] { 14L * 24 });
        world.Date = new GameDate(deadline, 1, 8);
        LateModernEra.Tick(world);
        Require(era.Id == next && era.ForcedCount == 0, next + " follows research and literacy");
    }

    private static void BlockedOrders(Campaign c, Nation n)
    {
        var state = QuickAmountRules.EligibleRecruitRegions(c, n).First();
        var before = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        var count = c.Recruitment.Count;
        var next = c.NextRecruitmentId;
        var regular = HistoricalInfantry.Current(c);
        Require(regular.HistoricalInfantry && RecruitmentSystem.IsTemplateAvailable(c, n, regular.Id),
            "regular infantry remains available in its historical model");
        foreach (var (unit, _, _) in Vehicles)
        {
            var reason = RecruitmentSystem.TemplateRefusal(c, n, unit);
            Require(!RecruitmentSystem.IsTemplateAvailable(c, n, unit) && reason.Length > 0, "locked " + unit);
            foreach (var mode in new[] { MobilisationMode.Standard, MobilisationMode.RapidCallUp, MobilisationMode.TotalMobilisation })
            {
                var order = new RaiseArmyCommand { IssuerId = n.Id, StateMapIndex = state.MapIndex,
                    TemplateId = unit, Mode = mode, AllowDeficit = true };
                order.Apply(c);
                var quick = QuickAmountRules.EvaluateRecruitmentCap(c, n, state, unit, mode, true);
                var multi = QuickAmountRules.PlanEverywhereRecruitment(c, n, new[] { state }, unit, mode, 1, false, true);
                Require(order.FailureReason == reason && quick.MaxDivisions == 0 && quick.Refusal == reason &&
                    multi.Items.Count == 0 && multi.Refusal == reason, $"{n.Tag} {unit} {mode} bypassed its gate");
            }
        }
        Require(before == CampaignFingerprint.Of(c) && random == c.Random.State &&
            count == c.Recruitment.Count && next == c.NextRecruitmentId, "refusal mutated campaign or RNG");
        Console.WriteLine($"PASS {c.Date.Year} {n.Tag} human={n.IsHuman}: all vehicle orders, shortcuts and mass quotes refused");
    }

    private static void CheckStages(Campaign c, Nation ai)
    {
        var n = c.Player;
        var opening = c.HistoricalEra;
        foreach (var (_, tech, _) in Vehicles)
        {
            n.Technologies.Remove(tech);
            ai.Technologies.Remove(tech);
        }
        foreach (var i in new[] { 3, 4, 5 })
        {
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(i, 0, 0, 0, 0));
            foreach (var (unit, tech, first) in Vehicles)
            {
                var verdict = Availability.Verdict(c, n, Availability.Units, unit, out var detail);
                Require(i < first ? verdict == AvailabilityVerdict.NotYetEra :
                    verdict == AvailabilityVerdict.NeedsTechnology && detail == tech, $"{unit} stage {i} missing technology");
                n.Technologies.Add(tech);
                Require(RecruitmentSystem.IsTemplateAvailable(c, n, unit) == (i >= first) &&
                        !RecruitmentSystem.IsTemplateAvailable(c, ai, unit), $"{unit} national gate at stage {i}");
                n.Technologies.Remove(tech);
            }
        }
        var artillery = UnitTypeCatalog.Get("artillery_corps");
        var wartime = RecruitmentSystem.MaterialBill(c, artillery, 1, MobilisationMode.Standard);
        Require(wartime.ContainsKey("Oil") && wartime.ContainsKey("MotorVehicles") &&
            !wartime.ContainsKey("Electronics"), "total war opens fuel and trucks before electronics");
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(7, 0, 0, 0, 0));
        Require(RecruitmentSystem.MaterialBill(c, artillery, 1, MobilisationMode.Standard)
            .SequenceEqual(StrategicStockpiles.DivisionMaterialBill(artillery, 1, MobilisationMode.Standard)),
            "fully opened markets restore the ordinary bill");
        c.HistoricalEra = opening;
        using var oilOverride = JsonDocument.Parse("""{"market_opening":{"Oil":null}}""");
        EraSets.Merge(oilOverride.RootElement);
        Require(RecruitmentSystem.MaterialBill(c, artillery, 1, MobilisationMode.Standard).ContainsKey("Oil"),
            "mod removal of the market opening rule ignored");
        Console.WriteLine("PASS 1619 material availability follows market transitions and mod overrides");
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(5, 0, 0, 0, 0));

        // A mod can replace a requirement without special-casing a vehicle ID in C#.
        using var patch = JsonDocument.Parse("""{"units":{"armored_corps":{"requires_technologies":null}}}""");
        Availability.Merge(patch.RootElement);
        Require(RecruitmentSystem.IsTemplateAvailable(c, n, "armored_corps"), "mod override ignored");
        Console.WriteLine("PASS same BOH campaign: industrial, imperialism, total war, national research and mod override");
    }

    private static void CheckPrice(Campaign c, bool historical)
    {
        var id = HistoricalInfantry.Current(c).Id;
        Require(historical ? id != "line_infantry" : id == "line_infantry", "expected period infantry");
        var n = c.Player;
        var state = QuickAmountRules.EligibleRecruitRegions(c, n).First();
        var template = UnitTypeCatalog.Get(id);
        foreach (var t in UnitTypeCatalog.All)
        {
            var bill = RecruitmentSystem.MaterialBill(c, t, 3, MobilisationMode.Standard);
            if (historical)
                Require(!bill.ContainsKey("Oil") && !bill.ContainsKey("MotorVehicles") && !bill.ContainsKey("Electronics") &&
                    !bill.ContainsKey("Energy") && bill.ContainsKey("Food") && bill.ContainsKey("Arms"),
                    $"{c.HistoryFolder} {t.Id} unexpected early material");
            else
                Require(bill.SequenceEqual(StrategicStockpiles.DivisionMaterialBill(t, 3, MobilisationMode.Standard)),
                    $"{c.HistoryFolder} {t.Id} changed modern material bill");
        }
        var openingScale = n.OutputScale;
        var openingCost = RecruitmentSystem.TotalBatchCost(c, n, template, 1, MobilisationMode.Standard, out _);
        Require(float.IsFinite(openingCost) && openingCost > 0, "opening price");
        // A non-unit calibration detects double conversion even if the opening country has scale 1.
        n.OutputScale = .125f;
        n.StockpilesSeeded = true;
        n.Stockpiles.Clear();
        var conversion = historical ? .125f : 1f;
        foreach (var mode in new[] { MobilisationMode.Standard, MobilisationMode.RapidCallUp, MobilisationMode.TotalMobilisation })
        {
            var raw = RecruitmentSystem.CostOf(n, template, mode);
            var bill = RecruitmentSystem.MaterialBill(c, template, 1, mode);
            Require(bill.ContainsKey("Oil") != historical, $"{c.HistoryFolder} {mode} infantry oil rule");
            if (mode == MobilisationMode.RapidCallUp) n.Stockpiles["Oil"] = 7f;
            var oil = StrategicStockpiles.Peek(c, n, "Oil");
            var shortage = StrategicStockpiles.SurchargeForMissingStockpile(c, n, bill, out _);
            var quote = RecruitmentSystem.TotalBatchCost(c, n, template, 1, mode, out var extra);
            var quick = QuickAmountRules.EvaluateRecruitmentCap(c, n, state, id, mode);
            Require(shortage > 0 && extra == shortage * conversion && quote == (raw + shortage) * conversion &&
                quick.SingleCost == quote && quick.MaxDivisions > 0, $"{c.HistoryFolder} {mode} price or eligibility");
            if (mode == MobilisationMode.Standard)
                Require(Attrition.StaffDivisionCost(c, n) == quote, "AI staff quote disagrees");

            var treasury = n.Treasury;
            var men = n.ManpowerReserve;
            var order = new RaiseArmyCommand { IssuerId = n.Id, StateMapIndex = state.MapIndex, TemplateId = id, Mode = mode };
            order.Apply(c);
            Require(order.FailureReason == "", "affordable order refused: " + order.FailureReason);
            var admitted = c.Recruitment.Last();
            var expectedOil = historical ? oil : MathF.Max(0, StableMath.Round(oil - bill["Oil"], 3));
            Require(StrategicStockpiles.Peek(c, n, "Oil") == expectedOil,
                $"{c.HistoryFolder} {mode} order debited the wrong oil quantity");
            Require(admitted.PaidCost == quote && n.Treasury == treasury - quote &&
                n.ManpowerReserve == men - template.RecruitmentPersonnel, "order did not charge the quote");
            n.OutputScale = .25f; // Cancellation uses the stored receipt, not a new price.
            var afterPayment = n.Treasury;
            new CancelRecruitmentCommand { IssuerId = n.Id, OrderId = admitted.Id }.Apply(c);
            Require(n.Treasury == afterPayment + quote * .75f && n.ManpowerReserve == men &&
                    !c.Recruitment.Contains(admitted), "cancellation did not use the paid price");
            n.OutputScale = .125f;
        }
        Console.WriteLine($"PASS {c.HistoryFolder} {n.Tag} opening scale={openingScale:R} price={openingCost:R}, " +
            $"controlled scale={conversion:R}, three orders, AI quote and refunds");
    }

    private static void CheckRegions(Campaign c)
    {
        var id = HistoricalInfantry.Current(c).Id;
        const MobilisationMode mode = MobilisationMode.Standard;
        var n = c.Player;
        var regions = QuickAmountRules.EligibleRecruitRegions(c, n, preferBarracks: false).Take(2).ToArray();
        Require(regions.Length == 2, "need two French training regions");
        var bill = RecruitmentSystem.MaterialBill(c, UnitTypeCatalog.Get(id), 1, mode);
        n.Stockpiles.Clear();
        foreach (var pair in bill) n.Stockpiles[pair.Key] = pair.Value;
        var before = CampaignFingerprint.Of(c);
        var treasury = n.Treasury;
        var men = n.ManpowerReserve;
        var plan = QuickAmountRules.PlanEverywhereRecruitment(c, n, regions, id, mode, 1, false);
        Require(plan.Items.Count == 2 && plan.Items[1].Cost > plan.Items[0].Cost &&
            CampaignFingerprint.Of(c) == before, "preview must use one shared depot without spending it");
        var startId = c.NextRecruitmentId;
        BatchActionUndo.ExecuteEverywhereRecruitment(c, n, regions, id, mode, 1, false);
        var paid = c.Recruitment.Where(o => o.NationId == n.Id && o.Id >= startId).Select(o => o.PaidCost).ToArray();
        Require(paid.SequenceEqual(plan.Items.Select(i => i.Cost)) && paid.Sum() == plan.TotalCost,
            "multi-region bill differs from the quote");
        var undo = BatchActionUndo.CreateUndoCommand(c, n.Id);
        Require(undo is not null, "missing batch undo");
        undo.Apply(c);
        Require(undo.RefundedCash == plan.TotalCost && MathF.Abs(n.Treasury - treasury) < .0001f &&
                n.ManpowerReserve == men && bill.All(kv => n.Stockpiles[kv.Key] == kv.Value),
            "undo must restore money, men and the physical depot");
        Console.WriteLine("PASS 1854 two regions, one depot, quoted and paid costs, full undo");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException("Era recruitment: " + detail);
    }
}
