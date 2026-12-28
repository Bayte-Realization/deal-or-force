// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

internal static class WorldLoadIsolationTests
{
    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
        Console.WriteLine("PASS load isolation " + label);
    }

    [TestSuite("--world-load-isolation-only", Order = 3686, IncludeInDefaultRun = true,
        Description = "A failed disk load or peer resync, or an editor preview must not change the live world")]
    internal static void Run()
    {
        using var sandbox = new SaveFixtureDirectory("world-isolation");
        var restoreHistory = ScenarioHistory.Capture();
        var folders = ScenarioContent.Folders;
        var startMap = MapCatalog.ActiveMapId;
        var startLayer = ModOverlayPolicy.ScenarioLayer;
        var failures = new List<string>();
        try
        {
            Check(MapCatalog.SetActiveMap(MapCatalog.StandardId), "standard map");
            Check(MapCatalog.TryGet(MapCatalog.CompactId, out var compact) && compact.IsPlayable, "other map available");
            CheckPrimaryMapRoot(sandbox.Folder, compact);
            var live = ExclaveSupplyTests.Rack();
            var before = CampaignFingerprint.Of(live);
            var baseline = JsonNode.Parse(SaveSystem.ExportScenarioJson(live, "isolation"));
            baseline["HistoryFolder"] = "1854";
            baseline["OwnWorld"] = false;
            baseline["MapId"] = MapCatalog.CompactId;
            var count = compact.CompiledProvinceCount;
            var path = Path.Combine(sandbox.Folder, "probe" + SaveSystem.LegacyJsonExtension);
            var wrongCount = baseline.ToJsonString();
            baseline["ProvinceCount"] = count;
            foreach (var key in new[] { "ProvinceController", "ProvinceOccupation", "ProvinceOwner", "ProvinceState" })
                baseline[key] = JsonSerializer.SerializeToNode(new int[count + 1]);

            string Broken(string name, JsonNode value)
            {
                var copy = baseline.DeepClone();
                copy[name] = value;
                return copy.ToJsonString();
            }

            var badRestore = Broken("Recruitment", new JsonArray((JsonNode)null));
            var missingMap = Broken("ProvinceController", null);
            var missingWars = Broken("Wars", null);
            void Exercise(string mode, Action attempt)
            {
                ScenarioHistory.Use("1986");
                MapCatalog.SetActiveMap(MapCatalog.StandardId);
                var expected = ScenarioHistory.Key;
                try
                {
                    attempt();
                    Check(MapCatalog.ActiveMapId == MapCatalog.StandardId && ScenarioHistory.Key == expected
                        && CampaignFingerprint.Of(live) == before, mode + " kept active map, history and running world");
                }
                catch (Exception e)
                {
                    failures.Add(mode + " " + e.GetType().Name + " " + e.Message + " actual=" + MapCatalog.ActiveMapId + "/" + ScenarioHistory.Folder);
                }
            }

            foreach (var (test, json) in new[] { ("count", wrongCount), ("layer", missingMap),
                         ("war list", missingWars), ("restore", badRestore) })
            {
                File.WriteAllText(path, json);
                Exercise("disk " + test, () => Failed(SaveSystem.Load(sandbox.Folder, "probe", "")));
                Exercise("host " + test, () => Failed(SaveSystem.ImportNetworkSnapshot(Encoding.UTF8.GetBytes(json), "")));
            }
            var valid = baseline.ToJsonString();
            Exercise("preview", () => Check(SaveSystem.PreviewScenarioJson(valid, "isolation", count)
                .HistoryFolder == "1854", "preview reads its own history"));
            Exercise("editor", () =>
            {
                var draft = new ScenarioMapDraft(valid, count, "isolation");
                Check(draft.PreviewWorld().HistoryFolder == "1854" && !draft.Dirty, "draft reads its own history");
            });
            Exercise("bad scenario", () =>
            {
                try { SaveSystem.ImportScenarioJson(badRestore, "isolation", count, 42); }
                catch (Exception) { return; }
                throw new InvalidOperationException("Bad import accepted");
            });
            CheckFormats(valid, sandbox.Folder, path);
            Check(failures.Count == 0, "all failure paths returned safely. " + string.Join(" / ", failures));
            sandbox.Passed();
        }
        finally
        {
            MapCatalog.SetActiveMap(startMap);
            ModOverlayPolicy.SetScenarioLayer(startLayer);
            restoreHistory();
            ScenarioContent.Use(folders);
        }
    }

    private static void Failed(SaveLoadResult failed) =>
        Check(!failed.Success && !string.IsNullOrWhiteSpace(failed.Warning), "returned a visible reason");

    private static void CheckFormats(string text, string folder, string path)
    {
        File.WriteAllText(path, text);
        MapCatalog.SetActiveMap(MapCatalog.StandardId);
        var disk = SaveSystem.Load(folder, "probe", "");
        Check(disk.Success && MapCatalog.ActiveMapId == MapCatalog.CompactId && ScenarioHistory.Folder == "1854",
            "successful disk switch " + disk.Warning);
        var bytes = Encoding.UTF8.GetBytes(text);
        foreach (var kind in new[] { "plain", "gzip", "brotli" })
        {
            MapCatalog.SetActiveMap(MapCatalog.StandardId);
            ScenarioHistory.Use("1986");
            var loaded = SaveSystem.ImportNetworkSnapshot(Encode(bytes, kind), "");
            Check(loaded.Success && MapCatalog.ActiveMapId == MapCatalog.CompactId && ScenarioHistory.Folder == "1854"
                && loaded.Campaign.Nations.Count == 2 && loaded.Campaign.Armies.Count == 1, "successful host switch " + kind + " " + loaded.Warning);
        }
    }

    private static void CheckPrimaryMapRoot(string folder, MapPackEntry shipped)
    {
        var saved = Directory.GetCurrentDirectory();
        var pack = Path.Combine(folder, "game", "maps", shipped.Id);
        Directory.CreateDirectory(pack);
        try
        {
            foreach (var src in new[] { Path.Combine(shipped.Directory, "map.json"), shipped.ProvincesPath, shipped.DefinitionPath })
                File.Copy(src, Path.Combine(pack, Path.GetFileName(src)));
            Directory.SetCurrentDirectory(folder);
            MapCatalog.RefreshCatalog();
            Check(MapCatalog.TryGet(shipped.Id, out var first) && first.IsPlayable &&
                    Path.GetFullPath(first.Directory) == Path.GetFullPath(pack),
                "selected data root keeps both its region and province layers beside another installation");
        }
        finally
        {
            Directory.SetCurrentDirectory(saved);
            MapCatalog.RefreshCatalog();
        }
    }

    private static byte[] Encode(byte[] data, string kind)
    {
        if (kind == "plain") return data;
        using var output = new MemoryStream();
        if (kind == "brotli") output.Write("BDF2"u8);
        using (Stream encoder = kind == "brotli"
            ? new BrotliStream(output, CompressionLevel.Fastest, true)
            : new GZipStream(output, CompressionLevel.Fastest, true))
            encoder.Write(data);
        return output.ToArray();
    }
}
