// SPDX-License-Identifier: GPL-3.0-only
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class PeaceOutcome
{
    /// <summary>A capitulation can reunite a country before the remaining frontier is drawn.</summary>
    public bool MinimumOnly { get; private init; }
    public bool BorderIndemnity { get; private init; }

    internal static bool SettlesTerritory(PeaceTerms terms) =>
        terms is PeaceTerms.EnforceWarGoal or PeaceTerms.EnforceDemands or PeaceTerms.Capitulate;

    internal static bool RestoresControl(PeaceTerms terms) => terms is
        PeaceTerms.WhitePeace or PeaceTerms.FieldVictory or PeaceTerms.WarReparations or
        PeaceTerms.TradeConcessions or PeaceTerms.DemilitarizedSettlement or PeaceTerms.Ceasefire;

    private PeaceOutcome() { }

    public static PeaceOutcome Standing(Campaign campaign, StrategicWar war, int proposer, PeaceTerms terms)
    {
        if (war is not { Ended: false } || campaign?.ProvinceMap is null || campaign.ProvinceController is null)
            return null;
        if (terms == PeaceTerms.StatusQuo)
            return new PeaceOutcome(campaign, war, null, new StatusQuoSettlement(campaign, war));
        if (terms == PeaceTerms.Ceasefire && campaign.FeatureEnabled("land_arrangements"))
            return FrozenLine(campaign, war);
        if (RestoresControl(terms)) return WhitePeace(campaign, war);
        if (!SettlesTerritory(terms) || campaign.ProvinceOccupation is null || !war.Involves(proposer)) return null;

        var border = new EnforcedSettlement(campaign, war, proposer, terms);
        border.Preview();
        var result = new PeaceOutcome { MinimumOnly = border.MinimumOnly, BorderIndemnity = border.Indemnity };
        // A whole-region award takes precedence over the preliminary evacuation.
        foreach (var (province, before) in border.Returns)
            result.Record(campaign, province, before, Disposition.Return);
        foreach (var province in border.Transfers)
            result.Record(campaign, province, border.WinnerIndex, Disposition.Cession);
        return result;
    }

    private static PeaceOutcome FrozenLine(Campaign campaign, StrategicWar war)
    {
        var result = new PeaceOutcome();
        var frozen = ArmisticeLine.Read(campaign, war).Select(x => x.Region).ToHashSet();
        foreach (var (p, before) in war.OriginalController)
        {
            if (!PeaceOccupation.MaySettle(campaign, war, p)) continue;
            var holder = campaign.ProvinceController[p];
            if (holder == before) continue;
            if (frozen.Contains(campaign.ProvinceMap.ProvinceToState[p]))
                result.Record(campaign, p, holder, Disposition.Frozen);
            else result.Record(campaign, p, before, Disposition.Return);
        }
        return result;
    }
}
