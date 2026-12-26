using Environment = System.Environment;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyLocalRelief(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        var shell = Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        var world = game.VerificationWorld;
        game.VerificationPause();
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(world.NationByTag("POL").Id);
            world.Player.Treasury = -17;
            world.Player.PoliticalPoints = world.Player.Stability = 0;
        }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationSelectPlayerCountry();
        SettingsCatalog.Store("ui_shell", shell);
        game.Call("ApplySetting", "ui_shell");
        var language = Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (language is "english" or "russian")
        {
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
        }
        await Wait(.3);
        var country = world.Player;
        var before = CampaignFingerprint.Of(world);
        if (shell == "new")
        {
            game.OpenNewShellCountryDossier(country);
            await Wait(.15);
            var tabs = game.FindChild("WorkPanelTabs", true, false);
            var society = tabs?.GetChildren().OfType<Button>().ElementAtOrDefault(1);
            Check(society?.IsVisibleInTree() == true, "Society is reachable for the active player");
            society?.EmitSignal(BaseButton.SignalName.Pressed);
        }
        else
        {
            game.VerificationInspectPick(new GlobePick(country, null, -1, country.CapitalLatitude, country.CapitalLongitude));
            (game.FindChild("CountryPageOverview", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
        }
        await Wait(.25);
        var btn = game.FindChildren("OutlookLocalRelief", "Button", true, false).OfType<Button>().FirstOrDefault(b => b.IsVisibleInTree());
        Check(btn is { Disabled: false } && btn.Text == Loc.Get("relief.review"), "a bankrupt country can review a local relief programme");
        if (btn is null) return;
        for (var p = btn.GetParent(); p is not null; p = p.GetParent())
            if (p is ScrollContainer scroll) scroll.EnsureControlVisible(btn);
        await Wait(.15);
        var rect = btn.GetGlobalRect();
        Check(GetViewport().GetVisibleRect().Encloses(rect) && rect.Size.Y >= 44, "the whole relief button fits on screen");
        Check(Fmt.StabilityPercent(.0002f).StartsWith('<') && Fmt.StabilityPercent(0) == Fmt.Percent(0), "rounding preserves the difference between near zero and collapse");
        await Capture("relief-card-" + shell);
        btn.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.45);
        var title = game.FindChild("AgendaTitle", true, false) as Label;
        Check(title?.IsVisibleInTree() == true && title.Text == Loc.Get("Local relief committees"), "review goes directly to the correct decision");
        Check(world.IsPaused && CampaignFingerprint.Of(world) == before && country.Treasury == -17 && country.Stability == 0,
            "opening the terms never commits resources or changes time");
        await Capture("relief-decision-" + shell);
    }
}
