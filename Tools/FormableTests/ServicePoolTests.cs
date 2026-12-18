using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;

internal static class ServicePoolTests
{
    [TestSuite("--service-pool-only", Order = 3468, IncludeInDefaultRun = false,
        Description = "Reserve, age, law, war intensity, separation, admission, save and legacy checks.")]
    public static void Run()
    {
        try
        {
            Exposure();
            CompareWars();
            Singerei2092();
            Moldova();
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Service: " + label);
        Console.WriteLine("PASS service " + label);
    }

    private static (Campaign, Nation) Sample(int wars)
    {
        var c = new Campaign(42);
        c.Defines.ServicePoolEnabled = true;
        var n = new Nation { Id = 0, MapIndex = 1, Tag = "MDA", Population = 287500,
            WorkingShare = .62f, ManpowerReserve = 0, WarSupport = .65f };
        c.Nations.Add(n);
        for (int i = 1; i <= wars; i++)
        {
            c.Nations.Add(new Nation { Id = i, MapIndex = 1 + i, Population = 15000, Tag = "X0" + i });
            c.Wars.Add(new StrategicWar { Id = i, AttackerId = i, DefenderId = 0,
                Intensity = 2, DefenderOccupiedValue = .3f });
        }
        return (c, n);
    }

    private static void Exposure()
    {
        var (c, n) = Sample(1);
        c.Armies.Add(new Army { NationId = n.Id, Personnel = 800, MaxPersonnel = 1600,
            Strength = .5f, Recovering = 27, Divisions = 1f });
        c.Armies.Add(new Army { NationId = n.Id, Personnel = 1500, ContractUntilDay = 900, Divisions = 1f });
        c.Armies.Add(new Army { NationId = 1, Personnel = 121, LentById = n.Id, Divisions = 1f });
        c.Recruitment.Add(new RecruitmentOrder { NationId = n.Id, Count = 2, PersonnelPerDivision = 500 });
        c.SupportOrders.Add(new SupportOrder { NationId = n.Id, Personnel = 275 });
        c.Wars[0].Prisoners[n.Id] = 60;
        var first = ServicePool.Read(c, n);
        Check(first.Serving == 921 && first.Training == 1275 && first.Captive == 60 &&
            first.Recovering == 27 && first.Divisions == 2 && first.Batches == 1, "duties counted once at the sending country");
        Check(first.Headroom == first.Eligible - 921 - 1275 - 60 - 27, "busy people excluded from future intake");
        ServicePool.PrepareEconomy(c);
        Check(ServicePool.UnavailableWorkers(c, n) == first.Eligible - first.Headroom,
            "labour sees the same committed people");
        var room = first.Headroom;
        var population = n.Population;
        Check(ServicePool.CallUp(c, n, 180000) == room && ServicePool.CallUp(c, n, 1) == 0 &&
            ServicePool.Room(c, n) == 0 && n.Population == population, "drive cannot create extra workers or recruit twice");
        n.WorkingShare = 0f;
        c.Defines.DemographyAgeStructureEnabled = true;
        ServicePool.Reconcile(c, n);
        Check(n.ManpowerReserve == 0 && c.Armies[0].Personnel == 800 && c.Recruitment[0].Count == 2,
            "a lower civilian ceiling does not erase existing commitments");
    }

    private static void CompareWars()
    {
        static float Tick(int wars)
        {
            var (c, n) = Sample(wars);
            ServicePool.Start(c);
            var expected = ServicePool.Read(c, n);
            Check(!expected.HasWeek && expected.TotalWar == (wars > 0) && expected.Invaded == (wars > 0),
                "correct opening posture " + wars);
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.Defines.EconomyTickDays * 24L);
            ServicePool.Mobilise(c);
            var after = ServicePool.Read(c, n);
            Check(after.HasWeek && after.WeeklyChange == after.WeeklyIntake &&
                after.WeeklyIntake == expected.ExpectedIntake && n.Population == 287500, "closed week " + wars);
            return n.ManpowerReserve;
        }
        float peace = Tick(0), total = Tick(1), two = Tick(2);
        Check(peace > 0 && total > peace && total == two, "two total wars produce only one call-up");

        var (c, n) = Sample(0);
        var other = new Nation { Id = 1, MapIndex = 2, Tag = "Z11", Population = 287500,
            WorkingShare = .62f, ManpowerReserve = 119000 };
        c.Nations.Add(other);
        c.States.Add(new ScenarioState { MapIndex = 1, Id = "md_n", NationMapIndex = 1, Population = 5000000 });
        c.States.Add(new ScenarioState { MapIndex = 2, Id = "md_s", NationMapIndex = 2, Population = 287500 });
        c.InvalidateStateIndex();
        RegionalResourcePartition.RecountResidents(c, n, other);
        Check(other.Population == 287500 && other.ManpowerReserve > 0 &&
            other.ManpowerReserve == ServicePool.Read(c, other).Eligible, "secession reconciles the smaller pool immediately");
    }

