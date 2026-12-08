using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    /// <summary>
    /// DOF_TOUR_SCENARIO=&lt;id&gt; (with --verify-tour-only): a scenario as a player meets it, photographed. The
    /// scenario window with it chosen, its world loaded the way "Choose country on map" loads it, the country
    /// picker on its first morning, its seat played on the opening day over the world and over Europe (with
    /// the interface and without), and the played country's screens (DOF_TOUR_SCENARIO_SCREENS, a comma or
    /// slash list of OpenScreen names; State Affairs and Diplomacy by default). Written for the 1986 test
    /// scenario (7 December 2026); any listed scenario works.
    /// </summary>
    private async Task TourScenario(DealOrForceGame game, string id)
    {
        game.VerificationOpenScenarioLibrary(id);
        await Wait(2.0);
        await Capture($"scenario-{id}-library");

        var loaded = await game.VerificationLoadScenario(id);
        Check(loaded, $"scenario {id} is listed and loads from the scenario window");
        if (!loaded) return;
        await Wait(4.0);
        var world = game.VerificationWorld;
        Check(world.ScenarioId == id && world.OwnWorld, $"the world behind the picker is scenario {id}'s own ({world.ScenarioId})");
        GD.Print($"TOUR_SCENARIO {id} date={world.Date} countries={world.Nations.Count(n => n.Movement is null && world.HasOwnedLand(n))} " +
                 $"wars={world.Wars.Count(w => !w.Ended)} player={world.Player?.Tag} language={Loc.Language}");
        await Capture($"scenario-{id}-picker");

        game.VerificationBeginPicked();
        await Wait(1.0);
        game.VerificationPause();
        // The opening day is in January: its borders are photographed without the snow, as the store's pictures are.
        if (game.FindChildren("*", "", true, false).OfType<GlobePresentation>().FirstOrDefault() is { } globe) globe.ShowSeasonThisSession(null, 7);
        await Wait(3.0);
        Check(world.ElapsedDays == 0, "the pictures are of the opening day");
        var views = new[] { ("world", 28f, 25f, 12.5f), ("europe", 50f, 20f, 9f), ("central-asia", 36f, 66f, 8.6f), ("africa", -8f, 25f, 9.4f), ("berlin", 52.5f, 13.4f, 5.6f) };
        foreach (var (name, latitude, longitude, distance) in views)
        {
            game.VerificationFocusMap(latitude, longitude, distance);
            await Wait(4.0);
            await Capture($"scenario-{id}-{name}");
        }
        game.Call("ToggleInterfaceHidden");
        foreach (var (name, latitude, longitude, distance) in views)
        {
            game.VerificationFocusMap(latitude, longitude, distance);
            await Wait(4.0);
            await Capture($"scenario-{id}-{name}-map");
        }
        game.Call("ToggleInterfaceHidden");
        await Wait(1.0);

        var screens = System.Environment.GetEnvironmentVariable("DOF_TOUR_SCENARIO_SCREENS") is { Length: > 0 } asked ? asked : "State Affairs/Diplomacy";
        foreach (var screen in screens.Split(new[] { ',', '/' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            CloseTourScreens(game);
            await Wait(0.6);
            game.Call("OpenScreen", screen);
            await Wait(2.0);
            GD.Print($"TOUR_SCENARIO_SCREEN {screen} country={world.Player?.Tag}");
            await Capture($"scenario-{id}-screen-" + screen.Replace(' ', '-').ToLowerInvariant());
        }
        CloseTourScreens(game);
    }
}

public partial class DealOrForceGame
{
    /// <summary>The scenario window (Singleplayer), opened with scenario <paramref name="id"/> chosen.</summary>
    internal void VerificationOpenScenarioLibrary(string id)
    {
        _authorScenarioId = id ?? "";
        OpenScenarioLibrary();
    }

    /// <summary>Scenario <paramref name="id"/> loaded as "Choose country on map" loads it, and the country picker opened on it.</summary>
    internal async Task<bool> VerificationLoadScenario(string id)
    {
        var entry = ScenarioLibrary.Discover(ScenarioRoots, Path.Combine(AuthorRoot, "scenarios"))
            .FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
        if (entry is null || _isLoading) return false;
        if (!await RebuildAuthoredScenarioWithLoading(entry)) return false;
        CloseAuthorWindow(restoreClock: false);
        OpenCountryPicker();
        return true;
    }

    /// <summary>The picker's "Begin as" button.</summary>
    internal void VerificationBeginPicked() => BeginPickedCampaign();
}
