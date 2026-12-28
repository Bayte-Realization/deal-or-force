// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

internal static class ShipyardPreviewTests
{
    [TestSuite("--shipyard-preview-only", Order = 3400, IncludeInDefaultRun = false,
        Description = "Slipway forecasts and settlement explanations on a six-province map, in English and Russian")]
    public static void Run()
    {
        const BuildingKind yard = BuildingKind.Shipyard;
        var language = Loc.Language;
        var original = BuildingCatalog.Get(yard);
        try
        {
            var c = World();
            var sea = c.States[0];
            var lake = c.States[2];
            var open = c.States[5];
            var closed = c.States[4];
            var maritime = c.Nations[0];
            var inland = c.Nations[1];
            sea.Buildings[yard] = lake.Buildings[yard] = 1;
            var fp = CampaignFingerprint.Of(c);
            foreach (var lang in new[] { "english", "russian" })
            {
                Loc.Language = lang;
                bool ru = lang == "russian";
                var oceanYard = BuildingEraPresentation.ShipyardPreview(c, sea, yard);
                var localYard = BuildingEraPresentation.ShipyardPreview(c, lake, yard);
                Check(oceanYard.Amount == "+2" && localYard.Amount == (ru ? "+0,9" : "+0.9") &&
                    localYard.Brief.Contains(ru ? "внутренние воды" : "inland waters") &&
                    oceanYard.Brief.Contains(ru ? "выход в океан" : "ocean access") &&
                    !oceanYard.Brief.Contains('\n') && !localYard.Brief.Contains('\n'), lang + " one-line forecasts");
                Check(localYard.Brief.Contains(oceanYard.Amount) && localYard.Detail.Contains(oceanYard.Amount) &&
                    oceanYard.Detail.Contains(localYard.Amount) &&
                    localYard.Detail.Contains(ru ? "замкнутом море" : "enclosed sea") &&
                    localYard.Detail.Contains(Fmt.Percent(c.Defines.InlandWaterworksYield)),
                    lang + " inland and sea comparison");
                Check(Math.Abs(Shipbuilding.Slipways(c, maritime) - 2f) < 0.00001f &&
                    Math.Abs(Shipbuilding.Slipways(c, inland) - .9f) < 0.00001f, lang + " installed capacity");
                Check(ColonisationCore.Refusal(c, inland, open) == Loc.Get("colony.route.origin") &&
                    ColonisationCore.Refusal(c, inland, open).Contains(ru ? "Замкнутое море" : "enclosed sea") &&
                    ColonisationCore.Refusal(c, maritime, closed) == Loc.Get("colony.route.destination") &&
                    ColonisationCore.Refusal(c, maritime, closed).Contains(ru ? "в эту область" : "this region",
                        StringComparison.OrdinalIgnoreCase), lang + " correct side of the blocked route");
                Check(ColonisationCore.Refusal(c, maritime, open).Length == 0 &&
                    ColonisationCore.Refusal(c, inland, c.States[3]).Length == 0,
                    lang + " ocean voyage and land border remain available");
                Check(BuildingEraPresentation.ShipyardPreview(c, c.States[3], yard).Amount.Length == 0 &&
                    BuildingEraPresentation.ShipyardPreview(c, lake, BuildingKind.Hospital).Brief.Length == 0 &&
                    BuildingEraPresentation.ShipyardPreview(c, null, yard).Brief.Length == 0 &&
                    CampaignFingerprint.Of(c) == fp && c.Construction.Count == 0, lang + " read only, dry or missing site");
                Console.WriteLine($"PREVIEW {lang} {localYard.Brief} | {oceanYard.Brief} | {localYard.Detail}");
            }
            c.Defines.SlipwaysPerShipyard = 3.5f;
            c.Defines.InlandWaterworksYield = .25f;
            c.Caches.ShipbuildingSlipways.Day = -1;
            var custom = BuildingEraPresentation.ShipyardPreview(c, lake, yard);
            Check(custom.Amount == "+0,875" && custom.Detail.Contains("+3,5") &&
                Shipbuilding.Slipways(c, inland) == .875f, "custom capacity and inland share");
            Check(BuildingCatalog.Override(yard, null, null, null, null, null, needsWater: false), "remove water rule");
            c.Caches.ShipbuildingSlipways.Day = -1;
            var anywhere = BuildingEraPresentation.ShipyardPreview(c, lake, yard);
            Check(anywhere.Amount == "+3,5" && anywhere.Detail == anywhere.Output &&
                Shipbuilding.Slipways(c, inland) == 3.5f, "no invented inland penalty");
        }
        finally
        {
            BuildingCatalog.Override(yard, null, null, null, null, null, original.NeedsWater);
            Loc.Language = language;
        }
    }

    private static Campaign World()
    {
        // Ocean, maritime owner, empty, lake owner, empty, river, ocean shore.
        const int width = 14, height = 2;
        var cells = new ushort[width * height];
        var control = new ushort[cells.Length];
        var pixels = new byte[cells.Length * 3];
        var palette = new Dictionary<int, int>();
        var c = new Campaign(42);
        for (int i = 0; i < 2; i++)
            c.Nations.Add(new Nation { Id = i, Tag = i == 0 ? "AAA" : "BBB", MapIndex = 101 + i,
                Treasury = 100f, Population = 1000000, Gdp = 50, OutputScale = 1 });
        for (int p = 1; p <= 6; p++)
        {
            var owner = p == 1 ? c.Nations[0] : p == 3 ? c.Nations[1] : null;
            c.States.Add(new ScenarioState { Id = "shore_" + p, Name = "Region " + p, MapIndex = 1000 + p,
                NationId = owner?.Tag ?? "", NationMapIndex = owner?.MapIndex ?? 0, Unclaimed = owner is null,
                Population = owner is null ? 0 : 1000000 });
            palette[p] = p;
        }
        for (int i = 0; i < cells.Length; i++)
        {
            int x = i % width;
            if (x == 0 || x == width - 1) continue;
            int p = (x + 1) / 2;
            cells[i] = (ushort)(1000 + p);
            control[i] = (ushort)(p == 1 ? 101 : p == 3 ? 102 : 103);
            pixels[i * 3 + 2] = (byte)p;
        }
        var map = ProvinceTopology.FromColorRaster(cells, control, width, height,
            new RgbDataMap(width, height, pixels), palette);
        foreach (var p in new[] { 2, 4, 5, 6 }) map.ProvinceToNation[p] = 0;
        map.LakeAccessByProvince[3] = true;
        map.RiverIntensityByProvince[5] = 80;
        c.ConfigureSinglePlayer(0);
        c.AttachProvinceTopology(map);
        c.Fleets.Clear();
        return c;
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Shipyard preview: " + detail);
        Console.WriteLine("PASS shipyard preview " + detail);
    }
}
