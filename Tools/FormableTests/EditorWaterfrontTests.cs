// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

internal static class EditorWaterfrontTests
{
    [TestSuite("--editor-waterfront-only", Order = 2709, IncludeInDefaultRun = false,
        Description = "Map editor transfers and restores a port without changing the source or refreshing an unchanged ownership cache")]
    public static void Run()
    {
        var source = World();
        var original = CampaignFingerprint.Of(source);
        var draft = new ScenarioMapDraft(SaveSystem.ExportScenarioJson(source, "harbour_copy"), 3, "harbour_copy");
        var editor = draft.CreateMapPreview();
        var map = source.ProvinceMap.CloneForOverrides();
        editor.UpdateEditorMap(draft, map);
        Check(Waterfront.OfRegion(source, 1002) == WaterAccess.None &&
              Waterfront.OfRegion(editor, 1002) == WaterAccess.None &&
              Waterfront.OfRegion(editor, 1001) == WaterAccess.Sea,
            "only the first region borders the sea on opening");
        int ownership = editor.OwnershipRevision;
        int layout = editor.RegionLayoutRevision;
        if (!draft.Paint(1, 102, 1002)) throw new Exception("Failed to paint the port");
        draft.EndStroke();
        editor.UpdateEditorMap(draft, map);
        Check(map.ProvinceToState[1] == 1002 && map.ProvincesOfState(1002).Length == 2,
            "painting moved the province into the destination");
        var access = Waterfront.OfRegion(editor, 1002);
        Check(access == WaterAccess.Sea, "port access after painting, expected Sea and got " + access);
        Check(editor.OwnershipRevision != ownership && editor.RegionLayoutRevision != layout,
            "a transfer refreshes the preview indexes");
        ownership = editor.OwnershipRevision;
        layout = editor.RegionLayoutRevision;
        for (int i = 0; i < 4; i++)
        {
            _ = draft.OwnerAt(1);
            _ = draft.StateAt(1);
            editor.UpdateEditorMap(draft, map);
        }
        Check(editor.OwnershipRevision == ownership && editor.RegionLayoutRevision == layout &&
              Waterfront.OfRegion(editor, 1002) == WaterAccess.Sea,
            "repeated refreshes do not invalidate ownership or layout");
        draft.Undo();
        editor.UpdateEditorMap(draft, map);
        Check(Waterfront.OfRegion(editor, 1002) == WaterAccess.None && map.ProvincesOfState(1002).Length == 1,
            "undo removes coastal access");
        draft.Redo();
        editor.UpdateEditorMap(draft, map);
        Check(Waterfront.OfRegion(editor, 1002) == WaterAccess.Sea && source.ProvinceMap.ProvinceToState[1] == 1001 &&
              Waterfront.OfRegion(source, 1002) == WaterAccess.None && CampaignFingerprint.Of(source) == original,
            "redo restores the coast only in the editor");
        Check(ReferenceEquals(map.CellToProvince, source.ProvinceMap.CellToProvince) &&
              !ReferenceEquals(map.ProvinceToState, source.ProvinceMap.ProvinceToState),
            "editor and campaign share cells and own separate borders");
        SeaLanes.ReleaseFor(source.ProvinceMap);
    }

    private static Campaign World()
    {
        const int width = 12, height = 4;
        var states = new ushort[width * height];
        var owners = new ushort[states.Length];
        var pixels = new byte[states.Length * 3];
        for (int i = 0; i < states.Length; i++)
        {
            var x = i % width;
            if (x == 0) continue;
            var p = x < 4 ? 1 : x < 8 ? 2 : 3;
            pixels[3 * i + 2] = (byte)p;
            states[i] = (ushort)(p == 2 ? 1002 : 1001);
            owners[i] = (ushort)(p == 2 ? 102 : 101);
        }
        var c = new Campaign(42) { ScenarioId = "harbour_fixture" };
        for (int i = 0; i < 2; i++)
        {
            string tag = i == 0 ? "AAA" : "BBB";
            c.Nations.Add(new Nation { Id = i, Tag = tag, MapIndex = 101 + i, Name = tag, Population = 1000000, Gdp = 50, OutputScale = 1 });
            c.States.Add(new ScenarioState { Id = "region_" + i, Name = "Region " + i, MapIndex = 1001 + i,
                NationId = tag, NationMapIndex = 101 + i, Population = 1000000 });
        }
        c.ConfigureSinglePlayer(0);
        c.AttachProvinceTopology(ProvinceTopology.FromColorRaster(states, owners, width, height,
            new RgbDataMap(width, height, pixels), new Dictionary<int, int> { [1] = 1, [2] = 2, [3] = 3 }));
        c.Armies.Clear();
        return c;
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Editor waterfront " + detail);
        Console.WriteLine("PASS editor waterfront " + detail);
    }
}
