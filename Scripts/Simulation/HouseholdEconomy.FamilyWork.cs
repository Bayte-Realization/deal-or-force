using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    // Enabled by the data for new campaigns. Old ScenarioRules lack the switch.
    public bool HouseholdFamilyWorkEnabled { get; set; }
    public float FamilyWorkRecoveryAnnual { get; set; } = .12f;
    public float FamilyWorkRecessionShare { get; set; } = .75f;
    public string[] FamilyWorkFarmers { get; set; } = new[] { "subsistence_farmers", "farmers" };
    public string[] FamilyWorkShopkeepers { get; set; } = new[] { "shopkeepers" };
}

public static partial class HouseholdEconomy
{
    internal static bool FamilyWorkActive(Campaign c) =>
        c.Defines.HouseholdFamilyWorkEnabled && HistoricalMarkets.UsesHistoricalUnits(c) &&
        !c.HistoricalEra.HasPassed("total_war");

    // Work outside the installed shifts. Keep the initial calibration and the
    // normal damage and employment adjustments in the existing household review.
    private static void RenewFamilyWork(Campaign c, ScenarioState s, float jobs, float food, float energy,
        float medicine, ref float annualConditions)
    {
        if (s.NonBuildingJobs < 0f || !FamilyWorkActive(c)) return;
        var d = c.Defines;
        var basic = M.Clamp01(.60f * food + .25f * energy + .15f * medicine);
        var capacity = FamilyWorkCapacity(d, s, jobs, food, basic);
        if (capacity <= 0f) return;

        var gap = MathF.Max(0f, capacity - s.NonBuildingJobs);
        var interval = Math.Clamp(d.EconomyTickDays, 1, 365) / 365f;
        s.NonBuildingJobs += gap * M.Clamp01(d.FamilyWorkRecoveryAnnual) * basic *
            (1f - M.Clamp01(s.WarDamage)) * interval;
        if (annualConditions >= 0f || s.NonBuildingJobs <= 0f) return;

        // Only the covered share can weather part of a recession. The country's
        // actual macro rate and every other use of it remain unchanged.
        var family = MathF.Min(1f, capacity / s.NonBuildingJobs);
        var exposure = 1f - (1f - M.Clamp01(d.FamilyWorkRecessionShare)) * family;
        annualConditions = MathF.Max(-.25f, annualConditions) * exposure;
    }

    internal static float FamilyWorkCapacity(Defines d, ScenarioState s, float jobs, float food, float basic)
    {
        double labour = 0, farms = 0, shops = 0;
        var working = DemographicCycle.WorkingShare(s);
        if (s.TryGetUnexposedSoASlice(out var slice, out var start, out var count))
        {
            var sizes = slice.RawSize;
            var classes = slice.RawClassAndSector;
            var professions = slice.RawProfessionId;
            for (int i = start; i < start + count; i++)
                Add(sizes[i], PopulationSoA.IsUpper(classes[i]) != 0, slice.GetProfession(professions[i]));
        }
        else
        {
            foreach (var group in s.PopulationGroups)
                Add(group.Size, group.Class == SocialClass.Upper, group.Profession);
        }

        var town = M.Clamp01(s.Urbanization);
        var free = MathF.Max(0f, (float)labour - MathF.Max(0f, jobs));
        var field = MathF.Min((float)farms, (float)labour * (1f - town)) * (.6f + .4f * M.Clamp01(food));
        var stalls = MathF.Min((float)shops, (float)labour * town) * basic;
        return MathF.Min(free, field + stalls);

        void Add(long size, bool upper, string profession)
        {
            var active = size * working * 1e-6 * (upper ? .15 : 1.0);
            labour += active;
            // Catalogue employment is an opening potential. Using current employment
            // here would prevent even a well supplied family from starting at zero.
            bool farming = Listed(d.FamilyWorkFarmers, profession);
            if (!farming && !Listed(d.FamilyWorkShopkeepers, profession)) return;
            var viable = active * M.Clamp01(LookupProfession(profession)?.Employment ?? 0f);
            if (farming) farms += viable;
            else shops += viable;
        }
    }

    private static bool Listed(string[] occupations, string id)
    {
        if (occupations is null || string.IsNullOrEmpty(id)) return false;
        foreach (var trade in occupations)
            if (string.Equals(trade, id, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
