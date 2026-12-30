using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class Danube1854Tests
{
    [TestSuite("--danube-1854-only", Order = 3395, IncludeInDefaultRun = false,
        Description = "1854 Prut border, Ottoman dependencies, Russian occupation through the war and its release at peace")]
    public static void Run()
    {
        var saved = MapCatalog.ActiveMapId;
        var errors = new List<string>();
        try
        {
            foreach (var id in new[] { MapCatalog.StandardId, MapCatalog.TacticalId, MapCatalog.CompactId })
                Verify(id, errors);
        }
        finally
        {
            MapCatalog.SetActiveMap(saved);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        Console.WriteLine("PASS 1854 Danube, Bessarabia, Crimea and wartime control on all three maps");
    }

    private static void Verify(string id, List<string> errors)
    {
        if (!MapCatalog.SetActiveMap(id)) throw new InvalidOperationException("Missing map " + id);
        ProvinceOwnership.ResetCatalog();
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
        new ModLoader().ApplyCampaignData(world);
        if (!ScenarioWorldCheck.AttachMap(world, out var error)) throw new InvalidOperationException(error);
        var map = world.ProvinceMap;
        var rus = world.NationByTag("RUS");
        var ott = world.NationByTag("OTT");
        var mol = world.NationByTag("MOL");
        var wal = world.NationByTag("WAL");
        void Check(bool ok, string detail)
        {
            if (!ok) errors.Add("1854 " + id + " " + detail);
        }
        int At(float lon, float lat) => map.CellToProvince[
            (int)((90f - lat) / 180f * map.Height) * map.Width + (int)((lon + 180f) / 360f * map.Width)];
        void Ground(string name, int p, int owner, int holder) =>
            Check(p > 0 && !map.IsWater(p) && map.ProvinceToNation[p] == owner && world.ProvinceController[p] == holder,
                $"{name} p={p} expected={owner}/{holder} actual={map.ProvinceToNation[p]}/{world.ProvinceController[p]}");
        void Russian(string name, float lon, float lat) => Ground(name, At(lon, lat), rus.MapIndex, rus.MapIndex);
        Russian("Orhei", 28.82f, 47.383f);
        Russian("Chisinau", 28.85f, 47.01f);
        Russian("Balti", 27.92f, 47.76f);
        Russian("Cahul", 28.19f, 45.9f);
        Russian("Izmail", 28.84f, 45.35f);
        Russian("Sulina", 29.659f, 45.156f);
        Russian("Henichesk", 34.8f, 46.17f);
        Russian("Arabat", 35.03f, 45.45f);
        Russian("Sivash", 35.03f, 46.09f);
        if (id == MapCatalog.TacticalId) Ground("Orhei region", 8252, rus.MapIndex, rus.MapIndex);
        Ground("Tulcea", At(28.79f, 45.16f), ott.MapIndex, ott.MapIndex);
        Ground("Constanta", At(28.62f, 44.18f), ott.MapIndex, ott.MapIndex);
        Ground("Iasi", At(27.58f, 47.16f), mol.MapIndex, rus.MapIndex);
        Ground("Bucharest", At(26.10f, 44.43f), wal.MapIndex, rus.MapIndex);
        Check(mol.OverlordId == ott.Id && wal.OverlordId == ott.Id, "Ottoman suzerainty");
        var provinces = Enumerable.Range(1, map.ProvinceCount)
            .Where(p => map.ProvinceToNation[p] == mol.MapIndex || map.ProvinceToNation[p] == wal.MapIndex).ToArray();
        int Held() => provinces.Count(p => world.ProvinceController[p] == rus.MapIndex);
        var opening = Held();
        var waiting = ReleasedSubjectTests.Waiting(world, mol, wal);
        var wars = world.Wars.Where(w => !w.Ended && w.Involves(rus.Id) && w.Involves(ott.Id)).ToList();
        Check(wars.Count > 0, "missing Crimean War");
        Occupations.Tick(world);
        var wartime = Held();
        var bucharest = At(26.10f, 44.43f);
        world.SetProvinceController(bucharest, (ushort)wal.MapIndex);
        var serbia = world.NationByTag("SRB");
        var third = Enumerable.Range(1, map.ProvinceCount).First(p => map.ProvinceToNation[p] == serbia.MapIndex);
        world.SetProvinceController(third, (ushort)rus.MapIndex);
        Occupations.Tick(world);
        Check(world.ProvinceController[bucharest] == wal.MapIndex, "restored a lost occupation");
        Check(world.ProvinceController[third] == serbia.MapIndex, "protected occupation of an unrelated Ottoman subject");
        foreach (var war in wars) war.Ended = true;
        world.MarkWarsChanged();
        Occupations.Tick(world);
        Console.WriteLine($"DANUBE_CONTROL map={id} provinces={provinces.Length} opening={opening} wartime={wartime} peace={Held()}");
        Check(opening > 0 && opening == provinces.Length && wartime == opening, "lost occupation before peace");
        Check(provinces.All(p => world.ProvinceController[p] == map.ProvinceToNation[p]), "occupation continued after peace");
        ReleasedSubjectTests.AfterPeace(world, waiting);
    }
}
