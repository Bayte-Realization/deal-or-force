using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>Source raster for Tools/bake-scenario-plates.py, after the historical
/// world has been matched to the actual provinces but before the first tick.</summary>
internal static class ScenarioPlatesReport
{
    [SimBenchReport("--scenario-plate", SimBenchPhase.PreWarm,
        Description = "Export day-zero land ownership, colours and capitals to a gzip atlas source")]
    public static int Run(SimBenchContext ctx)
    {
        var path = ctx.Arg("--scenario-plate");
        var world = ctx.Campaign;
        if (string.IsNullOrWhiteSpace(path) || !ctx.Mapped || world.ProvinceMap is not { } map ||
            world.ElapsedHours != 0 || ctx.Has("--load") || ctx.Has("--split-regions"))
            throw new InvalidOperationException("Use --scenario ID --map-pack world_standard --scenario-plate FILE on a new world.");

        var header = new
        {
            scenario = world.ScenarioId, seed = world.Seed, width = map.Width, height = map.Height,
            countries = world.Nations.Where(n => n.MapIndex > 0 && world.HasOwnedLand(n))
                .OrderBy(n => n.MapIndex)
                .Select(n => new { id = n.MapIndex, tag = n.Tag, colour = n.Color,
                    lon = n.CapitalLongitude, lat = n.CapitalLatitude, population = n.Population,
                    name = n.DisplayName, flag = n.CustomFlag, gdp = n.Gdp, cash = n.Treasury,
                    subject = n.SubjectType, overlord = n.IsSubject ? world.NationById(n.OverlordId)?.Tag : null }).ToArray()
        };
        // JSON header + LF, then one little-endian ushort per cell in map order.
        // Sea is zero. Unclaimed land must not take on the modern owner's colour.
        using var output = File.Create(path);
        using var compressed = new GZipStream(output, CompressionLevel.Fastest);
        compressed.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(header) + "\n"));
        var row = new byte[map.Width * 2];
        for (int y = 0, cell = 0; y < map.Height; y++)
        {
            for (int x = 0; x < row.Length; x += 2)
            {
                var province = map.CellToProvince[cell++];
                var holder = map.ProvinceToNation[province];
                var id = province == 0 ? 0 : holder == 0 ? ushort.MaxValue : holder;
                row[x] = (byte)id;
                row[x + 1] = (byte)(id >> 8);
            }
            compressed.Write(row);
        }
        Console.WriteLine($"SCENARIO_PLATE scenario={world.ScenarioId} countries={header.countries.Length} provinces={map.ProvinceCount} cells={map.Width}x{map.Height}");
        return 0;
    }
}
