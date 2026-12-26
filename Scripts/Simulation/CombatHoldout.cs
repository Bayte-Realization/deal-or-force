using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>Maximum share of organisation damage resisted at an isolated home post on Last Stand.
    /// Zero disables supply spending. A formation always takes at least a fifth of the shock.</summary>
    public float LastStandOrganisationRetention { get; set; } = .65f;

    /// <summary>Delivered supply spent per point of organisation damage absorbed.
    /// Non-positive costs disable the benefit. Casualties are charged on the full exchange.</summary>
    public float LastStandSupplyCost { get; set; } = .90f;
}

public static partial class Warfare
{
    private readonly record struct DamageOrder(float OrganisationLoss, float CasualtyScale, HeldGround Ground = default);

    // Check the actual map once. A cut-off flag is several hours old and a
    // last home province can still have local supplies and a working depot.
    private static HeldGround LastStandAtHome(Campaign c, StrategicWar war, LandBattle battle)
    {
        battle.LastHoldout = default;
        var d = c.Defines;
        if (!d.PocketResistanceEnabled || !(d.LastStandOrganisationRetention > 0f) ||
            !(d.LastStandSupplyCost > 0f) || !float.IsFinite(d.LastStandSupplyCost)) return default;
        var home = c.NationById(battle.DefenderId);
        int province = battle.ProvinceId;
        if (home is null || province <= 0 || !HoldsHomeProvince(c, home.MapIndex, province)) return default;
        foreach (var a in DefenderLine)
        {
            if (a.NationId != home.Id || a.ProvinceId != province || a.Stance != ArmyStance.LastStand) continue;
            if (WarCoalition.RetreatProvince(c, war, a, province) > 0) return default;
            return new HeldGround(battle, d);
        }
        return default;
    }

    private static bool HoldsHomeProvince(Campaign c, int owner, int province) =>
        c.ProvinceMap?.ProvinceToNation is { } land && province < land.Length && land[province] == owner &&
        c.ProvinceController is { } control && province < control.Length && control[province] == owner;

    private readonly struct HeldGround(LandBattle battle, Defines d)
    {
        // Only the actual line can spend stores. Raw exposure, including
        // Last Stand's higher casualty rate, was sampled before this pass.
        internal float PayForResistance(Army a, float loss)
        {
            if (battle is null || !(loss > 0f) || !CanHold(a)) return loss;
            float floor = MathF.Max(.30f, M.Clamp01(d.PocketResistanceMinSupply));
            float available = a.SupplyLevel - floor;
            if (!(available > 0f)) return loss;
            float share = MathF.Min(.8f, d.LastStandOrganisationRetention) * M.Clamp01(available * 2.5f);
            float absorbed = MathF.Min(loss * share, available / d.LastStandSupplyCost);
            if (a.CutOff) absorbed = MathF.Min(absorbed, a.PocketStores * .10f);

            float reduced = loss - absorbed;
            float remaining = MathF.Max(floor, a.SupplyLevel - absorbed * d.LastStandSupplyCost);
            // An overrun, empty stores or an unpayable cost grants nothing.
            if (!(reduced < MathF.Min(loss, a.Organisation)) || !(remaining < a.SupplyLevel)) return loss;
            float saved = MathF.Min(loss, a.Organisation) - reduced;
            battle.LastHoldout = battle.LastHoldout.Add(a.SupplyLevel - remaining, saved);
            a.SupplyLevel = remaining;
            if (a.CutOff) a.PocketStores = MathF.Max(0f, a.PocketStores - absorbed * 10f);
            return reduced;
        }

        private bool CanHold(Army a)
        {
            if (a.NationId != battle.DefenderId || a.ProvinceId != battle.ProvinceId) return false;
            if (a.Stance != ArmyStance.LastStand || a.Organisation <= d.BattleBreakOrganisation) return false;
            if (a.CutOff && !(a.PocketStores > 0f)) return false;
            return a.Strength > MathF.Max(d.DivisionBrokenStrength, M.Clamp01(d.PocketResistanceMinStrength));
        }
    }
}
