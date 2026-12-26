using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>A limited pre-industrial frontier dispute cannot dissolve a state.</summary>
    public bool PreIndustrialBorderWarPreserveLastRegion { get; set; } = true;
    public float FrontierIndemnityCashLimit { get; set; } = 0.25f;

    /// <summary>Maximum relief from the nationwide cost of one local frontier dispute.</summary>
    public float FrontierStabilityRelief { get; set; }
}

/// <summary>Territorial limits and post-treaty force cleanup for <see cref="PeaceConference"/>.</summary>
internal static class PeaceAnnexation
{
    internal static bool LimitedFrontier(Campaign c, StrategicWar war) =>
        war is { Limited: true, CivilConflict: false, Justification: "border_war" } &&
        EstateCouncil.PreIndustrial(c) && c.Defines.PreIndustrialBorderWarPreserveLastRegion;

    // A flat modern minimum can exceed an early country's entire yearly output.
    // Preview and execution use the same price, reassessed at the time of signing.
    internal static float Indemnity(Campaign c, StrategicWar war, Nation payer, float share, float minimum = .10f)
    {
        if (payer is null) return 0f;
        var cash = System.MathF.Max(0f, payer.Treasury);
        if (!LimitedFrontier(c, war))
            return System.MathF.Min(cash, System.MathF.Max(minimum, payer.Gdp * share));
        var ceiling = cash * M.Clamp01(c.Defines.FrontierIndemnityCashLimit);
        return System.MathF.Min(ceiling, System.MathF.Max(0f, payer.Gdp * share));
    }

    // Apply after rounding and pocket cleanup. A single occupied province can otherwise
    // become the entire war goal, even when it is someone's only inhabited region.
    internal static bool KeepLastRegion(Campaign c, StrategicWar war, HashSet<int> transfers)
    {
        if (transfers.Count == 0 || !LimitedFrontier(c, war) || c.ProvinceMap is not { } map) return false;
        var owners = new HashSet<int>();
        foreach (var p in transfers)
            if (p > 0 && p <= map.ProvinceCount) owners.Add(map.ProvinceToNation[p]);

        var before = transfers.Count;
        foreach (var id in owners)
        {
            var owner = c.NationByMapIndex(id);
            if (owner is null || !war.Involves(owner.Id)) continue;
            ScenarioState reserve = null;
            var keepsLand = false;
            var keepsPeople = false;
            foreach (var region in c.StatesOf(owner))
            {
                var ceded = false;
                foreach (var p in map.ProvincesOfState(region.MapIndex))
                {
                    if (map.ProvinceToNation[p] != id || map.IsWater(p) || c.DestroyedProvinces.Contains(p)) continue;
                    if (transfers.Contains(p)) ceded = true;
                    else
                    {
                        keepsLand = true;
                        if (region.Population > 0) keepsPeople = true;
                    }
                }
                if (keepsPeople) break;
                if (ceded && (reserve is null || Priority(region).CompareTo(Priority(reserve)) > 0)) reserve = region;
            }
            if (keepsPeople || reserve is null || (keepsLand && reserve.Population <= 0)) continue;
            foreach (var p in map.ProvincesOfState(reserve.MapIndex))
                if (map.ProvinceToNation[p] == id) transfers.Remove(p);

            // A populated capital comes first, then the largest inhabited region.
            // Break ties independently of offer and scenario ordering.
            (bool, bool, long, int) Priority(ScenarioState s) =>
                (s.Population > 0, s.MapIndex == owner.CapitalStateMapIndex, s.Population, -s.MapIndex);
        }
        return transfers.Count != before;
    }

