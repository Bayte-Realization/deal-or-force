using System;

namespace DealOrForce.Simulation;

/// <summary>
/// The household review on a region's <see cref="PopulationSoA"/> slice, for regions whose managed
/// <see cref="ScenarioState.PopulationGroups"/> list nobody holds: no <see cref="PopulationGroup"/> is built.
/// Each routine repeats its list twin's arithmetic in the same order and types (a long size times a float
/// share is a float; the sums are doubles), so either path leaves bit-identical cohorts and fingerprints.
/// Safe inside the weekly parallel pass: it reads and writes only this region's slice, and
/// <see cref="PopulationSoA.MarkStateModifiedBySoa"/> is atomic.
/// </summary>
public static partial class HouseholdEconomy
{
    private static bool TryLabourSoA(ScenarioState s, float share, out float labour)
    {
        labour = 0f;
        if (!s.TryGetUnexposedSoASlice(out var soa, out var offset, out var count)) return false;
        if (count == 0)
        {
            labour = s.Population * share * 1e-6f;
            return true;
        }
        var sizes = soa.RawSize;
        var cs = soa.RawClassAndSector;
        var sum = 0.0;
        var end = offset + count;
        for (var i = offset; i < end; i++)
            sum += sizes[i] * share * 1e-6 * (PopulationSoA.IsUpper(cs[i]) != 0 ? .15 : 1);
        labour = (float)sum;
        return true;
    }

    private static bool TryEmploymentSumSoA(ScenarioState s, float share, out double sum)
    {
        sum = 0.0;
        if (!s.TryGetUnexposedSoASlice(out var soa, out var offset, out var count)) return false;
        var sizes = soa.RawSize;
        var cs = soa.RawClassAndSector;
        var emp = soa.RawEmployment;
        var end = offset + count;
        for (var i = offset; i < end; i++)
            sum += sizes[i] * share * 1e-6 * (PopulationSoA.IsUpper(cs[i]) != 0 ? .15 : 1) * emp[i];
        return true;
    }

    private static float AnchorWealthOf(string profession, SocialClass socialClass) =>
        LookupProfession(profession)?.Wealth ??
        (socialClass == SocialClass.Upper ? .9f : socialClass == SocialClass.Middle ? .6f : .35f);

