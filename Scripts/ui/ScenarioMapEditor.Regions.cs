using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ScenarioMapEditor
{
    private static VBoxContainer MapForm(VBoxContainer rows)
    {
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill, FollowFocus = true
        };
        rows.AddChild(scroll);
        var form = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        form.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(form);
        return form;
    }

    private void EditSelectedLand()
    {
        _map.FinishStroke();
        var province = _inspectedProvince;
        var region = Draft.Regions.FirstOrDefault(r => r.MapIndex == Draft.StateAt(province));
        var country = Draft.Countries.FirstOrDefault(c => c.MapIndex == Draft.OwnerAt(province));
        if (region is null || country is null) return;
        if (region.Owner != country.MapIndex) return;
        var current = JsonNode.Parse(Draft.ReadEntity(false, region.MapIndex))["Population"]?.GetValue<long>() ?? 0;
        var (window, rows) = EditorDialog("MapRegionForm", "editor.region.actions", 570, 480);
        var form = MapForm(rows);
        var header = Caption(Loc.Format("editor.region.selected", province, country.Tag, Loc.Get(region.Name), current));
        header.AddThemeColorOverride("font_color", Ui.Colour("text.accent"));
        form.AddChild(header);
        var operation = new OptionButton { Name = "MapRegionMode", FitToLongestItem = false, CustomMinimumSize = new Vector2(0, 42) };
        operation.AddItem(Loc.Get("editor.region.split"));
        operation.AddItem(Loc.Get("editor.region.seat"));
        form.AddChild(operation);
        var help = Caption("");
        form.AddChild(help);
        var label = Caption("");
        form.AddChild(label);
        var name = new LineEdit { Name = "MapRegionName", MaxLength = 100, CustomMinimumSize = new Vector2(0, 42) };
        form.AddChild(name);
        var count = Caption("editor.region.people");
        form.AddChild(count);
        var residents = new LineEdit { Name = "MapRegionResidents", MaxLength = 11, CustomMinimumSize = new Vector2(0, 42) };
        form.AddChild(residents);
        var error = Caption("");
        error.Name = "MapRegionError";
        error.AddThemeColorOverride("font_color", Ui.Colour("state.warning"));
        rows.AddChild(error);
        name.TextChanged += _ => error.Text = "";
        residents.TextChanged += value =>
        {
            error.Text = "";
            count.Text = TransferLabel(value, current);
        };
        void Mode(long index)
        {
            help.Text = Loc.Get(index == 0 ? "editor.region.split_help" : "editor.region.seat_help");
            label.Text = Loc.Get(index == 0 ? "editor.region.new_name" : "editor.region.seat_name");
            count.Visible = residents.Visible = index == 0;
            error.Text = "";
        }
        operation.ItemSelected += Mode;
        Mode(0);
        var buttons = new HBoxContainer();
        rows.AddChild(buttons);
        buttons.AddChild(ActionButton("MapRegionApply", "Apply to draft", () =>
        {
            try
            {
                if (operation.Selected == 0) SplitSelectedProvince(province, name, residents);
                else Draft.PlaceCapital(Surface, province, name.Text);
                RefreshMap();
                window.QueueFree();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        }));
        buttons.AddChild(ActionButton("MapRegionCancel", "Cancel", () => window.QueueFree()));
        window.PopupCentered();
    }

    private static string TransferLabel(string value, long current)
    {
        if (!long.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var transfer))
            return Loc.Get("editor.region.people");
        if (transfer is <= 0 or > 10_000_000_000L || transfer >= current) return Loc.Get("editor.region.people");
        return Loc.Format("editor.region.balance", current - transfer, transfer);
    }

    private void SplitSelectedProvince(int province, LineEdit name, LineEdit residents)
    {
        if (!long.TryParse(residents.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var transfer))
            throw new System.IO.InvalidDataException(Loc.Get("editor.region.leave_residents"));
        Draft.SplitRegion(Surface, province, name.Text, transfer);
    }

    private void ReviewMap()
    {
        _map.FinishStroke();
        var changes = Draft.CompareMap();
        var (window, rows) = EditorDialog("MapReview", "editor.region.compare", 730, 540);
        var form = MapForm(rows);
        AddMapSummary(form, changes);
        AddPlaceChanges(form, "editor.region.nations", changes.Countries);
        AddPlaceChanges(form, "editor.region.areas", changes.Regions);
        AddProvinceChanges(form, changes);
        AddReviewButtons(window, rows);
        window.PopupCentered();
    }

    private void AddMapSummary(VBoxContainer form, ScenarioMapDraft.MapComparison changes)
    {
        var title = Caption($"{Loc.Get(Draft.Settings.Name)} · {MapName(Draft.MapId)} · {Draft.WorldFileName}");
        title.AddThemeColorOverride("font_color", Ui.Colour("text.accent"));
        form.AddChild(title);
        form.AddChild(Caption("editor.region.reference"));
        var summary = Caption(changes.HasChanges ? Loc.Format("editor.region.summary", changes.ChangedProvinces,
            changes.RegionsBefore, changes.RegionsAfter, changes.ResidentsBefore, changes.ResidentsAfter) :
            Loc.Get("editor.region.unchanged"));
        summary.Name = "MapReviewSummary";
        summary.AddThemeColorOverride("font_color", Ui.Colour(changes.HasChanges ? "state.info" : "state.positive"));
        form.AddChild(summary);
        if (Draft.IsBlankWorld && GeographyAudit().EmptyRegions is { Count: > 0 } empty)
        {
            var lost = Caption(Loc.Format("editor.region.empty", empty.Count, string.Join(", ", empty.Take(4))));
            lost.AddThemeColorOverride("font_color", Ui.Colour("state.warning"));
            form.AddChild(lost);
        }
    }

    private static string ReviewPlace(ScenarioMapDraft.Place place)
    {
        if (place is null) return "—";
        var seat = place.CapitalProvince <= 0 ? "" : $" · {Loc.Get(place.Capital)} #{place.CapitalProvince}";
        if (place.TemporarySeat > 0) seat += " · " + Loc.Format("editor.region.temporary", place.TemporarySeat);
        if (place.TemporarySeat < 0) seat += " · " + Loc.Get("editor.region.no_seat");
        return $"{place.Tag} · {Loc.Get(place.Name)} · {place.Population:N0}{seat}";
    }

    private static void AddReviewHeading(VBoxContainer form, string key, int total, int shown)
    {
        var heading = Caption(Loc.Format("editor.region.rows", Loc.Get(key), shown, total));
        heading.AddThemeColorOverride("font_color", Ui.Colour("text.accent"));
        form.AddChild(new HSeparator());
        form.AddChild(heading);
    }

    private static void AddPlaceChanges(VBoxContainer form, string key,
        IReadOnlyList<ScenarioMapDraft.Difference<ScenarioMapDraft.Place>> lines)
    {
        if (lines.Count == 0) return;
        AddReviewHeading(form, key, lines.Count, Math.Min(12, lines.Count));
        foreach (var row in lines.Take(12))
            form.AddChild(Caption($"#{row.Id}   {ReviewPlace(row.Before)}  →  {ReviewPlace(row.After)}"));
    }

    private void AddProvinceChanges(VBoxContainer form, ScenarioMapDraft.MapComparison changes)
    {
        if (changes.ChangedProvinces == 0) return;
        AddReviewHeading(form, "editor.region.cells", changes.ChangedProvinces, changes.Samples.Count);
        string Tag(int id) => id == 0 ? "—" : Draft.Countries.FirstOrDefault(c => c.MapIndex == id)?.Tag
            ?? changes.Countries.FirstOrDefault(c => c.Id == id).Before?.Tag ?? "#" + id;
        string Cell(ScenarioMapDraft.Cell c) => Loc.Format("editor.region.cell", Tag(c.Owner), c.State, Tag(c.Controller), c.Occupation);
        foreach (var row in changes.Samples)
            form.AddChild(Caption($"#{row.Id}   {Cell(row.Before)}  →  {Cell(row.After)}"));
    }

    private void AddReviewButtons(Window window, VBoxContainer rows)
    {
        var error = Caption("");
        error.AddThemeColorOverride("font_color", Ui.Colour("state.warning"));
        rows.AddChild(error);
        var buttons = new HFlowContainer();
        rows.AddChild(buttons);
        buttons.AddChild(ActionButton("MapReviewSave", Draft.HasSavedVersion ? "Save scenario changes" : "Save new scenario copy", () =>
        {
            if (!SaveForSwitch())
            {
                error.Text = _status.Text;
                return;
            }
            RefreshSavedScenario();
            window.QueueFree();
        }));
        buttons.AddChild(ActionButton("MapReviewCancel", "Cancel", () => window.QueueFree()));
    }
}
