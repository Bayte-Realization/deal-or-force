using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce;

internal enum NuclearStrikeMode
{
    TacticalArmy = 0,
    StrategicRegion = 1
}

/// <summary>
/// Presentation targeting helper and consequence estimator for nuclear strike planning.
/// Every list, refusal and command goes through <see cref="NuclearPosture"/>: Targets, EligibleRegions,
/// EligibleArmies, Refusal/RefusalForTarget, ReadinessOf, EstimateInterceptShare and
/// <see cref="NuclearPostureCommand"/>'s explicit region / army / province / preemptive fields.
/// </summary>
internal static class NuclearTargetingHelper
{
    public sealed record CountryOption(Nation Nation, bool AtWar, bool HoldsDeterrent, bool PeacetimePreemptive);

    public sealed record RegionOption(
        ScenarioState Region,
        int RepresentativeProvinceId,
        long Population,
        float WarDamage,
        int EnemyArmyCount,
        int EnemyPersonnel,
        bool IsCapital,
        string DisplayLabel);

    public sealed record ArmyOption(
        Army Army,
        int ProvinceId,
        ScenarioState Region,
        int Personnel,
        float Divisions,
        float Strength,
        string DisplayLabel);

    public sealed record StrikePreview(
        bool CanExecute,
        string BlockedReason,
        float CostCredit,
        bool RequiresPreemptiveWar,
        string PreemptiveWarning,
        int EstimatedMilitaryCasualties,
        long EstimatedCivilianCasualties,
        string AbmDefenseNote,
        int EstimatedDefconAfter,
        string ConsequenceLine);

    public static bool IsAtWarWith(Campaign campaign, int a, int b)
    {
        if (campaign is null || a == b) return false;
        foreach (var w in Warfare.OpenWars(campaign))
            if (!w.Ended && w.Opposes(a, b)) return true;
        return false;
    }

    public static Nation ResolveRegionOwner(Campaign campaign, ScenarioState region)
    {
        if (campaign is null || region is null) return null;
        foreach (var nation in campaign.ActiveNations)
            if (nation.MapIndex == region.NationMapIndex && nation.Population > 0)
                return nation;
        return null;
    }

    public static ScenarioState ResolveProvinceRegion(Campaign campaign, int provinceId)
    {
        if (campaign?.ProvinceMap is null || provinceId <= 0 || provinceId > campaign.ProvinceMap.ProvinceCount)
            return null;
        var stateIdx = campaign.ProvinceMap.ProvinceToState[provinceId];
        return campaign.States.Find(s => s.MapIndex == stateIdx);
    }

    public static List<CountryOption> ListCandidateCountries(Campaign campaign, Nation player, bool includePeacetime)
    {
        var result = new List<CountryOption>();
        if (campaign is null || player is null) return result;

        // The simulation's own target list (war opponents incl. civil-war factions, plus every
        // living country when the peacetime opt-in is on); this only sorts and tags it.
        foreach (var candidate in NuclearPosture.Targets(campaign, player, includePeacetime))
        {
            if (candidate is null || candidate.Id == player.Id) continue;
            var atWar = IsAtWarWith(campaign, player.Id, candidate.Id);
            if (!atWar && (candidate.Population <= 0 || candidate.Movement is not null)) continue;
            result.Add(new CountryOption(candidate, AtWar: atWar,
                HoldsDeterrent: NuclearPosture.IsHolder(campaign, candidate), PeacetimePreemptive: !atWar));
        }

        result.Sort((a, b) =>
        {
            var warCmp = b.AtWar.CompareTo(a.AtWar);
            if (warCmp != 0) return warCmp;
            var popCmp = b.Nation.Population.CompareTo(a.Nation.Population);
            if (popCmp != 0) return popCmp;
            return string.Compare(a.Nation.DisplayName, b.Nation.DisplayName, StringComparison.OrdinalIgnoreCase);
        });
        return result;
    }