    /// <summary>
    /// Checks whether an AI-vs-AI peace demand should be blocked because an enemy insurgent
    /// still fights on without ground. Human proposers and collapsed/totally-occupied wars
    /// are never blocked by this refusal.
    /// </summary>
    public static string LastGroundFieldBlock(Campaign campaign, StrategicWar war, PeaceDemand rounded,
        bool forcePeace, Nation proposer)
    {
        if (proposer is { IsHuman: true }) return "";
        var topology = campaign.ProvinceMap;
        if (topology is null) return "";

        foreach (var memberId in war.EnemiesOf(rounded.ProposerId))
        {
            if (campaign.NationById(memberId) is { IsHuman: false } member &&
                Factions.FightsOnWithoutGround(campaign, member) &&
                rounded.Provinces.Any(province => topology.ProvinceToNation[province] == member.MapIndex) &&
                !Enumerable.Range(1, topology.ProvinceCount).Any(province =>
                    topology.ProvinceToNation[province] == member.MapIndex && !rounded.Provinces.Contains(province)))
            {
                if (forcePeace || war.Collapsed != 0 || PeaceNegotiation.IsTotallyOccupiedInWar(campaign, war, member))
                    continue;
                return Loc.Get("They will not sign away the last of their ground while they still have an army in the field");
            }
        }
        return "";
    }

