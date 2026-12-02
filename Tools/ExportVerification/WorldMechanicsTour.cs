using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    internal void VerificationOpenCountryPicker() => OpenCountryPicker();
    internal void VerificationOpenPickerWorldDrawer() => SetPickerWorldFormatExpanded(true);
    internal void VerificationShowWorldMechanics() => ShowWorldMechanics();
    internal void VerificationShowMechanicsTab(string tab) => ShowMechanicsTab(tab);
    internal void VerificationHideWorldMechanics() => HideWorldMechanics();
    internal bool VerificationWorldMechanicsOpen => _mechanicsLayer is { Visible: true };
    internal MechanicPlan VerificationMechanicsPlan => _pickerMechanics;
    internal string VerificationPickerWorldSummary => _pickerWorldFormatSummary?.Text ?? "";
    internal void VerificationOpenScenarioLibrary() => OpenScenarioLibrary();
    internal string VerificationMechanicsAuthorRoot => AuthorRoot;
    internal MechanicPlan VerificationWorkshopMechanics => _workshopMechanics;
    internal void VerificationCloseWorkshop() => CloseAuthorWindow();
}

public partial class ExportVerification
{
    /// <summary>
    /// DOF_TOUR_EDITOR=mechanics: the World mechanics window over the picker - its ready sets, a group with a switch
    /// that leaves four others without what they need, the ancient world chosen - then the world built again without
    /// international organizations when the window closes, and the campaign beginning with those mechanics.
    /// </summary>
    private async Task TourWorldMechanics(DealOrForceGame game)
    {
        game.VerificationOpenCountryPicker();
        await Wait(2.0);
        game.VerificationShowWorldMechanics();
        await Wait(1.0);
        Check(game.VerificationWorldMechanicsOpen, "the world mechanics window opens over the picker");
        await Capture("mechanics-sets");

        var plan = game.VerificationMechanicsPlan;
        game.VerificationShowMechanicsTab("armed_forces");
        await Wait(.5);
        var toggle = game.FindChild("MechanicToggle_long_range_forces", true, false) as Button;
        Check(toggle is not null, "each mechanic has its own switch");
        toggle?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.5);
        Check(plan.Problems(game.VerificationWorld).Count == 4, "long-range forces off names the four kinds left without them");
        await Capture("mechanics-armed-forces");

        game.VerificationShowMechanicsTab("__sets");
        await Wait(.3);
        (game.FindChild("MechanicSet_ancient_world", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.5);
        Check(plan.Matching(game.VerificationWorld)?.Id == "ancient_world", "the ancient world is lit once chosen");
        await Capture("mechanics-ancient");
        Check(!(game.FindChild("WorldMechanicsSaveMod", true, false) as Button)?.Visible ?? true,
            "a player choosing mechanics for a campaign is not offered to write them into a mod");

        var organizationsBefore = game.VerificationWorld.Organizations.Count;
        game.VerificationHideWorldMechanics();
        await Wait(1.0);
        for (var i = 0; i < 120 && game.VerificationLoading; i++) await Wait(.5);
        await Wait(1.0);
        var world = game.VerificationWorld;
        Check(organizationsBefore > 0 && world.Organizations.Count == 0 && !world.FeatureEnabled("organizations"),
            $"closing the window built the world again without international organizations ({organizationsBefore} before)");
        game.VerificationOpenPickerWorldDrawer();
        await Wait(.5);
        Check(game.VerificationPickerWorldSummary.Length > 0, "the picker's world line names the chosen set: " + game.VerificationPickerWorldSummary);
        await Capture("mechanics-picker");

        // Opened from the workshop it stands over the workshop, and closing it leaves the workshop and the world as they were.
        game.VerificationOpenScenarioLibrary();
        await Wait(1.5);
        (game.FindChild("OpenWorldMechanics", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(1.0);
        Check(game.VerificationWorldMechanicsOpen, "the workshop opens the world mechanics window over itself");
        Check(game.VerificationWorkshopMechanics.IsEmpty, "the author's changes start apart from the player's choice");

        // The author's side: a set chosen here and made the mod's own, so its players start with it.
        game.VerificationShowMechanicsTab("__sets");
        await Wait(.3);
        (game.FindChild("MechanicSet_no_bomb", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.3);
        (game.FindChild("WorldMechanicsSaveMod", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.5);
        var written = System.IO.Path.Combine(game.VerificationMechanicsAuthorRoot, MechanicDefaults.ModFile);
        var text = System.IO.File.Exists(written) ? System.IO.File.ReadAllText(written) : "";
        Check(text.Contains("\"Features\"") && text.Contains("\"defcon\": false") && text.Contains("\"nuclear_strikes\": false") &&
              !text.Contains("\"aviation\""),
            "saving to my mod writes the author's set, and only it, into the mod's defines: " + written);
        Check(plan.Matching(game.VerificationWorld)?.Id == "ancient_world", "the player's choice for the campaign is untouched by the author's");
        await Capture("mechanics-over-workshop");
        var worldBefore = game.VerificationWorld;
        game.VerificationHideWorldMechanics();
        await Wait(1.0);
        Check(!game.VerificationWorldMechanicsOpen && ReferenceEquals(worldBefore, game.VerificationWorld),
            "closing it over the workshop builds no world");
        game.VerificationCloseWorkshop();
        await Wait(1.0);

        game.VerificationBeginObserving();
        await Wait(1.5);
        world = game.VerificationWorld;
        Check(!world.FeatureEnabled("aviation") && !MechanicCatalogue.IsOn(world, "public_debt") && !world.Defines.ParliamentEnabled &&
              world.FeatureEnabled("navy"),
            "the campaign begins with the ancient world's mechanics and keeps the rest");
        GD.Print($"TOUR_WORLD_MECHANICS organizations_before={organizationsBefore} changed={plan.Choices.Count} summary=\"{game.VerificationPickerWorldSummary}\"");
    }
}
