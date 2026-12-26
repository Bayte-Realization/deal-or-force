using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// Read the border already rounded by the conference. A return restores the controller
/// recorded by this war, who need not be the owner. Never infer it from the front line.
/// Only actual cessions get a new colour on the globe.
/// </summary>
public sealed class PeaceOutcome
{
    public enum Disposition { Return, Cession, Ally, Offer, Independence }

    public readonly record struct Change(int Region, int Owner, int Controller,
        int NewOwner, int NewController, Disposition Kind);

    private readonly Dictionary<int, Change> _changes = new();
    private readonly Dictionary<int, int> _transfers = new();
    public IReadOnlyDictionary<int, Change> Changes => _changes;
    public IReadOnlyDictionary<int, int> Transfers => _transfers;
    internal PeaceDemand Signed { get; }
    internal int StatusQuoWinnerId { get; } = -1;

    public static PeaceOutcome WhitePeace(Campaign campaign, StrategicWar war) => new(campaign, war, null);

    public static PeaceOutcome Written(Campaign campaign, StrategicWar war, PeaceDemand rounded) =>
        new(campaign, war, rounded);

    /// <summary>Separate exits and frozen lines have different rules for occupation.</summary>
    public static PeaceOutcome Incoming(Campaign campaign, StrategicWar war)
    {
        if (war is not { Ended: false } || campaign?.ProvinceMap is not { } map) return null;
        if (!war.PendingOfferIsWritten && war.PendingOfferTerms == PeaceTerms.StatusQuo)
            return new PeaceOutcome(campaign, war, null, new StatusQuoSettlement(campaign, war));
        if (!war.PendingOfferIsWritten)
            return RestoresControl(campaign, war.PendingOfferTerms) ? WhitePeace(campaign, war) : null;
        if (war.PendingOffer is not { IsSeparate: false } demand) return null;
        if (demand.Provinces.Any(p => p < 1 || p > map.ProvinceCount)) return null;
        // Put stored a rounded copy. Answer prices it again against the current map.
        return Written(campaign, war, PeaceConference.Round(campaign, war, demand));
    }

    private static bool RestoresControl(Campaign campaign, PeaceTerms terms) => terms switch
    {
        PeaceTerms.WhitePeace or PeaceTerms.FieldVictory or PeaceTerms.WarReparations or PeaceTerms.TradeConcessions or
            PeaceTerms.DemilitarizedSettlement => true,
        PeaceTerms.Ceasefire => !campaign.FeatureEnabled("land_arrangements"),
        _ => false
    };

    private PeaceOutcome(Campaign campaign, StrategicWar war, PeaceDemand signed, StatusQuoSettlement line = null)
    {
        Signed = signed;
        if (campaign?.ProvinceMap is null || war is null || signed is { IsSeparate: true }) return;
        if (line is not null)
        {
            StatusQuoWinnerId = line.ProjectedWinner();
            foreach (var (province, receiver, transfer) in line.Changes())
                Record(campaign, province, receiver, transfer ? Disposition.Cession : Disposition.Return);
            return;
        }
        if (signed is not null) RecordTransfers(campaign, war, signed);
        if (campaign.ProvinceController is null) return;
        foreach (var (province, before) in war.OriginalController)
            if (!_changes.ContainsKey(province) && PeaceOccupation.MaySettle(campaign, war, province))
                Record(campaign, province, before, Disposition.Return);
    }

    private void RecordTransfers(Campaign campaign, StrategicWar war, PeaceDemand signed)
    {
        if (PeaceConference.Beneficiary(campaign, signed) is { } recipient)
        {
            var kind = signed.ReleaseRegions ? Disposition.Independence :
                recipient.Id == signed.ProposerId ? Disposition.Cession : Disposition.Ally;
            foreach (var province in signed.Provinces)
                Record(campaign, province, signed.ReleaseRegions ? -1 : recipient.MapIndex, kind);
        }
        if (signed.OfferProvinces.Count == 0) return;
        if (campaign.NationById(war.EnemyLeaderOf(signed.ProposerId)) is not { } other) return;
        foreach (var province in signed.OfferProvinces) Record(campaign, province, other.MapIndex, Disposition.Offer);
    }

