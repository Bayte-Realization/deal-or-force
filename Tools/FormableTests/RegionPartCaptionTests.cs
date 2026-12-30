// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

internal static class RegionPartCaptionTests
{
    [TestSuite("--partition-labels-only", IncludeInDefaultRun = false,
        Description = "Generated labels use the local parent and keep numeric disambiguation and custom names.")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            ConciliationLabel();
            var c = new Campaign(42);
            var parent = new ScenarioState { Id = "us_ak", Name = "Alaska", MapIndex = 851 };
            var part = new ScenarioState { Id = "us_ak_4002", Name = "Eastern Alaska 2",
                MapIndex = 4002, ParentMapIndex = 851 };
            c.States.Add(parent);
            c.States.Add(part);
            Loc.Language = "english";
            Check(RegionNames.DisplayName(c, part) == "Eastern Alaska 2");
            Loc.Language = "russian";
            Check(RegionNames.DisplayName(c, part) == "Аляска · восток 2");
            Check(part.Name == "Eastern Alaska 2" && part.Id == "us_ak_4002");
            part.Id = "us_ak_4001_4002";
            part.Name = "Alaska (3)";
            Check(RegionNames.DisplayName(c, part) == "Аляска (3)");
            part.Name = "Western Alaska Republic";
            Check(RegionNames.DisplayName(c, part) == part.Name);
            part.Name = "Western Alaska";
            part.Id = "custom_4002";
            Check(RegionNames.DisplayName(c, part) == part.Name);
        }
        finally { Loc.Language = language; }
    }

    private static void ConciliationLabel()
    {
        var c = new Campaign(42);
        var nation = new Nation { Id = 0, MapIndex = 1, Tag = "PAK", DomesticCrisis = new DomesticCrisisState
            { ConciliationRegion = 4002, ConciliationUntilDay = c.ElapsedDays + 12 } };
        c.Nations.Add(nation);
        var root = new ScenarioState { Id = "pk_gb", MapIndex = 851, Name = "Gilgit-Baltistan" };
        var part = new ScenarioState { Id = "pk_gb_4002", MapIndex = 4002,
            ParentMapIndex = root.MapIndex, Name = "Western Gilgit-Baltistan" };
        c.States.Add(root);
        c.States.Add(part);
        c.InvalidateStateIndex();
        var before = CampaignFingerprint.Of(c);
        Loc.Language = "english";
        CheckLabel(c, nation, part.Name);
        Loc.Language = "russian";
        CheckLabel(c, nation, "Гилгит-Балтистан · запад");
        Loc.Language = "english";
        CheckLabel(c, nation, part.Name);
        Check(part.Name == "Western Gilgit-Baltistan" && part.Id == "pk_gb_4002");
        Check(CampaignFingerprint.Of(c) == before);
    }

    private static void CheckLabel(Campaign c, Nation nation, string label)
    {
        var item = SituationReport.Conciliation(c, nation);
        Check(item.Facts[0].Value == label);
        Check(item.Summary == Loc.Format("{0} is being settled. {1} days of it are left.", label, 12));
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Unexpected regional partition label");
    }
}