    // Recorded in the owner's 16 July 2092 observer save. MLD is the breakaway
    // country at Sîngerei, distinct from MDA. Two Personnel fields are omitted
    // by the save's default elision and take Army's normal complement of 15,000.
    private static void Singerei2092()
    {
        var (c, n) = Sample(0);
        c.Date = new GameDate(2092, 7, 16);
        c.Defines.DemographyAgeStructureEnabled = true;
        n.Tag = "MLD";
        n.Population = 287426;
        n.WorkingShare = .7792728f;
        n.ManpowerReserve = 118974.55f;
        n.LawsActive = false;
        int[] people = { 14994, 15000, 14994, 14999, 14972, 14993, 15000 };
        float[] recovering = { 134.6717f, 79.7583f, 72.823715f, 73.95984f, 79.82582f, 199.91565f, 0 };
        for (int i = 0; i < people.Length; i++)
            c.Armies.Add(new Army { Id = i, NationId = n.Id, Divisions = 1, Personnel = people[i], Recovering = recovering[i] });
        c.Defines.ServicePoolEnabled = false;
        Check(ServicePool.AvailableNow(c, n) == 118974.55f, "MLD old save keeps its reserve");
        c.Defines.ServicePoolEnabled = true;
        var q = ServicePool.Read(c, n);
        Check(q.Eligible is > 16000 and < 16500 && q.Serving == 104952 && q.Recovering == 640 &&
            q.Headroom == 0 && q.Available == 0 && ServicePool.AvailableNow(c, n) == 0 &&
            ServicePool.CallUp(c, n, 180000) == 0, "MLD existing army alone exceeds the cohort");
        ServicePool.Mobilise(c);
        Check(n.ManpowerReserve == 0 && n.Population == 287426 && c.Armies.Sum(a => a.Personnel) == 104952,
            "MLD overhang reconciled once without reducing army or residents");
        Console.WriteLine($"SERVICE MLD 2092-07-16 residents={n.Population} eligible={q.Eligible} serving={q.Serving} available={q.Available}");
    }

    private static Campaign Load(Campaign c)
    {
        var result = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(result.Success && ScenarioWorldCheck.AttachMap(result.Campaign, out _), "snapshot " + result.Warning);
        return result.Campaign;
    }

    private static void Moldova()
    {
        var c = Campaign.CreateBootstrap(42);
        Check(ServicePool.Enabled(c) && ScenarioWorldCheck.AttachMap(c, out _), "direct new 2024 start");
        c = Load(c);
        Check(ServicePool.Enabled(c), "2024 switch survives load");
        var n = c.NationByTag("MDA") ?? throw new Exception("MDA missing");
        c.ConfigureSinglePlayer(n.Id);
        c.Date = new GameDate(2092, 1, 1);
        c.Armies.RemoveAll(a => a.NationId == n.Id || a.LentById == n.Id);
        c.SupportFormations.RemoveAll(f => f.NationId == n.Id);
        c.Recruitment.RemoveAll(o => o.NationId == n.Id);
        c.SupportOrders.RemoveAll(o => o.NationId == n.Id);
        c.Wars.Clear();
        c.MarkWarsChanged();
        n.LawsActive = false;
        n.Population = 287500;
        n.WorkingShare = .62f;
        n.ManpowerReserve = 119000;
        n.Treasury = 100;
        var population = c.StatesOf(n).Sum(s => s.Population);
        var state = QuickAmountRules.EligibleRecruitRegions(c, n).First();
        var fp = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        var balance = ServicePool.Read(c, n);
        Check(balance.Available == balance.Eligible && balance.Available is > 12000 and < 14000 &&
            balance.Headroom == 0 && ServicePool.Room(c, n) == 0 && n.ManpowerReserve == 119000 &&
            ServicePool.Read(c, n) == balance && CampaignFingerprint.Of(c) == fp && c.Random.State == rng,
            "Moldova 2092 read fence, 287500 residents, 119000 registered");
        Check(RecruitmentSystem.Validate(c, n.Id, state.MapIndex, "line_infantry", 1) == "Insufficient manpower reserve." &&
            QuickAmountRules.EvaluateRecruitmentCap(c, n, state, "line_infantry").MaxDivisions == 0 &&
            QuickAmountRules.PlanEverywhereRecruitment(c, n, null, "line_infantry", MobilisationMode.Standard, 1, false).Items.Count == 0,
            "oversized reserve cannot fund a division in live or mass quotes");
        var order = new RaiseArmyCommand { IssuerId = n.Id, StateMapIndex = state.MapIndex, Divisions = 1, TemplateId = "line_infantry" };
        order.Apply(c);
        Check(order.FailureReason.Length > 0 && c.Random.State == rng && n.ManpowerReserve == 119000 && n.Treasury == 100,
            "refused before payment");
        ServicePool.Mobilise(c);
        Check(n.ManpowerReserve == balance.Available && n.Population == 287500 &&
            c.StatesOf(n).Sum(s => s.Population) == population, "weekly reconciliation leaves residents alone");
        Console.WriteLine($"SERVICE 2092 population={n.Population} registered=119000 eligible={balance.Eligible} free={balance.Available}");

        n.ManpowerReserve = 119000;
        c.Defines.ServicePoolEnabled = false;
        Check(CampaignFingerprint.Of(c) != fp && ServicePool.AvailableNow(c, n) == 119000,
            "disabled switch changes fingerprint and preserves reserve");
        var legacy = Load(c);
        var old = legacy.NationByTag("MDA");
        Check(!ServicePool.Enabled(legacy) && old.ManpowerReserve == 119000 &&
            RecruitmentSystem.Validate(legacy, old.Id, state.MapIndex, "line_infantry", 1) == "",
            "legacy 2024 snapshot without service flag keeps actual admission rule");
    }
}
