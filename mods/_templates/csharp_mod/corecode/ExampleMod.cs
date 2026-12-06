using DealOrForce.Modding;
using DealOrForce.Simulation;

namespace ExampleCSharpMod;

public sealed class ExampleMod : IGlobalityMod
{
    private bool _reportedPass;
    // OnLoad runs for every world: a new game, a loaded save, a joined network game.
    // Replacements and windows belong to one world, so they are registered here and made again for the next.
    public void OnLoad(ModContext context)
    {
        context.Log("Example corecode mod loaded");
        // A real supported core replacement. Here we preserve the built-in work;
        // omitting original() would replace it, not run a second construction loop.
        context.ReplaceSimulationPass(SimulationPass.Construction, (_, original) =>
        {
            original();
            if (!_reportedPass) { context.Log("Construction pass forwarded once"); _reportedPass = true; }
        });
        // Since 0.9.4.3 eight more passes can be decorated or replaced (economy, research, events,
        // recruitment, military operations, the computer's statecraft, political mood, opinions).
        // This one lets the built-in economic day run, then counts it in the mod's saved state.
        context.ReplaceSimulationPass(SimulationPass.Economy, (_, original) =>
        {
            original();
            context.SetNumber("economy_days", context.GetNumber("economy_days") + 1);
        });
        // A window, declared in manifest.json under "panels". The mod says what it shows; the game draws it
        // in its own style (pause menu -> Mod windows). The builder reads the world; the button queues a command.
        context.RegisterPanel("overview", () => Overview(context), action => Press(context, action));
    }

    // A new world only: one-time setup goes here.
    public void OnCampaignCreated(ModContext context)
    {
        var korea = context.Nation("KOR");
        if (korea is not null)
            context.Log($"Campaign ready: {korea.Name}, {korea.Population:N0} people");
    }

    // A saved world: whatever OnCampaignCreated set up is in the save already.
    public void OnCampaignLoaded(ModContext context) =>
        context.Log($"Campaign loaded on {context.Date}");

    public void OnDayAdvanced(ModContext context)
    {
        if (context.Day % 30 != 0) return;
        // State kept in the campaign: saved with the world and back with a loaded save.
        context.SetNumber("months_watched", context.GetNumber("months_watched") + 1);
        var korea = context.Nation("KOR");
        if (korea is not null)
            korea.Stability = Math.Clamp(korea.Stability + 0.002f, 0f, 1f);
    }

    // What the window shows now. Called on the interface thread while the game holds a read of the world:
    // read here, do not write.
    private static ModPanel Overview(ModContext context)
    {
        var panel = new ModPanel
        {
            Title = "Example mod",
            Subtitle = "What this mod has counted, and one thing it can do."
        };
        panel.Section("This campaign")
            .Figure("Economic days seen", context.GetNumber("economy_days").ToString("N0"))
            .Figure("Months watched", context.GetNumber("months_watched").ToString("N0"));
        var player = context.Campaign?.Player;
        if (player is null) return panel.Text("Nobody is playing a country in this world.");
        panel.Section(player.Name)
            .Bar("Stability", player.Stability, player.Stability.ToString("P0"))
            .Figure("Treasury", $"${player.Treasury:N1} bn")
            .Text("The button asks the treasury to repay one billion of debt. The game checks it as the budget screen would.")
            .Button("Repay 1 bn of debt", "repay");
        return panel;
    }

    // A button's action. Queue a command; the game applies and checks it at its next command boundary.
    private static string Press(ModContext context, string action)
    {
        var player = context.Campaign?.Player;
        if (action != "repay" || player is null) return "";
        return context.ManageDebt(player.Tag, "repay", 1)
            ? "Repayment queued: the treasury pays it at the next command boundary."
            : "The treasury refused the repayment.";
    }
}
