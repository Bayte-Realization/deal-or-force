// SPDX-License-Identifier: GPL-3.0-only
namespace DealOrForce.Simulation;

/// <summary>One stability bill for a new squadron or an extension of an existing order.</summary>
internal static class NavalMobilisation
{
    internal static float Cost(MobilisationMode mode, int count) => mode switch
    {
        MobilisationMode.RapidCallUp when count > 0 => .0015f * count,
        MobilisationMode.TotalMobilisation when count > 0 => .003f * count,
        _ => 0f
    };

    internal static string Refusal(Nation n, float cost) =>
        cost > 0 && cost > n.Stability ? Loc.Format("yards.low_stability", Percent(cost)) : "";

    internal static string Price(MobilisationMode mode, int count) =>
        Loc.Format("yards.stability", Percent(Cost(mode, count)));

    internal static string Percent(float cost) => Fmt.Pc(Fmt.Number(cost * 100f, "0.##") + "%");
}
