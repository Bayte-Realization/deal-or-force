using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static partial class BenchChecks
{
    private static string CheckGovernanceSpacing(IEnumerable<GovernanceReport> changes)
    {
        var previous = new Dictionary<int, GovernanceReport>();
        foreach (var change in changes)
        {
            var nation = change.Nation;
            if (previous.TryGetValue(nation.Id, out var last) &&
                change.Day - last.Day < PoliticsCore.ChangeCooldownDays)
                return $"{nation.Tag} changed by {last.TransitionId} on day {last.Day} and {change.TransitionId} " +
                       $"on day {change.Day}, inside the {PoliticsCore.ChangeCooldownDays}-day cooldown";
            previous[nation.Id] = change;
        }
        return "";
    }

    [SimBenchReport("--governance-cooldown-only", SimBenchPhase.PreCampaign, Order = 556,
        Description = "Verify a political transition just before and exactly at its cooldown boundary")]
    internal static int RunGovernanceCooldown(SimBenchContext ctx) =>
        Check("government transitions respect their actual spacing", GovernanceCooldownBoundary());

    private static string GovernanceCooldownBoundary()
    {
        var world = Campaign.CreateBootstrap(883);
        var country = world.NationByTag("GBR");
        var coup = GovernanceEvents.All.FirstOrDefault(t => t.Id == "quiet_coup");
        if (country is null || coup is null) return "the 2024 fixture requires GBR and quiet_coup";
        world.ConfigureSinglePlayer(country.Id);
        world.Wars.Clear();
        country.Government = "parliamentary_republic";
        country.Stability = .05f;
        var before = (country.Government, country.Ideology);
        var cooldown = PoliticsCore.ChangeCooldownDays;
        var boundary = world.ElapsedDays - cooldown;

        // Vary only the date of the prior decision, so the same pressure and
        // cabinet meet both sides of the production eligibility check.
        country.PoliticsChangedDay = boundary + 1;
        if (GovernanceEvents.Eligible(world, country, coup) || GovernanceEvents.ApplyTransition(world, country, coup) ||
            (country.Government, country.Ideology) != before || GovernanceEvents.Recent(world).Any(r => r.Nation == country))
            return $"quiet_coup was allowed after just {cooldown - 1} days";
        country.PoliticsChangedDay = boundary;
        if (!GovernanceEvents.Eligible(world, country, coup) || !GovernanceEvents.ApplyTransition(world, country, coup) ||
            country.PoliticsChangedDay != world.ElapsedDays || country.Government != coup.Government)
            return $"quiet_coup failed at the exact {cooldown}-day boundary";

        var report = GovernanceEvents.Recent(world).SingleOrDefault(r => r.Nation == country);
        if (report is null || report.TransitionId != coup.Id || report.Day != world.ElapsedDays)
            return "the accepted transition did not record its cause and day";
        if (world.ChangePolitics(country.Id, before.Government, before.Ideology, out _) || country.Government != coup.Government)
            return "the player could immediately undo a transition during its cooldown";

        var prior = new GovernanceReport { Nation = country, Day = boundary, TransitionId = "prior" };
        if (CheckGovernanceSpacing(new[] { prior, report }).Length != 0)
            return "the log rejected a transition exactly at its cooldown";
        prior.Day++;
        if (CheckGovernanceSpacing(new[] { prior, report }).Length == 0)
            return "the log accepted a pair of transitions one day too close";
        Console.WriteLine($"  GBR: {coup.Id} blocked at {cooldown - 1}, allowed at {cooldown}, immediate reversal blocked.");
        return "";
    }
}
