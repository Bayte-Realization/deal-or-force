using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// One building in every region of an area: Ctrl and drag a box over the map, then pick what to
/// build. Age of History's players single out its selection tool - highlight a region of the map,
/// choose a building, and it is ordered everywhere at once - and placing the same factory in
/// twenty regions one click at a time was the slowest thing a builder did here.
///
/// Every order is the ordinary QueueConstructionCommand, region by region: the same admission,
/// the same price, the same host validation in a network game. Nothing here decides anything
/// the single-region order does not.
/// </summary>
public partial class DealOrForceGame
{
    private PanelContainer _regionGroupBuild;

    private void OnRegionsBoxSelected(IReadOnlyList<int> provinces)
    {
        if (_campaign?.Player is not { } player || _campaign.ProvinceMap is not { } map || !_hudLayer.Visible) return;
        var wanted = new HashSet<int>();
        foreach (var province in provinces)
            if (province > 0 && province < map.ProvinceToState.Length && map.ProvinceToState[province] > 0)
                wanted.Add(map.ProvinceToState[province]);
        // The regions a country builds in: its own and those it administers (ConstructionAdmission).
        var regions = _campaign.States
            .Where(state => wanted.Contains(state.MapIndex) && !state.Unclaimed &&
                            (state.NationMapIndex == player.MapIndex || state.HeldById == player.Id))
            .OrderByDescending(state => state.Population).ToList();
        if (regions.Count == 0)
        {
            PlayStrategicCue("ui_error");
            return;
        }
        ShowRegionGroupBuild(player, regions);
    }

    private void CloseRegionGroupBuild()
    {
        if (IsInstanceValid(_regionGroupBuild)) { _regionGroupBuild.Hide(); _regionGroupBuild.QueueFree(); }
        _regionGroupBuild = null;
    }

    private void ShowRegionGroupBuild(Nation player, List<ScenarioState> regions)
    {
        CloseRegionGroupBuild();
        _regionGroupBuild = new PanelContainer { Name = "RegionGroupBuild", MouseFilter = MouseFilterEnum.Stop };
        _regionGroupBuild.AddThemeStyleboxOverride("panel", AtlasSurfaceSkin.Section("surface.inset"));
        _hudLayer.AddChild(_regionGroupBuild);
        _regionGroupBuild.Position = new Vector2(120, 148);
        _regionGroupBuild.Size = new Vector2(640, 520);
        var rows = new VBoxContainer();
        rows.AddThemeConstantOverride("separation", 8);
        _regionGroupBuild.AddChild(rows);
        rows.AddChild(Title(Simulation.Loc.Format("works.group.title", regions.Count), 20, Ui.Colour("text.accent")));
        var names = string.Join(", ", regions.Take(6).Select(region => region.DisplayName)) +
                    (regions.Count > 6 ? Simulation.Loc.Format(" and {0} more", regions.Count - 6) : "");
        var list = WrappedUltimatumText(names, 13);
        rows.AddChild(list);
        var feedback = WrappedUltimatumText("Each button orders one building in every region of the selection that can take it.", 14);
        feedback.Name = "RegionGroupBuildFeedback";
        rows.AddChild(feedback);

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            CustomMinimumSize = new Vector2(0, 60) };
        rows.AddChild(scroll);
        var table = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        table.AddThemeConstantOverride("separation", 4);
        scroll.AddChild(table);

        var refresh = new List<Action>();
        foreach (var kind in BuildingCatalog.All.OrderBy(kind => Tr(BuildingCatalog.Get(kind).Name), StringComparer.CurrentCulture))
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 8);
            table.AddChild(row);
            var label = Title("", 14, Ui.Colour("text.body"));
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(label);
            var name = Tr(BuildingCatalog.Get(kind).Name);
            var button = ActionButton("", () =>
            {
                var plan = CommitImmediateCampaignWrite(c =>
                    Simulation.Controls.BatchActionUndo.ExecuteEverywhereConstruction(c, c.Player, regions, kind, 1), true, true);
                feedback.Text = IsNetworkClient ? Tr("Order submitted. The host will validate the construction sites.")
                    : plan.TotalBuildings == 0 ? plan.Refusal
                    : Simulation.Loc.Format("Queued {0} × {1} for {2}.", plan.TotalBuildings, name, Fmt.Money(plan.TotalCost));
                PlayStrategicCue(plan.TotalBuildings > 0 || IsNetworkClient ? "ui_select" : "ui_error");
                foreach (var update in refresh) update();
            }, 160, IsTouchPrimaryUi ? 48 : 32);
            button.Name = "GroupOrder_" + BuildingCatalog.IdOf(kind);
            label.Name = "GroupCost_" + BuildingCatalog.IdOf(kind);
            row.AddChild(button);
            void ShowQuote()
            {
                var quote = Simulation.Controls.QuickAmountRules.PlanEverywhereConstruction(_campaign, player, regions, kind, 1);
                var count = quote.Items.Count;
                label.Text = Simulation.Loc.Format("works.group.total", name, Fmt.Money(quote.TotalCost));
                label.AddThemeColorOverride("font_color", Ui.Colour(count > 0 ? "text.body" : "text.muted"));
                button.Text = Simulation.Loc.Format("works.group.choose", count);
                button.Disabled = count == 0;
                button.TooltipText = count == 0 ? quote.Refusal : count == regions.Count
                    ? Tr("Every selected region can take it.")
                    : Simulation.Loc.Format("{0} of the {1} regions can take it.", count, regions.Count);
            }
            refresh.Add(ShowQuote);
            ShowQuote();
        }

        var close = ActionButton("Close", CloseRegionGroupBuild, 0, IsTouchPrimaryUi ? 48 : 34);
        close.Name = "CloseRegionGroupBuild";
        rows.AddChild(close);
        _regionGroupBuild.AddChild(new DecisionDialogLayout { Panel = _regionGroupBuild, PreservePlacement = true, PlacementHeight = 520,
            AvoidLeft = _hudNavigationPanel, AvoidTop = _hudTopPanel });
        GetViewport().GuiReleaseFocus();
        _undoToast?.MoveToFront();
    }
}
