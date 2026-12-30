using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static class MapCrosswalkReport
{
    [SimBenchReport("--prepare-map-crosswalks", SimBenchPhase.PreCampaign,
        Description = "Prepare the province tables from Standard to all other shipped world maps.")]
    public static int Prepare(SimBenchContext ctx)
    {
        var folder = ctx.Arg("--prepare-map-crosswalks");
        if (string.IsNullOrWhiteSpace(folder)) return 2;
        Directory.CreateDirectory(folder);
        foreach (var target in MapCatalog.ShippedGrids.Where(id => id != MapCatalog.StandardId))
        {
            if (!MapCatalog.SetActiveMap(target)) return 2;
            var source = MapCatalog.StandardId;
            var inputs = ProvinceCrosswalk.InputDigest(MapProvinceGrid.FilesOf(source), MapProvinceGrid.FilesOf(target));
            var original = Build(target);
            using var memory = new MemoryStream();
            using (var binary = new BinaryWriter(memory, Encoding.UTF8, leaveOpen: true)) original.WriteTables(binary);
            var tables = memory.ToArray();
            var path = Path.Combine(folder, $"{source}-{target}.json");
            using (var file = File.Create(path))
            using (var writer = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString("format", ProvinceCrosswalk.PreparedFormat);
                writer.WriteString("from", source);
                writer.WriteString("to", target);
                writer.WriteString("inputs_sha256", Convert.ToHexString(inputs));
                writer.WriteString("tables_sha256", Convert.ToHexString(SHA256.HashData(tables)));
                writer.WriteBase64String("tables", tables);
                writer.WriteEndObject();
            }
            if (!ProvinceCrosswalk.TryPrepared(path, source, target, inputs, out var saved) || !Same(original, saved))
                throw new InvalidDataException($"Prepared table changed the mapping for {target}");
            inputs[0] ^= 1;
            if (ProvinceCrosswalk.TryPrepared(path, source, target, inputs, out _))
                throw new InvalidDataException($"Accepted a different map for {target}");
            Console.WriteLine($"CROSSWALK_WRITTEN {source}->{target} bytes={new FileInfo(path).Length} exact=True rejectChanged=True");
        }
        return 0;
    }

    [SimBenchReport("--crosswalk-profile", SimBenchPhase.PreCampaign,
        Description = "Compare both directions of the raw and prepared tables in ABBA order, without local caches.")]
    public static int Benchmark(SimBenchContext ctx)
    {
        foreach (var target in MapCatalog.ShippedGrids.Where(id => id != MapCatalog.StandardId))
        {
            if (!MapCatalog.SetActiveMap(target)) return 2;
            ProvinceCrosswalk first = null;
            foreach (bool prepared in new[] { false, true, true, false })
            {
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                long ticks = Stopwatch.GetTimestamp();
                var walk = ProvinceCrosswalk.Resolve(MapCatalog.StandardId, target, null, null,
                    allowPrepared: prepared, useCache: false, out var usedPrepared);
                var ms = Stopwatch.GetElapsedTime(ticks).TotalMilliseconds;
                bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                first ??= walk;
                bool equal = Same(first, walk);
                Console.WriteLine($"CROSSWALK_ABBA target={target} prepared={usedPrepared} ms={ms:F2} kb={bytes / 1024} equal={equal}");
                if (!equal || prepared != usedPrepared) return 1;
            }
        }
        return 0;
    }

    private static ProvinceCrosswalk Build(string target)
    {
        var a = MapProvinceGrid.Load(MapCatalog.StandardId);
        var b = MapProvinceGrid.Load(target);
        return ProvinceCrosswalk.Build(a.MapId, a.Cells, a.ProvinceCount, b.MapId, b.Cells, b.ProvinceCount, a.StateOf, b.StateOf);
    }

    private static bool Same(ProvinceCrosswalk a, ProvinceCrosswalk b) =>
        a.SourceOf.AsSpan().SequenceEqual(b.SourceOf) && a.TargetOf.AsSpan().SequenceEqual(b.TargetOf);
}
