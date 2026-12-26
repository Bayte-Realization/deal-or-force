using System;

namespace DealOrForce.Simulation;

/// <summary>Last recorded household outcomes and current market quotes are separate observations.
/// A state starts at 1 for the simulation, but it has no observed coverage until its first review.</summary>
public readonly record struct HouseholdReading(
    bool Enabled, long Residents, long ReviewedResidents, float? Coverage,
    HouseholdNeed Food, HouseholdNeed Energy, HouseholdNeed Medicine)
{
    public bool HasMarket => Food.Satisfied.HasValue && Energy.Satisfied.HasValue && Medicine.Satisfied.HasValue;

    // Rank observed shortages by their contribution to the unmet share of basic needs.
    // No suggestion when an absent quote could change that ranking.
    public Commodity? MainShortage
    {
        get
        {
            if (!HasMarket || !Enabled) return null;
            var worst = Food.Gap >= Energy.Gap ? Food : Energy;
            if (Medicine.Gap > worst.Gap) worst = Medicine;
            return worst.Gap > 0 ? worst.Good : null;
        }
    }

    public static HouseholdReading Read(Campaign world, Nation nation)
    {
        bool enabled = world.Defines.HouseholdDynamicsEnabled;
        long residents = 0, reviewed = 0;
        double covered = 0;
        foreach (var state in world.StatesOf(nation))
        {
            if (state.Unclaimed || state.Population <= 0 || LakeRegions.IsWaterState(state)) continue;
            residents += state.Population;
            if (!enabled || state.LastHouseholdReviewDay < 0 || state.LastHouseholdReviewDay > world.ElapsedDays ||
                !float.IsFinite(state.BasicNeedsCoverage)) continue;
            reviewed += state.Population;
            covered += state.Population * (double)Math.Clamp(state.BasicNeedsCoverage, 0f, 1f);
        }

        HouseholdNeed Quote(Commodity good, float weight)
        {
            if (nation.Market.TryGetValue(good, out var quote) && quote.Demand > 0f &&
                float.IsFinite(quote.Demand) && float.IsFinite(quote.Satisfaction))
                return new(good, weight, Math.Clamp(quote.Satisfaction, 0f, 1f), quote.IsShortage);
            return new(good, weight, null, false);
        }
        // HouseholdEconomy.ReviewCore uses these three shares in both paths.
        // Never reconstruct past outcomes from today's quotes.
        return new(enabled, residents, reviewed, reviewed > 0 ? (float)(covered / reviewed) : null,
            Quote(Commodity.Food, .60f), Quote(Commodity.Energy, .25f), Quote(Commodity.Pharmaceuticals, .15f));
    }
}

public readonly record struct HouseholdNeed(Commodity Good, float Weight, float? Satisfied, bool Shortage)
{
    public float Gap => Shortage && Satisfied is float share ? Weight * (1f - share) : 0f;
}
