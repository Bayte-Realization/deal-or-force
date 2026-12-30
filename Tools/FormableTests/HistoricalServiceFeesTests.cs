// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class HistoricalServiceFeesTests
{
    [TestSuite("--historical-service-fees-only", IncludeInDefaultRun = false,
        Description = "Check early administrative prices, commands, editor-only saves and explicit override precedence.")]
    public static void Run()
    {
        var oldMap = MapCatalog.ActiveMapId;
        var language = Loc.Language;
        var scratch = Directory.CreateTempSubdirectory("dof-fees-");
        try
        {
            Require(MapCatalog.SetActiveMap(MapCatalog.StandardId), "standard map");
            var c = Start("1619");
            var scotland = c.NationByTag("SCO");
            CheckSchedule(c, scotland);
            TestOrders(c, scotland);
            CheckDisk(Start("1619"), scratch.FullName);
            var industrial = Start("1854");
            CheckSchedule(industrial, industrial.NationByTag("CAN"));
            Overrides(industrial);
            foreach (var year in new[] { "1986", "2024" })
                Require(Floors(Start(year)) == (.05f, .05f, .05f), year + " modern schedule");
            Console.WriteLine("PASS historical service costs and legacy disk loads");
        }
        finally
        {
            Loc.Language = language;
            MapCatalog.SetActiveMap(oldMap);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            scratch.Delete(true);
        }
    }

    private static Campaign Start(string year)
    {
        ProvinceOwnership.ResetCatalog();
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(c);
        if (!ScenarioWorldCheck.AttachMap(c, out var error)) throw new InvalidOperationException(error);
        return c;
    }

    private static (float, float, float) Floors(Campaign c) =>
        (c.Defines.CapitalMoveCostFloor, c.Defines.RulerCabinetAppointmentCostFloor, c.Defines.IntelNetworkMinimumCost);

    private static void CheckSchedule(Campaign c, Nation n)
    {
        Require(Floors(c) == (.000001f, .000001f, .000001f), "historical units");
        Require(CapitalCore.Cost(c, n) == n.Gdp * .0015f, "capital share");
        Require(IntelNetworks.Cost(c, n) == n.Gdp * .0008f, "network share");
        var cabinet = Rulers.CabinetAppointmentCost(c, n);
        Require(cabinet == n.Gdp * .002f, "cabinet share");
        Require(PoliticalAppointments.LeaderCost(c, n) == cabinet * 1.5f, "leader premium");
        Require(PoliticalAppointments.ScoutCost(c, n) == cabinet * .5f, "search discount");
    }

    private static void TestOrders(Campaign c, Nation n)
    {
        var before = n.Treasury;
        Rulers.Tick(c);
        Require(n.Treasury == before, "no automatic minister fee on day zero");
        Appoint(c, n);
        var scout = PoliticalAppointments.ScoutCost(c, n);
        var generation = n.RulerGeneration;
        n.Treasury = scout;
        new RecruitPoliticianCommand { IssuerId = n.Id, RefreshPool = true }.Apply(c);
        Require(n.Treasury == 0f && n.RulerGeneration == generation + 1, "candidate search");
        var foreign = c.NationByTag("ENG");
        n.Treasury = IntelNetworks.Cost(c, n);
        new IntelNetworkCommand { IssuerId = n.Id, TargetId = foreign.Id, Action = "found" }.Apply(c);
        Require(n.Treasury == 0f && n.IntelNetworks.ContainsKey(foreign.Id), "paid intelligence order");
        Move(c, n);
    }

    private static void Appoint(Campaign c, Nation n)
    {
        var post = Rulers.AllPortfolios.First(p => p.Options.Count > 1);
        var current = Rulers.ActiveMinister(n, post.Id)?.Id;
        var next = post.Options.First(o => o.Id != current);
        var price = Rulers.CabinetAppointmentCost(c, n);
        var order = new AppointMinisterCommand { IssuerId = n.Id, PortfolioId = post.Id, OptionId = next.Id };
        n.Treasury = price / 2;
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            Require(!Rulers.CanAppointMinister(c, n, post.Id, next.Id, out var reason), "insufficient funds");
            Require(reason.Contains(Fmt.ContractMoney(price)) && reason.Contains(Fmt.ContractMoney(n.Treasury)),
                "exact charge and treasury");
        }
        order.Apply(c);
        Require(n.Treasury == price / 2, "rejected command");
        n.Treasury = price;
        order.Apply(c);
        Require(n.Treasury == 0f && n.Cabinet[post.Id] == next.Id, "quoted price charged");
    }

    private static void Move(Campaign c, Nation n)
    {
        n.Treasury = CapitalCore.Cost(c, n);
        var site = c.StatesOf(n).SelectMany(s => CapitalCore.Candidates(c, n, s)
            .Select(city => (Region: s, City: city))).First(x =>
                CapitalCore.Refusal(c, n, x.Region, x.City.Id).Length == 0);
        var order = new MoveCapitalCommand
            { IssuerId = n.Id, StateMapIndex = site.Region.MapIndex, CityId = site.City.Id };
        order.Apply(c);
        Require(order.Moved && n.Treasury == 0f && n.CapitalCityId == site.City.Id, "capital order");
    }

    private static void Overrides(Campaign c)
    {
        var errors = new System.Collections.Generic.List<string>();
        DefinesLayers.SetScenarioPatches(c,
            new[] { """{"CapitalMoveCostFloor":0.05,"RulerCabinetAppointmentCostFloor":0.17}""" }, errors);
        Require(errors.Count == 0 && DefinesLayers.Pin(c, "IntelNetworkMinimumCost", .09f), "authored rules");
        HistoricalServiceFees.Restore(c, "");
        Require(Floors(c) == (.05f, .17f, .09f), "scenario and pin precedence");
    }

    private static void CheckDisk(Campaign c, string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "inactive")).FullName;
        const string fingerprint = "empty-layer@1.0.0";
        File.WriteAllText(Path.Combine(folder, "manifest.json"), """{"id":"empty-layer","version":"1.0.0"}""");
        c.Defines.CapitalMoveCostFloor = .05f;
        c.Defines.RulerCabinetAppointmentCostFloor = .05f;
        c.Defines.IntelNetworkMinimumCost = .05f;
        var cash = c.NationByTag("SCO").Treasury;
        SaveSystem.Save(root, "legacy", c, fingerprint);
        Campaign Load(string current) => ScenarioHistory.ReadWithRoots(new[] { folder },
            () => SaveSystem.Load(root, "legacy", current).Campaign);
        var old = Load(fingerprint);
        CheckSchedule(old, old.NationByTag("SCO"));
        Require(old.NationByTag("SCO").Treasury == cash, "no retroactive charges");
        Require(Floors(Load("")) == Floors(c), "missing package");
        var rules = Directory.CreateDirectory(Path.Combine(folder, "common", "defines"));
        File.WriteAllText(Path.Combine(rules.FullName, "fees.json"), """{"CapitalMoveCostFloor":0.05}""");
        Require(Floors(Load(fingerprint)) == Floors(c), "authored price equal to the old default");
        c.Defines.CapitalMoveCostFloor = .11f;
        SaveSystem.Save(root, "custom", c, "");
        Require(Floors(SaveSystem.Load(root, "custom", "").Campaign) == Floors(c), "custom schedule kept");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Historical service fees: " + detail);
    }
}
