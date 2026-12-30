using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// Who a war has killed, wounded and taken, and what becomes of the ones it took.
///
/// A war used to keep one number per side - shown as "dead", and made of everybody a battle
/// cost, the wounded included - and nothing else. What a pocket did to the men inside it was
/// in none of it. The strength a cut-off formation lost every day came off the formation and
/// out of the world without being counted anywhere, and when the pocket finally went, the
/// formation was removed with everybody still in it. So closing a pocket, the one manoeuvre
/// that ought to show in a war's butcher's bill, cost the side inside it nothing anybody could
/// see.
///
/// Now every man a war takes is one of three things, and the third is new:
///
///   killed     gone
///   wounded    most of them go back to their formation once treated (WoundedReturningShare)
///   captured   held by the other side, and sent home by an exchange or by the peace
///
/// The totals on the war keep their meaning - the war score and home support read them - so
/// what has changed there is only that a pocket now puts its losses in.
/// </summary>
public sealed partial class StrategicWar
{
    /// <summary>
    /// The war's losses once more, by the country that bore them. The side totals say what the
    /// war cost "the attackers"; a coalition war is fought by a dozen countries, and the one that
    /// sent an expedition and the one that lost its army are not the same line. A country that
    /// made a separate peace keeps its line. Empty for the part of a war that was fought before
    /// this record was kept (saves older than 16 November 2026).
    /// </summary>
    public readonly Dictionary<int, WarToll> Toll = new();
}

/// <summary>What one country has lost in one war, and which side it lost them on.</summary>
public sealed class WarToll
{
    public bool Attacking;
    public float Killed;
    public float Wounded;
    public float Captured;

    public float Total => Killed + Wounded + Captured;
}

public static class WarLosses
{
    /// <summary>
    /// Every country with losses in this war on one side, heaviest first, and what the side lost
    /// before losses were kept by country (zero in a war begun after 16 November 2026).
    /// </summary>
    public static (List<(int NationId, WarToll Toll)> Countries, float Unattributed) ByCountry(StrategicWar war, bool attacking)
    {
        var countries = new List<(int NationId, WarToll Toll)>();
        if (war is null) return (countries, 0f);
        var named = 0f;
        foreach (var (id, toll) in war.Toll)
        {
            if (toll.Attacking != attacking || toll.Total < 0.5f) continue;
            countries.Add((id, toll));
            named += toll.Total;
        }
        countries.Sort((left, right) =>
        {
            var byLoss = right.Toll.Total.CompareTo(left.Toll.Total);
            return byLoss != 0 ? byLoss : left.NationId.CompareTo(right.NationId);
        });
        var side = attacking ? war.AttackerLosses : war.DefenderLosses;
        return (countries, MathF.Max(0f, side - named));
    }

    /// <summary>Formations that surrendered whole, this process: a bench counter, not campaign state.</summary>
    public static int SurrenderedFormations;

    /// <summary>Put one side's losses on the war, broken down.</summary>
    public static void Record(StrategicWar war, int nationId, float killed, float wounded, float captured)
    {
        if (war is null) return;
        killed = MathF.Max(0f, killed);
        wounded = MathF.Max(0f, wounded);
        captured = MathF.Max(0f, captured);
        var total = killed + wounded + captured;
        if (total <= 0f) return;

        if (war.IsAttacking(nationId))
        {
            war.AttackerLosses += total;
            war.AttackerKilled += killed;
            war.AttackerWounded += wounded;
            war.AttackerCaptured += captured;
        }
        else
        {
            war.DefenderLosses += total;
            war.DefenderKilled += killed;
            war.DefenderWounded += wounded;
            war.DefenderCaptured += captured;
        }
        if (captured > 0f) war.Prisoners[nationId] = war.Prisoners.GetValueOrDefault(nationId) + captured;

        if (!war.Toll.TryGetValue(nationId, out var toll))
            war.Toll[nationId] = toll = new WarToll { Attacking = war.IsAttacking(nationId) };
        toll.Killed += killed;
        toll.Wounded += wounded;
        toll.Captured += captured;
    }

    /// <summary>
    /// Wounded who died because nobody could reach them. Already counted as losses, so the
    /// total does not move: they change column.
    /// </summary>
    public static void DiedOfWounds(StrategicWar war, int nationId, float men)
    {
        if (war is null || men <= 0f) return;
        if (war.IsAttacking(nationId))
        {
            men = MathF.Min(men, war.AttackerWounded);
            war.AttackerWounded -= men;
            war.AttackerKilled += men;
        }
        else
        {
            men = MathF.Min(men, war.DefenderWounded);
            war.DefenderWounded -= men;
            war.DefenderKilled += men;
        }
        if (war.Toll.TryGetValue(nationId, out var toll))
        {
            var own = MathF.Min(men, toll.Wounded);
            toll.Wounded -= own;
            toll.Killed += own;
        }
    }

