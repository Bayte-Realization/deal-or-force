using System.Diagnostics;
using System.Linq;
using DealOrForce.Simulation;

static partial class ScenarioMapConversionTests
{
    private static void CheckCache(MapProvinceGrid standard, ProvinceCrosswalk toCompact, string cache)
    {
        var clock = Stopwatch.StartNew();
        var cached = ProvinceCrosswalk.Between(MapCatalog.StandardId, MapCatalog.CompactId, standard, cache);
        var firstMs = clock.ElapsedMilliseconds;
        clock.Restart();
        var again = ProvinceCrosswalk.Between(MapCatalog.StandardId, MapCatalog.CompactId, null, cache);
        var secondMs = clock.ElapsedMilliseconds;
        Check(again.SourceOf.SequenceEqual(cached.SourceOf) && again.TargetOf.SequenceEqual(cached.TargetOf) &&
              again.SourceOf.SequenceEqual(toCompact.SourceOf),
            $"the crosswalk is kept in the cache and read back the same ({firstMs} ms built, {secondMs} ms read)");
        Check(secondMs < firstMs, "and reading it back is quicker than building it");

        // A supplied grid uses the local cache. With no grid the game first verifies
        // the packaged table. Keep the two paths distinct and compare both directions.
        clock.Restart();
        var repeated = ProvinceCrosswalk.Between(MapCatalog.StandardId, MapCatalog.CompactId, standard, cache);
        var repeatMs = clock.Elapsed.TotalMilliseconds;
        Check(SameCrosswalk(repeated, cached) && repeatMs < firstMs,
            $"same-grid cache hit is exact and quicker ({repeatMs:F2} ms)");
        for (int pass = 2; pass <= 3; pass++)
        {
            clock.Restart();
            var fromFiles = ProvinceCrosswalk.Resolve(MapCatalog.StandardId, MapCatalog.CompactId, null,
                cache, allowPrepared: true, useCache: true, out var prepared);
            var elapsed = clock.Elapsed.TotalMilliseconds;
            Check(SameCrosswalk(fromFiles, cached),
                $"without a supplied grid #{pass} both directions agree (prepared={prepared}, {elapsed:F2} ms)");
        }
    }

    private static bool SameCrosswalk(ProvinceCrosswalk read, ProvinceCrosswalk cached) =>
        read.SourceOf.SequenceEqual(cached.SourceOf) && read.TargetOf.SequenceEqual(cached.TargetOf);
}
