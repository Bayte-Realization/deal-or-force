using System;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;
using DealOrForce.Simulation.Eras;

internal static class HistoricalLevyTests
{
    private const string Id = HistoricalLevy.Id;
    private const MobilisationMode Normal = MobilisationMode.Standard;
    // These openings have 1,500 to 2,999 available people and can pay for a local levy.
    private static readonly string[] Tags = { "BRE", "RAG", "MLT" };

    [TestSuite("--historical-levy-only", Order = 3407, IncludeInDefaultRun = false,
        Description = "Paid local levy, country cap, staff orders, depot draw, saves and era transition")]
    public static void Run()
    {
        try
        {
            var c = Start("1619");
            Check(!RecruitmentSystem.IsTemplateAvailable(c, c.NationByTag("FRA"), Id) &&
                !UnitTypeCatalog.All.Any(t => t.Id == Id), "large powers and global catalogue untouched");
            RegularAlternatives(c);
            Staff(c);
            c = Start("1619");
            foreach (var tag in Tags)
            {
                var country = c.NationByTag(tag);
                c.ConfigureSinglePlayer(country.Id);
                Orders(c, country);
            }
            c = Reload(c);
            Check(c.Recruitment.Count(o => o.TemplateId == Id) == 3, "three paid orders restored");
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(3, 0, 0, 0, 0));
            Check(!RecruitmentSystem.Templates(c).Any(t => t.Id == Id), "no new levy after the early eras");
            int duration = c.Recruitment.Where(o => o.TemplateId == Id).Max(o => o.DurationDays);
            for (int day = 0; day < duration; day++)
            {
                Advance(c, 1);
                RecruitmentSystem.Tick(c);
            }
            c = Reload(c);
            foreach (var tag in Tags)
            {
                var n = c.NationByTag(tag);
                var army = c.Armies.Single(a => a.NationId == n.Id && a.TemplateId == Id);
                Check(army.Personnel == 1500 && army.MaxPersonnel == 1500 &&
                    army.Divisions * MilitaryBootstrap.DivisionSize == 1500f && army.Equipment < .85f &&
                    UnitTypeCatalog.Get(army.TemplateId).RecruitmentPersonnel == 1500 &&
                    !RecruitmentSystem.IsTemplateAvailable(c, n, Id), tag + " one small field unit survives era and save");
            }
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(1, 0, 0, 0, 0));
            Check(RecruitmentSystem.TemplateRefusal(c, c.Player, Id) == Loc.Get("levy.limit"),
                "standing unit still counts towards the cap");
            // The artificial legacy reserve and the long law probe must not change
            // opening cash, service limits or the date of the three real orders.
            var mod = Start("1619");
            foreach (var tag in new[] { "KZY", "MCH" })
            {
                var country = mod.NationByTag(tag);
                mod.ConfigureSinglePlayer(country.Id);
                ReformProbe(mod, country);
            }
            var control = Start("1619");
            var eligible = control.NationByTag("BRE");
            Check(RecruitmentSystem.IsTemplateAvailable(control, eligible, Id), "before mod the levy is available");
            using var patch = JsonDocument.Parse("""{"units":{"local_levy_1619":{"from_era":"industrial"}}}""");
            Availability.Merge(patch.RootElement);
            Check(!RecruitmentSystem.IsTemplateAvailable(control, eligible, Id), "mod can forbid a levy");
            foreach (var year in new[] { "1854", "1986", "2024" })
            {
                var other = Start(year);
                Check(!RecruitmentSystem.Templates(other).Any(t => t.Id == Id) &&
                      !RecruitmentSystem.IsTemplateAvailable(other, other.Player, Id), year + " roster unchanged");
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

    private static Campaign Start(string year)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(c);
        Check(ScenarioWorldCheck.AttachMap(c, out _), year + " map");
        return c;
    }

    private static Campaign Reload(Campaign c)
    {
        var result = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(result.Success && ScenarioWorldCheck.AttachMap(result.Campaign, out _), "reload " + result.Warning);
        return result.Campaign;
    }

