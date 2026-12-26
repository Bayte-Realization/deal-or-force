using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace DealOrForce.Simulation;

internal sealed partial record ScenarioHistorySource
{
    // One binding per fresh read. Reopening the same id must invalidate every
    // lazy catalogue, including rulers, faction definitions and personnel.
    internal sealed class Binding
    {
        private static long _generation;
        internal readonly string StockDirectory;
        internal readonly long Generation = Interlocked.Increment(ref _generation);
        private readonly Dictionary<string, string[]> _opening = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _substitutions = new(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _additions = new(StringComparer.OrdinalIgnoreCase);
        private readonly IReadOnlyDictionary<string, string> _local;

        internal Binding(string stock, ScenarioManifest manifest, IReadOnlyDictionary<string, string> files)
        {
            StockDirectory = stock;
            _local = files;
            foreach (var category in Categories)
                _opening[category] = files.Where(f => f.Key.StartsWith(category + "/", StringComparison.Ordinal))
                    .Select(f => f.Value).ToArray();
            if (files.Count > _opening.Values.Sum(items => items.Length))
                IndexOverrides(StockDetails(ScenarioWorld.PackageOf(stock), manifest));
        }

        private void IndexOverrides(Dictionary<string, string> stock)
        {
            foreach (var (key, path) in _local)
            {
                var category = key.Split('/')[0];
                if (_opening.ContainsKey(category) || category == Provinces) continue;
                if (stock.TryGetValue(key, out var original)) _substitutions.Add(original, path);
                else
                {
                    if (!_additions.TryGetValue(category, out var files)) _additions[category] = files = new();
                    files.Add(path);
                }
            }
        }

        internal bool TryFiles(string category, out string[] files) => _opening.TryGetValue(category, out files);

        internal bool HasCategory(string category) =>
            _local.Keys.Any(key => key.StartsWith(category + "/", StringComparison.Ordinal));

        internal IEnumerable<ProvinceTable> Borders(string mapId) => Tables(_local, mapId);

        // A stock file retains its place in its original layer. This matters for
        // inherited state population weights and for later mods that patch files.
        internal string Replace(string file) => _substitutions.GetValueOrDefault(file, file);

        internal IReadOnlyList<string> Extras(string category) =>
            _additions.TryGetValue(category, out var files) ? files : Array.Empty<string>();

        internal bool HasReplacements(IReadOnlyList<string> files) =>
            _substitutions.Count > 0 && files.Any(_substitutions.ContainsKey);

        internal void ValidateOpening()
        {
            var seen = new HashSet<(string Key, string A, string B)>();
            foreach (var (key, path) in _local)
            {
                ContentWorkbench.RejectLinks(path);
                ScenarioHistoryDraft.ValidateText(key, File.ReadAllText(path), seen);
            }
        }
    }
}
