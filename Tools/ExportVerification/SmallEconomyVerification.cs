// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifySmallEconomy(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        var world = game.VerificationWorld;
        var player = world.NationByTag("PSE");
        var state = world.StatesOf(player).OrderByDescending(s => s.Population).First();
        const BuildingKind kind = BuildingKind.CivilianIndustry;
        string id = BuildingCatalog.IdOf(kind);
        var classic = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic";
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        SettingsCatalog.Store("ui_shell", classic ? "classic" : "new");
        game.Call("ApplySetting", "ui_shell");
        game.Call("RefreshLocalisedText");
        game.CommitImmediateCampaignWrite(c =>
        {
            c.FinishStep();
            c.ConfigureSinglePlayer(player.Id);
            player.Treasury = 1.63f;
            foreach (var s in c.StatesOf(player)) s.Buildings.Remove(kind);
            c.Construction.RemoveAll(p => p.NationId == player.Id);
        }, wakeGlobe: true);
        game.VerificationSelectPlayerCountry();
        game.VerificationContinuityView(false, 31.7f, 35.8f, 5.65f);
        CloseTourScreens(game);
        await Wait(.4);
        var before = CampaignFingerprint.Of(world);
        var quote = ConstructionCost.Quote(world, player, state, kind);
        Check(quote.LocalContribution > 0, "the first local industrial contract has a contribution");
        if (classic) game.VerificationOpenConstructionCatalogue();
        else game.OpenNewShellConstructionWorkspace();
        await Wait(.6);
        Label Price() => game.FindChild((classic ? "BuildCost_" : "ShellBuildCost_") + id, true, false) as Label;
        Button Batch() => game.FindChild((classic ? "Build3_" : "ShellBuildThree_") + id, true, false) as Button;
        var cost = Price();
        var button = Batch();
        Check(cost?.IsVisibleInTree() == true && button is { Disabled: false }, "the player sees an actionable civilian plant");
        if (cost is null || button is null) return;
        var scroll = AncestorScroll(cost);
        if (!classic && Platform.PlatformProfile.Current.IsTouchPrimary && scroll is not null)
        {
            var bounds = scroll.GetGlobalRect().Grow(1);
            var visible = scroll.FindChildren("ShellBuildCard_*", "PanelContainer", true, false).OfType<Control>()
                .Count(card => card.IsVisibleInTree() && bounds.Encloses(card.GetGlobalRect()));
            Check(visible >= 3, $"touch catalogue shows at least three complete offers ({visible})");
            Check(button.Size.X >= 44 && button.Size.Y >= 44, "the batch control retains a full finger target");
        }
        scroll?.EnsureControlVisible(cost);
        await Wait(.2);
        GD.Print($"WORKS_PRICE size={cost.Size} lines={cost.GetVisibleLineCount()}/{cost.GetLineCount()} amount={cost.Text.Replace('\n',' ')}");
        Check(cost.Text.Contains(Fmt.Money(quote.Cost)) && cost.Text.Contains(Fmt.Money(quote.LocalContribution)) &&
              cost.GetLineCount() >= 2 && cost.GetVisibleLineCount() >= cost.GetLineCount(),
            "public and private shares are on separate visible lines");
        Check(button.TooltipText.Contains(Fmt.Money(quote.Total(3))), "three-plant offer lists the actual total");
        Check(before == CampaignFingerprint.Of(world), "inspecting regional and group prices leaves the world unchanged");
        await Capture("local-industry");
        button.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.65);
        var contracts = world.Construction.Where(p => p.NationId == player.Id && p.Building == kind).ToArray();
        Check(contracts.Length == 3 && contracts[0].Cost == quote.Cost && contracts.Skip(1).All(p => p.Cost == quote.Standard),
            "three-button order uses the local contribution once");
        var revised = Price();
        Check(revised is not null && revised.Text.Contains(Fmt.Money(quote.Standard)) &&
              !revised.Text.Contains(Loc.Format("works.first.short", Fmt.Money(quote.LocalContribution))),
            "the paused catalogue immediately switches to the regular price");
        await Capture("local-industry-queue");

        game.CloseAllNewShellWorkspaces();
        CloseTourScreens(game);
        game.VerificationOpenRegionOrders(new List<ScenarioState> { state });
        await Wait(.45);
        var group = game.FindChild("GroupOrder_" + id, true, false) as Button;
        var total = game.FindChild("GroupCost_" + id, true, false) as Label;
        Check(group is { Disabled: false } && total is not null && total.Text.Contains(Fmt.Money(quote.Standard)),
            "box-selected orders see existing contracts");
        if (group is null) return;
        var groupScroll = AncestorScroll(group);
        groupScroll?.EnsureControlVisible(group);
        await Wait(.15);
        group.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.3);
        Check(BatchActionUndo.CanUndo(world, player.Id) && world.Construction.Count(p => p.NationId == player.Id) == 4,
            "a region group accepts exactly one extra contract and arms undo");
        await Capture("local-industry-group");
        var close = game.FindChild("CloseRegionGroupBuild", true, false) as Button;
        var viewport = game.GetViewport().GetVisibleRect();
        Check(close is not null && viewport.Grow(-2).Encloses(close.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, close.Size)),
            "group action and close remain fully inside the physical screen");
        var toast = game.FindChild("UndoToastControl", true, false) as Control;
        var area = game.FindChild("RegionGroupBuild", true, false) as Control;
        Check(toast?.IsVisibleInTree() == true && area is not null && !area.GetGlobalRect().Intersects(toast.GetGlobalRect()),
            "undo does not obscure the region list");
        var undo = game.FindChild("UndoToastButton", true, false) as Button;
        if (!await ClickCampaignIdentity(undo, "undo the selected area order")) return;
        Check(world.Construction.Count(p => p.NationId == player.Id) == 3, "undo leaves the first three contracts intact");

        static ScrollContainer AncestorScroll(Node child)
        {
            for (var parent = child.GetParent(); parent is not null; parent = parent.GetParent())
                if (parent is ScrollContainer scroll) return scroll;
            return null;
        }
    }
}

public partial class DealOrForceGame
{
    internal void VerificationOpenRegionOrders(List<ScenarioState> states) => ShowRegionGroupBuild(_campaign.Player, states);
}
