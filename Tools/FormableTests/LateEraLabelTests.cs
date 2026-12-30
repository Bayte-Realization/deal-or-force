// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class LateEraLabelTests
{
    [TestSuite("--late-era-place-labels-only", IncludeInDefaultRun = false,
        Description = "Late Cold War map and menu captions on a standard opening.")]
    public static void Run()
    {
        var language = Loc.Language;
        var map = MapCatalog.ActiveMapId;
        try
        {
            if (!MapCatalog.SetActiveMap(MapCatalog.StandardId)) throw new InvalidOperationException("standard map");
            ProvinceOwnership.ResetCatalog();
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1986"), 42);
            new ModLoader().ApplyCampaignData(c);
            if (!ScenarioWorldCheck.AttachMap(c, out var error)) throw new InvalidOperationException(error);
            var view = new HistoricalMapLettering();
            var towns = CityCatalog.All;
            var anchors = new CityCatalog.MapAnchor[towns.Count];
            int i = CityCatalog.IndexOf("st_petersburg_rus");
            var city = towns[i];
            anchors[i] = CityCatalog.AnchorOnLand(c.ProvinceMap, city.Latitude, city.Longitude);
            Loc.Language = "english";
            Check(c, view, anchors, "Leningrad");
            Loc.Language = "russian";
            Check(c, view, anchors, "Ленинград");
            c.Date = new GameDate(1991, 1, 1);
            Check(c, view, anchors, "Санкт-Петербург");
        }
        finally
        {
            Loc.Language = language;
            MapCatalog.SetActiveMap(map);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
        }
    }

    private static void Check(Campaign c, HistoricalMapLettering view,
        CityCatalog.MapAnchor[] anchors, string expected)
    {
        view.Refresh(c, CityCatalog.All, anchors);
        int i = CityCatalog.IndexOf("st_petersburg_rus");
        var city = CityCatalog.All[i];
        if ((view.Caption(i) ?? city.DisplayName) != expected || CityCatalog.DisplayName(c, city) != expected)
            throw new InvalidOperationException($"Late Cold War city name in {c.Date.Year}, {Loc.Language}");
    }
}
