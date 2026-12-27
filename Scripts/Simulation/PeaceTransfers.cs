using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// What goes with ground a peace takes, besides the ground: the share of the former owner's debt, and the
/// memory of the loss. Every way a peace moves a border measures the owners' people before
/// (<see cref="Before"/>) and settles after (<see cref="After"/>).
/// </summary>
public static class PeaceTransfers
{
    /// <summary>
    /// The people of each country before a peace moves ground, so that <see cref="After"/> can
    /// tell afterwards what share of each one's people went with it.
    /// </summary>
    public static Dictionary<int, double> BeforeOwners(Campaign c, IEnumerable<ushort> ownerMapIndices)
    {
        var people = new Dictionary<int, double>();
        if (c is null || ownerMapIndices is null) return people;
        foreach (var mapIndex in ownerMapIndices)
        {
            var owner = c.NationByMapIndex(mapIndex);
            if (owner is null || people.ContainsKey(owner.Id)) continue;
            people[owner.Id] = c.StatesOf(owner).Sum(s => (double)s.Population);
        }
        return people;
    }

    /// <summary>The same, for the owners of the provinces about to change hands.</summary>
    public static Dictionary<int, double> Before(Campaign c, IEnumerable<int> provinces)
    {
        var owners = new HashSet<ushort>();
        var map = c?.ProvinceMap;
        if (map is not null && provinces is not null)
            foreach (var province in provinces)
                if (province > 0 && province <= map.ProvinceCount) owners.Add(map.ProvinceToNation[province]);
        return BeforeOwners(c, owners);
    }

    /// <summary>
    /// A peace that takes ground takes the debt that was borrowed against it: the taker carries the share
    /// of each former owner's public debt and arrears that the share of its people taken comes to - the
    /// rule a released country's split already follows (RegionalResourcePartition). A country taken whole
    /// hands all of it over, instead of carrying it out of the world. Its treasury, its standing with
    /// lenders and any default stay where they were.
    /// </summary>
    public static void After(Campaign c, Dictionary<int, double> peopleBefore, Nation taker)
    {
        if (c is null || taker is null || peopleBefore is null) return;
        var debts = c.FeatureEnabled("public_debt");
        foreach (var (ownerId, before) in peopleBefore)
        {
            var owner = c.NationById(ownerId);
            if (owner is null || owner.Id == taker.Id || before <= 0) continue;
            var after = c.StatesOf(owner).Sum(s => (double)s.Population);
            var share = (float)Math.Clamp(1.0 - after / before, 0.0, 1.0);
            if (share <= 0.0001f) continue;
            // Remembered as a reason, so it lasts its twenty years: the settlement's own "bitterness"
            // is written straight into the opinion, and opinion is summed again from its reasons at the
            // next settle - the loss was forgotten within the week (WarCore says the same of a war).
            if (!c.Fallen.Contains(owner.Id))
                OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, owner.Id, taker.Id), "took_our_land");
            if (!debts) continue;
            MoveDebt(c, owner, taker, share, null);
        }
    }

    // Only the proposer can offer provinces. Freeze its own liabilities and residents
    // before resolving any demands, so a two-way exchange cannot send incoming debt back.
    internal readonly record struct OfferBalance(double Residents, float Principal, float Interest, float Bills);

    internal static OfferBalance BeforeOffer(Campaign c, Nation proposer) =>
        c.FeatureEnabled("public_debt")
            ? new OfferBalance(Residents(c, proposer), SovereignFinance.Outstanding(proposer),
                proposer.DebtArrears, proposer.PaymentArrears)
            : default;

    private static double Residents(Campaign c, Nation n) => c.StatesOf(n).Sum(s => (double)s.Population);

    internal static void TransferOffer(Campaign c, Nation proposer, Nation receiver,
        IEnumerable<int> provinces, OfferBalance original)
    {
        // Count only residents actually ceded in this leg, including split regions.
        // A voluntary offer does not add a conquest grievance.
        var before = original.Residents > 0 ? Residents(c, proposer) : 0d;
        StatePartition.Annex(c, provinces, receiver, asConquest: false, byConsent: true);
        if (original.Residents <= 0 || proposer.Id == receiver.Id) return;
        var share = (float)Math.Clamp((before - Residents(c, proposer)) / original.Residents, 0d, 1d);
        if (share > .0001f) MoveDebt(c, proposer, receiver, share, original);
    }

    private static void MoveDebt(Campaign c, Nation owner, Nation taker, float share, OfferBalance? original)
    {
        SovereignFinance.NormalizeAccounts(c, owner); SovereignFinance.NormalizeAccounts(c, taker);
        var debt = MathF.Max(0, original?.Principal ?? owner.PublicDebt) * share;
        var arrears = MathF.Max(0, original?.Interest ?? owner.DebtArrears) * share;
        var unpaid = MathF.Max(0, original?.Bills ?? owner.PaymentArrears) * share;
        // A final voluntary cession may already have dissolved the issuer.
        // Honour the agreed transfer without booking negative debt to its movement.
        owner.PublicDebt = MathF.Max(0f, owner.PublicDebt - debt); taker.PublicDebt += debt;
        owner.DebtArrears = MathF.Max(0f, owner.DebtArrears - arrears); taker.DebtArrears += arrears;
        owner.PaymentArrears = MathF.Max(0f, owner.PaymentArrears - unpaid); taker.PaymentArrears += unpaid;
        if (debt + arrears + unpaid > 0.0001f)
            DiagnosticLogs.Write("simulation",
                FormattableString.Invariant($"PEACE_DEBT from={owner.Tag} to={taker.Tag} share={share:0.000} debt={debt:0.###} arrears={arrears + unpaid:0.###} day={c.ElapsedDays}"));
    }
}
