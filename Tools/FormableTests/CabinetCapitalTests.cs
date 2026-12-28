using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class CabinetCapitalTests
{
    [TestSuite("--cabinet-capital-only", Order = 3398, IncludeInDefaultRun = false,
        Description = "An AI cabinet considers moving under pressure, saves the proposal and pays once")]
    public static void Run()
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("2024_neutral"), 42);
        new ModLoader().ApplyCampaignData(c);
        Require(ScenarioWorldCheck.AttachMap(c, out var error), "load " + error);
        c.ConfigureSinglePlayer(c.NationByTag("FRA").Id);
        var n = c.NationByTag("RUS");
        var home = c.StateByMapIndex(n.CapitalStateMapIndex);
        var next = c.States.First(s => s.Id == "ru_sve");
        n.Treasury = n.Gdp * 2;
        foreach (var region in c.StatesOf(n))
        {
            region.WarDamage = 0;
            region.Stability = 0.48f;
            region.RegionalOutputValue = 1;
            region.LastFoughtDay = -9999;
        }
        next.WarDamage = next.Radicalism = next.SecessionPressure = 0;
        next.Stability = .86f;
        next.Urbanization = .95f;
        next.Buildings[BuildingKind.Infrastructure] = 5;
        home.Buildings[BuildingKind.Infrastructure] = 1;
        home.Urbanization = .7f;
        home.Population = 2_000_000;
        next.Population = 3_000_000;
        home.RegionalOutputValue = 2;
        next.RegionalOutputValue = 3;
        Advance(c, 6000);

        void Step(int days = 30)
        {
            Advance(c, days);
            Require(!AiCapitalPolicy.Review(c, n, false), "premature relocation on " + c.ElapsedDays);
        }
        var original = n.Treasury;
        var rng = c.Random.State;
        for (int i = 0; i < 21; i++) Step();
        Require(n.CapitalProposal?.To == next.MapIndex && n.Treasury == original &&
            c.Random.State == rng, "a permanently larger city alone is not a reason to relocate");

        // A crash in the original centre can increase its rival's share even
        // while the candidate itself contracts. Relocation must still be refused.
        home.RegionalOutputValue = .9f;
        next.RegionalOutputValue = 2.95f;
        Step();
        Step();
        Require(n.CapitalProposal?.GrowthConfirmedDay < 0, "relative gain during a real contraction");
        next.RegionalOutputValue = 3.009f;
        Step();
        Step();
        Require(n.CapitalProposal?.GrowthConfirmedDay < 0, "a 0.3% increase cannot mask a collapse at home");
        next.RegionalOutputValue = 3.8f;
        Step();
        Require(n.CapitalProposal?.GrowthConfirmedDay == c.ElapsedDays, "first growth confirmation");
        Step(0);
        next.RegionalOutputValue = 3;
        Step();
        Require(n.CapitalProposal?.GrowthConfirmedDay < 0, "a rebound lasting one meeting is insufficient");
        home.RegionalOutputValue = 2;

        n.IsHuman = true;
        Step();
        Require(n.CapitalProposal is null, "human in charge");
        n.IsHuman = false;
        n.Treasury = CapitalCore.Cost(c, n);
        Step();
        Require(n.CapitalProposal is null, "does not spend the last reserve");
        n.Treasury = original;
        next.OwnerSinceDay = c.ElapsedDays;
        Step();
        Require(n.CapitalProposal is null, "recent acquisition");
        next.OwnerSinceDay = -1;
        next.RegionalOutputValue = -1;
        Step();
        Require(n.CapitalProposal is null, "no population proxy for missing production");
        next.RegionalOutputValue = 3;
        Step();
        var proposal = n.CapitalProposal;
        Step(90);
        Require(n.CapitalProposal is not null && n.CapitalProposal.Since != proposal.Since,
            "a missed season restarts the review");
        home.WarDamage = .38f;
        Step();
        Require(n.CapitalProposal?.Reason == "capital_move_recovery", "sustained reconstruction is assessed separately");
        n.GovernmentSeatProvinceId = next.MapIndex;
        Step();
        Require(n.CapitalProposal is null, "emergency government preserves the legal capital");
        n.GovernmentSeatProvinceId = 0;
        home.WarDamage = 0;
        Step();
        var hash = CampaignFingerprint.ForNetwork(c);
        n.CapitalProposal.Since--;
        Require(CampaignFingerprint.ForNetwork(c) != hash, "network includes pending review");
        n.CapitalProposal.Since++;

        var blob = SaveSystem.ExportNetworkSnapshot(c, "capital");
        var copy = SaveSystem.ImportNetworkSnapshot(blob, "capital");
        Require(copy.Success, "proposal saved and loaded " + copy.Warning);
        var loaded = copy.Campaign;
        if (loaded.ProvinceMap is null) loaded.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
        var savedNation = loaded.NationByTag(n.Tag);
        Require(savedNation.CapitalProposal is not null &&
            savedNation.CapitalProposal.Since == n.CapitalProposal.Since &&
            savedNation.CapitalProposal.City == n.CapitalProposal.City &&
            savedNation.CapitalProposal is { InitialOutput: 3, HomeOutput: 2, HomePopulation: 2_000_000 },
            "same proposal and regional baselines survive load");
        var restoredHome = loaded.StateByMapIndex(home.MapIndex);
        var restoredNext = loaded.StateByMapIndex(next.MapIndex);
        restoredNext.Stability = restoredHome.Stability + .06f;
        Resolve(loaded, savedNation, "capital_move_growth", 570, grow: true);
        home.WarDamage = .38f;
        Step();
        var recover = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "recovery"), "recovery");
        Require(recover.Success, "saved reconstruction");
        if (recover.Campaign.ProvinceMap is null) recover.Campaign.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
        Resolve(recover.Campaign, recover.Campaign.NationByTag(n.Tag), "capital_move_recovery", 180);
        home.WarDamage = 0;
        var war = new StrategicWar { Id = 993028, Name = "Front pressure", AttackerId = c.NationByTag("UKR").Id, DefenderId = n.Id };
        c.Wars.Add(war);
        var m = c.ProvinceMap;
        var occupied = m.LandNeighbors[n.CapitalProvinceId].First(p => m.ProvinceToNation[p] == n.MapIndex);
        c.SetProvinceController(occupied, (ushort)c.NationByTag("UKR").MapIndex);
        Require(!AiCapitalPolicy.Review(c, n, true) && n.CapitalProposal?.Reason == "capital_move_front",
            "hostile forces one province away");
        c.SetProvinceController(occupied, (ushort)n.MapIndex);
        Advance(c, 30);
        Require(!AiCapitalPolicy.Review(c, n, true) && n.CapitalProposal is null, "a passing alarm expires");
        c.SetProvinceController(occupied, (ushort)c.NationByTag("UKR").MapIndex);
        Advance(c, 30);
        Require(!AiCapitalPolicy.Review(c, n, true) && n.CapitalProposal?.Reason == "capital_move_front", "alarm returned");
        var rival = c.States.First(r => r.Id == "ru_ta");
        rival.Population = next.Population * 10;
        rival.Stability = rival.Urbanization = 1;
        rival.WarDamage = rival.Radicalism = rival.SecessionPressure = 0;
        rival.Buildings[BuildingKind.Infrastructure] = 5;
        Resolve(c, n, "capital_move_front", 60);
        var translated = NewsFeed.TextFor(c, c.Chronicle.Entries.Last() with
        {
            Kind = "capital_move_recovery", ActorId = n.Id, Subject = "city.mod_haven.name", Place = "New Port"
        });
        Require(translated.Contains("mod_haven") && !translated.Contains("city.") && translated.Contains("New Port"),
            "missing mod city never displays a localization key");
        Console.WriteLine("CABINET_CAPITAL_OK");
    }

    private static void Resolve(Campaign c, Nation n, string kind, int days, bool grow = false)
    {
        var plan = n.CapitalProposal;
        Require(plan?.Reason == kind, "plan for " + kind);
        var destination = c.StateByMapIndex(plan.To);
        if (grow)
        {
            destination.Population *= 2;
            destination.RegionalOutputValue *= 2;
        }
        var before = n.Treasury;
        var price = CapitalCore.Cost(c, n);
        var seat = n.CapitalCityId;
        var stability = n.StabilityGovernance;
        for (int i = 30; i <= days; i += 30)
        {
            Advance(c, 30);
            bool moved = AiCapitalPolicy.Review(c, n, kind == "capital_move_front");
            Require(moved == (i == days), kind + " wrong timing at " + i);
        }
        Require(n.CapitalProposal is null && n.CapitalCityId == plan.City && n.CapitalCityId != seat &&
            n.CapitalMovedDay == c.ElapsedDays && n.Treasury == before - price &&
            n.StabilityGovernance < stability && c.Chronicle.Entries.Last().Kind == kind, kind + " result and exact price");
        var text = NewsFeed.TextFor(c, c.Chronicle.Entries.Last());
        Require(!text.Contains("city.") && !text.Contains("chronicle.") && text.Contains(CapitalCore.City(n).DisplayName),
            "localized city and reason " + text);
        Require(!AiCapitalPolicy.Review(c, n, false) && n.CapitalProposal is null && n.Treasury == before - price,
            "no repeat or double charge");
        Console.WriteLine($"PASS {kind} {seat} -> {n.CapitalCityId} after {days} days · {text}");
    }

    private static void Advance(Campaign c, int days)
    {
        var date = new HistoricalDate(c.Date.Year, c.Date.Month, c.Date.Day).AddDays(days);
        c.Date = new GameDate(date.Year, date.Month, date.Day);
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.ElapsedHours + days * 24L);
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("capital policy: " + detail);
    }
}
