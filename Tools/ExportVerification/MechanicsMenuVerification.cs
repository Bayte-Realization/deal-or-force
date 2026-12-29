// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class MainMenuScene
{
    // Also cover the campaign-backed path used for snapshots and active packages,
    // without enabling a package on the machine running the export check.
    internal void VerificationEnterMechanicsWithWorld() =>
        EnterScenarioAction(DealOrForceGame.ScenarioAction.Mechanics, "2024", ScenarioWorkspace);
}

public partial class ExportVerification
{
    private async Task<bool> VerifyMenuMechanics(MainMenuScene menu)
    {
        PressMechanicsButton(menu, "ScenariosEditor");
        await Wait(.5);
        var list = menu.FindChild("ScenarioList", true, false) as ScrollContainer;
        Check(list is not null, "scenario list opens before the mechanics window");
        if (list is null) return false;
        SelectMechanicsScenario(list, "2024");
        var sources = MenuSources();
        if (!await VerifyMenuExits(menu, list, sources)) return false;
        if (!await VerifyOtherBookmarks(menu, list, sources)) return false;
        PressMechanicsButton(menu, "ScenarioBack");
        await Wait(.25);
        var ready = menu.FindChild("ScenariosEditor", true, false) is Button { Disabled: false } b && b.IsVisibleInTree();
        Check(ready, "main menu is reachable after repeated edits");
        return ready;
    }

    private async Task<bool> VerifyMenuExits(MainMenuScene menu, ScrollContainer list, string sources)
    {
        foreach (var route in new[] { "WorldMechanicsDone", "CloseWorldMechanics", "Escape", "SystemBack" })
        {
            var host = await OpenRulesPreview(menu, "2024");
            if (host is null) return false;
            if (route == "WorldMechanicsDone") await CheckMenuChoices(host);
            else CheckRestoredChoices(host);
            ExitMechanics(host, route);
            await Wait(.35);
            if (!CheckRulesReturn(menu, list, sources, route)) return false;
            if (route == "WorldMechanicsDone") await Capture("mechanics-menu-return");
        }
        return true;
    }

    private async Task<bool> VerifyOtherBookmarks(MainMenuScene menu, ScrollContainer list, string sources)
    {
        foreach (var id in new[] { "1986", "1986_neutral", "1854", "1619", "2024_neutral" })
        {
            SelectMechanicsScenario(list, id);
            var host = await OpenRulesPreview(menu, id);
            if (host is null) return false;
            Check(host.VerificationWorkshopMechanics.IsEmpty, $"{id} starts without another scenario's draft");
            ExitMechanics(host, "WorldMechanicsDone");
            await Wait(.3);
            if (!CheckRulesReturn(menu, list, sources, id)) return false;
        }
        return true;
    }

    private static void SelectMechanicsScenario(ScrollContainer list, string id)
    {
        var card = list.FindChildren("*", "Button", true, false).OfType<Button>()
            .First(b => b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == id);
        card.EmitSignal(BaseButton.SignalName.Pressed);
    }

    private async Task<DealOrForceGame> OpenRulesPreview(MainMenuScene menu, string id)
    {
        var control = WorldMapSource.PeekControlIfLoaded();
        var states = WorldMapSource.PeekStatesIfLoaded();
        PressMechanicsButton(menu, "OpenWorldMechanics");
        await Wait(.3);
        if (!IsInstanceValid(menu)) { Check(false, $"{id} changed the main scene"); return null; }
        var host = menu.GetNodeOrNull<DealOrForceGame>("FrontWorkshop");
        var opened = host is { VerificationWorldMechanicsOpen: true } && GetTree().CurrentScene == menu;
        Check(opened, $"{id} opens its editor on the main menu");
        if (!opened) return null;
        CheckPreviewContents(host, id);
        Check(ReferenceEquals(control, WorldMapSource.PeekControlIfLoaded()) &&
              ReferenceEquals(states, WorldMapSource.PeekStatesIfLoaded()), $"{id} loads no world rasters");
        return host;
    }

    private void CheckPreviewContents(DealOrForceGame host, string id)
    {
        var world = host.VerificationWorld;
        Check(world is { IsPaused: true, Nations.Count: 0, States.Count: 0, Armies.Count: 0 } &&
              world.ScenarioId == id,
            $"{id} loads the requested rules without creating a world");
        Check(!SettingsCatalog.CampaignBound && host.VerificationMechanicsPlan.IsEmpty,
            $"{id} leaves player options and campaign switches alone");
        if (Platform.PlatformProfile.Current?.IsTouchPrimary == true)
            Check(host.GetNodeOrNull<TouchScrollController>("TouchScrollController") is not null,
                $"{id} has a scroll handler on the visible host");
    }

    private async Task CheckMenuChoices(DealOrForceGame host)
    {
        await Capture("mechanics-menu");
        await VerifyMechanicsCategories(host);
        PressMechanicsButton(host, "MechanicSet_no_bomb");
        await Wait(.2);
        PressMechanicsButton(host, "MechanicsTab_armed_forces");
        await Wait(.2);
        CheckRestoredChoices(host);
    }

    private void CheckRestoredChoices(DealOrForceGame host)
    {
        var plan = host.VerificationWorkshopMechanics;
        Check(!plan.IsEmpty && plan.Matching(host.VerificationWorld)?.Id == "no_bomb",
            "author choices persist until leaving the scenario");
        Check(host.FindChild("Mechanic_*", true, false) is Control row && row.IsVisibleInTree(),
            "the author's last category is visible");
        Check(host.FindChild("WorldMechanicsSaveMod", true, false) is Button { Disabled: false } save && save.IsVisibleInTree(),
            "the draft is available to save");
    }

    private bool CheckRulesReturn(MainMenuScene menu, ScrollContainer list, string before, string route)
    {
        var usable = GetTree().CurrentScene == menu && menu.GetNodeOrNull("FrontWorkshop") is null &&
            IsInstanceValid(list) && list.IsVisibleInTree() &&
            menu.FindChild("OpenWorldMechanics", true, false) is Button { Disabled: false } button && button.IsVisibleInTree();
        Check(usable, $"{route} returns to the original scenario list and releases the editor");
        Check(before == MenuSources() && !SettingsCatalog.CampaignBound, $"{route} restores the menu rules");
        return usable;
    }

    private static string MenuSources() => string.Join("|", ScenarioHistory.Root, ScenarioHistory.Folder,
        string.Join(",", ScenarioContent.Folders), MapCatalog.ActiveMapId, ModOverlayPolicy.ContentSignature);
}
