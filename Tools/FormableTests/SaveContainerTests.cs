using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DealOrForce.Simulation;

/// <summary>
/// The framed binary save ("BDF3", SaveContainer) of 18 November 2026: every older save still
/// loads as the same world, the new one comes back as it went - history to the bit - a damaged
/// one is refused rather than loaded wrong, and the history table reads files with fewer or
/// more columns than this version writes.
/// </summary>
static class SaveContainerTests
{
    public static void Run()
    {
        var campaign = Campaign.CreateBootstrap(61117);
        var state = campaign.States.First(s => s.NationMapIndex == campaign.Player.MapIndex);
        campaign.AttachProvinceTopology(ProvinceTopology.Build(
            Enumerable.Repeat((ushort)state.MapIndex, 512).ToArray(),
            Enumerable.Repeat((ushort)campaign.Player.MapIndex, 512).ToArray(), 32, 16, _ => false));
        campaign.Armies.Clear();
        foreach (var nation in campaign.Nations) TacticalDoctrines.EnsureShelves(nation);
        // A history with awkward numbers in every column: negative zero, subnormals, the
        // largest float, values JSON prints with seventeen digits. The binary table must give
        // back the same bits, and the JSON one the same values.
        campaign.History.Restore(SyntheticHistory(campaign), campaign.Defines);
        var folder = Path.Combine(Path.GetTempPath(), "dof-save-container-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        campaign.Defines.SaveTextFormat = false;
        var saved = SaveSystem.Save(folder, "framed", campaign, "tests");
        var framed = File.ReadAllBytes(Path.Combine(folder, "framed.dofsave"));
        // Reference values come from the world as it loads, not as it stood: Restore normalises
        // a few derived fields, and the claim is that every container restores the same world.
        var reference = SaveSystem.Load(folder, "framed", "tests");
        Check(reference.Success, "a framed save loads: " + reference.Warning);
        var fingerprint = CampaignFingerprint.Of(reference.Campaign);
        var history = HistoryDigest(reference.Campaign);
        Check(HistoryDigest(campaign) == history, "the framed save brings back the history bit for bit");
        Check(Encoding.ASCII.GetString(framed, 0, 4) == "BDF3", "a binary save is written framed (BDF3)");
        using (var header = new MemoryStream(framed))
        {
            var h = SaveContainer.ReadHeader(header);
            Check(h.Version == SaveContainer.ContainerVersion && h.FormatVersion == SaveSystem.FormatVersion &&
                  h.Sections.Length == 3 && h.Sections.All(s => s.Codec == SaveContainer.BrotliCodec && s.Level == 1) &&
                  h.Find(SaveContainer.GraphSection) is not null &&
                  h.Find(SaveContainer.HistorySection) is not null &&
                  h.Find(SaveContainer.PopulationSection) is not null,
                "the header names the container version, format version, three Brotli quality-1 sections");
            Check(h.Sections.Sum(s => s.StoredLength) + h.Length == framed.Length, "section lengths add up to the file");
        }
        Check(saved.Checksum.Length == 64 && saved.CompressedBytes == framed.Length, "the save reports its checksum and size");

        // Every older generation of the same world, made from the text save the way each one
        // was written: plain JSON, with a byte-order mark, gzip, and Brotli under "BDF2".
        campaign.Defines.SaveTextFormat = true;
        var textSaved = SaveSystem.Save(folder, "text", campaign, "tests");
        var plain = File.ReadAllBytes(Path.Combine(folder, "text.dofsave"));
        Check(plain[0] == (byte)'{', "the text save is still the editable JSON the setting chose");
        Check(textSaved.CompressedBytes == plain.Length && textSaved.Checksum.Length == 0,
            "the streamed text save reports its exact file size and has no checksum");
        using (var json = JsonDocument.Parse(plain))
        {
            var ledger = json.RootElement.GetProperty("History");
            Check(ledger.EnumerateObject().Any() && !ledger.GetRawText().Contains('\n'),
                "the history stays compact inside the readable JSON");
        }
        var variants = new Dictionary<string, byte[]>
        {
            ["text"] = plain,
            ["bom"] = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(plain).ToArray(),
        };
        using (var output = new MemoryStream())
        {
            using (var zip = new GZipStream(output, CompressionLevel.Fastest, true)) zip.Write(plain);
            variants["gzip"] = output.ToArray();
        }
        foreach (var level in new[] { CompressionLevel.Optimal, CompressionLevel.Fastest })
            using (var output = new MemoryStream())
            {
                output.Write("BDF2"u8);
                using (var zip = new BrotliStream(output, level, true)) zip.Write(plain);
                variants["bdf2_" + level.ToString().ToLowerInvariant()] = output.ToArray();
            }
        using (var output = new MemoryStream())
        {
            SaveContainer.Write(output, s => s.Write(plain), campaign.History.Export(), SaveContainer.BrotliCodec, 1, SaveSystem.FormatVersion);
            var bytes2 = output.ToArray();
            using var h2Stream = new MemoryStream(bytes2);
            var h2 = SaveContainer.ReadHeader(h2Stream);
            Check(h2.Sections.Length == 2 && h2.Find(SaveContainer.PopulationSection) is null,
                "legacy 2-section BDF3 contains only GraphSection and HistorySection");
            variants["bdf3_two_sections"] = bytes2;
        }
        foreach (var (name, bytes) in variants)
        {
            File.WriteAllBytes(Path.Combine(folder, name + ".dofsave"), bytes);
            var loaded = SaveSystem.Load(folder, name, "tests");
            Check(loaded.Success, $"an older save ({name}) still loads: {loaded.Warning}");
            Check(CampaignFingerprint.Of(loaded.Campaign) == fingerprint && HistoryDigest(loaded.Campaign) == history,
                $"an older save ({name}) restores the same world and the same history as the framed one");
        }
        // Previous .dfsave, .bdfsave, and .bdfsave.json extension variants still list and load identically.
        File.WriteAllBytes(Path.Combine(folder, "prev_ext.dfsave"), framed);
        var prevExt = SaveSystem.Load(folder, "prev_ext", "tests");
        Check(prevExt.Success && SaveSystem.List(folder).Any(m => m.Slot == "prev_ext" && m.FormatLabel == "DOF3") &&
              CampaignFingerprint.Of(prevExt.Campaign) == fingerprint && HistoryDigest(prevExt.Campaign) == history,
            "a legacy .dfsave still lists and loads identically");
        File.WriteAllBytes(Path.Combine(folder, "legacy_ext.bdfsave"), framed);
        var legacyExt = SaveSystem.Load(folder, "legacy_ext", "tests");
        Check(legacyExt.Success && SaveSystem.List(folder).Any(m => m.Slot == "legacy_ext" && m.FormatLabel == "DOF3") &&
              CampaignFingerprint.Of(legacyExt.Campaign) == fingerprint && HistoryDigest(legacyExt.Campaign) == history,
            "a legacy .bdfsave still lists and loads identically");
        File.WriteAllBytes(Path.Combine(folder, "legacy.bdfsave.json"), plain);
        var legacy = SaveSystem.Load(folder, "legacy", "tests");
        Check(legacy.Success && CampaignFingerprint.Of(legacy.Campaign) == fingerprint, "a legacy .bdfsave.json still loads");

        // The slot list reads the framed file's embedded metadata from its first section.
        var listed = SaveSystem.List(folder).FirstOrDefault(m => m.Slot == "framed");
        Check(listed is not null && listed.NationTag == campaign.Player.Tag && listed.CompressedBytes == framed.Length &&
              listed.FormatLabel == "DOF3",
            "the save list reads a framed slot's metadata");

        // Damage. Each of these must be refused, never loaded as some other world.
        Refused(folder, "truncated", framed.Take(framed.Length - 1).ToArray(), "a framed save missing its last byte");
        Refused(folder, "half", framed.Take(framed.Length / 2).ToArray(), "a framed save cut in half");
        Refused(folder, "header-only", framed.Take(90).ToArray(), "a framed save that is only its header");
        foreach (var at in new[] { 12, 30, 50, 100, framed.Length / 3, framed.Length / 2, framed.Length - 10 })
        {
            var flipped = (byte[])framed.Clone();
            flipped[at] ^= 0x10;
            Refused(folder, "flip" + at, flipped, $"a framed save with one bit flipped at byte {at}");
        }
        var longer = framed.Concat(new byte[] { 0 }).ToArray();
        // A trailing byte is not covered by any section; it is the one change that is harmless,
        // and the reader may load it. It must not load a different world.
        File.WriteAllBytes(Path.Combine(folder, "longer.dofsave"), longer);
        var longerLoaded = SaveSystem.Load(folder, "longer", "tests");
        Check(!longerLoaded.Success || CampaignFingerprint.Of(longerLoaded.Campaign) == fingerprint,
            "a trailing byte never loads as another world");

        // Stored (uncompressed) sections: nothing but the checksum stands between a flipped bit
        // in a figure and a wrong chart. This is the case the checksum exists for.
        var payload = SaveSystem.CampaignSave.Capture(campaign, "tests");
        using (var stored = new FileStream(Path.Combine(folder, "stored.dofsave"), FileMode.Create, FileAccess.ReadWrite))
            SaveSystem.WriteBinary(stored, payload, null, SaveContainer.StoredCodec, 0);
        var storedBytes = File.ReadAllBytes(Path.Combine(folder, "stored.dofsave"));
        var storedLoaded = SaveSystem.Load(folder, "stored", "tests");
        Check(storedLoaded.Success && CampaignFingerprint.Of(storedLoaded.Campaign) == fingerprint &&
              HistoryDigest(storedLoaded.Campaign) == history, "an uncompressed framed save round-trips");
        var figure = (byte[])storedBytes.Clone();
        figure[^5] ^= 0x01;
        Refused(folder, "stored-figure", figure, "an uncompressed save with one figure's last bit changed");

        CheckDecodedTables(framed);
        Directory.Delete(folder, recursive: true);
        Console.WriteLine("PASS save container: framed save, older saves, damage and history columns");
    }

    static void CheckDecodedTables(byte[] framed)
    {
        HistoryColumns();
        DiskTableOwnership(framed);
        ReusableTables(framed);
        OlderLedgerFirst();
    }

    static void DiskTableOwnership(byte[] framed)
    {
        using var stream = new MemoryStream(framed);
        var payload = SaveSystem.ReadBinary(stream, reserveHistory: true);
        var (key, rows) = payload.History.First();
        var original = CollectionsMarshal.AsSpan(rows);
        var population = payload.PopulationSoaSnapshot;
        var world = payload.RestoreDiskPayload();
        Check(rows.Capacity > rows.Count && ReferenceEquals(world.History.ForNation(key), rows) &&
              original == CollectionsMarshal.AsSpan(rows), "a disk restore keeps the pre-sized history storage");
        Check(population.IsBound && ReferenceEquals(world.Population, population),
            "a disk restore binds the decoded population store directly");
        Check(payload.History is null && payload.PopulationSoaSnapshot is null,
            "the disk payload releases both transferred tables");
    }

    static void ReusableTables(byte[] framed)
    {
        using var stream = new MemoryStream(framed);
        var payload = SaveSystem.ReadBinary(stream);
        var (key, rows) = payload.History.First();
        var population = payload.PopulationSoaSnapshot;
        var first = payload.Restore();
        var size = population.Size[0];
        first.Population.Size[0] = size + 1;
        ((List<NationHistorySample>)first.History.ForNation(key)).Clear();
        var next = payload.Restore();
        Check(rows.Count > 0 && next.History.ForNation(key).SequenceEqual(rows) &&
              !ReferenceEquals(next.History.ForNation(key), rows), "repeated restores own separate history lists");
        Check(population.Size[0] == size && next.Population.Size[0] == size &&
              !ReferenceEquals(next.Population, population), "repeated restores own separate population columns");
    }

    static void OlderLedgerFirst()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            SaveHistoryTable.Write(writer, new()
            {
                [1] = new() { Row(7, 1) }, [2] = new() { Row(70, 2) }, [3] = null, [4] = new()
            });
        stream.Position = 0;
        using var reader = new BinaryReader(stream);
        var table = SaveHistoryTable.Read(reader, reserveHistory: true);
        var history = new CampaignHistory();
        history.Restore(table, takeOwnership: true);
        Check(table[1].Capacity == 1 && table[2].Capacity > 1 && history.Size() == (4, 2),
            "a newer ledger read later corrects the capacity of an archived one and keeps empty rows");
    }