    public static List<RegionOption> ListTargetRegions(Campaign campaign, Nation target, NuclearStrikeMode mode,
        Nation striker = null, bool includePeacetime = false)
    {
        var result = new List<RegionOption>();
        if (campaign?.ProvinceMap is null || target is null) return result;

        // With a striker named, only the regions the simulation would accept (EligibleRegions) are listed.
        HashSet<int> eligible = null;
        if (striker is not null)
        {
            eligible = new HashSet<int>();
            foreach (var s in NuclearPosture.EligibleRegions(campaign, striker, includePeacetime)) eligible.Add(s.MapIndex);
        }

        var map = campaign.ProvinceMap;
        var regions = campaign.StatesOf(target);
        var armyByRegion = new Dictionary<int, (int Count, int Men, int FirstProv)>();
        foreach (var army in campaign.Armies)
        {
            if (army.NationId != target.Id || army.EmbarkedFleetId >= 0 || army.ProvinceId <= 0 || army.ProvinceId > map.ProvinceCount)
                continue;
            var sIdx = map.ProvinceToState[army.ProvinceId];
            var prev = armyByRegion.GetValueOrDefault(sIdx);
            armyByRegion[sIdx] = (prev.Count + 1, prev.Men + army.Personnel, prev.FirstProv > 0 ? prev.FirstProv : army.ProvinceId);
        }

        // Pre-scan representative land province per state map index.
        var repProvByState = new Dictionary<int, int>(regions.Length);
        if (target.CapitalProvinceId > 0 && target.CapitalProvinceId <= map.ProvinceCount &&
            map.ProvinceToNation[target.CapitalProvinceId] == target.MapIndex && !map.IsWater(target.CapitalProvinceId))
        {
            repProvByState[map.ProvinceToState[target.CapitalProvinceId]] = target.CapitalProvinceId;
        }
        for (var p = 1; p <= map.ProvinceCount; p++)
        {
            if (map.ProvinceToNation[p] != target.MapIndex || map.IsWater(p)) continue;
            var sIdx = map.ProvinceToState[p];
            if (!repProvByState.ContainsKey(sIdx)) repProvByState[sIdx] = p;
        }

        foreach (var region in regions)
        {
            if (region is null) continue;
            if (eligible is not null && !eligible.Contains(region.MapIndex)) continue;
            var info = armyByRegion.GetValueOrDefault(region.MapIndex);
            var prov = info.FirstProv > 0 ? info.FirstProv : repProvByState.GetValueOrDefault(region.MapIndex, 0);
            if (prov <= 0) continue;
            var isCapital = region.MapIndex == target.CapitalStateMapIndex;
            var capTag = isCapital ? " [" + Loc.Get("Capital") + "]" : "";
            var label = mode == NuclearStrikeMode.StrategicRegion
                ? Loc.Format("ui.nuc.region_opt.strategic_fmt", region.DisplayName + capTag, Fmt.People(region.Population), info.Count)
                : Loc.Format("ui.nuc.region_opt.tactical_fmt", region.DisplayName + capTag, info.Count, Fmt.People(info.Men));
            result.Add(new RegionOption(region, prov, region.Population, region.WarDamage, info.Count, info.Men, isCapital, label));
        }

        result.Sort((a, b) =>
        {
            if (mode == NuclearStrikeMode.TacticalArmy)
            {
                var menCmp = b.EnemyPersonnel.CompareTo(a.EnemyPersonnel);
                if (menCmp != 0) return menCmp;
            }
            var capCmp = b.IsCapital.CompareTo(a.IsCapital);
            if (capCmp != 0) return capCmp;
            return b.Population.CompareTo(a.Population);
        });
        return result;
    }

    public static List<ArmyOption> ListTargetArmies(Campaign campaign, Nation target, ScenarioState regionFilter = null,
        Nation striker = null, bool includePeacetime = false)
    {
        var result = new List<ArmyOption>();
        if (campaign?.ProvinceMap is null || target is null) return result;
        var map = campaign.ProvinceMap;
        var statesByIndex = new Dictionary<int, ScenarioState>(campaign.States.Count);
        foreach (var s in campaign.States) statesByIndex.TryAdd(s.MapIndex, s);

        // With a striker named, only the formations the simulation would accept (EligibleArmies) are listed.
        HashSet<int> eligible = null;
        if (striker is not null)
        {
            eligible = new HashSet<int>();
            foreach (var a in NuclearPosture.EligibleArmies(campaign, striker, includePeacetime)) eligible.Add(a.Id);
        }

        foreach (var army in campaign.Armies)
        {
            if (army.NationId != target.Id || army.EmbarkedFleetId >= 0 || army.Divisions < 0.05f ||
                army.ProvinceId <= 0 || army.ProvinceId > map.ProvinceCount)
                continue;
            if (eligible is not null && !eligible.Contains(army.Id)) continue;
            var region = statesByIndex.GetValueOrDefault(map.ProvinceToState[army.ProvinceId]);
            if (regionFilter is not null && region?.MapIndex != regionFilter.MapIndex) continue;
            var regionName = region?.DisplayName ?? Loc.Format("ui.nuc.prov_fmt", army.ProvinceId);
            var label = Loc.Format("ui.nuc.army_opt_fmt", army.Name, army.Divisions, Fmt.People(army.Personnel), regionName);
            result.Add(new ArmyOption(army, army.ProvinceId, region, army.Personnel, army.Divisions, army.Strength, label));
        }

        result.Sort((a, b) => b.Personnel.CompareTo(a.Personnel));
        return result;
    }

