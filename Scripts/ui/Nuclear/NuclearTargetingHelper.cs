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
/// Reads existing simulation state cleanly and exposes // WAVE2_HOOK adapters ready for Track C's
/// TargetStateMapIndex / TargetArmyId / TargetProvinceId / AllowPreemptiveWar command extensions.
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

        // WAVE2_HOOK: NuclearPosture.Targets(campaign, player, includePeacetime) — replace explicit peacetime enumeration once Track C adds preemptive target support
        var warTargets = NuclearPosture.Targets(campaign, player);
        var warIds = new HashSet<int>();
        foreach (var enemy in warTargets)
        {
            if (enemy is null || enemy.Id == player.Id || enemy.Population <= 0) continue;
            warIds.Add(enemy.Id);
            result.Add(new CountryOption(enemy, AtWar: true, HoldsDeterrent: NuclearPosture.IsHolder(campaign, enemy), PeacetimePreemptive: false));
        }

        if (includePeacetime)
        {
            foreach (var candidate in campaign.ActiveNations)
            {
                if (candidate is null || candidate.Id == player.Id || candidate.Population <= 0 || candidate.Movement is not null)
                    continue;
                if (warIds.Contains(candidate.Id)) continue;
                result.Add(new CountryOption(candidate, AtWar: false, HoldsDeterrent: NuclearPosture.IsHolder(campaign, candidate), PeacetimePreemptive: true));
            }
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

    public static List<RegionOption> ListTargetRegions(Campaign campaign, Nation target, NuclearStrikeMode mode)
    {
        var result = new List<RegionOption>();
        if (campaign?.ProvinceMap is null || target is null) return result;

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

    public static List<ArmyOption> ListTargetArmies(Campaign campaign, Nation target, ScenarioState regionFilter = null)
    {
        var result = new List<ArmyOption>();
        if (campaign?.ProvinceMap is null || target is null) return result;
        var map = campaign.ProvinceMap;
        var statesByIndex = new Dictionary<int, ScenarioState>(campaign.States.Count);
        foreach (var s in campaign.States) statesByIndex.TryAdd(s.MapIndex, s);

        foreach (var army in campaign.Armies)
        {
            if (army.NationId != target.Id || army.EmbarkedFleetId >= 0 || army.Divisions < 0.05f ||
                army.ProvinceId <= 0 || army.ProvinceId > map.ProvinceCount)
                continue;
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

        // WAVE2_HOOK: NuclearPosture.Refusal(campaign, player, action, target, targetRegion?.MapIndex ?? -1, targetArmy?.Id ?? -1, includePeacetime) — swap once Track C extends NuclearPosture.Refusal for preemptive & specific target validation
        var baseRefusal = NuclearPosture.Refusal(campaign, player, action, target);
        if (requiresWar && includePeacetime && !NuclearPosture.Active(campaign))
            baseRefusal = Loc.Get("The nuclear alert is switched off in this campaign.");
        else if (requiresWar && includePeacetime && !NuclearPosture.IsHolder(campaign, player))
            baseRefusal = Loc.Get("Your country holds no nuclear deterrent.");
        else if (requiresWar && !includePeacetime && baseRefusal.Length == 0)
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

        var abmNote = EstimateAbmNote(campaign, target, resolvedRegion);
        var consequence = BuildConsequenceSummary(campaign, player, target, strategic, requiresWar);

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
        // WAVE2_HOOK: Track C expands NuclearPostureCommand with TargetStateMapIndex, TargetArmyId, TargetProvinceId, and AllowPreemptiveWar — add those init setters directly once merged
        return new NuclearPostureCommand
        {
            IssuerId = issuerId,
            Action = mode == NuclearStrikeMode.StrategicRegion ? "devastate" : "strike",
            TargetId = target.Id
            // TargetStateMapIndex = region?.MapIndex ?? -1,
            // TargetArmyId = army?.Id ?? -1,
            // TargetProvinceId = provinceId,
            // AllowPreemptiveWar = allowPreemptiveWar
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

    private static string EstimateAbmNote(Campaign campaign, Nation target, ScenarioState region)
    {
        // WAVE2_HOOK: Track C may expose dedicated ABM / strategic missile defense interception math on NuclearPosture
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
