// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Use an ordinary foreign homeland: the present owner's conquest meter need not exist.
    private static GlobePick FormerRulePick(Campaign world)
    {
        var map = world.ProvinceMap;
        foreach (var state in world.States)
        {
            if (ForeignHomeland(world, state) is not { } owner) continue;
            var province = FormerRuleProvince(map, state);
            if (province <= 0) continue;
            var point = map.CenterOf(province);
            return new GlobePick(owner, state, province, point.Latitude, point.Longitude);
        }
        throw new InvalidOperationException("Former rule requires a selectable foreign homeland.");
    }

    private static Nation ForeignHomeland(Campaign world, ScenarioState state)
    {
        var owner = world.NationByMapIndex(state.NationMapIndex);
        if (owner is null || owner == world.Player) return null;
        return TerritorialClaims.TitleOf(world, owner, state) == TerritorialTitle.Homeland ? owner : null;
    }

    private static int FormerRuleProvince(ProvinceTopology map, ScenarioState state)
    {
        foreach (var id in map.ProvincesOfState(state.MapIndex))
            if (!map.IsWater(id) && map.ProvinceToNation[id] == state.NationMapIndex) return id;
        return 0;
    }

    private static void SetFormerRuleRows(Campaign world, ScenarioState state, List<AcceptanceMemory.Entry> rows)
    {
        world.AccessGate.EnterWrite();
        try { state.FormerAcceptance = rows; }
        finally { world.AccessGate.ExitWrite(); }
    }

    private async Task VerifyFormerRule(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        CloseTourScreens(game);
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        var world = game.VerificationWorld;
        world.AccessGate.EnterWrite();
        try { world.FinishStep(); world.IsPaused = true; }
        finally { world.AccessGate.ExitWrite(); }
        var pick = FormerRulePick(world);
        var original = pick.State.FormerAcceptance;
        var before = CampaignFingerprint.Of(world);
        try
        {
            await InspectFormerRule(game, pick, "classic");
            await InspectFormerRule(game, pick, "new");
        }
        finally
        {
            game.VerificationOrderObserver(false);
            SetFormerRuleRows(world, pick.State, original);
        }
        Check(CampaignFingerprint.Of(world) == before, "restoring the test fixture restores the complete world fingerprint");
    }

    private async Task InspectFormerRule(DealOrForceGame game, GlobePick pick, string shell)
    {
        game.ApplySettingChoice("ui_shell", shell);
        await Wait(.25);
        var world = game.VerificationWorld;
        var player = world.Player ?? throw new InvalidOperationException("Former rule needs a seated player.");
        var other = world.Nations.First(n => n != player && n != pick.Nation);
        var hidden = new AcceptanceMemory.Entry(other.Id, world.ElapsedDays, .81f);
        SetFormerRuleRows(world, pick.State, [hidden]);
        game.VerificationInspectPick(pick);
        await Wait(.3);
        var name = shell == "new" ? "WorkPanelBodyScroll" : "RegionFactsScroll";
        var scroll = game.FindChild(name, true, false) as ScrollContainer;
        Check(scroll?.IsVisibleInTree() == true && !ShowsFormerRule(scroll), shell + " keeps another country's history private");
        if (scroll is null) return;

        var own = new AcceptanceMemory.Entry(player.Id, world.ElapsedDays, .625f);
        SetFormerRuleRows(world, pick.State, new[] { hidden, own }.OrderBy(r => r.NationId).ToList());
        var before = CampaignFingerprint.Of(world);
        game.VerificationInspectPick(pick);
        await Wait(.4);
        await CheckFormerRuleLabel(scroll, world, shell);
        Check(CampaignFingerprint.Of(world) == before, shell + " only read acceptance memory");
        game.VerificationOrderObserver(true);
        await Wait(.4);
        Check(!ShowsFormerRule(scroll), shell + " hides the previous player's credit on a paused switch to observer");
        game.VerificationOrderObserver(false);
        await Wait(.2);
    }

    private static bool ShowsFormerRule(ScrollContainer scroll) =>
        (scroll.FindChild(FormerRuleHint.LabelName, true, false) as Label)?.IsVisibleInTree() == true;

    private async Task CheckFormerRuleLabel(ScrollContainer scroll, Campaign world, string shell)
    {
        var label = scroll.FindChild(FormerRuleHint.LabelName, true, false) as Label;
        Check(label?.IsVisibleInTree() == true, shell + " shows the former player's own acceptance");
        if (label is null) return;
        var amount = Fmt.Percent(.625f);
        var expected = Loc.Format("rule.former.acceptance", amount, 0) + "\n" +
            Loc.Format("rule.former.decay", amount, world.Defines.AcceptanceMemoryHalfLifeYears);
        Check(label.Text == expected && !label.Text.Contains("rule.former.", StringComparison.Ordinal),
            shell + " displays both the retained balance and the condition for a suppressed revolt");
        scroll.EnsureControlVisible(label);
        await Wait(.2);
        Check(!label.ClipText && label.AutowrapMode == TextServer.AutowrapMode.WordSmart &&
            scroll.GetGlobalRect().Grow(1).Encloses(label.GetGlobalRect()), shell + " entire note reachable without hover");
        await Capture("former-rule-" + shell);
    }
}
