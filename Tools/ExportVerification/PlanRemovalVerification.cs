// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // One isolated campaign per language/viewport. Click through both doors instead
    // of invoking a deletion method or accepting a dialog programmatically.
    private async Task VerifyPlanRemoval(DealOrForceGame game)
    {
        if (DisplayServer.GetName() == "headless") { Check(false, "plan controls need drawing"); return; }
        var target = int.TryParse(System.Environment.GetEnvironmentVariable("DOF_ORDER_WIDTH"), out var width)
            ? new Vector2I(width, width < 1800 ? 720 : 1080) : GetTree().Root.Size;
        GetTree().Root.Mode = Window.ModeEnum.Windowed;
        await Wait(.15);
        GetTree().Root.Size = target;
        await Wait(.25);
        var c = game.VerificationWorld;
        game.VerificationPause();
        c.ConfigureSinglePlayer(c.NationByTag("CHN").Id);
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationResetArmyOrdersPanel();
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") ?? "english";
        game.Call("RefreshLocalisedText");
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") ?? "new";
        SettingsCatalog.Store("ui_shell", shell);
        game.Call("ApplySetting", "ui_shell");
        await Wait(.28);
        Check(GetTree().Root.Size == target, $"army plan tools tested at {target}");
        var player = c.Player;
        var group = c.Armies.Where(a => a.NationId == player.Id && !a.InBattle && a.EmbarkedFleetId < 0 &&
            a.Personnel > 0 && a.FrontLineId < 0).Take(4).ToArray();
        Check(group.Length == 4 && game.IsNewShellActive == (shell == "new"), "four free formations in requested shell");
        if (group.Length < 4) return;
        var enemy = c.Nations.First(n => n.Id != player.Id);
        DrawnFrontLine Line(int owner, params Army[] members)
        {
            var line = new DrawnFrontLine { Id = c.NextFrontLineId++, NationId = owner, Kind = FrontLineKind.Fallback };
            foreach (var a in members)
            {
                a.FrontLineId = line.Id;
                a.OrderKind = ArmyOrder.DefendFront;
                a.DirectOrder = false;
                line.Provinces.Add(a.ProvinceId);
                line.ArmyIds.Add(a.Id);
            }
            c.FrontLines.Add(line);
            return line;
        }
        var first = Line(player.Id, group[0], group[1]);
        var second = Line(player.Id, group[2], group[3]);
        var protectedLine = Line(enemy.Id);
        game.VerificationPickOrderUnits(new[] { group[0] });
        await Wait(.27);
        Button Find(string name) => game.FindChild(name, true, false) as Button;
        ConfirmationDialog Prompt() => game.GetChildren().OfType<ConfirmationDialog>()
            .FirstOrDefault(d => d.Name == "ConfirmPlanRemoval" && d.Visible);
        async Task Press(string name)
        {
            var button = Find(name);
            if (button is not { Disabled: false } || !button.IsVisibleInTree())
                throw new InvalidOperationException("missing plan action " + name);
            ClickBattleControl(button, name);
            await Wait(.22);
        }
        var before = CampaignFingerprint.Of(c);
        await Press("ArmyStripMore");
        var eraser = Find("ArmyStripErase");
        var clearAll = Find("ArmyStripClearAll");
        Check(Mathf.Abs(eraser.GlobalPosition.Y - clearAll.GlobalPosition.Y) < 1 &&
            clearAll.GetGlobalRect().End.Y <= game.GetViewport().GetVisibleRect().End.Y + 1,
            "eraser and clear-all share the final row within the screen");
        await Capture("plans-more");
        await Press("ArmyStripErase");
        Check(game.VerificationOrderInPlan && game.VerificationOrderDrawing &&
            game.VerificationGlobe.PlanEraseMode, "More arms the actual plan eraser");
        await Press("PlanDrawCancel");
        var area = Find("ArmyDrawAreaDefence");
        var expected = Loc.Language == "russian" ? "Область прикрытия" : "Area to guard";
        Check(area.Text == expected && area.TooltipText.Contains(expected, StringComparison.Ordinal),
            "area defence label and heading begin with a capital");
        Check(!game.VerificationGlobe.PlanEraseMode && !game.VerificationOrderDrawing, "cancel disarms the eraser");
        await Capture("plans-tools");
        await Press("ArmyStripClear");
        var review = Prompt() ?? throw new InvalidOperationException("no selection review");
        Check(review.FindChild("AllCountryPlans", true, false) is CheckBox { Visible:true, ButtonPressed:false },
            "selected scope defaults to the shared plan only");
        Check(((Label)review.FindChild("PlanRemovalDetail", true, false)).Text.Contains(
            Loc.Format("army.plan.selected_count", 1, 2, 1)), "shared plan warns about a formation not selected");
        await Capture("plans-selection");
        ClickBattleControl(review.GetCancelButton(), "leave plans intact");
        await Wait(.2);
        Check(Prompt() is null && before == CampaignFingerprint.Of(c) && c.Commands.Count == 0,
            "opening, arming and cancelling cannot mutate orders");
        await Press("ArmyStripClear");
        ClickBattleControl(Prompt().GetOkButton(), "remove only shared plan");
        await Wait(.26);
        Check(!c.FrontLines.Contains(first) && c.FrontLines.Contains(second) && c.FrontLines.Contains(protectedLine),
            "selected scope removes the chosen plan only");
        if (game.VerificationOrderInPlan) await Press("ArmyStripBack");
        await Press("ArmyStripMore");
        await Press("ArmyStripClearAll");
        var country = Prompt() ?? throw new InvalidOperationException("no national review");
        Check(country.GetOkButton().Text == Loc.Get("army.plan.remove_all") && c.FrontLines.Contains(second),
            "country-wide action explicitly requires confirmation");
        await Capture("plans-country");
        ClickBattleControl(country.GetOkButton(), "clear remaining country plans");
        await Wait(.27);
        Check(Prompt() is null && c.FrontLines.All(l => l.NationId != player.Id) && c.FrontLines.Contains(protectedLine) &&
            group.All(u => u.FrontLineId < 0) && c.Commands.Count == 0, "country confirmation never touches unrelated plans");
    }
}