    private static void RegularAlternatives(Campaign c)
    {
        var regular = HistoricalInfantry.Current(c);
        foreach (var tag in new[] { "KZY", "KBT", "MCH" })
        {
            var n = c.NationByTag(tag);
            var district = QuickAmountRules.EligibleRecruitRegions(c, n, preferBarracks: false).First();
            var quote = QuickAmountRules.EvaluateRecruitmentCap(c, n, district, regular.Id);
            var available = ServicePool.AvailableNow(c, n);
            Console.WriteLine(FormattableString.Invariant($"REGULAR {tag} {regular.Id} cash={n.Treasury:R} reserve={available:R} cost={quote.SingleCost:R}"));
            Check(regular.Id == "pike_and_shot" && quote.MaxDivisions > 0 && available >= regular.RecruitmentPersonnel &&
                n.Treasury >= quote.SingleCost && quote.SingleCost > 0 &&
                RecruitmentSystem.Validate(c, n.Id, district.MapIndex, regular.Id, 1).Length == 0 &&
                !RecruitmentSystem.IsTemplateAvailable(c, n, Id), tag + " can pay for a regular regiment");
        }
    }

    private static void Staff(Campaign c)
    {
        var n = c.NationByTag("BRE");
        var cash = n.Treasury;
        var price = RecruitmentSystem.TotalBatchCost(c, n, HistoricalLevy.Template, 1, Normal, out _);
        Check(!n.IsHuman && n.FoundingDivisions == 0 && cash >= price, "unarmed AI can afford its first order");
        var interval = c.Defines.ArmyRebuildIntervalDays;
        Advance(c, interval - (c.ElapsedDays + n.Id) % interval);
        Attrition.Tick(c);
        Check(c.Recruitment.Count(o => o.NationId == n.Id && o.TemplateId == Id) == 1 &&
            n.Treasury == cash - price, "actual staff pass pays its invoice");
        Attrition.Tick(c);
        Check(n.Treasury == cash - price, "staff does not submit a duplicate");
    }

    private static void Orders(Campaign c, Nation n)
    {
        var regions = QuickAmountRules.EligibleRecruitRegions(c, n, preferBarracks: false);
        var home = regions.First();
        if (n.Tag == "RAG") Check(regions.Count > 1, "Ragusa tests the nationwide limit across districts");
        var template = UnitTypeCatalog.Get(Id);
        var price = RecruitmentSystem.TotalBatchCost(c, n, template, 1, Normal, out var extra);
        var cash = n.Treasury;
        var reserve = n.ManpowerReserve;
        int days = RecruitmentSystem.TrainingDaysOf(n, template);
        var rng = c.Random.State;
        var reason = RecruitmentSystem.Validate(c, n.Id, home.MapIndex, Id, 1);
        Console.WriteLine(FormattableString.Invariant($"LEVY {n.Tag} cash={cash:R} reserve={reserve:R} days={days} cost={price:R} extra={extra:R} short={MathF.Max(0, price - cash):R} ready={reason.Length == 0}"));
        Check(RecruitmentSystem.IsTemplateAvailable(c, n, Id) && price > 0 && template.TrainingDays == 28 &&
            days == Math.Max(1, (int)MathF.Round(28f / NationalModifiers.Factor(n, "recruitment_speed"))) &&
            reason.Length == 0 && cash >= price && ServicePool.AvailableNow(c, n) >= HistoricalLevy.People &&
            ServicePool.AvailableNow(c, n) < HistoricalInfantry.Current(c).RecruitmentPersonnel,
            n.Tag + " real opening constraints " + reason);
        RaiseArmyCommand Order(int count, int region)
        {
            var command = new RaiseArmyCommand { IssuerId = n.Id, StateMapIndex = region, TemplateId = Id, Divisions = count };
            command.Apply(c);
            return command;
        }
        try
        {
            n.Treasury = 0f;
            Check(Order(1, home.MapIndex).FailureReason.Length > 0 && n.Treasury == 0 && n.ManpowerReserve == reserve &&
                c.Random.State == rng, n.Tag + " no credit or draws on refusal");
        }
        finally { n.Treasury = cash; }

        var bill = RecruitmentSystem.MaterialBill(c, template, 1, Normal);
        var before = bill.Keys.ToDictionary(k => k, k => StrategicStockpiles.Peek(c, n, k));
        var plan = QuickAmountRules.PlanEverywhereRecruitment(c, n, regions, Id, Normal, 4, false);
        Check(plan.TotalDivisions == 1 && plan.TotalManpower == 1500 && plan.TotalCost == price &&
            QuickAmountRules.EvaluateRecruitmentCap(c, n, home, Id).MaxDivisions == 1 &&
            Order(2, home.MapIndex).FailureReason.Length > 0 && n.Treasury == cash && c.Random.State == rng,
            n.Tag + " national cap for multi-region preview and direct command");
        Check(Order(1, home.MapIndex).FailureReason == "" && n.Treasury == cash - price &&
            c.Recruitment.Single(o => o.NationId == n.Id && o.TemplateId == Id).DurationDays == days &&
            n.ManpowerReserve == reserve - 1500 && bill.Count > 0 &&
            bill.All(kv => kv.Value > 0 && MathF.Abs(StrategicStockpiles.Peek(c, n, kv.Key) -
                MathF.Max(0f, before[kv.Key] - kv.Value)) < .001f), n.Tag + " paid domestic stores and manpower");
        rng = c.Random.State;
        Check(Order(1, regions.Last().MapIndex).FailureReason.Length > 0 &&
            QuickAmountRules.PlanEverywhereRecruitment(c, n, regions, Id, Normal, 4, false).Items.Count == 0 &&
            n.Treasury == cash - price && n.ManpowerReserve == reserve - 1500 && c.Random.State == rng,
            n.Tag + " duplicate blocked nationwide with no further cost or RNG draw");
    }

