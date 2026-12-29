using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// Every shipped map pack goes through the exact check the game runs at "Loading province topology"
/// (<see cref="MapRasterCatalog.TryBuildProvinceTopology"/>: the stamped region layer of the pack against the
/// region layer this code draws). Added on 9 December 2026 after the exported 0.10.2.1 refused the Standard map
/// after switching away from Tactical in the 1986 scenario (OwnWorld merged base tags caused partial repairs).
/// </summary>
public static class MapPackTopologyLoadTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("map pack topology: " + label);
        Console.WriteLine("PASS map pack topology: " + label);
    }

    private static bool Markers(ushort[] states)
    {
        var w = WorldMapSource.Width; var h = WorldMapSource.Height;
        var vat = Math.Clamp((int)((90f - 41.9029f) / 180f * h), 0, h - 1) * w + Math.Clamp((int)((12.4534f + 180f) / 360f * w), 0, w - 1);
        var gib = Math.Clamp((int)((90f - 36.1408f) / 180f * h), 0, h - 1) * w + Math.Clamp((int)((-5.3536f + 180f) / 360f * w), 0, w - 1);
        return states[vat] == 1717 && states[gib] == 1719;
    }

    [TestSuite("--map-pack-topology-only", Order = 3316, IncludeInDefaultRun = true,
        Description = "Loads every shipped province grid, including live switches under 1986.")]
    public static void Run()
    {
        var previous = MapCatalog.ActiveMapId;
        try
        {
            MapCatalog.RefreshCatalog();
            // Reproduce live switch inside 1986: Tactical -> Standard -> Compact -> Standard, forcing
            // ReleaseDecodedGrids() after 1986 has deleted RUS/UKR/SRB/CZE from the campaign.
            foreach (var id in new[] { MapCatalog.TacticalId, MapCatalog.StandardId, MapCatalog.CompactId,
                         MapCatalog.StandardId, MapCatalog.GeographicId, MapCatalog.StandardId })
            {
                Check(MapCatalog.SetActiveMap(id), id + " activates");
                MapRasterCatalog.ResetCatalog();
                var entry0 = ScenarioLibrary.Discover(Array.Empty<string>(), "").First(e => e.Id == "1986");
                var shell = ScenarioLibrary.Create(entry0, 1986);
                new ModLoader().ApplyCampaignData(shell);
                WorldMapSource.ReleaseDecodedGrids();
                var already = false;
                if (WorldMapSource.PeekStatesIfLoaded() is { Length: > 0 } loaded) already = Markers(loaded);
                else if (TerritorialTopology.TryPeekBootCacheRegionFingerprint(WorldMapSource.Width, WorldMapSource.Height, out _) &&
                         LakeRegions.CreatedCount > 0) already = true;
                else already = Markers(WorldMapSource.States);
                if (!already)
                    TerritorialTopology.Apply(shell, WorldMapSource.Control, WorldMapSource.States, WorldMapSource.Width, WorldMapSource.Height);
                var ok = MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                    WorldMapSource.Width, WorldMapSource.Height, out var topology, out var message);
                Check(ok, id + " loads its province topology (" + message + ")");
                Check(MapCatalog.TryGet(id, out var entry) && topology.ProvinceCount == entry.CompiledProvinceCount,
                    id + " has the province count its pack names (" + topology.ProvinceCount + ")");
            }
        }
        finally
        {
            MapCatalog.SetActiveMap(previous);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261207));
        }
    }
}
