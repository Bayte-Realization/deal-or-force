using System;
using System.Globalization;
using System.Linq;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class ScenarioMapEditor
{
    private void AddBlankTools(HFlowContainer toolbar)
    {
        var button = new MenuButton
        {
            Name = "MapBlankWorld", Text = Loc.Get("editor.blank.new"),
            CustomMinimumSize = _select.CustomMinimumSize
        };
        DealOrForceGame.StyleButton(button, false);
        toolbar.AddChild(button);
        var menu = button.GetPopup();
        menu.AddItem(Loc.Get("editor.blank.new") + "…", 0);
        menu.AddItem(Loc.Get("editor.blank.add_country") + "…", 1);
        menu.AddItem(Loc.Get("editor.blank.add_region") + "…", 2);
        void UpdateActions()
        {
            menu.SetItemDisabled(1, !Draft.IsBlankWorld);
            menu.SetItemDisabled(2, !Draft.IsBlankWorld || _owner <= 0);
        }
        menu.AboutToPopup += UpdateActions;
        menu.IdPressed += id =>
        {
            _map.FinishStroke();
            if (id is 1 or 2 && Draft.IsBlankWorld) ShowCountrySetup(false, id == 2);
            else if (id == 0)
            {
                if (Draft.HasSavedVersion && !Draft.Dirty) { ShowCountrySetup(true, false); return; }
                var confirm = new ConfirmationDialog
                {
                    Name = "MapBlankDiscard", Title = Loc.Get("editor.blank.new"),
                    DialogText = Loc.Get("editor.blank.discard"), Exclusive = true
                };
                AddChild(confirm);
                confirm.Confirmed += () =>
                {
                    confirm.Hide();
                    confirm.QueueFree();
                    ShowCountrySetup(true, false);
                };
                confirm.Canceled += () => confirm.QueueFree();
                confirm.PopupCentered();
            }
        };
    }

    private void ShowCountrySetup(bool fresh, bool regionOnly)
    {
        var heading = fresh ? "editor.blank.new" : regionOnly ? "editor.blank.add_region" : "editor.blank.add_country";
        var (window, rows) = EditorDialog("MapCountrySetup", heading, 580, regionOnly ? 370 : 586);
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            FollowFocus = true
        };
        rows.AddChild(scroll);
        var form = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(form);
        form.AddThemeConstantOverride("separation", 6);
        if (fresh) form.AddChild(Caption("editor.blank.start"));
        else if (regionOnly) form.AddChild(Caption(Draft.Countries.First(c => c.MapIndex == _owner).Name));
        LineEdit Field(string id, string label, int maxLength)
        {
            form.AddChild(Caption(label));
            var field = new LineEdit { Name = id, MaxLength = maxLength, CustomMinimumSize = new Vector2(0, 40) };
            form.AddChild(field);
            return field;
        }

        LineEdit tag = null, name = null;
        ColorPickerButton colour = null;
        if (!regionOnly)
        {
            tag = Field("MapNewTag", "Tag", 8);
            tag.PlaceholderText = "ABC";
            name = Field("MapNewCountryName", "Country name", 100);
            form.AddChild(Caption("Map colour"));
            colour = new ColorPickerButton
            {
                Name = "MapNewColour", EditAlpha = false,
                Color = Color.FromHsv(fresh ? .57f : (.57f + Draft.Countries.Length * .381966f) % 1f, .52f, .8f),
                CustomMinimumSize = new Vector2(0, 40)
            };
            form.AddChild(colour);
        }
        var region = Field("MapNewRegionName", "Region", 100);
        var population = Field("MapNewPopulation", "Population", 11);
        population.Text = "1000000";
        var error = Caption("");
        error.AddThemeColorOverride("font_color", Ui.Colour("state.warning"));
        rows.AddChild(error);
        var buttons = new HBoxContainer();
        rows.AddChild(buttons);
        var apply = ActionButton("MapNewApply", "Create", () =>
        {
            try
            {
                if (!long.TryParse(population.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var residents)
                    || residents is <= 0 or > 10_000_000_000L)
                {
                    error.Text = Loc.Get("Population") + " · 1 – 10 000 000 000";
                    return;
                }
                int owner, target;
                if (fresh)
                {
                    var next = Draft.NewBlank(tag.Text, name.Text, "#" + colour.Color.ToHtml(false), region.Text, residents);
                    Draft = next;
                    ScenarioSource = "";
                    if (_scenarioPicker is not null) ResetScenarioChoice();
                    owner = Draft.Countries[0].MapIndex;
                    target = Draft.Regions[0].MapIndex;
                    _inspectedProvince = 0;
                    _lastHoveredProvince = -1;
                    _hoverReadout.Text = "";
                    var destination = FindChild("ScenarioSaveDestination", true, false) as Label;
                    if (destination is not null)
                    {
                        destination.Text = Loc.Get("New independent copy. Saving creates a new scenario; the source is not overwritten.");
                        destination.TooltipText = ModRoot + "/scenarios/" + Draft.Id;
                    }
                    RefreshMapNote();
                }
                else if (regionOnly)
                {
                    owner = _owner;
                    target = Draft.AddBlankRegion(owner, region.Text, residents);
                }
                else
                {
                    owner = Draft.AddBlankCountry(tag.Text, name.Text, "#" + colour.Color.ToHtml(false), region.Text, residents);
                    target = Draft.Regions[^1].MapIndex;
                }
                RebindEditorMap(Draft);
                _search.Text = "";
                FilterCountries("");
                ChooseOwner(owner);
                _regions.Select(_regions.GetItemIndex(target));
                _map.TargetRegion = target;
                _map.PaintMode = true;
                RefreshStatus();
                _status.Text += " · " + Loc.Get("editor.blank.paint");
                window.QueueFree();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        });
        apply.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        buttons.AddChild(apply);
        var cancel = ActionButton("MapNewCancel", "Cancel", () => window.QueueFree());
        cancel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        buttons.AddChild(cancel);
        window.PopupCentered();
    }
}
