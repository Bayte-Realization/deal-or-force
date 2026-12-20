using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static partial class BenchChecks
{
    [SimBenchReport("--cadence-only", SimBenchPhase.PreCampaign, Order = 551,
        Description = "Compare daily decisions and per-step work over 30 days at 24-hour and 1-hour steps")]
    internal static int RunCadence(SimBenchContext ctx) =>
        Check("each system runs on its own cadence", EverySystemRunsOnItsOwnCadence());

    [SimBenchReport("--governance-controls-only", SimBenchPhase.PreCampaign, Order = 552,
        Description = "Check protected and exposed player governments under the same political pressure")]
    internal static int RunGovernanceControls(SimBenchContext ctx) =>
        Check("player governments respect the weekly and crisis switches", PlayerGovernanceControls());

    [SimBenchReport("--governance-only", SimBenchPhase.PreCampaign, Order = 553,
        Description = "Check player protections and 15 years of real government transitions")]
    internal static int RunGovernance(SimBenchContext ctx) =>
        Check("government transitions have a cause and respect campaign options", GovernmentsChangeWithoutBeingTold());

    private static string PlayerGovernanceControls()
    {
        static Nation UnderPressure(Campaign world)
        {
            world.Wars.Clear();
            var n = world.NationByTag("GBR");
            if (n is null) return null;
            world.ConfigureSinglePlayer(n.Id);
            n.Government = "parliamentary_republic";
            n.Stability = .05f;
            n.StandardOfLiving = .20f;
            foreach (var state in world.StatesOf(n)) state.Radicalism = 1f;
            n.CapitalStateMapIndex = world.StatesOf(n).First().MapIndex;
            n.DomesticCrisis.CoupPressure = .90f;
            n.DomesticCrisis.DaysAboveThreshold = world.Defines.CoupRequiredPressureDays - 1;
            return n;
        }

        var crisis = Campaign.CreateBootstrap(883);
        var exposed = UnderPressure(crisis);
        if (exposed is not { IsHuman: true } || !crisis.Defines.PoliticsStrikesPlayers ||
            !DomesticCrises.Read(crisis, exposed).CoupEligible)
            return "the exposed player fixture does not face an eligible coup";
        DomesticCrises.Tick(crisis);
        if (exposed.Government != "military_junta" || exposed.DomesticCrisis.LastOutcomeId != "quiet_coup" ||
            !GovernanceEvents.Recent(crisis).Any(r => r.Nation == exposed && r.TransitionId == "quiet_coup"))
            return "sustained pressure did not trigger the player's declared quiet_coup transition";

        // Find a weekly roll that will fire. The two reviews below use the very same
        // country, date and roll, so an ignored player switch cannot pass by chance.
        var seed = Enumerable.Range(1, 4096).FirstOrDefault(s =>
            Escalation.Roll(s, exposed.Id, GovernanceEvents.RollStream, 0, GovernanceEvents.ChanceSalt) < GovernanceEvents.Base);
        if (seed == 0) return "no positive weekly governance control found";
        var world = Campaign.CreateBootstrap(seed);
        var player = UnderPressure(world);
        if (player is not { IsHuman: true } || player.Id != exposed.Id ||
            !DomesticCrises.Read(world, player).CoupEligible)
            return "the protected player fixture did not start under the same threat";
        var before = (player.Government, player.Ideology);
        var pressure = player.DomesticCrisis.CoupPressure;
        world.Defines.PoliticsStrikesPlayers = false;
        world.SetFeature("domestic_crises", false);
        DomesticCrises.Tick(world);
        if ((player.Government, player.Ideology) != before || player.DomesticCrisis.CoupPressure != pressure ||
            GovernanceEvents.Recent(world).Any(r => r.Nation == player))
            return "disabled domestic crises changed the player's government or pressure";
        GovernanceEvents.Tick(world);
        if ((player.Government, player.Ideology) != before || GovernanceEvents.Recent(world).Any(r => r.Nation == player))
            return "a weekly transition overruled the player's protected government";

        world.Defines.PoliticsStrikesPlayers = true;
        GovernanceEvents.Tick(world);
        var report = GovernanceEvents.Recent(world).FirstOrDefault(r => r.Nation == player);
        if (report is null || (player.Government, player.Ideology) == before ||
            (report.NowGovernment, report.NowIdeology) != (player.Government, player.Ideology))
            return "the same weekly roll failed to change the exposed player's government";
        Console.WriteLine($"  governance controls: protected GBR unchanged, weekly seed {seed} triggered " +
                          $"{report.TransitionId}, sustained pressure triggered quiet_coup.");
        return "";
    }
}