    private static void ReformProbe(Campaign c, Nation n)
    {
        Check(ServicePool.Enabled(c), "service limits active for law probe");
        var levy = HistoricalLevy.People;
        var policy = PoliticalPolicyCatalog.Find("service_reserve");
        var slot = PoliticalPolicies.Slot(policy);
        var oldPop = n.Population;
        var oldReserve = n.ManpowerReserve;
        var oldCash = n.Treasury;
        n.Laws.TryGetValue(slot, out var oldLaw);
        try
        {
            n.Population = 20_100;
            n.ManpowerReserve = 215f;
            n.Laws.Remove(slot);
            var prior = ServicePool.AvailableNow(c, n);
            Check(prior < levy && ServiceEligibility.Evaluate(c, n).Eligible < levy,
                n.Tag + " (20.1k probe) cannot assemble a levy under the opening law");
            var ready = PoliticalPolicies.CanAdopt(c, n, policy, "", 0, false, out var why);
            Check(ready, n.Tag + " (20.1k probe) can reform from opening cash " + why);
            var beforeCash = n.Treasury;
            new AdoptPoliticalPolicyCommand { IssuerId = n.Id, PolicyId = policy.Id }.Apply(c);
            Check(PoliticalPolicies.Effective(n, policy)?.Id == policy.Id &&
                n.Treasury == beforeCash - n.Gdp * policy.CostShare && n.ManpowerReserve == 215f &&
                ServiceEligibility.Evaluate(c, n).Eligible >= levy,
                n.Tag + " (20.1k probe) paid law opens places but issues no people");
            for (int w = 0; w < 520 && ServicePool.AvailableNow(c, n) < levy; ++w)
            {
                Advance(c, 7);
                ServicePool.Mobilise(c);
            }
            Check(ServicePool.AvailableNow(c, n) >= levy, n.Tag + " (20.1k probe) replenishes by weekly intake");
            // A legacy inflated reserve cannot create a regiment above the working-age cap.
            n.ManpowerReserve = 20000;
            n.Treasury = 1f;
            Check(RecruitmentSystem.IsTemplateAvailable(c, n, Id), n.Tag + " excess legacy reserve respects eligibility");
            c.Defines.ServicePoolEnabled = false;
            try { Check(!RecruitmentSystem.IsTemplateAvailable(c, n, Id), "legacy affordable alternative takes priority"); }
            finally { c.Defines.ServicePoolEnabled = true; }
        }
        finally
        {
            n.Population = oldPop;
            n.Treasury = oldCash;
            n.ManpowerReserve = oldReserve;
            if (oldLaw is not null) n.Laws[slot] = oldLaw; else n.Laws.Remove(slot);
        }
    }

    private static void Advance(Campaign c, int days)
    {
        var date = c.Date;
        date.Advance(days * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.ElapsedHours + days * 24L);
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Levy: " + label);
        Console.WriteLine("PASS levy " + label);
    }
}
