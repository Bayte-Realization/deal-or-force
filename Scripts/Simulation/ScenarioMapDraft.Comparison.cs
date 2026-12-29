using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioMapDraft
{
    // One small political layer, not a second world document or a replay of the bounded undo stack.
    // The reference is immutable, including if the author undoes past the most recent Save.
    public sealed record Place(string Name, string Tag, long Population, string Capital, int CapitalProvince, int TemporarySeat);
    public readonly record struct Difference<T>(int Id, T Before, T After);
    public sealed record MapComparison(int ChangedProvinces, IReadOnlyList<Difference<Cell>> Samples,
        IReadOnlyList<Difference<Place>> Countries, IReadOnlyList<Difference<Place>> Regions,
        int RegionsBefore, int RegionsAfter, decimal ResidentsBefore, decimal ResidentsAfter)
    {
        public bool HasChanges => ChangedProvinces != 0 || Countries.Count != 0 || Regions.Count != 0;
    }

    private sealed record MapReference(Cell[] Layer, Dictionary<int, Place> Countries, Dictionary<int, Place> Regions);
    private MapReference _reference;

    private Dictionary<int, Place> Places(bool country) => _world[country ? "Nations" : "States"].AsArray()
        .ToDictionary(n => n["MapIndex"].GetValue<int>(), n => new Place(n["Name"]?.GetValue<string>() ?? "",
            n[country ? "Tag" : "NationId"]?.GetValue<string>() ?? "", n["Population"]?.GetValue<long>() ?? 0,
            country ? n["CapitalName"]?.GetValue<string>() ?? "" : "",
            country ? n["CapitalProvinceId"]?.GetValue<int>() ?? 0 : 0,
            country ? n["GovernmentSeatProvinceId"]?.GetValue<int>() ?? 0 : 0));

    private MapReference CaptureReference() =>
        new(Enumerable.Range(0, ProvinceCount + 1).Select(Read).ToArray(), Places(true), Places(false));

    public MapComparison CompareMap()
    {
        var changed = 0;
        var samples = new List<Difference<Cell>>();
        for (int p = 1; p <= ProvinceCount; p++)
        {
            var before = _reference.Layer[p];
            var after = Read(p);
            if (before == after) continue;
            changed++;
            if (samples.Count < 12) samples.Add(new(p, before, after));
        }
        var regions = Places(false);
        return new(changed, samples, Changes(_reference.Countries, Places(true)), Changes(_reference.Regions, regions),
            _reference.Regions.Count, regions.Count, _reference.Regions.Values.Sum(r => (decimal)r.Population),
            regions.Values.Sum(r => (decimal)r.Population));

        static Difference<Place>[] Changes(Dictionary<int, Place> before, Dictionary<int, Place> after) =>
            before.Keys.Union(after.Keys).Order().Select(id =>
                new Difference<Place>(id, before.GetValueOrDefault(id), after.GetValueOrDefault(id)))
                .Where(row => row.Before != row.After).ToArray();
    }
}
