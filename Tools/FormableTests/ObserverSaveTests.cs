using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// A world nobody plays can be saved and comes back as it was: nobody in a chair, the same country
/// looked at or none. And the chair and the look stay two things for those who do play: a load marks
/// the country somebody sits in, never the one that is only being watched.
/// </summary>
public static class ObserverSaveTests
{
    [TestSuite("--observer-save-only", Order = 2748, IncludeInDefaultRun = true,
        Description = "Saving and loading a world nobody plays")]
    public static void Run()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dof-observer-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            NobodyLookedAt(folder);
            ACountryLookedAt(folder);
            AnOrdinaryCampaign(folder);
            ASeatedPlayerLookingElsewhere(folder);
            AGuestOfASharedGame(folder);
            ASaveNamedForAnotherMap();
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception("FAIL observer save: " + what);
        Console.WriteLine("PASS observer save: " + what);
    }

    /// <summary>The opening world on a strip of map eight countries share.</summary>
    private static Campaign World()
    {
        var c = Campaign.CreateBootstrap(61116);
        var landed = c.Nations.Where(n => c.States.Any(s => s.NationMapIndex == n.MapIndex)).Take(8).ToList();
        if (!landed.Contains(c.Player)) landed[0] = c.Player;
        const int width = 64, height = 8;
        var regions = new ushort[width * height];
        var owners = new ushort[width * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var owner = landed[x * landed.Count / width];
            regions[y * width + x] = (ushort)c.States.First(s => s.NationMapIndex == owner.MapIndex).MapIndex;
            owners[y * width + x] = (ushort)owner.MapIndex;
        }
        c.AttachProvinceTopology(ProvinceTopology.Build(regions, owners, width, height, _ => false));
        c.Armies.Clear();
        c.Fleets.Clear();
        return c;
    }

    private static void Watch(Campaign c)
    {
        foreach (var nation in c.Nations) nation.IsHuman = false;
        c.HumanSeats.Clear();
        c.SetPlayer(-1);
        c.ObserverMode = true;
    }

    private static Campaign Through(string folder, string slot, Campaign c, out SaveMetadata written)
    {
        written = SaveSystem.Save(folder, slot, c, "tests");
        var back = SaveSystem.Load(folder, slot, "tests");
        if (back.Campaign is null) throw new Exception("FAIL observer save: " + slot + " did not load: " + back.Warning);
        back.Campaign.AttachProvinceTopology(c.ProvinceMap);
        return back.Campaign;
    }

    private static string Chairs(Campaign c) =>
        string.Join(",", c.Nations.Where(n => n.IsPlayer).Select(n => n.Id)) + "/" +
        string.Join(",", c.Nations.Where(n => n.IsHuman).Select(n => n.Id)) + "/" + string.Join(",", c.HumanSeats);

    private static void NobodyLookedAt(string folder)
    {
        var c = World();
        Watch(c);
        Check(c.Player is null, "an observer who has tapped nothing looks at no country");
        var print = CampaignFingerprint.Of(c);
        var back = Through(folder, "nobody", c, out var written);
        Check(written.NationTag == "" && written.NationName.Length > 0, "such a world is saved, under a name of its own");
        Check(back.Player is null && Chairs(back) == "//", $"and comes back with nobody in a chair and nobody looked at ({Chairs(back)})");
        Check(CampaignFingerprint.Of(back) == print, "as the same world");
        Check(SaveSystem.ExportScenarioJson(c, "observer_export").Length > 0, "and can be exported as a scenario");
    }

    private static void ACountryLookedAt(string folder)
    {
        var c = World();
        var looked = c.Nations.First(n => c.States.Any(s => s.NationMapIndex == n.MapIndex)).Id;
        Watch(c);
        c.ViewAs(looked);
        var back = Through(folder, "looked", c, out var written);
        Check(written.NationTag == c.NationById(looked).Tag, "a watched country gives the save its flag");
        Check(back.Player?.Id == looked, "the observer is looking at the same country after the load");
        Check(Chairs(back) == "//", $"and it is still the computer's: no chair, no player mark ({Chairs(back)})");
    }

    private static void AnOrdinaryCampaign(string folder)
    {
        var c = World();
        var seat = c.Player.Id;
        var back = Through(folder, "ordinary", c, out _);
        Check(back.Player?.Id == seat && Chairs(back) == $"{seat}/{seat}/{seat}", $"a played country comes back played ({Chairs(back)})");
    }

    private static void ASeatedPlayerLookingElsewhere(string folder)
    {
        var c = World();
        var seat = c.Player.Id;
        var other = c.Nations.First(n => n.Id != seat && c.States.Any(s => s.NationMapIndex == n.MapIndex)).Id;
        c.ViewAs(other);
        var back = Through(folder, "elsewhere", c, out _);
        Check(back.Player?.Id == other, "a player who was looking at another country still is");
        Check(Chairs(back) == $"{seat}/{seat}/{seat}", $"and the chair is his own, not the one he looked at ({Chairs(back)})");
    }

    private static void ASaveNamedForAnotherMap()
    {
        Check(MapCatalog.MapIdForProvinceCount(MapCatalog.StandardId, 10370) == MapCatalog.CompactId,
            "a save that names the standard map and holds the compact one's provinces is read as compact");
        Check(MapCatalog.MapIdForProvinceCount(MapCatalog.CompactId, 10370) == MapCatalog.CompactId &&
              MapCatalog.MapIdForProvinceCount(MapCatalog.StandardId, 0) == MapCatalog.StandardId &&
              MapCatalog.MapIdForProvinceCount(MapCatalog.StandardId, 7) == MapCatalog.StandardId,
            "a save that names its own map, holds no count, or a count no map has, keeps the name");
    }

    private static void AGuestOfASharedGame(string folder)
    {
        var c = World();
        var host = c.Player.Id;
        var guest = c.Nations.First(n => n.Id != host && c.States.Any(s => s.NationMapIndex == n.MapIndex)).Id;
        Check(c.AddHumanSeat(guest), "a second chair is taken");
        // What a guest's machine holds: the host's seat is the active one, the guest plays his own.
        c.SetPlayer(guest);
        var back = Through(folder, "guest", c, out _);
        Check(back.Player?.Id == guest && back.Nations.Where(n => n.IsPlayer).Select(n => n.Id).SequenceEqual(new[] { guest }),
            $"a guest's save comes back as the guest's ({Chairs(back)})");
        Check(back.NationById(host).IsHuman && back.NationById(guest).IsHuman, "with both chairs still taken");
    }
}