    /// <summary>
    /// Disbands stranded armies, fleets, sea lifts, support formations, orders, and army groups
    /// of any non-movement nation that lost its last owned province in a signed annexation.
    /// </summary>
    public static void DisbandFullyAnnexedForces(Campaign campaign, PeaceDemand demand, HashSet<ushort> cededOwners)
    {
        if (campaign is null || demand is null || demand.ReleaseRegions || cededOwners is null || cededOwners.Count == 0) return;
        var cleaned = 0;
        for (var ni = 0; ni < campaign.Nations.Count; ni++)
        {
            var nation = campaign.Nations[ni];
            if (!cededOwners.Contains((ushort)nation.MapIndex)) continue;
            // Settle this only after all exchanges in the treaty have been applied.
            if (SubjectSystem.EndAnnexedDependency(campaign, nation)) cleaned++;
            if (nation.Landless || nation.Movement is not null) continue;
            if (campaign.HasOwnedLand(nation)) continue;

            for (var ai = campaign.Armies.Count - 1; ai >= 0; ai--)
            {
                var army = campaign.Armies[ai];
                if (army.NationId != nation.Id) continue;
                WarLosses.Surrender(campaign, army);
                for (var fi = 0; fi < campaign.Fleets.Count; fi++)
                    campaign.Fleets[fi].Carried.Remove(army.Id);
                Attrition.Destroy(campaign, army, "destroyed: annexed in peace treaty");
                cleaned++;
            }
            cleaned += campaign.SeaLifts.RemoveAll(lift => lift.NationId == nation.Id);
            cleaned += campaign.Fleets.RemoveAll(fleet => fleet.NationId == nation.Id);
            cleaned += campaign.SupportFormations.RemoveAll(formation => formation.NationId == nation.Id);
            cleaned += campaign.SupportOrders.RemoveAll(order => order.NationId == nation.Id);
            cleaned += campaign.ArmyGroups.RemoveAll(group => group.NationId == nation.Id);
            cleaned += campaign.Recruitment.RemoveAll(order => order.NationId == nation.Id);
            if (nation.CapitalStateMapIndex != 0 || nation.CapitalProvinceId != 0 || nation.GovernmentSeatProvinceId != 0)
            {
                nation.CapitalStateMapIndex = 0;
                nation.CapitalProvinceId = 0;
                nation.GovernmentSeatProvinceId = 0;
                campaign.CapitalRevision++;
            }

            // Release subjects of a fully annexed overlord so they do not stay bound to a dead state.
            for (var si = 0; si < campaign.Nations.Count; si++)
            {
                var sub = campaign.Nations[si];
                if (sub.Id != nation.Id && sub.AnswersTo(nation.Id))
                {
                    // They may both have been taken in the same treaty. The ordering of
                    // the countries must not decide whether the subject remembers a favour.
                    if (!SubjectSystem.EndAnnexedDependency(campaign, sub))
                        SubjectSystem.Release(campaign, sub, broke: false);
                    cleaned++;
                }
            }

            // Remove stale drawn front lines owned by or anchored specifically on the annexed nation.
            for (var fl = campaign.FrontLines.Count - 1; fl >= 0; fl--)
            {
                var line = campaign.FrontLines[fl];
                if (line.NationId != nation.Id && line.BorderNationId != nation.Id) continue;
                var lineId = line.Id;
                for (var ai = 0; ai < campaign.Armies.Count; ai++)
                    if (campaign.Armies[ai].FrontLineId == lineId) campaign.Armies[ai].FrontLineId = -1;
                campaign.FrontLines.RemoveAt(fl);
                cleaned++;
            }

            // Clear dangling alliances, guarantees, and military access pointing at the annexed nation.
            foreach (var rel in campaign.Relations.Values)
            {
                if (rel.A != nation.Id && rel.B != nation.Id) continue;
                if (rel.Stance == DiplomaticStance.Allied) { rel.Stance = DiplomaticStance.Neutral; campaign.NoteAllianceChange(); cleaned++; }
                if (rel.GuaranteeByA || rel.GuaranteeByB) { rel.GuaranteeByA = rel.GuaranteeByB = false; campaign.NoteAllianceChange(); cleaned++; }
                if (rel.MilitaryAccessByA || rel.MilitaryAccessByB)
                {
                    rel.MilitaryAccessByA = rel.MilitaryAccessByB = false;
                    WarCoalition.InvalidateRoutes(campaign);
                    Warfare.InvalidateAccessRoutes(campaign);
                    cleaned++;
                }
            }

            // Close any other open war where the annexed nation was the sole belligerent on its side.
            var closedAnyWar = false;
            for (var wi = 0; wi < campaign.Wars.Count; wi++)
            {
                var other = campaign.Wars[wi];
                if (other.Ended || !other.Involves(nation.Id)) continue;
                var onAtt = other.IsAttacking(nation.Id);
                var ownSide = other.Side(onAtt).Where(id => id != nation.Id && campaign.NationById(id) is { } m && campaign.HasOwnedLand(m)).ToList();
                if (ownSide.Count == 0)
                {
                    other.Ended = true;
                    other.EndedDay = campaign.ElapsedDays;
                    other.LastNegotiation = "Enemy annexed";
                    foreach (var oppId in other.Side(!onAtt))
                    {
                        var r = CampaignDiplomacy.Peek(campaign, nation.Id, oppId);
                        if (r is { Stance: DiplomaticStance.AtWar }) r.Stance = DiplomaticStance.Neutral;
                    }
                    for (var bi = 0; bi < campaign.Battles.Count; bi++)
                        if (campaign.Battles[bi].WarId == other.Id && !campaign.Battles[bi].Ended)
                            Warfare.EndBattleWithoutVictory(campaign, campaign.Battles[bi], "Enemy annexed");
                    PostwarArmyOrders.AfterPeace(campaign, other.Side(true).Concat(other.Side(false)));
                    closedAnyWar = true;
                    cleaned++;
                }
                else
                {
                    other.AttackerAllies.Remove(nation.Id);
                    other.DefenderAllies.Remove(nation.Id);
                    if (other.AttackerId == nation.Id) other.AttackerId = ownSide[0];
                    if (other.DefenderId == nation.Id) other.DefenderId = ownSide[0];
                    closedAnyWar = true;
                    cleaned++;
                }
            }
            if (closedAnyWar) campaign.MarkWarsChanged();
        }
        if (cleaned > 0) campaign.MarkStrategicChange();
    }

    /// <summary>
    /// Offers separate peace from a totally occupied enemy ally to a human war leader while
    /// enforcing the separate-peace cooldown so declining does not re-spawn the modal daily.
    /// </summary>
    public static void OfferTotallyOccupiedSeparatePeace(Campaign c, StrategicWar war, Nation enemyLeader,
        Nation member, string cooldownKey, int cooldownDays)
    {
        if (member.DecisionAvailableDay.GetValueOrDefault(cooldownKey) > c.ElapsedDays) return;
        member.DecisionAvailableDay[cooldownKey] = c.ElapsedDays + System.Math.Max(30, cooldownDays);
        SeparatePeace.Offer(c, war, enemyLeader, member, SeparatePeaceTerms.Concede, fromMember: true);
    }
}