    /// <summary>
    /// The war a formation is losing men in. The one it is posted to first; failing that the
    /// war against whoever holds the ground it is standing on, which for a pocket is the
    /// country that closed it; failing that any war its country is fighting.
    /// </summary>
    public static StrategicWar WarOf(Campaign campaign, Army army) =>
        campaign is null || army is null ? null : WarOf(campaign, army.NationId, army.AssignedWarId, army.ProvinceId);

    internal static StrategicWar WarOf(Campaign campaign, int nationId, int assignedWarId, int provinceId)
    {
        if (campaign is null) return null;
        StrategicWar fallback = null;
        var holder = -1;
        var controllers = campaign.ProvinceController;
        if (controllers is not null && provinceId > 0 && provinceId < controllers.Length)
        {
            var map = controllers[provinceId];
            if (map > 0 && campaign.NationByMapIndex(map) is { } holderNation)
                holder = holderNation.Id;
        }
        foreach (var war in Warfare.OpenWars(campaign))
        {
            if (war.Ended || !war.Involves(nationId)) continue;
            if (war.Id == assignedWarId) return war;
            if (holder >= 0 && war.Opposes(nationId, holder)) fallback = war;
            else fallback ??= war;
        }
        return fallback;
    }

    // Hunger can lower strength without touching the roll. A thin or understrength
    // formation can also have fewer people than its strength suggests.
    internal static float Present(Army army)
    {
        var establishment = army.MaxPersonnel > 0 ? army.MaxPersonnel : army.Divisions * MilitaryBootstrap.DivisionSize;
        return MathF.Max(0f, MathF.Min(army.Personnel, establishment * M.Clamp01(army.Strength)));
    }

    // Older wars have unattributed wounded. They can still be taken, while the
    // named wounded of other members of the coalition stay with their country.
    private static float CarriedWounded(StrategicWar war, Army army, bool attacking)
    {
        if (army.Recovering <= 0f) return 0f;
        double available = attacking ? war.AttackerWounded : war.DefenderWounded;
        foreach (var (id, toll) in war.Toll)
            if (id != army.NationId && toll.Attacking == attacking) available -= toll.Wounded;
        return MathF.Max(0f, MathF.Min(army.Recovering, (float)available));
    }

    /// <summary>
    /// A formation that surrenders: the pocket that has collapsed, or the formation beaten with
    /// nowhere to fall back to. A share die in the last of it and the rest are taken, together
    /// with the wounded it was carrying - who are already on the war's books as wounded, and so
    /// move from that column to this one rather than being counted twice.
    /// </summary>
    public static void Surrender(Campaign campaign, Army army)
    {
        var war = WarOf(campaign, army);
        if (war is null) return;
        SurrenderedFormations++;
        var defines = campaign.Defines;
        var standing = Present(army);
        var killed = standing * M.Clamp01(defines.SurrenderKilledShare);
        Record(war, army.NationId, killed, 0f, standing - killed);

        var attacking = war.IsAttacking(army.NationId);
        var carried = CarriedWounded(war, army, attacking);
        if (carried <= 0f) return;
        if (attacking)
        {
            war.AttackerWounded -= carried;
            war.AttackerCaptured += carried;
        }
        else
        {
            war.DefenderWounded -= carried;
            war.DefenderCaptured += carried;
        }
        if (war.Toll.TryGetValue(army.NationId, out var own))
        {
            var named = MathF.Min(own.Wounded, carried);
            own.Wounded -= named;
            own.Captured += named;
        }
        war.Prisoners[army.NationId] = war.Prisoners.GetValueOrDefault(army.NationId) + carried;
    }

    /// <summary>Men of one country the other side holds in this war.</summary>
    public static float HeldFrom(StrategicWar war, int nationId) =>
        war?.Prisoners.GetValueOrDefault(nationId) ?? 0f;

