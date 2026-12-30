using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The map format the draft is drawn on, and the switch between formats. A scenario keeps one world per
/// format it has been saved on (world.json for the first, world.&lt;map&gt;.json for the others); a format it
/// has no world for gets the draft carried over (<see cref="ScenarioMapConversion"/>), unsaved edits
/// included. The game keeps running the map it runs: only this editor changes what it shows.
/// </summary>
public partial class ScenarioMapEditor
{
    /// <summary>Asked to show the draft on another map; the game builds that map's surface and the carried draft.</summary>
    public Action<string> SwitchMapRequested;
    private OptionButton _mapFormat;
    private Label _mapNote;
    private Control _switchShade;

    private static string MapName(string mapId) =>
        MapCatalog.TryGet(mapId, out var entry) ? entry.LocalizedName(Loc.Language) : mapId;

    private string FormatKey(string id)
    {
        if (OpeningMap.Family(Draft.MapId) == id) return Draft.MapId;
        if (OpeningMap.Family(Draft.HomeMapId) == id) return Draft.HomeMapId;
        return ScenarioMapVersion.Key(id, Draft.SavedWorldMaps);
    }

    private Control BuildMapFormatRow()
    {
        var row = new HBoxContainer { Name = "MapFormatRow" };
        row.AddThemeConstantOverride("separation", 8);
        AddScenarioPicker(row);
        var caption = Caption("Map format");
        caption.AutowrapMode = TextServer.AutowrapMode.Off;
        row.AddChild(caption);
        _mapFormat = new OptionButton { Name = "MapFormat", FitToLongestItem = true };
        foreach (var entry in MapCatalog.AvailableMaps.Where(e => e.IsPlayable))
        {
            _mapFormat.AddItem(entry.LocalizedName(Loc.Language));
            var key = FormatKey(entry.Id);
            _mapFormat.SetItemMetadata(_mapFormat.ItemCount - 1, key);
            if (key == Draft.MapId) _mapFormat.Select(_mapFormat.ItemCount - 1);
        }
        _mapFormat.Disabled = SwitchMapRequested is null || _mapFormat.ItemCount < 2 || !Draft.OnCatalogueMap;
        if (!Draft.OnCatalogueMap) _mapFormat.Selected = -1;
        _mapFormat.TooltipText = Ui.Tip(Loc.Get("A scenario keeps its own world for each map format it is saved on. A format without one gets this draft carried over: check its borders and save."));
        _mapFormat.ItemSelected += index => RequestMapSwitch(_mapFormat.GetItemMetadata((int)index).AsString());
        row.AddChild(_mapFormat);
        _mapNote = Caption("");
        _mapNote.Name = "MapFormatNote";
        _mapNote.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _mapNote.AddThemeColorOverride("font_color", Ui.Colour("text.caption"));
        row.AddChild(_mapNote);
        RefreshMapNote();
        return row;
    }

    private void RefreshMapNote()
    {
        if (_mapNote is null || Draft is null) return;
        if (!Draft.OnCatalogueMap)
        {
            _mapNote.Text = Loc.Format("This world is a map of its own ({0:N0} provinces): it has no other formats.", Draft.ProvinceCount);
            return;
        }
        var file = Draft.WorldFileName;
        if (Draft.CarryReport is { } carried)
        {
            var cleared = carried.Cleared.Count == 0 ? "" : " " + Loc.Format("Emptied: {0}.",
                string.Join(", ", carried.Cleared.Select(ClearedName).Distinct()));
            _mapNote.Text = Loc.Format("Carried from {0}: {1:N0} provinces become {2:N0}.", MapName(carried.FromMapId), carried.FromCount, carried.ToCount) +
                cleared + " " + Loc.Format("Check the borders and save: this becomes the scenario's world for {0} ({1}).", MapName(Draft.MapId), file);
        }
        else
            _mapNote.Text = Loc.Format("Saving writes this map's world: {0}.", file);
    }

    // What a conversion empties, in words: the names in the report are the world file's.
    private static string ClearedName(string field) => Loc.Get(field switch
    {
        "Battles" => "battles under way",
        "Route" or "PlannedRoute" or "PostBattleWaypoints" => "armies' routes",
        "SeaLifts" => "landings under way",
        "CrossoverScars" => "scars between worlds",
        _ => field
    });

    private void RequestMapSwitch(string mapId)
    {
        if (Draft is null || string.IsNullOrEmpty(mapId) || mapId == Draft.MapId || SwitchMapRequested is null) return;
        _map?.FinishStroke();
        // A saved layer can lose a small island in conversion. Keep its edits at source
        // before switching. An untouched preview can still return without writing a file.
        if (Draft.Dirty && Draft.HasSavedVersion && !Draft.UnchangedPreview)
        {
            var dialog = new ConfirmationDialog
            {
                Name = "SwitchMapWithChanges", Title = Loc.Get("Unsaved changes"), Exclusive = true,
                DialogText = Loc.Format("editor.map.save_source", MapName(Draft.MapId), MapName(mapId)),
                OkButtonText = Loc.Get("Save and switch"), CancelButtonText = Loc.Get("Cancel")
            };
            AddChild(dialog);
            dialog.Confirmed += () => { dialog.QueueFree(); if (SaveForSwitch()) BeginMapSwitch(mapId); else SelectMapFormat(Draft.MapId); };
            dialog.Canceled += () => { dialog.QueueFree(); SelectMapFormat(Draft.MapId); };
            dialog.PopupCentered();
            return;
        }
        BeginMapSwitch(mapId);
    }

    private bool SaveForSwitch()
    {
        try { Draft.Save(ModRoot); return true; }
        catch (Exception e) { _status.Text = Loc.Get("Could not save scenario") + ": " + e.Message; return false; }
    }

    private void BeginMapSwitch(string mapId)
    {
        _mapFormat.Disabled = true;
        _switchShade?.QueueFree();
        var shade = new PanelContainer { Name = "MapSwitchShade", MouseFilter = MouseFilterEnum.Stop };
        shade.AddThemeStyleboxOverride("panel", Ui.ChromeBox("surface.inset", 0.82f, "text.accent", 0.6f, cornerRadius: 3, borderWidth: 1, padX: 24, padY: 24));
        var label = new Label
        {
            Text = Loc.Format("Carrying the scenario to {0}…", MapName(mapId)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        label.AddThemeColorOverride("font_color", Ui.Colour("text.bright"));
        shade.AddChild(label);
        AddChild(shade);
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _switchShade = shade;
        SwitchMapRequested(mapId);
    }

    /// <summary>The switch failed: the draft stays where it was.</summary>
    public void MapSwitchFailed(string message)
    {
        _switchShade?.QueueFree();
        _switchShade = null;
        SelectMapFormat(Draft.MapId);
        _mapFormat.Disabled = false;
        _status.Text = Loc.Get("Could not open the scenario on that map") + DealOrForce.Simulation.Loc.Colon + message;
    }

    private void SelectMapFormat(string mapId)
    {
        if (_mapFormat is null) return;
        for (var i = 0; i < _mapFormat.ItemCount; i++)
            if (_mapFormat.GetItemMetadata(i).AsString() == mapId) { _mapFormat.Select(i); return; }
    }
}
