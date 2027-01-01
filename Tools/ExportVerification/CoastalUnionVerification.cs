// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private const string CoastalUnionOption = "--verify-coastal-union-only";
    private static readonly int[] CoastalCells = { 750 * 5760 + 3530, 750 * 5760 + 3531, 751 * 5760 + 3534 };

    private readonly record struct CoastPair(int West, int East);
    private sealed record CoastCase(string Family, int Count, int Parent, CoastPair Pockets)
    {
        internal string Edition => Family + "_2024";
        internal string Label => Family.Substring("world_".Length);
        internal int OldProvince(int cell) => cell == CoastalCells[2] ? Pockets.East : Pockets.West;
    }

    private static CoastCase RequestedCoast(string[] args) =>
        (VerificationArgument(args, "--coast-map") ?? MapCatalog.TacticalId) switch
        {
            MapCatalog.StandardId => new(MapCatalog.StandardId, 34138, 18735, new(18847, 18872)),
            MapCatalog.CompactId => new(MapCatalog.CompactId, 10368, 5090, new(5148, 5159)),
            MapCatalog.TacticalId => new(MapCatalog.TacticalId, 18491, 9344, new(9456, 9484)),
            MapCatalog.GeographicId => new(MapCatalog.GeographicId, 33998, 9270, new(9393, 9407)),
            _ => throw new ArgumentException("Expected --coast-map world_<family>.")
        };

    private static void PrepareCoastalUnion(string[] args)
    {
        if (!args.Contains(CoastalUnionOption)) return;
        if (!args.Contains("--verify-development") || !IslandProfileIsIsolated())
            throw new InvalidOperationException("COAST requires a private --verify-development profile.");
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("COAST needs a rendered viewport.");
        SettingsCatalog.Store("map_pack", RequestedCoast(args).Family);
        SettingsCatalog.Store("fresh_world_each_game", false);
    }

    private async Task VerifyCoastalUnion(DealOrForceGame game, string[] args)
    {
        var test = RequestedCoast(args);
        await ConfigureVerificationWindow();
        if (Platform.GodotPlatformBridge.EmulatedPhone) GetTree().Root.Size = Platform.GodotPlatformBridge.EmulatedCanvas;
        var language = VerificationArgument(args, "--verify-language") ?? "english";
        game.ApplySettingChoice("language", language);
        game.VerificationPause();
        CloseTourScreens(game);
        await Wait(.5);
        var footprint = CoastFootprint(CheckCoastalMap(game, test, "2024"), test.Pockets);
        await CoastalViewport(game, test);
        await CheckCoastalWorkshop(game, test);
        await LoadEarlyPicker(game, "1854");
        CheckOldCoast(game, test, footprint);
        await LoadEarlyPicker(game, "2024_neutral");
        CheckCoastalMap(game, test, "2024_neutral");
        await Capture("coast-" + test.Label + "-neutral");
        await LoadEarlyPicker(game, "2024");
        var returned = CheckCoastalMap(game, test, "2024");
        Check(footprint.SequenceEqual(CoastFootprint(returned, test.Pockets)), "same remapped cells on return");
        GD.Print($"COAST complete family={test.Family} new={test.Count} old={test.Count + 2}");
    }

    private static List<int> CoastFootprint(ProvinceTopology map, CoastPair pair)
    {
        var result = new List<int>();
        for (int i = 0; i < map.CellToProvince.Length; ++i)
        {
            int id = map.CellToProvince[i];
            if (id == pair.West) result.Add(i + 1);
            if (id == pair.East) result.Add(-i - 1);
        }
        return result;
    }

    private void CheckOldCoast(DealOrForceGame game, CoastCase test, List<int> footprint)
    {
        var world = game.VerificationWorld;
        var map = world.ProvinceMap;
        Check(world.MapId == test.Family && map.ProvinceCount == test.Count + 2, "1854 keeps the original physical grid");
        Check(CoastalCells.All(cell => map.CellToProvince[cell] == test.OldProvince(cell)), "both original pockets survive on the old grid");
        var previous = CoastFootprint(map, new(test.Count + 1, test.Count + 2));
        Check(previous.Count > 1 && footprint.SequenceEqual(previous), "the last two original provinces keep every cell and orientation");
        CheckCoastCache(test);
    }

    private ProvinceTopology CheckCoastalMap(DealOrForceGame game, CoastCase test, string year)
    {
        var world = game.VerificationWorld;
        var map = world.ProvinceMap;
        Check(world.ScenarioId == year && world.MapId == test.Edition && MapCatalog.ActiveMapId == world.MapId,
            $"COAST {year} installed physical map {world.MapId}");
        Check(map.ProvinceCount == test.Count && MapCatalog.ActiveEntry.CompiledProvinceCount == test.Count,
            "compiled and playable sizes " + test.Count);
        Check(!MapCatalog.AvailableMaps.Any(p => OpeningMap.IsCoastal(p.Id)), "no duplicate entries in map settings");
        var owner = world.NationByTag("ABK");
        Check(owner is { MapIndex: 259 } && CapitalCore.HasSeat(world, owner), "Abkhazia retains a capital");
        var parent = test.Parent;
        Check(map.ProvinceToState[parent] == 1711 && map.ProvinceToNation[parent] == 259 &&
            world.ProvinceController[parent] == 259, "region 1711, owner and controller ABK");
        Check(CoastalCells.All(cell => map.CellToProvince[cell] == parent), "three coastal cells in their common neighbour");
        Check(game.VerificationMapControl.CoastalTextureIds(CoastalCells, parent), "uploaded province and region IDs");
        CheckCoastCache(test);
        if (game.VerificationMapControl.CountrySelectionOnly) CheckCoastCaption(game, test);
        return map;
    }

    private void CheckCoastCaption(DealOrForceGame game, CoastCase test)
    {
        var summary = game.FindChild("PickerMapSummaryLabel", true, false) as Label;
        var count = test.Count.ToString("N0", Loc.InterfaceCulture);
        Check(summary != null && summary.Text.Contains(count, StringComparison.Ordinal),
            "physical map size on the picker " + summary?.Text);
    }

    private void CheckCoastCache(CoastCase test)
    {
        var root = Path.Combine(GamePaths.Root, "cache");
        if (!MapCatalog.TryGet(test.Family, out var old) || !MapCatalog.TryGet(test.Edition, out var edition))
            throw new InvalidOperationException("Missing physical grid");
        var before = MapCacheScope.DirectoryFor(root, old);
        var after = MapCacheScope.DirectoryFor(root, edition);
        Check(before != after, "separate writable map cache scopes");
        var active = MapCatalog.ActiveMapId == test.Edition ? after : before;
        var writable = MapBootCache.ResolveWritableCachePath(root);
        Check(writable == null || Path.GetDirectoryName(writable) == active, "cache follows the active map or is disabled");
        GD.Print($"COAST cache map={MapCatalog.ActiveMapId} enabled={writable != null} " +
            $"topology={File.Exists(writable)} raster={File.Exists(Path.Combine(active, MapBootCache.PoliticalRasterFileName))}");
    }

    private async Task CoastalViewport(DealOrForceGame game, CoastCase test)
    {
        var globe = game.VerificationMapControl;
        var world = game.VerificationWorld;
        var before = CampaignFingerprint.ForNetwork(world);
        var picking = globe.CountrySelectionOnly;
        try
        {
            // As in the country picker, a nearby army marker must not consume
            // this test's attempt to select a country on its own territory.
            globe.CountrySelectionOnly = true;
            foreach (var flat in new[] { false, true })
            {
                game.VerificationCloseContentionSelection();
                game.VerificationContinuityView(flat, 43.09375f, 40.71875f, 5.45f);
                await Wait(.5);
                Check(globe.IsFlatMap == flat, "requested projection available");
                foreach (var cell in CoastalCells)
                {
                    var pixel = globe.CoastalRay(cell);
                    Check(globe.VerificationPickAt(pixel, out var pick) && CoastMatches(pick, test),
                        $"COAST pick flat={flat} cell={cell} province={pick.ProvinceId} state={pick.State?.MapIndex} owner={pick.Nation?.Tag}");
                }
                await CoastClick(globe, test);
                Check(globe.VerificationLiveSelection(world.ProvinceMap, 1711, test.Parent), "selected region covers the merged ground");
                await Capture("coast-" + test.Label + (flat ? "-flat" : "-globe"));
            }
        }
        finally
        {
            globe.CountrySelectionOnly = picking;
            game.VerificationCloseContentionSelection();
        }
        Check(CampaignFingerprint.ForNetwork(world) == before, "coastal inspection did not change the campaign");
    }

    private static bool CoastMatches(GlobePick pick, CoastCase test) =>
        pick.ProvinceId == test.Parent && pick.State?.MapIndex == 1711 && pick.Nation?.Tag == "ABK";

    private async Task CoastClick(GlobePresentation globe, CoastCase test)
    {
        var pos = globe.CoastalRay(CoastalCells[2]);
        var at = globe.GetGlobalTransformWithCanvas() * pos;
        var viewport = globe.GetViewport();
        var count = 0;
        GlobePick delivered = default;
        void Record(GlobePick pick) { delivered = pick; count++; }
        globe.CountryPicked += Record;
        try
        {
            using var move = new InputEventMouseMotion { Position = at, GlobalPosition = at };
            viewport.PushInput(move, true);
            Check(viewport.GuiGetHoveredControl() == globe, "click reaches the visible map");
            foreach (var down in new[] { true, false })
            {
                using var click = new InputEventMouseButton
                {
                    Position = at, GlobalPosition = at, Pressed = down,
                    ButtonIndex = MouseButton.Left, ButtonMask = down ? MouseButtonMask.Left : 0
                };
                viewport.PushInput(click, true);
            }
            await Wait(.35);
            Check(count == 1 && CoastMatches(delivered, test), "one viewport click selected the parent in ABK");
        }
        finally { globe.CountryPicked -= Record; }
    }

    private async Task CheckCoastalWorkshop(DealOrForceGame game, CoastCase test)
    {
        var world = game.VerificationWorld;
        var before = CampaignFingerprint.ForNetwork(world);
        var restore = WorkshopScenarioLoader.CaptureCatalogs();
        var status = new Label { Visible = false };
        AddChild(status);
        try
        {
            var (draft, surface) = await game.PrepareCoastalDraft(status);
            Check(surface.MapId == test.Edition && draft.MapId == surface.MapId, "Workshop retains the physical map id");
            Check(surface.ProvinceCount == test.Count && draft.ProvinceCount == test.Count, "workshop geometry matches the draft");
            Check(CoastalCells.All(cell => surface.CellToProvince[cell] == test.Parent), "Workshop canvas uses the merged province");
            Check(draft.OwnerAt(test.Parent) == 259 && draft.StateAt(test.Parent) == 1711,
                "Workshop opens the parent in Abkhazia");
        }
        finally
        {
            restore();
            status.QueueFree();
        }
        Check(MapCatalog.ActiveMapId == world.MapId && before == CampaignFingerprint.ForNetwork(world),
            "detached Workshop left the active campaign intact");
    }
}