    /// <summary>
    /// Everybody still held in a war that is over goes home. Once a day, over wars from the first
    /// unsettled war onward rather than scanning hundreds of long-ended wars forever.
    /// </summary>
    public static void Repatriate(Campaign campaign)
    {
        if (campaign is null) return;
        var wars = campaign.Wars;
        var count = wars.Count;
        var head = count > 0 ? wars[0] : null;
        var tail = count > 0 ? wars[count - 1] : null;
        if (count < campaign._repatriatedWarPrefix ||
            !ReferenceEquals(campaign._repatriatedWarHead, head) ||
            (campaign._repatriatedWarCount > 0 && count == campaign._repatriatedWarCount &&
             !ReferenceEquals(campaign._repatriatedWarTail, tail)))
            campaign._repatriatedWarPrefix = 0;

        var prefix = campaign._repatriatedWarPrefix;
        var advancing = true;
        for (var i = prefix; i < count; i++)
        {
            var war = wars[i];
            if (war is null)
            {
                if (advancing) prefix = i + 1;
                continue;
            }
            if (!war.Ended)
            {
                advancing = false;
                continue;
            }
            if (war.Prisoners.Count > 0)
            {
                foreach (var pair in war.Prisoners)
                    Release(campaign, pair.Key, pair.Value, war, "peace");
                war.Prisoners.Clear();
            }
            if (advancing) prefix = i + 1;
        }
        campaign._repatriatedWarPrefix = prefix;
        campaign._repatriatedWarCount = count;
        campaign._repatriatedWarHead = head;
        campaign._repatriatedWarTail = tail;
    }

    /// <summary>
    /// One for one: as many of each side's men as the smaller of the two holds. Both governments
    /// get the same number back, which is why belligerents who will agree on nothing else still
    /// agree on this.
    /// </summary>
    public static float Exchange(Campaign campaign, StrategicWar war, int first, int second)
    {
        if (campaign is null || war is null || war.Ended || !war.Opposes(first, second)) return 0f;
        var men = MathF.Min(HeldFrom(war, first), HeldFrom(war, second));
        if (men < MathF.Max(1f, campaign.Defines.PrisonerExchangeMinimum)) return 0f;
        foreach (var side in new[] { first, second })
        {
            war.Prisoners[side] = HeldFrom(war, side) - men;
            if (war.Prisoners[side] < 1f) war.Prisoners.Remove(side);
            Release(campaign, side, men, war, "exchange");
        }
        war.LastPrisonerExchangeDay = campaign.ElapsedDays;
        return men;
    }

    /// <summary>Why an exchange cannot happen now, or empty when it can.</summary>
    public static string ExchangeRefusal(Campaign campaign, StrategicWar war, int first, int second)
    {
        if (war is null || war.Ended || !war.Opposes(first, second)) return "Only two sides of the same war can exchange prisoners.";
        var minimum = MathF.Max(1f, campaign.Defines.PrisonerExchangeMinimum);
        if (HeldFrom(war, first) < minimum) return "The enemy holds none of our men.";
        if (HeldFrom(war, second) < minimum) return "We hold none of theirs to offer.";
        var wait = war.LastPrisonerExchangeDay < 0 ? 0 :
            war.LastPrisonerExchangeDay + campaign.Defines.PrisonerExchangeIntervalDays - campaign.ElapsedDays;
        if (wait > 0) return Loc.Format("The last exchange was too recent; the next can be arranged in {0} day(s).", wait);
        return "";
    }

    private static void Release(Campaign campaign, int nationId, float men, StrategicWar war, string how)
    {
        if (men <= 0f) return;
        var nation = campaign.NationById(nationId);
        if (nation is null || nation.Population <= 0) return;
        var home = men * M.Clamp01(campaign.Defines.PrisonersRepatriatedShare);
        nation.ManpowerReserve += home;
        DiagnosticLogs.Write("simulation",
            $"PRISONERS_RELEASED war={war.Id} nation={nation.Tag} held={DiagnosticLogs.N(men)} home={DiagnosticLogs.N(home)} by={how}");
    }
}

/// <summary>
/// Offer the other side a prisoner exchange. One for one, as many as the smaller side holds,
/// and at most once a month - see WarLosses.Exchange.
/// </summary>
public sealed class ExchangePrisonersCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int WarId { get; init; }
    public int CounterpartId { get; init; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var war = Warfare.WarById(campaign, WarId);
        if (war is null || war.Ended || !war.Involves(IssuerId)) return;
        var refusal = WarLosses.ExchangeRefusal(campaign, war, IssuerId, CounterpartId);
        if (refusal.Length > 0) { war.LastNegotiation = Loc.Get(refusal); return; }
        var men = WarLosses.Exchange(campaign, war, IssuerId, CounterpartId);
        var counterpart = campaign.NationById(CounterpartId);
        war.LastNegotiation = Loc.Format("{0} agreed to an exchange: {1} prisoners on each side are going home.",
            counterpart?.DisplayName ?? "", men.ToString("N0"));
    }
}
