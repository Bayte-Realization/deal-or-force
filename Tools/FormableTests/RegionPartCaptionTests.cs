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

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Unexpected regional partition label");
    }
}