public partial class DealOrForceGame
{
    internal Task<(ScenarioMapDraft, ScenarioMapSurface)> PrepareCoastalDraft(Label status)
    {
        var root = Path.Combine(OS.GetEnvironment("DOF_VERIFICATION_DOCUMENTS"), "CoastPreview");
        var entry = ScenarioLibrary.Discover(ScenarioRoots, null).First(e => e.Id == "2024");
        return WorkshopScenarioLoader.Prepare(_modLoader, entry, root, true, status, CancellationToken.None);
    }
}

public sealed partial class GlobePresentation
{
    internal Vector2 CoastalRay(int cell)
    {
        float lat = 90f - (cell / MapWidth + .5f) * 180f / MapHeight;
        float lon = (cell % MapWidth + .5f) * 360f / MapWidth - 180f;
        var point = _flatMap ? FlatPoint(lat, lon, 0f) : SurfacePoint(lat, lon, GlobeRadius);
        var pixel = _camera.UnprojectPosition(point);
        if (!TryLocate(pixel, out _, out _, out var located, out _) || located != cell)
            throw new InvalidOperationException($"COAST expected cell {cell}, ray gave {located}.");
        return pixel;
    }

    private Image CoastSampler(string name)
    {
        if (_packedLookups == null)
            return (_globeMaterial.GetShaderParameter(name).AsGodotObject() as Texture2D)?.GetImage();
        var ids = name == "province_ids";
        var array = _globeMaterial.GetShaderParameter(ids ? "packed_ids" : "packed_lookups").AsGodotObject() as Texture2DArray;
        var layer = ids ? 0 : PackedMapShader.Layer(PackedMapShader.Lookups, name);
        return array?.GetLayerData(layer);
    }

    private static int CoastalTexel(Image image, Vector2I position)
    {
        var colour = image.GetPixel(position.X, position.Y);
        return colour.R8 | (colour.G8 << 8);
    }

    internal bool CoastalTextureIds(int[] cells, int parent)
    {
        using var provinces = CoastSampler("province_ids");
        using var states = CoastSampler("province_to_region_lut");
        using var nations = CoastSampler("province_to_nation_lut");
        if (provinces == null) return false;
        if (states == null || nations == null) return false;
        int divisor = provinces.GetWidth() == MapWidth ? 1 : 2;
        if (provinces.GetSize() * divisor != new Vector2I(MapWidth, MapHeight)) return false;
        if (!CoastalLookup(states, nations, parent)) return false;
        return cells.All(i => CoastalTexel(provinces, new(i % MapWidth / divisor, i / MapWidth / divisor)) == parent);
    }

    private static bool CoastalLookup(Image states, Image nations, int parent)
    {
        var pixel = new Vector2I(parent & 255, parent >> 8);
        var state = CoastalTexel(states, pixel);
        var country = CoastalTexel(nations, pixel);
        GD.Print($"COAST textures province={parent} state={state} owner={country}");
        return (state, country) == (1711, 259);
    }
}
