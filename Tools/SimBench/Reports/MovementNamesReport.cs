using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static class MovementNamesReport
{
    private static readonly string[] Tags =
        { "ABT", "ACH", "BRZ", "BSM", "EUS", "FLA", "GLC", "SCZ", "SRD", "SRW", "VNT", "WCP" };

    [SimBenchReport("--movement-names-only", SimBenchPhase.PostOpening, Order = 647,
        Description = "Check 2024 civic names across languages, independence and a subsequent reform")]
    public static int Run(SimBenchContext ctx)
    {
        var language = Loc.Language;
        try
        {
            return BenchChecks.Check("a civic movement keeps its own name until it governs land", Check(ctx.Campaign));
        }
        finally { Loc.Language = language; }
    }

    private static string Check(Campaign campaign)
    {
        var opening = CampaignFingerprint.Of(campaign);
        var movements = Tags.Select(tag => campaign.NationByTag(tag)).ToArray();
        var cache = new CountryNames.DisplayNameCache();
        var languages = Loc.Languages;
        foreach (var language in languages)
        {
            Loc.Language = language;
            cache.Prepare(movements.Length);
            for (var i = 0; i < movements.Length; i++)
            {
                var nation = movements[i];
                if (nation?.Movement is not { Landless: true, Dissolved: false } movement)
                    return $"missing opening movement {Tags[i]} (use a new 2024 campaign)";
                var title = Loc.TextIn(language, $"movement.{movement.Id}.name");
                var state = Loc.TextIn(language, $"country.{nation.Tag}.name");
                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(state) || title == state ||
                    nation.DisplayName != title || nation.MapName != title || cache.Get(nation, i) != title)
                    return $"{language}/{nation.Tag}: expected {title}, got {nation.DisplayName} (state {state})";
                if (language == Loc.DefaultLanguage && state != Movements.DefinitionOf(nation)?.StateName)
                    return $"geographical name of {nation.Tag} differs from its declared state";
            }
            if (CampaignFingerprint.Of(campaign) != opening)
                return $"reading names in {language} changed the 2024 opening fingerprint";
        }
        Console.WriteLine($"  {movements.Length} movements in {languages.Count} languages, opening fingerprint {opening}");

        Loc.Language = Loc.DefaultLanguage;
        var first = movements[0];
        var preview = new Nation { Tag = first.Tag, Name = first.Name, Government = first.Government,
            Movement = new MovementState { Id = first.Movement.Id } };
        cache.Prepare(1);
        var active = cache.Get(preview, 0);
        preview.Movement.Dissolved = true;
        if (cache.Get(preview, 0) == active) return "a dissolved movement kept its cached title";
        preview.Movement.Dissolved = false;
        if (cache.Get(preview, 0) != active) return "reactivation did not restore the title";
        preview.Movement.Landless = false;
        if (cache.Get(preview, 0) == active) return "acquiring land left the movement title cached";
        preview.Movement.Landless = true;
        preview.Movement.Id = "untranslated_mod_movement";
        if (cache.Get(preview, 0) != CountryNames.Resolve(preview, false)) return "missing movement key changed fallback";
        preview.Movement.Id = first.Movement.Id;
        preview.CustomName = "Local charter";
        if (cache.Get(preview, 0) != preview.CustomName) return "movement displaced a custom name";

        // Give a real homeland a clear mandate and the parent state's consent.
        // Use the ordinary ballot, territory transfer and graduation paths.
        foreach (var nation in movements)
        {
            var region = Movements.StateById(campaign, Movements.DefinitionOf(nation).Headquarters);
            var parent = Movements.HostOf(campaign, nation);
            if (region is null || parent is null) continue;
            var movement = nation.Movement;
            movement.Legitimacy = 1f;
            movement.Support[region.MapIndex] = 1f;
            movement.ReadyOnDay[CivilIndependence.ConsentKey(parent.Id)] = campaign.ElapsedDays + 30;
            if (CivilIndependence.ResidentSupport(nation, region) <=
                campaign.Defines.CivilReferendumMajority + campaign.Defines.CivilReferendumSwing ||
                CivilIndependence.Refusal(campaign, nation, region).Length != 0) continue;
            var oldName = nation.DisplayName;
            if (!CivilIndependence.Ratify(campaign, nation, region) || nation.Movement is not null ||
                campaign.StatesOf(nation).Length == 0 || nation.DisplayName == oldName)
                return $"{nation.Tag} did not become a named territorial state after the vote";
            var republic = nation.DisplayName;
            var error = PoliticsCore.SetRegime(campaign, nation, "constitutional_monarchy", null, RegimeCause.Reform);
            if (error.Length != 0) return error;
            foreach (var language in languages)
            {
                Loc.Language = language;
                var land = CountryNames.Of(nation.Tag);
                if (!nation.DisplayName.Contains(land, StringComparison.Ordinal) ||
                    nation.DisplayName == Loc.Get($"movement.{movement.Id}.name"))
                    return $"{language}/{nation.Tag} after reform: {nation.DisplayName}, expected {land}";
            }
            Loc.Language = Loc.DefaultLanguage;
            Console.WriteLine($"  {oldName} -> {republic} -> {nation.DisplayName}");
            return "";
        }
        return "no 2024 homeland could hold a decisive referendum";
    }
}