    public static StrikePreview EvaluatePreview(
        Campaign campaign,
        Nation player,
        Nation target,
        NuclearStrikeMode mode,
        ScenarioState targetRegion,
        Army targetArmy,
        int targetProvinceId,
        bool includePeacetime)
    {
        if (campaign is null || player is null)
            return new StrikePreview(false, Loc.Get("Unknown order."), 0f, false, "", 0, 0, "", 5, "");

        var strategic = mode == NuclearStrikeMode.StrategicRegion;
        var action = strategic ? "devastate" : "strike";
        var d = campaign.Defines;
        var cost = strategic ? d.NuclearDevastateCost : d.NuclearStrikeCost;

        if (target is null)
        {
            return new StrikePreview(
                false,
                Loc.Get("Choose a target country before reviewing the order."),
                cost,
                false,
                "",
                0,
                0,
                "",
                1,
                Loc.Get("There is no taking it back."));
        }

        var atWar = IsAtWarWith(campaign, player.Id, target.Id);
        var requiresWar = !atWar;
        var preemptiveWarning = "";
        if (requiresWar)
        {
            preemptiveWarning = NuclearPosture.IsHolder(campaign, target)
                ? Loc.Format("ui.nuc.preempt.warn_holder_fmt", target.DisplayName)
                : Loc.Format("ui.nuc.preempt.warn_fmt", target.DisplayName);
        }

        // The simulation's authoritative check of this exact order: region / army / province, warheads,
        // cooldowns, credit and the explicit preemptive-war confirmation (the peacetime opt-in).
        var baseRefusal = NuclearPosture.Refusal(campaign, player, action, target,
            targetRegion?.MapIndex ?? -1,
            targetArmy?.Id ?? -1,
            targetProvinceId > 0 ? targetProvinceId : -1,
            allowPreemptiveWar: includePeacetime);
        if (baseRefusal.Length == 0 && requiresWar && !includePeacetime)
            baseRefusal = Loc.Get("The selected country is not an opponent in an active interstate war.");

        var resolvedProvince = targetArmy?.ProvinceId > 0
            ? targetArmy.ProvinceId
            : targetProvinceId > 0
                ? targetProvinceId
                : strategic
                    ? NuclearPosture.CityTarget(campaign, player, out _, target)
                    : NuclearPosture.StrikeTarget(campaign, player, out _, target);

        var resolvedRegion = targetRegion ?? ResolveProvinceRegion(campaign, resolvedProvince);
        var milCasualties = EstimateMilitaryCasualties(campaign, target, resolvedProvince, strategic ? resolvedRegion : null);
        var civCasualties = strategic && resolvedRegion is not null
            ? (long)(resolvedRegion.Population * M.Clamp01(d.NuclearCityCasualties))
            : 0L;

        var abmNote = EstimateAbmNote(campaign, player, target, resolvedRegion, resolvedProvince, strategic);
        var consequence = BuildConsequenceSummary(campaign, player, target, strategic, requiresWar);
        var readiness = NuclearPosture.ReadinessOf(campaign, player);
        if (readiness.TacticalCap > 0 || readiness.StrategicCap > 0)
            consequence = Loc.Format("ui.nuc.readiness_fmt",
                readiness.Tactical, readiness.TacticalCap, readiness.TacticalCooldownLeft,
                readiness.Strategic, readiness.StrategicCap, readiness.StrategicCooldownLeft) + "\n" + consequence;

        return new StrikePreview(
            baseRefusal.Length == 0,
            baseRefusal,
            cost,
            requiresWar,
            preemptiveWarning,
            milCasualties,
            civCasualties,
            abmNote,
            1,
            consequence);
    }

