using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class Balkans1854Tests
{
    [TestSuite("--balkans-1854-only", Order = 3563, IncludeInDefaultRun = false,
        Description = "1854 mainland Greek frontier, Habsburg border, Serbian and Montenegrin seats, Ottoman land route")]
    public static void Run()
    {
        var old = MapCatalog.ActiveMapId;
        try
        {
            foreach (var mapId in new[] { MapCatalog.StandardId, MapCatalog.TacticalId, MapCatalog.CompactId })
                Start(mapId);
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

    private static void Start(string mapId)
    {
        if (!MapCatalog.SetActiveMap(mapId)) throw new InvalidOperationException(mapId);
        ProvinceOwnership.ResetCatalog();
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
        new ModLoader().ApplyCampaignData(c);
        if (ScenarioCatalog.LastWorldErrors.Count != 0)
            throw new InvalidOperationException(mapId + " " + string.Join("; ", ScenarioCatalog.LastWorldErrors.Take(4)));
        if (!ScenarioWorldCheck.AttachMap(c, out var error)) throw new InvalidOperationException(mapId + " " + error);
        var map = c.ProvinceMap;
        int At(string label, float lon, float lat, string tag)
        {
            int p = CityCatalog.AnchorOnLand(map, lat, lon).ProvinceId;
            var n = c.NationByTag(tag) ?? throw new InvalidOperationException("Missing " + tag);
            if (p <= 0 || map.IsWater(p) || map.ProvinceToNation[p] != n.MapIndex || c.ProvinceController[p] != n.MapIndex)
                throw new InvalidOperationException($"1854 {mapId} {label} province {p} must belong to and be controlled by {tag}");
            return p;
        }

        int athens = At("Athens", 23.7314f, 37.9853f, "GRC");
        At("Lamia", 22.433f, 38.902f, "GRC");
        At("Agrinio", 21.41f, 38.623f, "GRC");
        At("Patras", 21.735f, 38.244f, "GRC");
        At("Sparta", 22.43f, 37.08f, "GRC");
        At("Methana", 23.37f, 37.59f, "GRC");
        At("Arta", 20.98f, 39.16f, "OTT");
        At("Ioannina", 20.86f, 39.667f, "OTT");
        At("Volos", 22.95f, 39.37f, "OTT");
        At("Larissa", 22.42f, 39.64f, "OTT");
        var trikala = At("Trikala", 21.768f, 39.553f, "OTT");
        if (mapId == MapCatalog.StandardId && trikala != 20144)
            throw new InvalidOperationException("1854 Trikala no longer exercises standard province 20144");
        At("Thessaloniki", 22.8831f, 40.6981f, "OTT");
        At("Tirana", 19.8189f, 41.3275f, "OTT");
        At("Shkoder", 19.5189f, 42.0685f, "OTT");
        At("Vlore", 19.49f, 40.47f, "OTT");
        int skopje = At("Skopje", 21.4335f, 42f, "OTT");
        At("Pristina", 21.166f, 42.6667f, "OTT");
        At("Prizren", 20.74f, 42.22f, "OTT");
        At("Nis", 21.9f, 43.3304f, "OTT");
        At("Vranje", 21.895f, 42.55f, "OTT");
        At("Novi Pazar", 20.51f, 43.14f, "OTT");
        int sarajevo = At("Sarajevo", 18.383f, 43.85f, "OTT");
        At("Mostar", 17.81f, 43.34f, "OTT");
        At("Novi Sad", 19.8499f, 45.2504f, "AUT");
        At("Dubrovnik", 18.109f, 42.65f, "AUT");
        At("Split", 16.44f, 43.51f, "AUT");
        int belgrade = At("Belgrade", 20.466f, 44.8206f, "SRB");
        At("Kragujevac", 20.915f, 44.015f, "SRB");
        At("Krusevac", 21.33f, 43.58f, "SRB");
        int cetinje = At("Cetinje", 18.92f, 42.39f, "MNE");
        if (c.NationByTag("GRC").CapitalProvinceId != athens ||
            c.NationByTag("SRB").CapitalProvinceId != belgrade ||
            c.NationByTag("MNE").CapitalProvinceId != cetinje ||
            c.NationByTag("MNE").CapitalCityId != "cetinje_mne")
            throw new InvalidOperationException(mapId + " lost a Balkan capital at launch");

        // These are resolution constraints, not historical ownership claims.
        bool compact = mapId == MapCatalog.CompactId;
        At("Podgorica", 19.2663f, 42.466f, compact ? "MNE" : "OTT");
        At("Kotor", 18.77f, 42.42f, mapId == MapCatalog.StandardId ? "AUT" : "MNE");
        At("Uzice", 19.84f, 43.86f, compact ? "OTT" : "SRB");
        At("Cacak", 20.35f, 43.89f, compact ? "OTT" : "SRB");
        var pending = new Queue<int>();
        var seen = new HashSet<int> { sarajevo };
        var ottoman = c.NationByTag("OTT").MapIndex;
        pending.Enqueue(sarajevo);
        while (pending.TryDequeue(out var here) && !seen.Contains(skopje))
            foreach (int next in map.LandNeighbors[here])
                if (map.ProvinceToNation[next] == ottoman && seen.Add(next)) pending.Enqueue(next);
        if (!seen.Contains(skopje))
            throw new InvalidOperationException(mapId + " isolated Bosnia from Ottoman Macedonia");
        Console.WriteLine($"PASS 1854 mainland Balkans {mapId} Trikala={trikala} Belgrade={belgrade} Cetinje={cetinje}");
    }
}