    /// <summary>A file written before a column was appended reads the new column as zero; a
    /// file with a column this version does not know skips it; a new version is refused.</summary>
    static void HistoryColumns()
    {
        var table = new Dictionary<int, List<NationHistorySample>>
        {
            [3] = new() { Row(7, 1.5f), Row(14, -2.25f) },
            [9] = new(),
            [11] = null,
        };
        Dictionary<int, List<NationHistorySample>> RoundTrip(int columns, ushort? version = null)
        {
            using var memory = new MemoryStream();
            using (var writer = new BinaryWriter(memory, Encoding.UTF8, leaveOpen: true))
                SaveHistoryTable.Write(writer, table, columns);
            if (version is { } v) { memory.Position = 0; memory.Write(BitConverter.GetBytes(v)); }
            memory.Position = 0;
            using var reader = new BinaryReader(memory);
            var back = SaveHistoryTable.Read(reader);
            Check(memory.Position == memory.Length, $"a {columns}-column table is read to its end");
            return back;
        }
        var same = RoundTrip(SaveHistoryTable.Columns);
        Check(same[3].SequenceEqual(table[3]) && same[9].Count == 0 && same[11] is null, "the history table round-trips");
        var older = RoundTrip(SaveHistoryTable.Columns - 1);
        Check(older[3].Select(s => s with { ArmsPriceIndex = 0 }).SequenceEqual(table[3].Select(s => s with { ArmsPriceIndex = 0 })) &&
              older[3].All(s => s.ArmsPriceIndex == 0),
            "a file written before the last history column existed loads, the new column reading as zero");
        var oldest = RoundTrip(1);
        Check(oldest[3].Select(s => s.Day).SequenceEqual(new[] { 7, 14 }) && oldest[3].All(s => s.Gdp == 0 && s.ArmsPriceIndex == 0),
            "a file with only the day column loads with every figure zero");
        var newer = RoundTrip(SaveHistoryTable.Columns + 3);
        Check(newer[3].SequenceEqual(table[3]), "a file with columns this version does not know skips them");
        try
        {
            RoundTrip(SaveHistoryTable.Columns, version: SaveHistoryTable.Version + 1);
            Check(false, "a history table of a newer version is refused");
        }
        catch (InvalidDataException) { Check(true, "a history table of a newer version is refused, not misread"); }

        // A damaged row count (the checksum is judged after the read) is refused before it can
        // ask for gigabytes: version u16, columns u16, count i32, key i32, then the rows at 12.
        using (var memory = new MemoryStream())
        {
            using (var writer = new BinaryWriter(memory, Encoding.UTF8, leaveOpen: true))
                SaveHistoryTable.Write(writer, table);
            memory.Position = 12;
            memory.Write(BitConverter.GetBytes(int.MaxValue));
            memory.Position = 0;
            try
            {
                SaveHistoryTable.Read(new BinaryReader(memory));
                Check(false, "a history table with a damaged row count is refused");
            }
            catch (InvalidDataException) { Check(true, "a history table with a damaged row count is refused without allocating it"); }
        }
    }

