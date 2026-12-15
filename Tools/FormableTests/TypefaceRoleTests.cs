using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class TypefaceRoleTests
{
    [TestSuite("--typeface-roles-only", Order = 3197, IncludeInDefaultRun = false,
        Description = "House typefaces, mod selectors, path resolution and map scale.")]
    public static void Run()
    {
        FontCatalog.Load(force: true);
        var errors = new List<string>();
        void Merge(string json) => FontCatalog.Merge(json, "user://mods/test/fonts", "fixture", errors);
        try
        {
            foreach (var role in new[] { "ui.default", "ui.display", "shell.sans", "shell.serif", "shell.serif_bold",
                "shell.serif_semibold", "map.countries", "map.cities", "map.rivers", "map.regions", "map.movements",
                "map.counters", "launcher.default", "launcher.heading" })
            {
                var physical = FontCatalog.PhysicalFileOf(role);
                Check(File.Exists(physical) && Path.GetFileName(physical).StartsWith("BayteSaybo-"), role);
            }
            Merge("""{"fonts":{"map.cities":"Old.otf"}}""");
            Check(FontCatalog.FileOf("map.regions") == "user://mods/test/fonts/Old.otf" &&
                  FontCatalog.FileOf("map.rivers") == FontCatalog.FileOf("map.cities"), "legacy place names");
            Merge("""{"fonts":{"map.countries":{"file":"fonts/Realm.ttf","scale":1.1},"ui.buttons":"Small.ttf","map.*":"Land.otf","*":"Text.ttf"}}""");
            Check(errors.Count == 0 && FontCatalog.FileOf("ui.buttons") == "user://mods/test/fonts/Small.ttf" &&
                FontCatalog.FileOf("shell.sans") == "user://mods/test/fonts/Text.ttf" &&
                FontCatalog.FileOf("map.cities") == "user://mods/test/fonts/Land.otf" &&
                FontCatalog.FileOf("map.countries") == "user://mods/test/fonts/Realm.ttf" &&
                FontCatalog.ScaleOf("map.countries") == 1.1f, "specific roles win and no double fonts prefix");
            Merge("""{"fonts":{"map.cities":{"scale":1.3}}}""");
            Check(FontCatalog.FileOf("map.cities").EndsWith("/Land.otf") && FontCatalog.ScaleOf("map.cities")==1.3f &&
                FontCatalog.ScaleOf("map.regions")==1f, "scale only preserves the file and adjacent roles");
            Merge("""{"fonts":{"ui.buttons":"../outside.ttf","map.countries":{"scale":99}}}""");
            Check(errors.Count==2 && FontCatalog.FileOf("ui.buttons").EndsWith("/Small.ttf") &&
                FontCatalog.ScaleOf("map.countries")==1.1f, "invalid file and scale retain previous assignments");
        }
        finally { FontCatalog.Load(force: true); }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
        Console.WriteLine("PASS typeface " + label);
    }
}
