// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class LandArrangementSystem
{
    /// <summary>The owner's strength with the allies and guarantors who would stand by it.</summary>
    internal static float OwnerSide(Campaign c, Nation owner, Nation holder)
    {
        var strength = AiStatecraft.StrengthOf(c, owner);
        foreach (var other in c.Nations)
        {
            if (other.Id == owner.Id || other.Id == holder.Id || other.Movement is not null) continue;
            var tie = CampaignDiplomacy.Peek(c, other.Id, owner.Id);
            if (tie is null) continue;
            if (tie.Stance == DiplomaticStance.Allied || tie.GuaranteedBy(other.Id)) strength += AiStatecraft.StrengthOf(c, other) * 0.5f;
        }
        return strength;
    }

    private static IEnumerable<int> AiMonthStages(Campaign c)
    {
        var defines = c.Defines;
        // A referendum may remove its own presence or create a new country.
        var presences = c.LandArrangements.FindAll(static a => a.Kind == Presence);
        for (var i = 0; i < presences.Count; i++)
        {
            if (i > 0) yield return 0;
            ReviewPresence(c, defines, presences[i]);
        }

        yield return 0;
        // Count searches, including those that found no target.
        var budget = 0;
        for (var i = 0; i < c.Nations.Count; i++)
        {
            if (!ConsiderDeployment(c, defines, c.Nations[i])) continue;
            if (++budget >= 4) { budget = 0; yield return 0; }
        }

        yield return 0;
        var powers = LeadingPowers(c);
        for (var i = 0; i < powers.Count; i++)
        {
            if (i > 0) yield return 0;
            ConsiderBase(c, defines, powers[i].Nation);
        }
    }

    private static void ConsiderBase(Campaign c, Defines defines, Nation power)
    {
        if (c.IsHumanControlled(power) || c.Random.NextFloat() >= defines.AiLeaseRequestChance) return;
        var region = AiBaseTarget(c, power);
        if (region is not null) RequestLease(c, power, region, defines.LeaseDefaultYears, "naval_base", out _);
    }

    private static void ReviewPresence(Campaign c, Defines defines, LandArrangement presence)
    {
        var owner = c.NationById(presence.OwnerId);
        var holder = c.NationById(presence.HolderId);
        if (owner is null || holder is null) return;

        // Only a declared war preempts the holder's decision this month.
        if (TryReconquest(c, defines, presence, owner, holder))
        {
            Fought++;
            return;
        }
        if (c.IsHumanControlled(holder) || ReferendumRefusal(c, holder, presence).Length != 0) return;
        if (c.Random.NextFloat() < defines.AiPresenceReferendumChance)
        {
            var kin = AverageKinShare(c, holder, presence);
            if (kin >= defines.PresenceReferendumKinShare || !ProclaimRepublic(c, holder, presence, out _))
                HoldReferendum(c, holder, presence, out _);
        }
    }

    private static bool TryReconquest(Campaign c, Defines defines, LandArrangement presence, Nation owner, Nation holder)
    {
        if (c.IsHumanControlled(owner)) return false;
        return c.Random.NextFloat() < defines.AiPresenceWarChance &&
            OwnerSide(c, owner, holder) >= AiStatecraft.StrengthOf(c, holder) * defines.AiPresenceWarRatio &&
            CampaignDiplomacy.DeclareWar(c, owner.Id, holder.Id, presence.Regions[0], "reconquest") is not null;
    }

    private static float AverageKinShare(Campaign c, Nation holder, LandArrangement presence)
    {
        var ours = WarAims.Cultures(holder);
        var sum = 0f;
        var count = 0;
        foreach (var region in presence.Regions)
        {
            var state = c.StateByMapIndex(region);
            if (state is null) continue;
            sum += WarAims.CultureShare(state, ours);
            count++;
        }
        return count > 0 ? sum / count : 0f;
    }

    private static bool ConsiderDeployment(Campaign c, Defines defines, Nation holder)
    {
        if (c.IsHumanControlled(holder) || holder.Movement is not null || c.StatesOf(holder).Length == 0) return false;
        if (c.Random.NextFloat() >= defines.AiPresenceChance) return false;
        var target = AiPresenceTarget(c, holder);
        if (target is not null) SendTroops(c, holder, target, out _);
        return true;
    }

    // Rank once, including human powers. Each country is assessed once in campaign order.
    private static List<(Nation Nation, float Strength)> LeadingPowers(Campaign c)
    {
        const int limit = 8;
        var powers = new List<(Nation Nation, float Strength)>(limit);
        for (var i = 0; i < c.Nations.Count; i++)
        {
            var nation = c.Nations[i];
            if (nation.Movement is not null || c.StatesOf(nation).Length == 0) continue;
            var strength = AiStatecraft.StrengthOf(c, nation);
            var position = powers.Count;
            while (position > 0 && Outranks(nation, strength, powers[position - 1])) position--;
            if (position == limit) continue;
            if (powers.Count == limit) powers.RemoveAt(limit - 1);
            powers.Insert(position, (nation, strength));
        }
        return powers;
    }

    private static bool Outranks(Nation nation, float strength, (Nation Nation, float Strength) other) =>
        strength > other.Strength || (strength == other.Strength && nation.Id < other.Nation.Id);

    private static ScenarioState AiPresenceTarget(Campaign c, Nation holder)
    {
        var defines = c.Defines;
        if (AiStatecraft.Restraint(c, holder) > defines.AiPresenceRestraintMax)
        {
            Pass("restrained");
            return null;
        }
        var own = AiStatecraft.StrengthOf(c, holder);
        ScenarioState best = null;
        var bestScore = 0f;
        var ours = WarAims.Cultures(holder);
        foreach (var mine in c.StatesOf(holder))
            foreach (var index in TerritorialCoherence.AdjacentRegions(c, mine.MapIndex))
            {
                var region = c.StateByMapIndex(index);
                if (region is null || region.NationMapIndex == holder.MapIndex) continue;
                var score = PresenceScore(c, holder, region, ours, own);
                if (score is null || score.Value <= bestScore) continue;
                bestScore = score.Value;
                best = region;
            }
        return best;
    }

    private static float? PresenceScore(Campaign c, Nation holder, ScenarioState region,
        IReadOnlySet<string> cultures, float own)
    {
        // The government needs a title or a clear local majority.
        var kin = WarAims.CultureShare(region, cultures);
        var title = TerritorialClaims.TitleOf(c, holder, region);
        if (title == TerritorialTitle.None && kin < c.Defines.AiPresenceKinMajority) return null;
        var owner = c.NationByMapIndex(region.NationMapIndex);
        if (owner is null || !CanChallenge(c, holder, owner, region, own)) return null;

        Pass("candidate");
        PassedPairs[$"{holder.Tag}>{owner.Tag}"] = $"candidate {region.Name} kin {kin:0.00} title {title}";
        var bonus = title switch
        {
            TerritorialTitle.Homeland => 0.5f,
            TerritorialTitle.Claim => 0.25f,
            _ => 0f
        };
        return (kin + bonus) * region.Population;
    }

    private static bool CanChallenge(Campaign c, Nation holder, Nation owner, ScenarioState region, float own)
    {
        var refusal = PresenceRefusal(c, holder, region);
        if (refusal.Length > 0)
        {
            Pass("refused");
            PassedPairs[$"{holder.Tag}>{owner.Tag}"] = refusal;
            return false;
        }
        var side = OwnerSide(c, owner, holder);
        var troubled = owner.Stability < 0.4f && side < own;
        if (side >= own * c.Defines.AiPresenceDeterrence && !troubled)
        {
            Pass("deterred");
            PassedPairs[$"{holder.Tag}>{owner.Tag}"] = $"ratio {side / MathF.Max(0.01f, own):0.00}";
            return false;
        }
        return true;
    }

    private static ScenarioState AiBaseTarget(Campaign c, Nation power)
    {
        ScenarioState best = null;
        var bestOpinion = c.Defines.LeaseOpinionNeeded;
        foreach (var host in c.Nations)
        {
            if (host.Id == power.Id || host.Movement is not null || host.Population > 20_000_000) continue;
            var tie = CampaignDiplomacy.Peek(c, power.Id, host.Id);
            if (tie is null || tie.Opinion < bestOpinion || HasArrangementBetween(c, power.Id, host.Id)) continue;
            var port = SmallestAvailablePort(c, host);
            if (port is null) continue;
            bestOpinion = tie.Opinion;
            best = port;
        }
        return best;
    }

    private static ScenarioState SmallestAvailablePort(Campaign c, Nation host)
    {
        ScenarioState port = null;
        foreach (var region in c.StatesOf(host))
        {
            if (region.MapIndex == host.CapitalStateMapIndex) continue;
            if (region.Buildings.GetValueOrDefault(BuildingKind.Port) <= 0) continue;
            if (Covering(c, region.MapIndex) is not null) continue;
            if (port is null || PreferPort(region, port)) port = region;
        }
        return port;
    }

    private static bool PreferPort(ScenarioState candidate, ScenarioState current) =>
        candidate.Population < current.Population ||
        (candidate.Population == current.Population && candidate.MapIndex < current.MapIndex);

    private static bool HasArrangementBetween(Campaign c, int holderId, int ownerId)
    {
        for (var i = 0; i < c.LandArrangements.Count; i++)
        {
            var a = c.LandArrangements[i];
            if (a.HolderId == holderId && a.OwnerId == ownerId) return true;
        }
        return false;
    }
}