    private static void ReviewGroupsPhaseSoA(Campaign c, Nation n, ScenarioState s, float annualConditions,
        float food, float energy, float medicine, float buildingJobs, PopulationSoA soa, int offset, int count)
    {
        var interval = Math.Clamp(c.Defines.EconomyTickDays, 1, 365) / 365f;
        var share = DemographicCycle.WorkingShare(s);
        var needEmployment = s.NonBuildingJobs < 0;
        var damage = Math.Clamp(s.WarDamage, 0, 1);
        var employmentRate = Math.Clamp(c.Defines.HouseholdEmploymentApproach, 0, 1);
        var wealthRate = Math.Clamp(c.Defines.HouseholdWealthApproach, 0, 1);

        var sizes = soa.RawSize;
        var cs = soa.RawClassAndSector;
        var professions = soa.RawProfessionId;
        var emp = soa.RawEmployment;
        var wealth = soa.RawWealth;
        var sol = soa.RawStandardOfLiving;
        var rad = soa.RawRadicalism;
        var end = offset + count;

        var handledGroups = false;
        if (count >= 16 &&
            Kernels.NativeKernelsLoader.EnableEconomyDemoDefault &&
            Kernels.NativeKernelsLoader.HasCapability(Kernels.NativeKernelsLoader.CapEconomyDemo))
        {
            var tPackHh = Kernels.KernelTelemetry.Begin();
            var scratch = _householdScratch ??= new HouseholdScratch();
            scratch.EnsureCapacity(count);
            for (var i = 0; i < count; i++)
            {
                var row = offset + i;
                var packed = cs[row];
                scratch.Sizes[i] = sizes[row];
                scratch.IsUpper[i] = PopulationSoA.IsUpper(packed);
                scratch.AnchorWealth[i] = AnchorWealthOf(soa.GetProfession(professions[row]), PopulationSoA.UnpackClass(packed));
                scratch.Employment[i] = emp[row];
                scratch.Wealth[i] = wealth[row];
                scratch.Sol[i] = sol[row];
                scratch.Radicalism[i] = rad[row];
            }
            Kernels.KernelTelemetry.EndHouseholdPack(tPackHh, fromSoa: true);

            if (Kernels.NativeEconomyDemoKernels.TryHouseholdGroups(
                    count,
                    scratch.Sizes.AsSpan(0, count),
                    scratch.IsUpper.AsSpan(0, count),
                    scratch.AnchorWealth.AsSpan(0, count),
                    scratch.Employment.AsSpan(0, count),
                    scratch.Wealth.AsSpan(0, count),
                    scratch.Sol.AsSpan(0, count),
                    scratch.Radicalism.AsSpan(0, count),
                    share,
                    needEmployment,
                    buildingJobs,
                    s.NonBuildingJobs,
                    annualConditions,
                    interval,
                    damage,
                    food,
                    energy,
                    medicine,
                    c.Defines.ScarcityTolerance,
                    employmentRate,
                    wealthRate,
                    n.StandardOfLiving,
                    s.Radicalism,
                    out var outNonBuildingJobs,
                    out var outEmpTarget,
                    out var outBasicNeeds,
                    out var outStress,
                    out var livingSum))
            {
                var tApplyHh = Kernels.KernelTelemetry.Begin();
                s.NonBuildingJobs = outNonBuildingJobs;
                s.EmploymentTarget = outEmpTarget;
                s.BasicNeedsCoverage = outBasicNeeds;
                s.LivelihoodStress = outStress;
                for (var i = 0; i < count; i++)
                {
                    var row = offset + i;
                    emp[row] = scratch.Employment[i];
                    wealth[row] = scratch.Wealth[i];
                    sol[row] = scratch.Sol[i];
                    rad[row] = scratch.Radicalism[i];
                }
                s.StandardOfLiving = M.Lerp(s.StandardOfLiving, (float)(livingSum / s.Population), .08f);
                Kernels.KernelTelemetry.EndApply(Kernels.KernelId.EconHouseholdGroups, tApplyHh);
                handledGroups = true;
            }
        }

        if (!handledGroups)
        {
            var sumLabour = 0.0;
            var sumEmployed = 0.0;
            if (count == 0)
            {
                sumLabour = s.Population * (double)share * 1e-6;
            }
            else if (needEmployment)
            {
                for (var i = offset; i < end; i++)
                {
                    var active = sizes[i] * share * 1e-6 * (PopulationSoA.IsUpper(cs[i]) != 0 ? .15 : 1);
                    sumLabour += active;
                    sumEmployed += active * emp[i];
                }
            }
            else
            {
                for (var i = offset; i < end; i++)
                    sumLabour += sizes[i] * share * 1e-6 * (PopulationSoA.IsUpper(cs[i]) != 0 ? .15 : 1);
            }
            var labour = (float)sumLabour;
            if (needEmployment)
            {
                var empShare = labour <= 0f ? 0f : (float)sumEmployed / labour;
                s.NonBuildingJobs = Math.Max(0, labour * empShare - buildingJobs);
            }
            s.NonBuildingJobs = Math.Max(0, s.NonBuildingJobs * (1 + Math.Clamp(annualConditions, -.25f, .15f) * interval));
            s.EmploymentTarget = labour <= 0 ? 0 : Math.Clamp((s.NonBuildingJobs + buildingJobs) * (1 - damage * .5f) / labour, 0, 1);
            s.BasicNeedsCoverage = food * .6f + energy * .25f + medicine * .15f;
            var scarcity = Math.Max(0, 1 - s.BasicNeedsCoverage - c.Defines.ScarcityTolerance);
            var unemployment = Math.Max(0, .9f - s.EmploymentTarget);
            s.LivelihoodStress = Math.Clamp(scarcity * .65f + unemployment * .25f + damage * .25f, 0, 1);
            double living = 0;
            for (var i = offset; i < end; i++)
            {
                emp[i] = M.Lerp(emp[i], s.EmploymentTarget, employmentRate);
                var anchor = AnchorWealthOf(soa.GetProfession(professions[i]), PopulationSoA.UnpackClass(cs[i]));
                var targetWealth = Math.Clamp(anchor + (emp[i] - .9f) * .22f - scarcity * .18f - damage * .12f, 0, 1);
                wealth[i] = M.Lerp(wealth[i], targetWealth, wealthRate);
                var targetLiving = Math.Clamp(n.StandardOfLiving + (wealth[i] - .5f) * .12f - s.LivelihoodStress * .25f, 0, 1);
                sol[i] = M.Lerp(sol[i], targetLiving, .04f);
                rad[i] = Math.Clamp(M.Lerp(rad[i], s.Radicalism + s.LivelihoodStress * .2f, .025f), 0, 1);
                living += sizes[i] * (double)sol[i];
            }
            if (count > 0) s.StandardOfLiving = M.Lerp(s.StandardOfLiving, (float)(living / s.Population), .08f);
        }

        if (count > 0) soa.MarkStateModifiedBySoa(s._populationSoaSlot);
    }
}