    static NationHistorySample Row(int day, float seed) =>
        new(day, seed, seed * 2, seed * 3, seed * 4, seed * 5, seed * 6, seed * 7, seed * 8, seed * 9, seed * 10,
            seed * 11, seed * 12, seed * 13, seed * 14, seed * 15, seed * 16, seed * 17, seed * 18, seed * 19, seed * 20, seed * 21);

    static Dictionary<int, List<NationHistorySample>> SyntheticHistory(Campaign campaign)
    {
        var random = new Random(18);
        var awkward = new[] { -0f, float.Epsilon, float.MaxValue, -float.MaxValue, 0.1f, 1f / 3f, 123456.789f, 1e-30f };
        var table = new Dictionary<int, List<NationHistorySample>>();
        foreach (var nation in campaign.Nations.Take(40))
        {
            var series = new List<NationHistorySample>();
            for (var week = 0; week < 30; week++)
            {
                float F(int column) => (week + column) % 9 == 0 ? awkward[(week + column) % awkward.Length]
                    : (float)(random.NextDouble() * 2000 - 1000);
                series.Add(new NationHistorySample(week * 7, F(1), F(2), F(3), F(4), F(5), F(6), F(7), F(8), F(9), F(10),
                    F(11), F(12), F(13), F(14), F(15), F(16), F(17), F(18), F(19), F(20), F(21)));
            }
            table[nation.Id] = series;
        }
        return table;
    }

    /// <summary>The history as its bits, in key order: CampaignFingerprint leaves the ledger out.</summary>
    internal static string HistoryDigest(Campaign campaign)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var table = campaign.History.Export();
        using var memory = new MemoryStream();
        using (var writer = new BinaryWriter(memory, Encoding.UTF8, leaveOpen: true))
            SaveHistoryTable.Write(writer, table.OrderBy(e => e.Key).ToDictionary(e => e.Key, e => e.Value));
        return Convert.ToHexString(SHA256.HashData(memory.ToArray()))[..16];
    }

    static void Refused(string folder, string slot, byte[] bytes, string what)
    {
        File.WriteAllBytes(Path.Combine(folder, slot + ".dofsave"), bytes);
        var loaded = SaveSystem.Load(folder, slot, "tests");
        Check(!loaded.Success, what + " is refused" + (loaded.Success ? "" : $" ({loaded.Warning})"));
    }

    static void Check(bool ok, string note)
    {
        if (!ok) throw new Exception("FAIL save container: " + note);
        Console.WriteLine("PASS save container: " + note);
    }
}