    public static NuclearPostureCommand BuildStrikeCommand(
        int issuerId,
        Nation target,
        NuclearStrikeMode mode,
        ScenarioState region,
        Army army,
        int provinceId,
        bool allowPreemptiveWar)
    {
        // The command carries the exact aimpoint the player reviewed; the simulation re-validates it.
        return new NuclearPostureCommand
        {
            IssuerId = issuerId,
            Action = mode == NuclearStrikeMode.StrategicRegion ? "devastate" : "strike",
            TargetId = target.Id,
            TargetStateMapIndex = region?.MapIndex ?? -1,
            TargetArmyId = mode == NuclearStrikeMode.TacticalArmy ? army?.Id ?? -1 : -1,
            TargetProvinceId = provinceId > 0 ? provinceId : -1,
            AllowPreemptiveWar = allowPreemptiveWar
        };
    }

    private static int EstimateMilitaryCasualties(Campaign campaign, Nation target, int provinceId, ScenarioState fallbackRegion)
    {
        var lossShare = M.Clamp01(campaign.Defines.NuclearStrikeLoss);
        var total = 0;
        if (provinceId > 0)
        {
            foreach (var army in campaign.Armies)
            {
                if (army.NationId == target.Id && army.EmbarkedFleetId < 0 && army.ProvinceId == provinceId)
                    total += (int)MathF.Floor(army.Personnel * lossShare);
            }
        }
        if (total == 0 && fallbackRegion is not null && campaign.ProvinceMap is { } map)
        {
            foreach (var army in campaign.Armies)
            {
                if (army.NationId == target.Id && army.EmbarkedFleetId < 0 && army.ProvinceId > 0 &&
                    army.ProvinceId <= map.ProvinceCount && map.ProvinceToState[army.ProvinceId] == fallbackRegion.MapIndex)
                {
                    total += (int)MathF.Floor(army.Personnel * lossShare);
                }
            }
        }
        return total;
    }

    private static string EstimateAbmNote(Campaign campaign, Nation player, Nation target, ScenarioState region, int province, bool strategic)
    {
        var airDefUnits = 0;
        foreach (var f in campaign.SupportFormations)
        {
            if (f.NationId != target.Id || f.CutOff || f.DeployDaysLeft > 0 || f.Strength <= 0.1f) continue;
            if (!SupportTypeCatalog.TryGet(f.TypeId, out var def)) continue;
            if (def.Kind is SupportKind.AirDefence or SupportKind.Air)
            {
                if (region is null || f.StateMapIndex == region.MapIndex) airDefUnits++;
            }
        }
        // The same SAM / ABM screen arithmetic the strike applies, read without mutating anything.
        var share = NuclearPosture.EstimateInterceptShare(campaign, player, target, province, strategic);
        if (share >= 0.05f)
            return Loc.Format("ui.nuc.abm.intercept_fmt", (int)MathF.Round(share * 100f), airDefUnits);
        return airDefUnits > 0
            ? Loc.Format("ui.nuc.abm.active_fmt", airDefUnits)
            : Loc.Get("ui.nuc.abm.none");
    }

    private static string BuildConsequenceSummary(Campaign campaign, Nation player, Nation target, bool strategic, bool requiresWar)
    {
        var d = campaign.Defines;
        var isFirstUse = NuclearPosture.Avenging(campaign, player)?.Id != target.Id;
        var notoriety = (isFirstUse ? d.NuclearFirstUseNotoriety : 0f) + (strategic ? d.NuclearDevastationNotoriety : 0f);
        var lines = new List<string>(3)
        {
            Loc.Format("ui.nuc.conseq.defcon_fmt", d.NuclearShadowDays, notoriety, d.NuclearStrikeTension)
        };
        if (requiresWar)
            lines.Add(Loc.Format("ui.nuc.conseq.preempt_war_fmt", target.DisplayName));
        if (NuclearPosture.IsHolder(campaign, target))
            lines.Add(Loc.Format("ui.nuc.conseq.retaliation_fmt", target.DisplayName));
        return string.Join("\n", lines);
    }
}
