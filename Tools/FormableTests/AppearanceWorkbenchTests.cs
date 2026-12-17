using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class AppearanceWorkbenchTests
{
    [TestSuite("--appearance-editor-only", Order = 2922, IncludeInDefaultRun = false,
        Description = "Map and interface overlays, live loaders, failed writes and data preservation")]
    public static void Run()
    {
        var count = 0;
        void Require(bool ok, string description)
        {
            if (!ok) throw new Exception(description);
            count++;
        }
        var root = Path.Combine(Path.GetTempPath(), "dof-palette-" + Guid.NewGuid().ToString("N"));
        var terrain = Path.Combine(root, AppearanceWorkbench.Terrain);
        var palette = Path.Combine(root, AppearanceWorkbench.Palette);
        try
        {
            InterfaceSkin.ResetCatalog();
            TerrainCatalog.ResetCatalog();
            var edit = new AppearanceWorkbench(root);
            Console.WriteLine("Exposed colour tokens: " + edit.Colours.Length);
            edit.Save();
            Require(!Directory.Exists(root), "opening and saving a clean draft creates nothing");
            edit.SetNumber("relief_shading", .87f);
            edit.Revert("relief_shading");
            Require(!edit.Dirty, "revert");
            foreach (var value in new[] { -1f, 2.01f, float.NaN, float.PositiveInfinity })
            {
                try { edit.SetNumber("relief_shading", value); throw new Exception("range accepted"); }
                catch (ArgumentOutOfRangeException) { Require(!edit.Dirty, "invalid value kept out"); }
            }
            try { edit.SetColour("shell.paper", "#nothex"); throw new Exception("bad colour"); }
            catch (InvalidDataException) { Require(!edit.Dirty, "invalid colour kept out"); }
            const string original = "{\"tile_resolution\":512,\"custom\":{\"version\":3}}";
            Directory.CreateDirectory(Path.GetDirectoryName(terrain)!);
            File.WriteAllText(terrain, original);
            edit = new AppearanceWorkbench(root);
            edit.SetNumber("relief_shading", .73f);
            edit.Save();
            Require(!File.Exists(palette), "no unrelated palette");
            Require(File.ReadAllText(terrain + ".bak") == original, "backup is exact");
            using (var json = JsonDocument.Parse(File.ReadAllText(terrain)))
                Require(json.RootElement.GetProperty("custom").GetProperty("version").GetInt32() == 3, "keeps unrelated fields");
            edit.SetColour("shell.paper", "#d9c198");
            edit.SetNumber("political_opacity", .69f);
            edit.Save();
            Require(!edit.Dirty && File.Exists(palette), "paired save");
            var errors = new List<string>();
            var heightPath = TerrainCatalog.HeightPath;
            TerrainCatalog.ApplyDirectory(root, errors);
            var updates = new List<string>();
            void ReadSkin() => updates.Add(InterfaceSkin.Colour("shell.paper"));
            InterfaceSkin.Changed += ReadSkin;
            try
            {
                InterfaceSkin.ResetCatalog();
                Require(updates.Count == 1, "base interface and gui publish once");
                using (InterfaceSkin.DeferChanges())
                {
                    InterfaceSkin.ResetCatalog();
                    InterfaceSkin.LoadDirectory(Path.Combine(root, "interface"), errors);
                    Require(updates.Count == 1, "no intermediate skin during mod reload");
                }
                Require(updates.Count == 2 && updates[1].Equals("#d9c198", StringComparison.OrdinalIgnoreCase),
                    "one notification carries the final override");
                using (InterfaceSkin.DeferChanges()) { }
                Require(updates.Count == 2, "empty batch is silent");
                InterfaceSkin.LoadDirectory(Path.Combine(root, "interface"), errors);
                Require(updates.Count == 3, "standalone editor reload still notifies immediately");
            }
            finally { InterfaceSkin.Changed -= ReadSkin; }
            Require(errors.Count == 0, string.Join("\n", errors));
            Require(InterfaceSkin.Colour("shell.paper").Equals("#d9c198", StringComparison.OrdinalIgnoreCase), "loaded palette");
            Require(TerrainCatalog.ReliefShading == .73f && TerrainCatalog.PoliticalOpacity == .69f, "loaded terrain");
            Require(TerrainCatalog.HeightPath == heightPath, "does not replace the physical Earth");
            edit.SetNumber("relief_strength", .49f);
            edit.SetColour("shell.paper", "#aaccee");
            var saved = File.ReadAllText(terrain);
            File.WriteAllText(palette, "{\"colours\":{}}");
            try { edit.Save(); throw new Exception("stale draft accepted"); }
            catch (InvalidDataException e) when (e.Message.StartsWith("Content changed", StringComparison.Ordinal))
            {
                Require(File.ReadAllText(terrain) == saved && File.ReadAllText(palette) == "{\"colours\":{}}" && edit.Dirty,
                    "external edits leave both documents intact");
            }
        }
        finally
        {
            InterfaceSkin.ResetCatalog();
            TerrainCatalog.ResetCatalog();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
        Console.WriteLine("Appearance checks passed: " + count);
    }
}