    private void Record(Campaign campaign, int province, int receiver, Disposition kind)
    {
        var map = campaign.ProvinceMap;
        if (province < 1 || province > map.ProvinceCount) return;
        var owner = map.ProvinceToNation[province];
        var control = campaign.ProvinceController;
        var holder = control is not null && province < control.Length ? control[province] : owner;
        if (kind == Disposition.Return && holder == receiver) return;
        var newOwner = kind == Disposition.Return ? owner : receiver;
        _changes[province] = new Change(map.ProvinceToState[province], owner, holder, newOwner, receiver, kind);
        if (kind is not (Disposition.Return or Disposition.Independence)) _transfers[province] = receiver;
    }

    /// <summary>Group identical outcomes within a region, keeping split settlements explicit.</summary>
    public string Describe(Campaign campaign, Nation viewer, int maxRows, out int rowCount)
    {
        rowCount = 0;
        if (_changes.Count == 0) return "";
        var lines = new List<string>();
        var you = viewer?.MapIndex ?? -1;
        if (StatusQuoWinnerId >= 0 && campaign.NationById(StatusQuoWinnerId) is { } winner)
            lines.Add(Loc.Format("peace.status.last_offer", winner.DisplayName));
        SummariseOccupation(lines, you);
        // Keep both halves of a split under one heading above the buttons on a phone.
        foreach (var region in Regions(you))
        {
            if (rowCount < maxRows)
            {
                var name = campaign.StateByMapIndex(region.Key.Region)?.DisplayName ??
                    Loc.Format("peace_offer.region_fallback", region.Key.Region);
                lines.Add(Loc.Format("peace.outcome.control", name, Country(campaign, region.Key.Controller)));
            }
            foreach (var group in region.GroupBy(change => change).OrderBy(group => group.Key.Kind == Disposition.Return)
                .ThenBy(group => group.Key.Kind).ThenBy(group => group.Key.Owner).ThenBy(group => group.Key.NewController))
                if (rowCount++ < maxRows) lines.Add(DescribeChange(campaign, group.Key, group.Count()));
        }
        return string.Join("\n", lines);
    }

    private void SummariseOccupation(List<string> lines, int you)
    {
        int held = 0, kept = 0;
        foreach (var change in _changes.Values)
        {
            if (change.Controller != you || change.Owner == you) continue;
            held++;
            if (change.NewOwner == you) kept++;
        }
        if (held > 0) lines.Add(Loc.Format("peace.outcome.held", held, kept));
    }

    private IEnumerable<IGrouping<(int Region, int Controller), Change>> Regions(int you) =>
        _changes.Values.GroupBy(row => (row.Region, row.Controller))
            .OrderByDescending(group => group.Key.Controller == you && group.Any(row => row.Owner != you))
            .ThenByDescending(group => group.Any(row => row.Owner == you || row.NewOwner == you))
            .ThenBy(group => group.Key.Region).ThenBy(group => group.Key.Controller);

    private static string Country(Campaign campaign, int index) =>
        campaign.NationByMapIndex(index)?.DisplayName ?? Loc.Get("Unknown");

    private static string DescribeChange(Campaign campaign, Change row, int count)
    {
        var total = campaign.ProvinceMap.ProvincesOfState(row.Region).Length;
        var scope = count == total ? Loc.Format("peace.outcome.whole", total)
            : Loc.Format("peace.outcome.part", count, total);
        var owner = Country(campaign, row.Owner);
        var result = row.Kind switch
        {
            Disposition.Return when row.NewController == row.Owner => Loc.Format("peace.outcome.return", owner),
            Disposition.Return => Loc.Format("peace.outcome.garrison", Country(campaign, row.NewController), owner),
            Disposition.Independence => Loc.Format("peace.outcome.independent", owner),
            Disposition.Ally => Loc.Format("peace.outcome.ally", owner, Country(campaign, row.NewOwner)),
            Disposition.Offer => Loc.Format("peace.outcome.offer", owner, Country(campaign, row.NewOwner)),
            _ => Loc.Format("peace.outcome.cession", owner, Country(campaign, row.NewOwner))
        };
        return scope + " · " + result;
    }
}
