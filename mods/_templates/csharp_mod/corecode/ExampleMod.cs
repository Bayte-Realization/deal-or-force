using DealOrForce.Modding;
using DealOrForce.Simulation;

namespace ExampleCSharpMod;

public sealed class ExampleMod : IGlobalityMod
{
    private bool _reportedPass;
    // OnLoad runs for every world: a new game, a loaded save, a joined network game.
    // Replacements belong to one world, so they are registered here and made again for the next.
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
}
