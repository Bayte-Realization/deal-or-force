// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class HistoricalNetworkTests
{
    [TestSuite("--historical-networks-only", IncludeInDefaultRun = false,
        Description = "Check access, spending, growth and the intelligence budget at early starts.")]
    public static void Run()
    {
        var old = MapCatalog.ActiveMapId;
        try
        {
            Require(MapCatalog.SetActiveMap(MapCatalog.StandardId), "standard map");
            foreach (var year in new[] { "1619", "1854" })
                Exercise(Create(year));
            Require(IntelNetworks.AiMinimumGdp(new Campaign(42)) == 10d, "modern threshold");
        }
        finally
        {
            MapCatalog.SetActiveMap(old);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
        }
    }

    private static Campaign Create(string year)
    {
        ProvinceOwnership.ResetCatalog();
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(c);
        if (!ScenarioWorldCheck.AttachMap(c, out var error)) throw new InvalidOperationException(error);
        return c;
    }

    private static void Exercise(Campaign c)
    {
        var n = c.NationByTag("FRA");
        double cutoff = IntelNetworks.AiMinimumGdp(c);
        Require(cutoff > 0 && cutoff < n.Gdp && n.Gdp < 10, "large early economy");
        var target = c.NationByTag("RUS");
        CampaignDiplomacy.Get(c, n.Id, target.Id).Stance = DiplomaticStance.Rival;
        n.IntelNetworks.Clear();
        n.LedgerBudgetLastWeek = null;
        var cash = n.Treasury;
        c.Defines.IntelNetworkLimit = 1;
        c.Defines.IntelNetworkExposure = 0;
        Restrictions(c, n);
        Require(n.Treasury == cash, "blocked orders cost nothing");
        var fee = IntelNetworks.Cost(c, n);
        var allowance = CovertBudget.Free(c, n);
        Require(allowance > 0 && float.IsFinite(allowance), "positive weekly allowance");
        IntelNetworks.Tick(c);
        var opened = n.IntelNetworks.Single();
        Require(n.Treasury == cash - fee, "charged quoted cost once");
        var wait = Math.Min(c.Defines.CovertAiLongestPause, (int)MathF.Ceiling((cash - n.Treasury) / allowance * 7f));
        Require(n.DecisionAvailableDay.GetValueOrDefault(CovertBudget.PauseKey) == wait, "allowance recovery");
        for (int day = 7; day <= 28; day += 7)
        {
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, day * 24L);
            IntelNetworks.Tick(c);
        }
        Require(n.IntelNetworks.Single().Value > opened.Value && n.Treasury == cash - fee, "growth without a second charge");
        Console.WriteLine($"PASS {c.ScenarioId} intelligence {n.Tag} fee={fee} recovery={wait}");
    }

    private static void Restrictions(Campaign c, Nation n)
    {
        c.FeatureOverrides["intelligence"] = false;
        IntelNetworks.Tick(c);
        Require(n.IntelNetworks.Count == 0, "disabled mechanic");
        c.FeatureOverrides["intelligence"] = true;
        var initial = c.Defines.IntelNetworkMinimumCost;
        c.Defines.IntelNetworkMinimumCost = n.Treasury;
        IntelNetworks.Tick(c);
        Require(n.IntelNetworks.Count == 0, "configured price and four fees in reserve");
        c.Defines.IntelNetworkMinimumCost = initial;
        var gdp = n.Gdp;
        n.Gdp = .001f;
        IntelNetworks.Tick(c);
        Require(n.IntelNetworks.Count == 0, "below the economic threshold");
        n.Gdp = gdp;
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Historical intelligence: " + detail);
    }
}
