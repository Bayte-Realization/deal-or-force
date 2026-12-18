using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;
using DealOrForce.Simulation.Eras;

internal static class HistoricalInfantryTests
{
    [TestSuite("--historical-infantry-only", Order = 3269, IncludeInDefaultRun = false,
        Description = "Portugal's infantry models, legacy orders and paid field re-equipment across eras")]
    public static void Run()
    {
        try
        {
            var c = Start("1619");
            var n = c.Player;
            var pike = HistoricalInfantry.Current(c);
            Require(pike.Id == "pike_and_shot" && pike.RecruitmentPersonnel == 3000 && pike.TrainingDays == 42 &&
                pike.Armour == 0f && pike.Hardness == 0f && pike.CombatWidth == 20f, "opening pike regiment");
            var roster = RecruitmentSystem.Templates(c).Where(t => RecruitmentSystem.IsTemplateAvailable(c, n, t.Id))
                .Select(t => t.Id).ToArray();
            Require(roster.Contains(pike.Id) && !roster.Contains("rifle_infantry") && !roster.Contains("line_infantry") &&
                roster.Contains("artillery_corps") && roster.Contains("marine_brigade"), "historical recruitment catalogue");
            var bill = RecruitmentSystem.MaterialBill(c, pike, 1, MobilisationMode.Standard);
            Require(bill.ContainsKey("Arms") && !bill.ContainsKey("Steel") && !bill.ContainsKey("Oil") &&
                !bill.ContainsKey("MotorVehicles"), "opening depot draw");
            var state = QuickAmountRules.EligibleRecruitRegions(c, n).First();
            var quote = QuickAmountRules.EvaluateRecruitmentCap(c, n, state, pike.Id);
            var people = n.ManpowerReserve;
            var cash = n.Treasury;
            var order = new RaiseArmyCommand
            {
                IssuerId = n.Id, StateMapIndex = state.MapIndex, TemplateId = "line_infantry", Divisions = 1f
            };
            order.Apply(c);
            Require(order.FailureReason.Length == 0, "legacy order refused " + order.FailureReason);
            var batch = c.Recruitment.Last();
            Require(batch.TemplateId == pike.Id && batch.PaidCost == quote.SingleCost && quote.MaxDivisions > 0 &&
                n.ManpowerReserve == people - 3000 && n.Treasury == cash - quote.SingleCost, "old ID pays the local quote");
            var last = c.Armies.Max(unit => unit.Id);
            Stage(c, 2);
            Require(HistoricalInfantry.Current(c).Id == "musket_line", "line model");
            Advance(c, batch.DurationDays);
            var a = c.Armies.Single(unit => unit.NationId == n.Id && unit.Id > last);
            Require(a.TemplateId == pike.Id && a.Personnel == 3000 && a.Power > 0f &&
                a.Divisions * MilitaryBootstrap.DivisionSize == 3000f, "admitted batch retains its model and fighting power");
            Stage(c, 3);
            var target = HistoricalInfantry.Current(c);
            Require(target.Id == "rifle_infantry" && a.TemplateId == pike.Id, "stage is not a free conversion");
            a.Experience = .46f;
            a.Equipment = .77f;
            a.SupplyLevel = .84f;
            var rng = c.Random.State;
            var before = CampaignFingerprint.Of(c);
            var price = HistoricalInfantry.Quote(c, n, a, target, out var supplies);
            Require(price > 0 && supplies.Count > 0 && CampaignFingerprint.Of(c) == before && rng == c.Random.State,
                "live quote is read-only");
            ReequipInfantryCommand Request(float amount, int issuer) => new()
            {
                IssuerId = issuer, ArmyId = a.Id, ExpectedTemplateId = pike.Id, TargetTemplateId = target.Id,
                ExpectedCost = amount, ExpectedDays = target.RefitDays
            };
            Request(price + 1, n.Id).Apply(c);
            Request(price, c.NationByTag("FRA").Id).Apply(c);
            Require(CampaignFingerprint.Of(c) == before && a.Refit is null, "stale and foreign orders rejected");
            cash = n.Treasury;
            n.Treasury = 0;
            Request(price, n.Id).Apply(c);
            Require(a.Refit is null && n.Treasury == 0, "no unpaid order");
            n.Treasury = cash;
            people = n.ManpowerReserve;
            var arms = StrategicStockpiles.Peek(c, n, "Arms");
            var expected = MathF.Max(0f, StableMath.Round(arms - supplies["Arms"], 3));
            Require(NetworkCommandCodec.TryEncode(Request(price, n.Id), out var type, out var json), "encode refit");
            Require(NetworkCommandCodec.TryDecode(type, json, out var replay), "decode refit");
            replay.Apply(c);
            Require(a.Refit?.Paid == price && a.Refit.Worked == 0 && a.TemplateId == pike.Id &&
                n.Treasury == cash - price && n.ManpowerReserve == people &&
                StrategicStockpiles.Peek(c, n, "Arms") == expected, "single admission debit, no recruits");
            var paid = CampaignFingerprint.Of(c);
            replay.Apply(c);
            Require(CampaignFingerprint.Of(c) == paid && rng == c.Random.State, "repeat cannot charge twice");
            a.CutOff = true;
            Advance(c, 2);
            Require(a.Refit.Worked == 0, "cut-off pauses");
            a.CutOff = false;
            Advance(c, 1);
            RecruitmentSystem.Tick(c);
            Require(a.Refit.Worked == 1, "same day cannot count twice");
            var imported = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
            Require(imported.Success && ScenarioWorldCheck.AttachMap(imported.Campaign, out _),
                "reload " + imported.Warning);
            c = imported.Campaign;
            n = c.NationByTag("PRT");
            a = c.Armies.Single(unit => unit.Id == a.Id);
            Require(a.Refit?.Worked == 1 && a.Refit.Paid == price && a.TemplateId == pike.Id, "saved paid progress");
            var formation = (a.Id, a.Personnel, a.MaxPersonnel, a.Divisions, a.Experience, a.Equipment, a.SupplyLevel, a.Strength);
            cash = n.Treasury;
            people = n.ManpowerReserve;
            Stage(c, 5);
            Advance(c, target.RefitDays - 2);
            Require(a.TemplateId == pike.Id && a.Refit is not null, "no early completion");
            Advance(c, 1);
            Require(a.TemplateId == target.Id && a.Refit is null && n.Treasury == cash && n.ManpowerReserve == people &&
                formation == (a.Id, a.Personnel, a.MaxPersonnel, a.Divisions, a.Experience, a.Equipment, a.SupplyLevel, a.Strength),
                "paid model delivered intact despite another era change");
            Require(HistoricalInfantry.Current(c).Id == "line_infantry", "modern endpoint");
            var large = new Army
            {
                Id = c.Armies.Max(unit => unit.Id) + 1, NationId = n.Id, ProvinceId = a.ProvinceId,
                TemplateId = a.TemplateId, Personnel = 2000, MaxPersonnel = 6000, Divisions = .4f
            };
            c.Armies.Add(large);
            new ConsolidateArmiesCommand { IssuerId = n.Id, ArmyIds = new[] { a.Id, large.Id } }.Apply(c);
            Require(a.Personnel == 3000 && large.Personnel == 2000 && c.Armies.Contains(large),
                "converted and new regiments do not mix establishments");
            c = Start("1854");
            Require(HistoricalInfantry.Current(c).Id == "rifle_infantry" &&
                HistoricalInfantry.Current(c).RecruitmentPersonnel == 6000, "industrial Portugal");
            using var patch = JsonDocument.Parse("""{"units":{"rifle_infantry":{"from_era":"total_war"}}}""");
            Availability.Merge(patch.RootElement);
            var prior = CampaignFingerprint.Of(c);
            new RaiseArmyCommand { IssuerId = c.Player.Id, StateMapIndex = QuickAmountRules.EligibleRecruitRegions(c, c.Player).First().MapIndex,
                TemplateId = "line_infantry", Divisions = 1f }.Apply(c);
            Require(!RecruitmentSystem.IsTemplateAvailable(c, c.Player, "rifle_infantry") &&
                CampaignFingerprint.Of(c) == prior, "mod restriction wins over legacy order");
            foreach (var year in new[] { "1986", "2024" })
            {
                c = Start(year);
                Require(HistoricalInfantry.Current(c).Id == "line_infantry" &&
                    !RecruitmentSystem.Templates(c).Any(t => t.HistoricalInfantry), year + " roster");
            }
            Console.WriteLine("PASS infantry progression, legacy intake, paid conversion, depot, save, command and mod gates");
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

    private static Campaign Start(string year)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(c);
        Require(ScenarioWorldCheck.AttachMap(c, out _), year + " map");
        c.ConfigureSinglePlayer(c.NationByTag("PRT").Id);
        c.Player.Treasury = 100;
        c.Player.ManpowerReserve = 2_000_000;
        return c;
    }

    private static void Stage(Campaign c, int stage) =>
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(stage, 0, 0, 0, 0));

    private static void Advance(Campaign c, int days)
    {
        for (var i = 0; i < days; i++)
        {
            var date = c.Date;
            date.Advance(24);
            c.Date = date;
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.ElapsedHours + 24L);
            RecruitmentSystem.Tick(c);
        }
    }

    private static void Require(bool ok, string description)
    {
        if (!ok) throw new InvalidDataException("Infantry: " + description);
    }
}
