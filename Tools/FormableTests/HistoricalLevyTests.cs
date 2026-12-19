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
    private static readonly string[] Tags = { "KZY", "KBT", "MCH" };

    [TestSuite("--historical-levy-only", Order = 3407, IncludeInDefaultRun = false,
        Description = "Paid local levy, country cap, staff orders, depot draw, saves and era transition")]
    public static void Run()
    {
        try
        {
            var c = Start("1619");
            Check(!RecruitmentSystem.IsTemplateAvailable(c, c.NationByTag("FRA"), Id) &&
                !UnitTypeCatalog.All.Any(t => t.Id == Id), "large powers and global catalogue untouched");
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
            var mod = Start("1619");
            using var patch = JsonDocument.Parse("""{"units":{"local_levy_1619":{"from_era":"industrial"}}}""");
            Availability.Merge(patch.RootElement);
            Check(!RecruitmentSystem.IsTemplateAvailable(mod, mod.NationByTag("KBT"), Id), "mod can forbid a levy");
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

    private static void Staff(Campaign c)
    {
        var n = c.NationByTag("KBT");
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
            (reason.Length == 0) == (n.Tag == "KBT"), n.Tag + " real opening constraints");
        RaiseArmyCommand Order(int count, int region)
        {
            var command = new RaiseArmyCommand { IssuerId = n.Id, StateMapIndex = region, TemplateId = Id, Divisions = count };
            command.Apply(c);
            return command;
        }
        if (cash < price)
            Check(Order(1, home.MapIndex).FailureReason.Length > 0 && n.Treasury == cash && n.ManpowerReserve == reserve &&
                c.Random.State == rng, n.Tag + " no credit or draws on refusal");

        if (ServicePool.Enabled(c))
        {
            var levy = HistoricalLevy.People;
            Check(ServicePool.AvailableNow(c, n) >= levy,
                n.Tag + " has manpower room for its levy on the raised 1619 opening service law");
            if (n.Tag != "KBT")
            {
                // Still verify the paid law-reform + weekly muster rule against a smaller polity (<25k pop)
                // whose 6% opening ceiling starts below one 1,500-man levy.
                var policy = PoliticalPolicyCatalog.Find("service_reserve");
                var slot = PoliticalPolicies.Slot(policy);
                var oldPop = n.Population;
                var oldReserve = n.ManpowerReserve;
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
                    n.Treasury = beforeCash;
                }
                finally
                {
                    n.Population = oldPop;
                    n.ManpowerReserve = oldReserve;
                    if (oldLaw is not null) n.Laws[slot] = oldLaw; else n.Laws.Remove(slot);
                }
                reserve = n.ManpowerReserve;
                price = RecruitmentSystem.TotalBatchCost(c, n, template, 1, Normal, out _);
                days = RecruitmentSystem.TrainingDaysOf(n, template);
                rng = c.Random.State;
            }
        }

        // Synthetic savings allow the admission path to run. No claim about time to accumulate them.
        // With 6% early-modern eligibility (1619), a 20.1k polity still cannot field a 3,000-man pike_and_shot
        // regiment even with an inflated legacy reserve; an 89k+ polity can once it has the cash.
        n.ManpowerReserve = 20000;
        n.Treasury = 1f;
        if (ServicePool.Enabled(c))
        {
            var oldPop = n.Population;
            try
            {
                n.Population = 20_100;
                Check(RecruitmentSystem.IsTemplateAvailable(c, n, Id),
                    n.Tag + " (20.1k probe) an excess legacy reserve cannot manufacture an ordinary alternative");
                c.Defines.ServicePoolEnabled = false;
                try { Check(!RecruitmentSystem.IsTemplateAvailable(c, n, Id), "legacy affordable alternative takes priority"); }
                finally { c.Defines.ServicePoolEnabled = true; }
            }
            finally { n.Population = oldPop; }
            Check(!RecruitmentSystem.IsTemplateAvailable(c, n, Id),
                n.Tag + " with raised 6% early cap and funding can field ordinary regiment instead of fallback levy");
        }
        else Check(!RecruitmentSystem.IsTemplateAvailable(c, n, Id), "ordinary affordable alternative takes priority");
        n.ManpowerReserve = reserve;
        var pike = UnitTypeCatalog.All.FirstOrDefault(t => t.Id == "pike_and_shot");
        var regularPrice = pike is not null
            ? RecruitmentSystem.TotalBatchCost(c, n, pike, 1, Normal, out _)
            : price * 10f;
        n.Treasury = cash = MathF.Min(price * 10f, MathF.Max(price * 1.1f, regularPrice * 0.9f));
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
