using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyCountryOutline(MainMenuScene menu)
    {
        static void Click(Node parent, string name) =>
            ((Button)parent.FindChild(name, true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        void CheckLeaderLines(DealOrForceGame game, string bookmark)
        {
            var well = game.FindChild("PickerLeaderWell", true, false);
            var lines = well?.FindChildren("*", "Label", true, false).OfType<Label>()
                .Count(l => l.IsVisibleInTree() && !string.IsNullOrWhiteSpace(l.Text)
                    && l.Size.X > 40 && l.Size.Y >= 9) ?? 0;
            Check(lines >= 4, $"{bookmark} leader dossier has four readable lines (found {lines})");
        }
        var tree = GetTree();
        var scenario = OS.GetEnvironment("DOF_VERIFY_BOOKMARK") switch
        { "1619" => "1619", "1854" => "1854", _ => "1986" };
        Click(menu, "ScenariosEditor");
        await Wait(.75);
        var list = menu.FindChild("ScenarioList", true, false);
        var card = list.FindChildren("*", "Button", true, false).OfType<Button>()
            .First(b => b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == scenario);
        card.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
        Click(menu, "StartSelectedScenario");
        var deadline = Time.GetTicksMsec() + 420_000;
        while (Time.GetTicksMsec() < deadline)
        {
            await Wait(.25);
            if (tree.CurrentScene is not DealOrForceGame game ||
                game.FindChild("PickerBeginButton", true, false) is not Control picker || !picker.IsVisibleInTree() ||
                game.VerificationGlobe is not { IsMapPresentationReady: true } globe) continue;
            var world = game.VerificationWorld;
            if (scenario != "1986")
            {
                var player = world.NationByTag(VerifiedOpeningSeat(scenario));
                Check(world.ScenarioId == scenario && world.Date.Year.ToString() == scenario &&
                    world.HistoricalEra is { Continuous: true }, scenario + " campaign opens in its era");
                Check(player != null && world.HasOwnedLand(player) && player.Population > 0,
                    scenario + " opening seat has territory and residents");
                game.VerificationOutlinePicker(player);
                await Wait(1);
                CheckLeaderLines(game, scenario);
                await Capture("opening-" + scenario);
                Click(game, "PickerBeginButton");
                await Wait(1.4);
                Check(!IsInstanceValid(picker) || !picker.IsVisibleInTree(), scenario + " leaves picker");
                Check(world.Player?.Id == player.Id, scenario + " retains chosen country");
                await Capture("campaign-" + scenario);
                await VerifyAtlasChronicle(game, scenario);
                return;
            }
            var nation = world.NationByTag("POL") ?? throw new InvalidOperationException("No POL in the selected scenario");
            Check(world.ScenarioId == "1986", "1986 country picker for outline check");
            game.VerificationOutlinePicker(nation);
            globe.SetFlatMap(true);
            await Wait(.5);
            CheckLeaderLines(game, scenario);
            foreach (var span in new[] { 56f, 27f })
            {
                globe.VerificationFramePoland(span);
                await Wait(1.5);
                globe.HighlightNation(-1);
                await Wait(.3);
                int hit = globe.VerificationWarsawProvince();
                await Capture("country-outline-base-" + (int)span);
                globe.HighlightNation(nation.MapIndex);
                await Wait(.35);
                Check(hit > 0 && hit == globe.VerificationWarsawProvince() &&
                    world.ProvinceMap.ProvinceToNation[hit] == nation.MapIndex,
                    "Warsaw still picks the same Polish province at span " + span);
                await Capture("country-outline-poland-" + (int)span);
            }
            return;
        }
        throw new TimeoutException("1986 country picker or flat map did not load");
    }
}

public partial class DealOrForceGame
{
    internal void VerificationOutlinePicker(Nation nation) => SetPickerNation(nation, false);
}

public sealed partial class GlobePresentation
{
    internal void VerificationFramePoland(float longitudeSpan)
    {
        if (!_flatMap) throw new InvalidOperationException("Flat projection unavailable");
        var view = ViewportSize();
        var zoom = longitudeSpan * view.Y / Math.Max(1f, view.X * 18f);
        FocusOn(51f, longitudeSpan > 40f ? 14f : 19f, DistanceForFlatZoom(zoom));
    }

    internal int VerificationWarsawProvince() =>
        ProjectMapPointToScreen(52.23f, 21.01f) is { } pos && TryLocate(pos, out _, out _, out _, out var p) ? p : 0;
}
