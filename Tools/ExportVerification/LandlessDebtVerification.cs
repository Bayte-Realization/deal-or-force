// SPDX-License-Identifier: GPL-3.0-only
using System.Linq;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyLandlessDebt(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        game.VerificationPause();
        var world = game.VerificationWorld;
        var former = world.NationByTag("PSE");
        var receiver = world.NationByTag("JOR");
        game.CommitImmediateCampaignWrite(c =>
        {
            c.FinishStep();
            c.ConfigureSinglePlayer(former.Id);
            former.Treasury = 0;
            former.PublicDebt = 12.79f;
            former.DebtArrears = .0802f;
            former.DebtCondition = DebtCondition.Default;
        }, wakeGlobe: true);
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        game.VerificationSelectPlayerCountry();
        game.VerificationContinuityView(false, 31.7f, 35.8f, 5.65f);
        await Wait(.5);
        var map = world.ProvinceMap;
        var provinces = Enumerable.Range(1, map.ProvinceCount)
            .Where(p => map.ProvinceToNation[p] == former.MapIndex).ToArray();
        Check(provinces.Length != 0 && former.PublicDebt > 0 && !former.Landless, "a sovereign borrower starts with debt");
        if (provinces.Length == 0) return;
        game.CommitImmediateCampaignWrite(c =>
        {
            StatePartition.Annex(c, provinces, receiver);
            if (!former.Landless) MovementFall.GoIntoExile(c, former, c.StatesOf(receiver).First());
            former.Gdp = .0278f;
            c.MarkStrategicChange();
        }, wakeGlobe: true);
        await Wait(.65);
        Check(former.Landless && !world.HasOwnedLand(former) && former.PublicDebt == 0 &&
            former.DebtArrears == 0 && former.DebtCondition == DebtCondition.Current, "a movement owes no inherited state debt");
        var debt = game.FindChild("ShellStat_Debt", true, false) as Control;
        if (debt is { Visible: true })
            Check((debt.FindChild("ShellStatFigure", true, false) as Label)?.Text == "—",
                "the country HUD drops its old debt ratio");
        await Capture("landless-statistics");
        var before = CampaignFingerprint.Of(world);
        game.VerificationOpenLoanFinance();
        await Wait(.3);
        Check((game.FindChild("FinancePrincipal", true, false) as Label)?.Text == Fmt.Money(0),
            "the finance screen has no old principal");
        Check((game.FindChild("FinanceCondition", true, false) as Label)?.Text == Loc.Get("movement.debt.closed"),
            "the ledger explains what happened to the debt");
        await Capture("landless-finance");
        game.VerificationCloseLoanFinance();
        Check(before == CampaignFingerprint.Of(world), "inspecting the balance sheet never changes cash or state");
    }
}
