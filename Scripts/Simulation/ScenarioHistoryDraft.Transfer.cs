using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Position = DealOrForce.Simulation.ScenarioBorderMap.Position;
using Input = DealOrForce.Simulation.ScenarioBorderMap.Input;
using Entry = DealOrForce.Simulation.ProvinceOwnership.Entry;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    internal sealed record TransferInput(MapProvinceGrid From, string Text, Input Destination);
    internal readonly record struct BorderChange(int Source, int Province, Position Before, Position After, bool Nearest);
    internal sealed record TransferReview(string Source, string SourceText, Input Target, BorderChange[] Changes);

    internal TransferInput PrepareTransfer(ScenarioBorderMap map, string target, IEnumerable<string> packages)
    {
        CheckMap(map);
        if (target == map.MapId) throw new InvalidDataException(Loc.Get("scenario.border.different"));
        if (ScenarioBorderTable.Entries(map.ManagedText).Count == 0)
            throw new InvalidDataException(Loc.Get("scenario.border.empty"));
        return new(map.Surface.Grid, map.ManagedText, BorderInput(target, packages));
    }

    // Only the sparse managed rows are offered, and only after an explicit
    // request. No target grid or campaign is retained by the resulting review.
    internal static TransferReview PreviewTransfer(TransferInput input)
    {
        var target = new ScenarioBorderMap(input.Destination);
        var from = input.From;
        var to = target.Surface.Grid;
        if (from.Width != to.Width || from.Height != to.Height)
            throw new InvalidDataException(Loc.Get("scenario.border.geometry"));
        var walk = ProvinceCrosswalk.Build(from.MapId, from.Cells, from.ProvinceCount,
            to.MapId, to.Cells, to.ProvinceCount, from.StateOf, to.StateOf);
        var source = ScenarioBorderTable.Entries(input.Text).ToDictionary(row => row.Province);
        var plan = new TransferPlan(target);
        var represented = new HashSet<int>();
        for (var p = 1; p <= to.ProvinceCount; p++)
        {
            if (!target.IsLand(p) || !source.TryGetValue(walk.FromSource(p), out var row)) continue;
            plan.Add(row, p, nearest: false);
            represented.Add(row.Province);
        }
        // A small island may not win a majority anywhere. Show its best
        // overlap separately instead of omitting the province or guessing.
        foreach (var row in source.Values.Where(row => !represented.Contains(row.Province)))
            plan.Add(row, walk.ToTarget(row.Province), nearest: true);
        return new(from.MapId, input.Text, input.Destination, plan.Changes());
    }

    private sealed class TransferPlan(ScenarioBorderMap target)
    {
        private readonly Dictionary<int, BorderChange> _all = new();
        private readonly HashSet<int> _protected = ScenarioBorderTable.Entries(target.ManagedText)
            .Select(row => row.Province).ToHashSet();

        internal void Add(Entry row, int province, bool nearest)
        {
            if (!target.IsLand(province))
                throw new InvalidDataException(Loc.Format("scenario.border.no_match_fmt", row.Province));
            var before = target.Read(province);
            var proposed = new Position(row.Owner, row.Controller);
            if ((_protected.Contains(province) || target.IsAuthored(province)) && !SameBorder(before, proposed))
                throw new InvalidDataException(Loc.Format("scenario.border.protected_fmt", province));
            if (_all.TryGetValue(province, out var previous) && !SameBorder(previous.After, proposed))
                throw new InvalidDataException(Loc.Format("scenario.border.overlap_fmt", previous.Source, row.Province, province));
            _all.TryAdd(province, new(row.Province, province, before, proposed, nearest));
        }

        internal BorderChange[] Changes() => _all.Values.Where(row => !SameBorder(row.Before, row.After))
            .OrderBy(row => row.Province).ToArray();
    }

    internal bool AcceptTransfer(ScenarioBorderMap map, TransferReview review)
    {
        CheckMap(map);
        var target = review.Target;
        if (review.Source != map.MapId || map.ManagedText != review.SourceText ||
            target.Revision != _borderRevision || target.Scenario != Id ||
            target.ManagedText != _documents.GetValueOrDefault(target.ManagedPath))
            throw BorderStale();
        if (review.Changes.Length == 0) return false;
        var edits = review.Changes.ToDictionary(change => change.Province, change =>
            new Position(Tag(change.After.Owner), Tag(change.After.Controller)));
        var text = ScenarioBorderTable.Patch(target.ManagedText, edits);
        PushBorder(new(target.Map, review.Changes[0].Province, new(target.ManagedPath, target.ManagedText, text)));
        return true;
    }
}
