using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static class IslandRegionsReport
{
    // A complete archipelago can include several large neighbours of the original
    // one-pixel mistakes. Compare actual attached maps, including cached topologies.
    private static readonly (string Region, string Early, string Industrial, string Modern, int[] Standard, int[] Compact, int[] Tactical)[] Samples =
    [
        ("es_cn", "ESP", "ESP", "ESP", [23819, 23975, 23996, 24051, 24173, 24197, 24303], [7035, 7088, 7099, 7124, 7161, 7171, 7203], [12829, 12937, 12950, 12992, 13063, 13085, 13152]),
        ("es_ib", "ESP", "ESP", "ESP", [20061, 20088, 20402, 20533, 20555, 33906], [5578, 5593, 5720, 5780, 5787, 10138], [10265, 10288, 10494, 10602, 10613, 18261]),
        ("ec_w", "-", "ECU", "ECU", [1, 166, 241, 272, 283, 390, 401, 33644, 34129, 34136], [1, 103, 127, 152, 194, 198, 9876, 10361, 10368], [1, 135, 181, 213, 287, 297, 17998, 18484, 18491]),
        ("co_sap", "-", "COL", "COL", [29753, 30080], [8791, 8883], [16083, 16233]),
        ("ve_w", "-", "-", "VEN", [30340, 30367, 30368, 30369, 30679], [8958, 8964, 8965, 8966, 9054], [16348, 16365, 16366, 16367, 16504]),
        ("cn_xs", "-", "-", "CHN", [34056, 34058], [10288, 10290], [18411, 18413]),
        ("mx_alc", "-", "-", "MEX", [34012, 34013], [10244, 10245], [18367, 18368]),
        ("gn_du", "-", "-", "GIN", [34084], [10316], [18439]),
        ("pe_lim", "VPE", "PER", "PER", [33698], [9930], [18053]),
        ("co_vac", "VPE", "COL", "COL", [32924], [9672], [17601]),
        ("es_gr", "ESP", "ESP", "ESP", [33936], [10168], [18291]),
        ("ve_o", "VPE", "VEN", "VEN", [30624, 30754], [9039, 9079], [16481, 16539]),
    ];

    [SimBenchReport("--island-regions-only", SimBenchPhase.PreWarm, Order = 47,
        Description = "Check the island regions and coastal outliers in the selected scenario and map")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var map = c.ProvinceMap;
        if (map is null) throw new InvalidOperationException("Missing map");
        int failures = 0, checkedCount = 0;
        foreach (var sample in Samples)
        {
            // The merged coast only reuses two IDs outside the sampled islands.
            var provinces = (c.MapId, map.ProvinceCount) switch
            {
                (MapCatalog.StandardId, 34140) or (OpeningMap.Standard2024, 34138) => sample.Standard,
                (MapCatalog.CompactId, 10370) or (OpeningMap.Compact2024, 10368) => sample.Compact,
                (MapCatalog.TacticalId, 18493) or (OpeningMap.Tactical2024, 18491) => sample.Tactical,
                _ => throw new InvalidOperationException("This check needs a shipped world map")
            };
            string expectedOwner = c.ScenarioId switch
            {
                "1619" => sample.Early,
                "1854" => sample.Industrial,
                "1986" or "2024" or "2024_neutral" => sample.Modern,
                _ => throw new InvalidOperationException("This check needs a shipped scenario")
            };
            foreach (int p in provinces)
            {
                var state = c.StateByMapIndex(map.ProvinceToState[p]);
                var owner = c.NationByMapIndex(map.ProvinceToNation[p])?.Tag ?? "-";
                var controller = c.NationByMapIndex(c.ProvinceController[p])?.Tag ?? "-";
                Console.WriteLine($"ISLAND {sample.Region} {p} {state?.Id} {state?.Population} {owner} {controller}");
                if (state?.Id != sample.Region || map.IsWater(p) || !map.ProvincesOfState(state.MapIndex).Contains(p)
                    || owner != expectedOwner || controller != expectedOwner
                    || (expectedOwner == "-" && state.Population != 0)
                    || (sample.Region == "mx_alc" && state.Population != 0)
                    || (expectedOwner != "-" && sample.Region != "mx_alc" && state.Population <= 0))
                {
                    Console.Error.WriteLine($"Invalid island {sample.Region}, province {p}, expected {expectedOwner}");
                    failures++;
                }
                checkedCount++;
            }
        }
        foreach (var n in c.Nations.Where(n => n.Tag is "ESP" or "ECU" or "VEN" or "CHN" or "MEX" or "COL" or "GIN" or "PER"))
        {
            long total = c.StatesOf(n).Sum(s => s.Population);
            Console.WriteLine($"NATION {n.Tag} {n.Population} {total} {n.CapitalStateMapIndex}");
            if (n.Population != total || n.Tag == "GIN" && n.CapitalStateMapIndex != 1012)
                failures++;
        }
        Console.WriteLine($"ISLAND_RESULT scenario={c.ScenarioId} provinces={map.ProvinceCount} checked={checkedCount} failures={failures}");
        return failures == 0 ? 0 : 1;
    }
}
