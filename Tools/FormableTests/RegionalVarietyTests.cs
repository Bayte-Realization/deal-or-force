using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class RegionalVarietyTests
{
    private const int Height = 64;
    private const int MinimumUnique = 6;
    private sealed record Family(string Parent, string Origins);
    private sealed record Sample(string Parent, string Tag, string Origin, FlagRaster Raster, string[] Marks)
    {
        public string Id => $"{Parent}/{Tag}/{Origin}";
        public string Hash { get; } = Convert.ToHexString(SHA256.HashData(Raster.Pixels));
    }

    // Controlled secessions, not a reconstruction of political borders. IDs from common/states,
    // with Edinburgh and Glasgow from map_data/cities. The SCO case in 1854 models a restored
    // Scotland. The eight allocated tags deliberately recur in separate parent campaigns.
    private static Family[] Families(int year) => new[]
    {
        new Family("OTT", "tr_16 tr_06 tr_35 tr_42 tr_25 tr_58 tr_01 sy_hl"),
        new Family("SCO", "gb_scb gb_dgy gb_agb gb_hld gb_abd gb_pkn edinburgh_gbr glasgow_gbr"),
        new Family(year == 1619 ? "ENG" : "GBR", "gb_nyk gb_nfk gb_dev gb_som gb_lan gb_lec gb_dby gb_sry"),
        new Family("ESP", "es_m es_b es_v es_gr es_se es_z es_to es_bu"),
        new Family("FRA", "fr_33 fr_44 fr_76 fr_30 fr_11 fr_21 fr_86 fr_24"),
        new Family("JPN", "jp_40 jp_43 jp_39 jp_32 jp_28 jp_15 jp_05 jp_22"),
        new Family(year == 1619 ? "MIG" : "QIN", "cn_gd cn_fj cn_zj cn_js cn_sd cn_he cn_sc cn_hn"),
        new Family("RUS", "ru_psk ru_ngr ru_tve ru_vlg ru_yar ru_vla ru_rya ru_tul")
    };

    private static Family[] ExtraFamilies(int year) => new[]
    {
        new Family("SWE", "se_w se_s se_x se_d se_e se_h se_u se_f"),
        new Family("DNK", "dk_83 kbenhavn_dnk arhus_dnk aalborg_dnk roskilde_dnk viborg_dnk svendborg_dnk hillerd_dnk"),
        new Family("NLD", "amsterdam_nld the_hague_nld rotterdam_nld utrecht_nld groningen_nld arnhem_nld leeuwarden_nld middelburg_nld"),
        new Family(year == 1619 ? "HAB" : "AUT", "at_3 at_4 at_6 vienna_aut innsbruck_aut klagenfurt_aut bregenz_aut wiener_neustadt_aut"),
        // PLC and MUG use their 1619 origins for hypothetical restorations in 1854.
        new Family("PLC", "pl_mz pl_wp pl_kp pl_lu pl_pd pl_sk vilnius_ltu kaunas_ltu"),
        new Family("MUG", "in_pb delhi_ind agra_ind patna_ind ahmedabad_ind lahore_pak multan_pak lucknow_ind"),
        new Family("IRN", "ir_04 ir_07 ir_12 ir_14 ir_15 ir_25 ir_26 ir_30"),
        new Family("PRT", "pt_03 pt_07 pt_14 pt_18 lisbon_prt porto_prt coimbra_prt faro_prt")
    };

    [TestSuite("--regional-variety-only", Order = 3209, IncludeInDefaultRun = false,
        Description = "Pixel collisions in historical regional banners. Optional --out <directory> for JSON and PPM.")]
    public static void Run(string[] args)
    {
        int option = Array.IndexOf(args, "--out");
        if (option >= 0 && (option + 1 >= args.Length || string.IsNullOrWhiteSpace(args[option + 1])
            || args[option + 1].StartsWith("--", StringComparison.Ordinal)))
            throw new ArgumentException("Expected a directory after --out.");
        var output = option < 0 ? null : Directory.CreateDirectory(args[option + 1]).FullName;
        SpriteCatalog.Load();
        FlagCatalog.ResetCatalog();
        FlagDesignCatalog.ResetCatalog();
        // Draw() may silently replace a stamp with a diamond before Render ever sees the sprite.
        foreach (var name in new[] { "stamp_gate", "stamp_horse", "stamp_lion", "stamp_peaks" })
            RequireMark(name);
        if (!SpriteCatalog.Has("flag_tur") || !SpriteCatalog.Has("flag_gbr"))
            throw new InvalidDataException("Missing modern control sprites. Check game/gfx/flags.");

        var failures = new List<string>();
        foreach (int year in new[] { 1619, 1854 })
        {
            var rows = new List<Sample[]>();
            var summaries = new List<object>();
            var problems = new List<string>();
            string[] tags = { "TUR", "ALP", "BLA", "DNK", "CAN", "IND", "AUS", "MEX" };
            foreach (var family in args.Contains("--extra-families") ? ExtraFamilies(year) : Families(year))
            {
                var origins = family.Origins.Split(' ');
                if (origins.Length != tags.Length || origins.Distinct().Count() != tags.Length)
                    throw new InvalidDataException($"Invalid origins for {family.Parent}.");
                var row = DrawRow(year, family.Parent, tags, origins, problems);
                rows.Add(row);
                var duplicates = Collisions(row);
                int unique = row.Length - duplicates.Sum(d => d.Length - 1);
                summaries.Add(new { family.Parent, Total = row.Length, Unique = unique, Duplicates = duplicates });
                Console.WriteLine($"{year} {family.Parent} unique={unique}/{row.Length} repeats={row.Length - unique}");
                foreach (var group in duplicates) Console.WriteLine("  identical RGBA: " + string.Join(" = ", group));
                if (unique < MinimumUnique) problems.Add($"{family.Parent} only {unique}/{row.Length} unique, need {MinimumUnique}.");
            }

            // Preserve the exact reported spelling and tags, outside the eight measured groups.
            var pair = DrawRow(year, "OTT", new[] { "TUR", "ALP" }, new[] { "adrianople", "aleppo" }, problems);
            bool same = EqualPixels(pair[0], pair[1]);
            if (same) problems.Add("OTT/TUR/adrianople and OTT/ALP/aleppo have identical pixels.");
            var measured = rows.SelectMany(row => row).ToArray();
            var collisions = Collisions(measured);
            int totalUnique = measured.Length - collisions.Sum(d => d.Length - 1);
            Console.WriteLine($"{year} overall unique={totalUnique}/{measured.Length} including cross-family comparisons, " +
                $"separate Ottoman pair identical={same}");
            foreach (var group in collisions.Where(g => g.Select(id => id.Split('/')[0]).Distinct().Count() > 1))
                Console.WriteLine("  cross-family identical RGBA: " + string.Join(" = ", group));
            if (output != null)
            {
                rows.Add(pair);
                WriteSheet(Path.Combine(output, $"regional-{year}.ppm"), rows);
                var report = new
                {
                    Year = year, Height, MinimumUnique, Total = measured.Length, Unique = totalUnique,
                    Families = summaries, Collisions = collisions, OttomanPairIdentical = same, Problems = problems,
                    Sheet = "Rows and columns are 1-based. Last row is the separate Ottoman pair. SHA256 over raw RGBA8.",
                    Samples = rows.SelectMany((row, y) => row.Select((s, x) => new
                    {
                        Row = y + 1, Column = x + 1, s.Parent, s.Tag, FoundNameId = s.Origin,
                        s.Raster.Width, s.Raster.Height, s.Marks, Sha256 = s.Hash
                    }))
                };
                File.WriteAllText(Path.Combine(output, $"regional-{year}.json"),
                    JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            }
            failures.AddRange(problems.Select(p => $"{year} {p}"));
        }
        // Keep both periods and all evidence even when the baseline fails the threshold.
        if (failures.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
        Console.WriteLine("PASS regional variety, Ottoman pair, repeat rendering, historical routing and campaign RNG");
    }

    private static FlagRaster RequireMark(string id)
    {
        var mark = FlagMarks.Find(id);
        if (mark != null)
            for (int i = 3; i < mark.Pixels.Length; i += 4)
                if (mark.Pixels[i] != 0) return mark;
        throw new InvalidDataException($"Missing or empty {id}. Check game/common/flag_designs.");
    }

    private static Sample[] DrawRow(int year, string parentTag, string[] tags, string[] origins, List<string> problems)
    {
        var c = new Campaign(42) { HistoryFolder = year.ToString(), Date = new GameDate(year, 9, 1) };
        var parent = c.AddNation(new Nation { Tag = parentTag, MapIndex = 8 });
        var before = c.Random.State;
        var period = OpeningBanners.RegionalPeriod(c);
        if (period != c.HistoryFolder) throw new InvalidDataException($"Expected {year}, got '{period}'.");
        Sample Draw(int i)
        {
            var n = new Nation
            {
                Tag = tags[i], MapIndex = 1220 + i, Name = "rising:front:" + parentTag,
                SecededFromId = parent.Id, RevoltParentId = parent.Id, FoundedInRevolt = "civil_war",
                FoundNameKind = "region", FoundNameId = origins[i], Ideology = "communism", Government = "one_party_state"
            };
            var sprite = FlagCatalog.Resolve(c, n);
            var direct = FlagCatalog.DisplayOverride(c, n, "flag_" + FlagCatalog.Slug(n.Tag), true, out var regional);
            if (sprite != "" || direct != "" || !regional || !FlagCatalog.NeedsRegionalBanner(c, n, sprite))
                problems.Add($"{parentTag}/{n.Tag}/{origins[i]} regional routing failed: '{sprite}' / '{direct}'.");
            var design = OpeningBanners.Standard(c, n, period).Draw();
            var marks = design.Emblems.Select(e => e.Sprite).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToArray();
            foreach (var mark in marks) RequireMark(mark);
            return new Sample(parentTag, n.Tag, origins[i], design.Render(Height, RequireMark), marks);
        }
        var original = Enumerable.Range(0, tags.Length).Select(Draw).ToArray();
        for (int i = original.Length - 1; i >= 0; --i)
            if (!EqualPixels(original[i], Draw(i))) problems.Add(original[i].Id + " changed on reverse-order redraw.");
        if (before != c.Random.State) problems.Add(parentTag + " consumed campaign RNG.");
        return original;
    }

    private static bool EqualPixels(Sample a, Sample b) => a.Raster.Width == b.Raster.Width &&
        a.Raster.Height == b.Raster.Height && a.Raster.Pixels.AsSpan().SequenceEqual(b.Raster.Pixels);

    private static string[][] Collisions(Sample[] samples)
    {
        var groups = new List<List<Sample>>();
        foreach (var sample in samples)
        {
            var group = groups.FirstOrDefault(g => g[0].Hash == sample.Hash && EqualPixels(g[0], sample));
            if (group == null) groups.Add(new List<Sample> { sample });
            else group.Add(sample);
        }
        return groups.Where(g => g.Count > 1).Select(g => g.Select(s => s.Id).ToArray()).ToArray();
    }

    private static void WriteSheet(string path, List<Sample[]> rows)
    {
        const int gap = 6;
        int cell = rows.SelectMany(row => row).Max(s => s.Raster.Width) + gap;
        int w = rows.Max(row => row.Length) * cell + gap, h = rows.Count * (Height + gap) + gap;
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)40);
        for (int r = 0; r < rows.Count; ++r)
        for (int col = 0; col < rows[r].Length; ++col)
        {
            var pic = rows[r][col].Raster;
            for (int y = 0; y < pic.Height; ++y)
            for (int x = 0; x < pic.Width; ++x)
            {
                int src = (y * pic.Width + x) * 4, alpha = pic.Pixels[src + 3];
                int dst = ((gap + r * (Height + gap) + y) * w + gap + col * cell + x) * 3;
                for (int k = 0; k < 3; ++k)
                    rgb[dst + k] = (byte)((pic.Pixels[src + k] * alpha + 40 * (255 - alpha) + 127) / 255);
            }
        }
        using var stream = File.Create(path);
        stream.Write(Encoding.ASCII.GetBytes($"P6\n{w} {h}\n255\n"));
        stream.Write(rgb);
    }
}
