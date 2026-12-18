using System;
using System.Collections.Generic;
using System.IO;
using DealOrForce.Simulation;

internal static class PlacementSkinTests
{
    [TestSuite("--placement-skin-only", Order = 3576, IncludeInDefaultRun = false,
        Description = "Layer the small placement example on the stock map and restore user defaults")]
    public static void Run()
    {
        InterfaceSkin.ResetCatalog();
        var font = InterfaceSkin.Metric("map.placement_font", 0);
        var original = InterfaceSkin.Colour("map.placement_build");
        var ink = InterfaceSkin.Colour("map.placement_ink");
        var errors = new List<string>();
        try
        {
            var directory = Path.GetFullPath(Path.Combine(GameDataLoader.DataFolder("common"), "..", "..",
                "mods", "_templates", "placement_queues", "gui"));
            InterfaceSkin.LoadDirectory(directory, errors);
            if (errors.Count != 0 || font != 15 || InterfaceSkin.Metric("map.placement_font", 0) != 18 ||
                !string.Equals(InterfaceSkin.Colour("map.placement_build"), "#FFDB63", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(ink) || InterfaceSkin.Colour("map.placement_ink") != ink)
                throw new InvalidDataException("Placement skin overlay " + string.Join(", ", errors));
        }
        finally { InterfaceSkin.ResetCatalog(); }
        if (InterfaceSkin.Metric("map.placement_font", 0) != font || InterfaceSkin.Colour("map.placement_build") != original)
            throw new InvalidDataException("Placement skin did not revert");
        Console.WriteLine("PASS placement skin overrides size and colour, inherits untouched ink, restores defaults");
    }
}
