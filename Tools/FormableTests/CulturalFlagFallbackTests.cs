using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class CulturalFlagFallbackTests
{
    private const string Legacy = "flag_culture_chechen_communism";
    private const string Base = "flag_culture_chechen";

    [TestSuite("--cultural-flag-fallback-only", Order = 4691, IncludeInDefaultRun = false,
        Description = "Cultural flag fallback, saved choices, explicit rules and same-ID editor/mod replacements")]
    public static void Run()
    {
        try
        {
            SpriteCatalog.Load(force: true);
            FlagDesignCatalog.ResetCatalog();
            FlagCatalog.ResetCatalog();
            AuditShippedArt();
            var c = Campaign.CreateBootstrap(20260928);
            var n = new Nation
            {
                Tag = "ZQZ", DeclaredCulture = "chechen", Ideology = "communism",
                Government = "provisional_government", Name = "Independent region"
            };
            var rng = c.Random.State;
            var fp = CampaignFingerprint.Of(c);
            foreach (var (government, ideology) in new[]
            {
                ("provisional_government", "communism"), ("provisional_government", "fascism"),
                ("theocracy", "liberalism"), ("absolute_monarchy", "liberalism"),
                ("provisional_government", "socialism")
            })
                Require(FlagCatalog.ResolvePreview(c, n, government, ideology) == Base, government + "/" + ideology);
            Require(FlagCatalog.Resolve(c, n) == Base && !FlagCatalog.Candidates(c, n).Contains(Legacy) &&
                SpriteCatalog.Has(Legacy) && FlagCatalog.IsLegacyCulturalTemplate(Legacy),
                "legacy pixels remain addressable, excluded only from automatic fallback");
            n.DeclaredCulture = "kurdish";
            Require(FlagCatalog.Resolve(c, n) == "flag_culture_kurdish_communism" &&
                FlagCatalog.ResolvePreview(c, n, ideology: "socialism") == "flag_culture_kurdish_socialism",
                "sourced variants outrank the ordinary banner");
            n.DeclaredCulture = "indian_diaspora";
            Require(FlagCatalog.Resolve(c, n) == "flag_culture_hindustani",
                "context redirection cannot resurrect a retired automatic template");
            n.DeclaredCulture = "chechen";
            Require(n.Ideology == "communism" && c.Random.State == rng && CampaignFingerprint.Of(c) == fp,
                "preview and resolution do not mutate the country or campaign");

            n.CustomFlag = Legacy;
            Require(FlagCatalog.Resolve(c, n) == Legacy && CampaignCosmetics.IsSafeSpriteId(Legacy),
                "explicit old artwork survives direct selection");
            n.CustomFlag = "";
            FlagCatalog.Merge("""{"regime_flags":{"zqz":[{"sprite":"flag_culture_chechen_communism","requires":{"ideology":"communism"}}]}}""");
            Require(FlagCatalog.Resolve(c, n) == Legacy, "explicit regime binding");
            FlagCatalog.ResetCatalog();
            FlagCatalog.Merge("""{"legacy_cultural_templates":{"flag_culture_chechen_communism":false}}""");
            Require(FlagCatalog.Resolve(c, n) == Legacy, "mod can explicitly re-enable the old artwork");
            FlagCatalog.ResetCatalog();

            const string modPath = "res://mods/qa/gfx/flags/flag_culture_chechen_communism.png";
            var errors = new List<string>();
            SpriteCatalog.Merge("""{"sprites":{"flag_culture_chechen_communism":"flags/flag_culture_chechen_communism.png"}}""",
                "res://mods/qa/gfx", "same ID replacement", errors);
            Require(errors.Count == 0 && SpriteCatalog.TextureOf(Legacy) == modPath &&
                !FlagCatalog.IsLegacyCulturalTemplate(Legacy) && FlagCatalog.Resolve(c, n) == Legacy,
                "same-ID mod file wins");
            SpriteCatalog.Load(force: true);
            Require(FlagCatalog.Resolve(c, n) == Base, "disabling the mod restores normal fallback");
            FlagDesignCatalog.Put(new FlagDesign { Id = Legacy });
            Require(SpriteCatalog.ActiveDesign(Legacy) is not null && !FlagCatalog.IsLegacyCulturalTemplate(Legacy) &&
                FlagCatalog.ResolvePreview(c, n) == Legacy, "editor design with the same ID wins");
            FlagDesignCatalog.ResetCatalog();
            Require(FlagCatalog.Resolve(c, n) == Base, "editor reset leaves no stale result");

            Require(ScenarioWorldCheck.AttachMap(c, out _), "snapshot map");
            var country = c.NationByTag("FRA");
            country.CustomFlag = Legacy;
            var loaded = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
            Require(loaded.Success, "snapshot " + loaded.Warning);
            var saved = loaded.Campaign.NationByTag("FRA");
            Require(saved.CustomFlag == Legacy && FlagCatalog.Resolve(loaded.Campaign, saved) == Legacy &&
                FlagCatalog.DisplayOverride(loaded.Campaign, saved, "flag_fra", true) == Legacy,
                "saved manual choice survives reload in both resolver and HUD");
            Console.WriteLine("PASS cultural flag fallback, preview, same-ID override, explicit rule and saved selection");
        }
        finally
        {
            SpriteCatalog.Load(force: true);
            FlagDesignCatalog.ResetCatalog();
            FlagCatalog.ResetCatalog();
        }
    }

    // Reading every PNG is a test-only data audit. New sourced art replacing
    // an old file must be removed from the explicit list in the same patch.
    private static void AuditShippedArt()
    {
        var folder = Path.Combine(GameDataLoader.DataFolder(), "gfx", "flags");
        var endings = new[] { "_communism", "_fascism", "_theocracy", "_absolute_monarchy" };
        int retired = 0, sourced = 0;
        var header = new byte[24];
        foreach (var path in Directory.EnumerateFiles(folder, "flag_culture_*.png"))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            if (!endings.Any(s => id.EndsWith(s, StringComparison.Ordinal)))
            {
                Require(!FlagCatalog.IsLegacyCulturalTemplate(id), "unexpectedly excluded " + id);
                continue;
            }
            using var stream = File.OpenRead(path);
            stream.ReadExactly(header);
            var small = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16, 4)) == 192 &&
                BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20, 4)) == 120;
            Require(SpriteCatalog.Has(id) && FlagCatalog.IsLegacyCulturalTemplate(id) == small,
                "review legacy cultural art manifest for " + id);
            if (small) retired++; else sourced++;
        }
        Require(retired > 0 && sourced > 0, "missing cultural test corpus");
        Console.WriteLine($"CULTURAL_FLAG_ART retired={retired} retained={sourced}");
    }

    private static void Require(bool result, string label)
    {
        if (!result) throw new InvalidDataException("Cultural flags: " + label);
    }
}
