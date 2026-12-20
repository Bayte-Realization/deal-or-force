using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static partial class BenchChecks
{
    [SimBenchReport("--assimilation-controls-only", SimBenchPhase.PreCampaign, Order = 554,
        Description = "Isolate assimilation and minority grievances on an actual territorial split")]
    internal static int RunAssimilationControls(SimBenchContext ctx) =>
        Check("minority assimilation responds to its rate and local culture", CheckAnnexedMinorities(fullCampaign: false));

    [SimBenchReport("--assimilation-only", SimBenchPhase.PreCampaign, Order = 555,
        Description = "Track a newly annexed mixed region under the same owner for 400 campaign days")]
    internal static int RunAssimilation(SimBenchContext ctx) =>
        Check("a moved border leaves a national minority behind", CheckAnnexedMinorities(fullCampaign: true));

    private static string CheckAnnexedMinorities(bool fullCampaign)
    {
        // A reproducible transfer between neighbours. The mixed population comes
        // from 2024 history. The transfer is staged exclusively for this test.
        var world = Campaign.CreateBootstrap(20260830);
        if (!AttachMap(world)) return "the minority check needs a province map";
        var source = Movements.StateById(world, "ro_ar");
        var donor = world.NationByTag("ROU");
        var owner = world.NationByTag("HUN");
        if (source is null || donor is null || owner is null || source.NationMapIndex != donor.MapIndex)
            return "the 2024 Arad fixture needs a Romanian region and Hungary";
        var map = world.ProvinceMap;
        var provinces = map.ProvincesOfState(source.MapIndex).ToArray();
        Array.Sort(provinces);
        if (provinces.Length < 2 || provinces.Any(p => map.ProvinceToNation[p] != donor.MapIndex))
            return "Arad needs at least two provinces under one owner";

        var originalPopulation = source.Population;
        var originalCultures = EconomySystem.Cultures(source);
        var handed = provinces.Take(provinces.Length / 2).ToArray();
        var created = StatePartition.Annex(world, handed, owner, asConquest: true);
        if (created.Count != 1 || source.NationMapIndex != donor.MapIndex ||
            created[0].NationMapIndex != owner.MapIndex || created[0].ParentMapIndex != source.MapIndex ||
            handed.Any(p => map.ProvinceToState[p] != created[0].MapIndex || map.ProvinceToNation[p] != owner.MapIndex))
            return "the treaty did not split Arad between the two owners";
        var piece = created[0];
        var peoples = EconomySystem.Cultures(piece);
        var combined = peoples.Concat(EconomySystem.Cultures(source)).GroupBy(p => p.Culture)
            .ToDictionary(group => group.Key, group => group.Sum(p => p.Size));
        if (piece.Population <= 0 || piece.Population + source.Population != originalPopulation ||
            combined.Count != originalCultures.Count || originalCultures.Any(p => combined.GetValueOrDefault(p.Culture) != p.Size))
            return "partition lost residents or changed their cultures on the day of transfer";
        var primary = DemographyCatalog.PrimaryCulture(owner.Tag);
        var present = peoples.FirstOrDefault(p => p.Culture == primary).Size;
        var foreign = EconomySystem.ForeignShare(piece, owner.Tag);
        var radicalism = piece.Radicalism;
        if (foreign < 0.5f || present < piece.Population * world.Defines.DemographyAssimilationNationalShare ||
            !DemographyCatalog.IsPrimary(donor.Tag, peoples[0].Culture))
            return $"Arad needs the donor's majority and a local {primary} community, got {foreign:P4} foreign and {present:N0} {primary}";
        if (!fullCampaign) return CheckMinorityControls(world, owner, piece, foreign, primary, present);

        world.IsPaused = false;
        for (var day = 1; day <= 400; day++)
        {
            world.TickDay();
            if (world.ElapsedDays != day || !string.IsNullOrEmpty(world.SimulationFault))
                return $"minority check stopped at day {world.ElapsedDays}: {world.SimulationFault}";
            if (!ReferenceEquals(world.StateByMapIndex(piece.MapIndex), piece) ||
                piece.NationMapIndex != owner.MapIndex || piece.Population <= 0 ||
                handed.Any(p => map.ProvinceToState[p] != piece.MapIndex || map.ProvinceToNation[p] != owner.MapIndex))
                return $"day {day}: the study region changed hands, split or disappeared";
        }
        var after = EconomySystem.ForeignShare(piece, owner.Tag);
        var now = EconomySystem.Cultures(piece).FirstOrDefault(p => p.Culture == primary).Size;
        Console.WriteLine($"  {piece.Id} 400 days under {owner.Tag}: foreign {foreign:P5} -> {after:P5}, " +
                          $"{primary} {present:N0} -> {now:N0}, radicalism {radicalism:P4} -> {piece.Radicalism:P4}");
        if (!(after < foreign) || now <= present)
            return "the owner's local culture did not gain residents and share after 400 days";
        if (!(piece.Radicalism > radicalism)) return "the annexed district grew no more restive";
        return "";
    }

    private static string CheckMinorityControls(Campaign world, Nation owner, ScenarioState piece,
        float foreign, string primary, long present)
    {
        var d = world.Defines;
        var annual = d.DemographyAssimilationAnnual;
        var grievance = d.MinorityRadicalismPerWeek;
        if (annual <= 0 || grievance <= 0) return "the control requires both shipped effects to be active";
        var pressure = RadicalismCore.WeeklyChange(world, owner, piece, false, 0, 0);
        var residents = EconomySystem.Cultures(piece).Sum(p => p.Size);
        // Advance only the demographic review marker. Hold births, deaths and
        // migration at zero so a changing culture count measures assimilation.
        void Review(int day)
        {
            piece.LastHouseholdReviewDay = day;
            piece.ReviewBirths = piece.ReviewDeaths = piece.ReviewNetMigration = 0;
            DemographicCycle.Tick(world);
        }
        try
        {
            d.MinorityRadicalismPerWeek = 0;
            if (!(pressure > RadicalismCore.WeeklyChange(world, owner, piece, false, 0, 0)))
                return "minority pressure made no difference to weekly unrest";
            d.MinorityRadicalismPerWeek = grievance;
            d.DemographyAssimilationAnnual = 0;
            Review(0);
            if (piece.LastDemographyDay != 0 || EconomySystem.ForeignShare(piece, owner.Tag) != foreign ||
                EconomySystem.Cultures(piece).FirstOrDefault(p => p.Culture == primary).Size != present)
                return "the disabled assimilation control changed the local culture balance or skipped its review";
        }
        finally
        {
            d.MinorityRadicalismPerWeek = grievance;
            d.DemographyAssimilationAnnual = annual;
        }
        var interval = Math.Clamp(d.EconomyTickDays, 1, 365);
        for (var day = interval; day <= 400; day += interval) Review(day);
        var after = EconomySystem.Cultures(piece);
        var now = after.FirstOrDefault(p => p.Culture == primary).Size;
        if (after.Sum(p => p.Size) != residents || now <= present || !(EconomySystem.ForeignShare(piece, owner.Tag) < foreign))
            return "enabled assimilation must move residents towards the owner's culture without adding or losing people";
        Console.WriteLine($"  {piece.Id}: {400 / interval} isolated reviews, {primary} {present:N0} -> {now:N0}, " +
                          $"population groups total {residents:N0}, zero-rate control unchanged");
        return "";
    }
}
