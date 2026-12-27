// SPDX-License-Identifier: GPL-3.0-only
namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public float SwayTrustedPartnerOpinion { get; set; } = 40f;
}

public static partial class ForeignSway
{
    // Do not infer the contents of a clandestine operation. Stake and weekly
    // change are visible, but only a public, running programme may direct a reform.
    internal static PoliticalPolicy RecommendedLaw(Campaign c, Nation home)
    {
        if (home.SwayStakes is not { Count: > 0 } && home.Laws.Count == 0) return null;
        if (!ApplySwayLaws(c, home)) return null;
        if (WantsRegistry(c, home)) return PoliticalPolicyCatalog.Find(RegistryLaw);
        var current = DomesticPolicy(home);
        if (current is { Default: false }) return ReviewExpiry(c, home, current);
        if (home.SwayStakes is not { Count: > 0 } rows) return null;
        var strongest = 0f;
        PoliticalPolicy best = null;
        foreach (var row in rows)
        {
            var pair = CampaignDiplomacy.Peek(c, home.Id, row.Actor);
            if (!SustainedPressure(c, home, row, pair)) continue;
            if (!(AiStrategyCatalog.Of(c, home).SwayVigilance > 0f)) return null;
            foreach (var programme in ForeignSwayCatalog.Programmes)
            {
                if (!PublicChannel(row, programme) || !Holds(programme, pair)) continue;
                var law = ProtectionFor(c, home, programme.Reach);
                if (law == null) continue;
                float pressure = row.Stake * PreventableGrowth(home, row, programme, pair) * (1f - law.SwayGrowth);
                if (pressure <= strongest) continue;
                strongest = pressure;
                best = law;
            }
        }
        return best;
    }

    private static bool PublicChannel(SwayStake row, SwayProgramme programme) =>
        !programme.Covert && (row.Programmes & programme.Bit) != 0 && (programme.Timed || row.UnpaidWeeks == 0);

    private static bool SustainedPressure(Campaign c, Nation home, SwayStake row, DiplomaticRelation pair)
    {
        if (row.Programmes == 0 || row.WeeklyDelta <= 0f || row.Stake <= c.Defines.SwayWeightAt) return false;
        if (row.ProgrammesSinceDay < 0 || c.ElapsedDays - row.ProgrammesSinceDay < 28) return false;
        if (HostileVisitor(c, home, row.Actor)) return true;
        if (row.Stake < c.Defines.SwaySphereAt || (home.IsSubject && home.OverlordId == row.Actor)) return false;
        return pair is not { Stance: DiplomaticStance.Friendly or DiplomaticStance.Allied } &&
            (pair?.Opinion ?? 0f) < c.Defines.SwayTrustedPartnerOpinion;
    }

    // Compare the public flow at risk over a quarter. A programme about to end
    // is a poor reason to incur a lasting cut in credit or forgo army instruction.
    private static float PreventableGrowth(Nation home, SwayStake row, SwayProgramme p, DiplomaticRelation pair)
    {
        float rate = p.Growth;
        if (p.Timed)
        {
            rate *= System.MathF.Min(1f, row.InvestmentWeeksLeft / 13f);
            if (pair is { TradeAgreement: true }) rate *= p.TradeAgreementGrowth;
        }
        if (p.ArmyExperienceWeekly > 0f) rate *= .6f;
        if (p.BacksParty && FindParty(home, row.BackedPartyId)?.Role == PartyRole.Opposition) rate *= 1.5f;
        return rate;
    }

    private static PoliticalPolicy ProtectionFor(Campaign c, Nation home, string reach)
    {
        if (string.IsNullOrEmpty(reach)) return null;
        PoliticalPolicy best = null;
        foreach (var policy in PoliticalPolicyCatalog.AllLaws)
            if (policy.SwayReach == reach && policy.SwayGrowth < (best?.SwayGrowth ?? 1f) &&
                PoliticalPolicies.CanAdopt(c, home, policy, "", 0, false, out _)) best = policy;
        return best;
    }

    // A cabinet can free up its tax base or borrowing capacity once pressure
    // has passed. A currently effective law may itself have stopped the growth.
    private static PoliticalPolicy ReviewExpiry(Campaign c, Nation home, PoliticalPolicy current)
    {
        if (current.SwayReach.Length == 0) return null;
        if (!home.Laws.TryGetValue(current.SlotKey, out var adoption)) return null;
        if (c.ElapsedDays - adoption.AdoptedDay < 365) return null;
        if (home.SwayStakes is { } rows)
            foreach (var row in rows)
                foreach (var p in ForeignSwayCatalog.Programmes)
                    if (p.Reach == current.SwayReach && PublicChannel(row, p)) return null;
        return PoliticalPolicyCatalog.Baseline(current);
    }
}
