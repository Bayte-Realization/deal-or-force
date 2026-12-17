using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DealOrForce.Simulation;
using static DealOrForce.Simulation.EraAudit;

namespace DealOrForce.Tools;

/// <summary>
/// Day-end ownership deltas exclude occupation. A matching war is a same-day association,
/// not proof that its treaty caused every change. Multiple recipients of the same country's
/// last land share a (day, from_id) key. Count those keys once when measuring disappearances.
/// </summary>
internal sealed class EraWarAudit
{
    private readonly record struct Land(int Regions, int Provinces);

    private sealed class Ending(StrategicWar war)
    {
        public readonly StrategicWar War = war;
        public bool Signed;
        public int Transferred;
        public readonly HashSet<int> LostOwners = new();
        public bool LimitedBorder => War is { Limited: true, CivilConflict: false, Justification: "border_war" };
    }

    private readonly ushort[] _owners;
    private readonly ushort[] _regions;
    private readonly Dictionary<int, Land> _opening = new();
    private Dictionary<int, Land> _land;
    private readonly List<Ending> _ended = new();
    private readonly StringBuilder _wars = new("day,date,war_id,started_day,attacker_id,attacker,defender_id,defender,winner_id,justification,limited,civil,limited_border,peace_signed,annexed_provinces,matched_provinces,matched_lost_owners,reparations\n");
    private readonly StringBuilder _transfers = new("day,date,from_id,from_tag,to_id,to_tag,provinces,regions_before,regions_after,provinces_before,provinces_after,last_land,war_matches,war_id,limited_border,peace_signed\n");

    public EraWarAudit(Campaign c)
    {
        _owners = (ushort[])c.ProvinceMap.ProvinceToNation.Clone();
        _regions = (ushort[])c.ProvinceMap.ProvinceToState.Clone();
        _land = CountLand();
        foreach (var n in c.Nations)
            if (n.Movement is null && _land.TryGetValue(n.MapIndex, out var land))
                _opening[n.Id] = land;
    }

    // Count only regions that actually contain a province of this owner, including after splits.
    private Dictionary<int, Land> CountLand()
    {
        var counts = new Dictionary<int, Land>();
        var seen = new HashSet<(int, int)>();
        for (int p = 1; p < _owners.Length; ++p)
        {
            int owner = _owners[p], region = _regions[p];
            if (owner == 0) continue;
            var old = counts.GetValueOrDefault(owner);
            int added = region > 0 && seen.Add((owner, region)) ? 1 : 0;
            counts[owner] = new Land(old.Regions + added, old.Provinces + 1);
        }
        return counts;
    }

    public void Observe(Campaign c, Window window, int firstEntry)
    {
        _ended.Clear();
        foreach (var war in c.Wars)
            if (war is { Ended: true } && war.EndedDay == c.ElapsedDays) _ended.Add(new Ending(war));

        // The chronicle identifies the two signatories, but carries no war ID.
        for (int i = firstEntry; i < window.ChronicleEntries.Count; ++i)
        {
            var e = window.ChronicleEntries[i];
            if (e.Day == c.ElapsedDays && e.Kind == "peace_signed" &&
                Match(e.ActorId, e.TargetId, out _) is { } signed) signed.Signed = true;
        }

        var map = c.ProvinceMap;
        bool changed = !_owners.AsSpan().SequenceEqual(map.ProvinceToNation) ||
                       !_regions.AsSpan().SequenceEqual(map.ProvinceToState);
        if (!changed && _ended.Count == 0) return;
        var date = FormattableString.Invariant($"{c.Date.Year:D4}-{c.Date.Month:D2}-{c.Date.Day:D2}");
        if (changed) ObserveTransfers(c, date);
        // Include non-territorial settlements. Standard terms may pay an indemnity
        // without emitting the peace_signed chronicle marker.
        foreach (var end in _ended)
        {
            var w = end.War;
            var attacker = CsvEscape(c.NationById(w.AttackerId)?.Tag);
            var defender = CsvEscape(c.NationById(w.DefenderId)?.Tag);
            _wars.AppendLine(FormattableString.Invariant(
                $"{c.ElapsedDays},{date},{w.Id},{w.StartedDay},{w.AttackerId},{attacker},{w.DefenderId},{defender},{w.WinnerId},{CsvEscape(w.Justification)},{w.Limited},{w.CivilConflict},{end.LimitedBorder},{end.Signed},{w.AnnexedProvinces},{end.Transferred},{end.LostOwners.Count},{w.Reparations:R}"));
        }
    }

    private Ending Match(int from, int to, out int matches)
    {
        matches = 0;
        if (from < 0 || to < 0) return null;
        Ending found = null;
        foreach (var end in _ended)
            if (end.War.Opposes(from, to)) { found = end; matches++; }
        return matches == 1 ? found : null;
    }

    private void ObserveTransfers(Campaign c, string date)
    {
        var changes = new SortedDictionary<(int From, int To), int>();
        var owners = c.ProvinceMap.ProvinceToNation;
        for (int p = 1; p < owners.Length; ++p)
        {
            if (_owners[p] == owners[p]) continue;
            (int, int) key = (_owners[p], owners[p]);
            changes[key] = changes.GetValueOrDefault(key) + 1;
        }
        owners.CopyTo(_owners, 0);
        c.ProvinceMap.ProvinceToState.CopyTo(_regions, 0);
        var before = _land;
        _land = CountLand();
        foreach (var ((source, target), count) in changes)
        {
            var from = source > 0 ? c.NationByMapIndex(source) : null;
            var to = target > 0 ? c.NationByMapIndex(target) : null;
            var old = before.GetValueOrDefault(source);
            var now = _land.GetValueOrDefault(source);
            bool lost = old.Provinces > 0 && now.Provinces == 0;
            var end = Match(from?.Id ?? -1, to?.Id ?? -1, out int matches);
            if (end is not null)
            {
                end.Transferred += count;
                if (lost) end.LostOwners.Add(from.Id);
            }
            _transfers.AppendLine(FormattableString.Invariant(
                $"{c.ElapsedDays},{date},{from?.Id},{CsvEscape(from?.Tag)},{to?.Id},{CsvEscape(to?.Tag)},{count},{old.Regions},{now.Regions},{old.Provinces},{now.Provinces},{lost},{matches},{end?.War.Id},{end?.LimitedBorder},{end?.Signed}"));
        }
    }

    public void Write(string prefix, Campaign c, CountryPeriods periods)
    {
        File.WriteAllText(prefix + "_war_outcomes.csv", _wars.ToString());
        File.WriteAllText(prefix + "_land_transfers.csv", _transfers.ToString());
        using var file = new StreamWriter(prefix + "_country_survival.csv");
        file.WriteLine("nation_id,tag,opening_regions,opening_provinces,first_loss_day,final_regions,final_provinces,landed_at_end,movement_at_end");
        // Province ownership can return to an ID now representing a movement. Keep
        // those counts, but measure country survival by the same rule as CountryPeriods.
        var active = new HashSet<int>();
        foreach (var row in periods.Rows)
            if (row.EndDay is null) active.Add(row.NationId);
        foreach (var row in periods.Rows)
        {
            if (row.StartKind != "initial") continue;
            var start = _opening[row.NationId];
            var nation = c.NationById(row.NationId);
            var final = _land.GetValueOrDefault(nation.MapIndex);
            file.WriteLine(FormattableString.Invariant(
                $"{row.NationId},{CsvEscape(row.Tag)},{start.Regions},{start.Provinces},{row.EndDay},{final.Regions},{final.Provinces},{active.Contains(row.NationId)},{nation.Movement is not null}"));
        }
    }
}
