// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    // Multipliers on the mod's own modern hull, not replacement prices.
    public bool HistoricalShipbuilding { get; set; } = true;
    public float CoastalSlipways { get; set; } = 1f;
    public float ContractSlipways { get; set; } = Shipbuilding.SlipwaysPerPort;
    public float HullPrice1619 { get; set; } = .00010f;
    public float HullPrice1854 { get; set; } = .00040f;
    public float HullPrice1914 { get; set; } = .003f;
    public float HullPrice1945 { get; set; } = .016f;
    public float HullPrice1986 { get; set; } = .20f;
}

/// <summary>Scale the price, build time and budget assumptions together as the campaign advances.</summary>
internal readonly record struct NavalEconomy(float Price, float Time, float Founding, float Ambition);

internal static class ShipPrices
{
    private static NavalEconomy Modern => new(1f, 1f, 1f, 1f);

    internal static NavalEconomy Read(Campaign c)
    {
        var d = c.Defines;
        var year = c.Date.Year > 0 ? c.Date.Year : d.StartYear;
        return !d.HistoricalShipbuilding || year is <= 0 or >= 2024 ? Modern : Historical(d, year);
    }

    private static NavalEconomy Historical(Defines d, int year)
    {
        var sail = new NavalEconomy(d.HullPrice1619, .5f, .035f / 15f, 38f / 2.5f);
        if (year <= 1619) return sail;
        var steam = new NavalEconomy(d.HullPrice1854, 2f / 3f, .09f / 15f, 24f / 2.5f);
        if (year <= 1854) return Between(sail, steam, (year - 1619) / 235f);
        var steel = new NavalEconomy(d.HullPrice1914, .9f, .05f, 5f);
        if (year <= 1914) return Between(steam, steel, (year - 1854) / 60f);
        var carrier = new NavalEconomy(d.HullPrice1945, 1f, .1f, 3f);
        if (year <= 1945) return Between(steel, carrier, (year - 1914) / 31f);
        var missile = new NavalEconomy(d.HullPrice1986, 1f, .4f, 2f);
        return year <= 1986
            ? Between(carrier, missile, (year - 1945) / 41f)
            : Between(missile, Modern, (year - 1986) / 38f);
    }

    private static NavalEconomy Between(NavalEconomy a, NavalEconomy b, float t) =>
        t >= 1f ? b : new(M.Lerp(a.Price, b.Price, t), M.Lerp(a.Time, b.Time, t),
            M.Lerp(a.Founding, b.Founding, t), M.Lerp(a.Ambition, b.Ambition, t));

    internal static float HullCost(Campaign c) => MathF.Max(0, c.Defines.HullCost * Read(c).Price);
}

/// <summary>What one yard can do today. A rush accelerates only the fleet that ordered it.</summary>
public readonly record struct YardRate(float Slipways, float Days, float UnitCost)
{
    public float Daily(int ordered) => MathF.Min(Slipways, ordered) * UnitCost / Days;

    internal static YardRate Today(Campaign c, Nation n, MobilisationMode mode, int arriving = 0)
    {
        var cost = ShipPrices.HullCost(c);
        var days = Shipbuilding.BuildDays(c, n);
        var slips = YardCapacity.Read(c, n, mode, arriving);
        return mode switch
        {
            MobilisationMode.RapidCallUp => new(slips, MathF.Max(14f, days * .4f), cost * 1.35f),
            MobilisationMode.TotalMobilisation => new(slips, MathF.Max(14f, days * .16f), cost * 1.75f),
            _ => new(slips, MathF.Max(14f, days), cost)
        };
    }
}
