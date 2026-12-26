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

    public static PeaceOutcome WhitePeace(Campaign campaign, StrategicWar war) => new(campaign, war, null);

    public static PeaceOutcome Written(Campaign campaign, StrategicWar war, PeaceDemand rounded) =>
        new(campaign, war, rounded);

    /// <summary>Separate exits and frozen lines have different rules for occupation.</summary>
    public static PeaceOutcome Incoming(Campaign campaign, StrategicWar war)
    {
        if (war is null || war.Ended || campaign?.ProvinceMap is not { } map) return null;
        if (!war.PendingOfferIsWritten)
        {
            var restores = war.PendingOfferTerms is PeaceTerms.WhitePeace or PeaceTerms.WarReparations or
                PeaceTerms.TradeConcessions or PeaceTerms.DemilitarizedSettlement ||
                war.PendingOfferTerms == PeaceTerms.Ceasefire && !campaign.FeatureEnabled("land_arrangements");
            return restores ? WhitePeace(campaign, war) : null;
        }
        if (war.PendingOffer is not { IsSeparate: false } demand ||
            demand.Provinces.Any(p => p < 1 || p > map.ProvinceCount)) return null;
        // Put stored a rounded copy. Answer prices it again against the current map.
        return Written(campaign, war, PeaceConference.Round(campaign, war, demand));
    }

    private PeaceOutcome(Campaign campaign, StrategicWar war, PeaceDemand signed)
    {
        Signed = signed;
        if (campaign?.ProvinceMap is not { } map || war is null || signed is { IsSeparate: true }) return;
        var control = campaign.ProvinceController;
        void Record(int province, int receiver, Disposition kind)
        {
            if (province < 1 || province > map.ProvinceCount) return;
            var owner = map.ProvinceToNation[province];
            var holder = control is not null && province < control.Length ? control[province] : owner;
            if (kind == Disposition.Return && holder == receiver) return;
            var newOwner = kind == Disposition.Return ? owner : receiver;
            _changes[province] = new Change(map.ProvinceToState[province], owner, holder, newOwner, receiver, kind);
            if (kind is not (Disposition.Return or Disposition.Independence)) _transfers[province] = receiver;
        }

        if (signed is not null)
        {
            if (PeaceConference.Beneficiary(campaign, signed) is { } recipient)
            {
                var kind = signed.ReleaseRegions ? Disposition.Independence :
                    recipient.Id == signed.ProposerId ? Disposition.Cession : Disposition.Ally;
                foreach (var province in signed.Provinces)
                    Record(province, signed.ReleaseRegions ? -1 : recipient.MapIndex, kind);
            }
            if (signed.OfferProvinces.Count > 0 && campaign.NationById(war.EnemyLeaderOf(signed.ProposerId)) is { } other)
                foreach (var province in signed.OfferProvinces) Record(province, other.MapIndex, Disposition.Offer);
        }
        if (control is not null)
            foreach (var (province, before) in war.OriginalController)
                if (!_changes.ContainsKey(province)) Record(province, before, Disposition.Return);
    }

    /// <summary>Group identical outcomes within a region, keeping split settlements explicit.</summary>
    public string Describe(Campaign campaign, Nation viewer, int maxRows, out int rowCount)
    {
        rowCount = 0;
        if (_changes.Count == 0) return "";
        var lines = new List<string>();
        var you = viewer?.MapIndex ?? -1;
        int held = 0, kept = 0;
        foreach (var change in _changes.Values)
            if (change.Controller == you && change.Owner != you)
            {
                held++;
                if (change.NewOwner == you) kept++;
            }
        if (held > 0) lines.Add(Loc.Format("peace.outcome.held", held, kept));
        string Country(int index) => campaign.NationByMapIndex(index)?.DisplayName ?? Loc.Get("Unknown");
        // A split under one occupier needs one region heading and two short lines.
        // On a phone that keeps both halves of the decision together above the buttons.
        var regions = _changes.Values.GroupBy(row => (row.Region, row.Controller))
            .OrderByDescending(group => group.Key.Controller == you && group.Any(row => row.Owner != you))
            .ThenByDescending(group => group.Any(row => row.Owner == you || row.NewOwner == you))
            .ThenBy(group => group.Key.Region).ThenBy(group => group.Key.Controller);
        foreach (var region in regions)
        {
            if (rowCount < maxRows)
            {
                var name = campaign.StateByMapIndex(region.Key.Region)?.DisplayName ??
                    Loc.Format("peace_offer.region_fallback", region.Key.Region);
                lines.Add(Loc.Format("peace.outcome.control", name, Country(region.Key.Controller)));
            }
            foreach (var group in region.GroupBy(change => change).OrderBy(group => group.Key.Kind == Disposition.Return)
                .ThenBy(group => group.Key.Kind).ThenBy(group => group.Key.Owner).ThenBy(group => group.Key.NewController))
            {
                if (rowCount++ >= maxRows) continue;
                var row = group.Key;
                var total = campaign.ProvinceMap.ProvincesOfState(row.Region).Length;
                var scope = group.Count() == total ? Loc.Format("peace.outcome.whole", total)
                    : Loc.Format("peace.outcome.part", group.Count(), total);
                var owner = Country(row.Owner);
                var result = row.Kind switch
                {
                    Disposition.Return when row.NewController == row.Owner => Loc.Format("peace.outcome.return", owner),
                    Disposition.Return => Loc.Format("peace.outcome.garrison", Country(row.NewController), owner),
                    Disposition.Independence => Loc.Format("peace.outcome.independent", owner),
                    Disposition.Ally => Loc.Format("peace.outcome.ally", owner, Country(row.NewOwner)),
                    Disposition.Offer => Loc.Format("peace.outcome.offer", owner, Country(row.NewOwner)),
                    _ => Loc.Format("peace.outcome.cession", owner, Country(row.NewOwner))
                };
                lines.Add(scope + " · " + result);
            }
        }
        return string.Join("\n", lines);
    }
}
