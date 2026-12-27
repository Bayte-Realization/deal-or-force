using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// Every flag the game says it will fly, checked against the art that is actually on disk.
///
/// The rest of the flag suite asks whether the *rule* picks the right sprite; this one asks
/// whether the sprite exists. They are different failures with different symptoms: a wrong rule
/// shows the wrong flag, and a missing file shows a grey rectangle - which is what a player
/// reported, half the picker's rows with nothing beside the name, and the only way to catch it
/// before they do is to resolve every flag the world can raise and look for the file.
///
/// Three populations, because all three are drawn on screens a player sees:
///   countries   - the map, the HUD, every list. 260 of them in the bootstrap scenario.
///   movements   - a banner each, listed without land in the picker (Movements).
///   formables   - what a country becomes, shown as a preview before it is proclaimed
///                 (common/formable_nations, FlagCatalog.ResolveFormationPreview).
/// </summary>
static class FlagArtworkTests
{
    // Recovery report only: no assets or catalogues are modified by this command.
    public static void AuditMovementBanners()
    {
        SpriteCatalog.Load(); FlagCatalog.ResetCatalog();
        var campaign = Campaign.CreateBootstrap(20260928); Movements.Found(campaign);
        var mappings = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (var nation in campaign.Nations.Where(n => n.Movement is not null))
        {
            var stem = "flag_" + nation.Tag.ToLowerInvariant();
            if (!WorkshopSized(stem)) continue;
            var previous = FlagCatalog.Candidates(campaign, nation).FirstOrDefault(name =>
                name != stem && !name.StartsWith(stem + "_", StringComparison.Ordinal) &&
                SpriteCatalog.Has(name) && Artwork(name) && !WorkshopSized(name));
            if (previous is not null) mappings[stem] = new { texture = SpriteCatalog.TextureOf(previous) };
        }
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { sprites = mappings },
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    private static bool WorkshopSized(string sprite)
    {
        var path = SpriteCatalog.TextureOf(sprite);
        if (!path.StartsWith("res://game/", StringComparison.Ordinal)) return false;
        return WorkshopFile(Path.Combine(GameDataLoader.DataFolder(), path["res://game/".Length..]));
    }

    private static bool WorkshopFile(string path)
    {
        if (!File.Exists(path)) return false;
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[24];
        if (stream.Read(header) != 24 || header[0] != 137 || header[1] != 80 ||
            header[2] != 78 || header[3] != 71) return false;
        return System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..20]) == 192 &&
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..24]) == 120;
    }

    static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
        Console.WriteLine("PASS flag artwork: " + label);
    }

    public static void Run()
    {
        SpriteCatalog.Load();
        FlagCatalog.ResetCatalog();
        var campaign = Campaign.CreateBootstrap(20260928);
        // A campaign that has been started founds the movements it declares (the scenario setup
        // does the same on a new game). The bare bootstrap has none, and a flag check with no
        // movements in it would pass while the picker's landless list showed grey rectangles.
        Movements.Found(campaign);
        MovementBannersKeepTheirIdentity(campaign);
        HistoricalMovementBindings(campaign);
        ScenarioRosterFlagsDoNotMaskProclamations();

        // Countries and movements: what the map draws for each of them today.
        var missing = new List<string>();
        var countries = 0;
        var movements = 0;
        foreach (var nation in campaign.Nations)
        {
            if (nation.Movement is not null) movements++; else countries++;
            var sprite = FlagCatalog.Resolve(campaign, nation);
            if (!Artwork(sprite)) missing.Add($"{nation.Tag} -> {sprite}");
        }
        Check(missing.Count == 0, $"{countries} countries all fly artwork that exists" +
            (missing.Count == 0 ? "" : $" — missing {missing.Count}: " + string.Join(", ", missing.Take(10))));
        Check(movements > 20, $"{movements} movements all fly artwork that exists");
        var placeholder = campaign.Nations
            .Where(nation => WorkshopSized(FlagCatalog.Resolve(campaign, nation)))
            .Select(nation => nation.Tag).ToArray();
        Check(placeholder.Length == 0,
            "no country or movement flies a 192×120 workshop placeholder" +
            (placeholder.Length == 0 ? "" : ": " + string.Join(", ", placeholder.Take(12))));

        // Movements once more by their own banners: a movement is a nation with no land, and the
        // file named after it is what a row in the picker shows.
        var bannered = 0;
        foreach (var nation in campaign.Nations.Where(n => n.Movement is not null))
            if (SpriteCatalog.Has("flag_" + nation.Tag.ToLowerInvariant())) bannered++;
        Check(bannered == movements, "every movement has a flag file named after its tag");

        // Formables: what the country would fly the day it proclaims itself.
        var total = 0;
        var own = 0;
        foreach (var definition in FormableNations.All)
        {
            total++;
            var founder = definition.EligibleTags.Select(campaign.NationByTag).FirstOrDefault(n => n is not null);
            if (founder is null)
            {
                // Nobody in this scenario can proclaim it, so there is no preview to resolve:
                // its artwork is checked by its own name instead. A formable whose claimants
                // are absent here is unreachable, not unflaggeable.
                if (Artwork("flag_formable_" + definition.Id)) own++;
                else missing.Add($"{definition.Id} -> flag_formable_{definition.Id}");
                continue;
            }
            var sprite = FlagCatalog.ResolveFormationPreview(campaign, founder, definition.Id);
            if (!Artwork(sprite)) { missing.Add($"{definition.Id} -> {sprite}"); continue; }
            // Its own artwork, not the flag the founder already flies: a formable shown wearing
            // the country that proclaims it is the bug this suite exists for.
            if (sprite.Contains(definition.Id, StringComparison.OrdinalIgnoreCase) ||
                sprite.StartsWith("flag_formable_", StringComparison.OrdinalIgnoreCase)) own++;
            else missing.Add($"{definition.Id} flies {sprite}, which is not its own");
        }
        Check(total > 70, "the formable catalogue is real: " + total);
        Check(missing.Count == 0, $"{total} formables all fly artwork of their own" +
            (missing.Count == 0 ? "" : $" — {missing.Count} exceptions: " + string.Join(", ", missing.Take(10))));
        Check(own == total, "every formable resolves to art made for it");
        var formablePlaceholder = FormableNations.All
            .Where(definition => WorkshopSized("flag_formable_" + definition.Id))
            .Select(definition => definition.Id).ToArray();
        Check(formablePlaceholder.Length == 0,
            "no formable flies a 192×120 workshop placeholder" +
            (formablePlaceholder.Length == 0 ? "" : ": " + string.Join(", ", formablePlaceholder.Take(12))));

        // A flag file that exists but no qualifier names is dead art: worth knowing, not fatal.
        var generic = Directory.Exists(Path.Combine(GameDataLoader.DataFolder(), "gfx", "flags"))
            ? Directory.GetFiles(Path.Combine(GameDataLoader.DataFolder(), "gfx", "flags"), "flag_formable_*.png").Length
            : 0;
        Check(generic >= total, $"a file exists for every formable: {generic} files for {total} formables");

        // And the newest additions are really in the catalogue: a suite that iterates what exists
        // passes just as happily when the content it is meant to guard was never loaded.
        foreach (var id in new[] { "congo_reunited", "mali_federation", "panama_reunited",
                     "polish_lithuanian", "samoa_reunited" })
        {
            var definition = FormableNations.Find(id);
            Check(definition is not null, $"the catalogue holds '{id}'");
            Check(Artwork("flag_formable_" + id), $"'{id}' flies its own flag");
        }
    }

    [TestSuite("--automatic-regime-flags-only", Order = 4781, IncludeInDefaultRun = false,
        Description = "Check every shipped workshop regime variant against its civil-war and movement paths")]
    public static void AutomaticRegimeFlags()
    {
        SpriteCatalog.Load(force: true);
        FlagCatalog.ResetCatalog();
        var world = new Campaign(20261227);
        var parent = world.AddNation(new Nation { Id = 0, MapIndex = 1, Tag = "GRC", Name = "Greece" });
        var rebel = new Nation { Id = 1, Tag = "QZ9", FoundedInRevolt = "uprising" };
        var rng = world.Random.State;
        CheckWorkshopMatrix(world, parent, rebel);
        try
        {
            FlagCatalog.Merge("""{"prefer_country_base":false}""");
            CheckHistoricalCopies(world);
        }
        finally { FlagCatalog.ResetCatalog(); }
        CheckRegimeOverrides(world, parent, rebel);
        CheckFactionAtWar(world, parent);
        Check(world.Random.State == rng, "automatic banners do not consume the campaign RNG");
    }

    private static HashSet<string> ShippedRegimeTemplates()
    {
        // Inspect the files independently of the catalogue lookup. Replacing a
        // workshop PNG in place requires reviewing its retirement in the data.
        var root = GameDataLoader.DataFolder();
        using var data = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root,
            "common", "flags", "29_legacy_regime_templates.json")), GameDataLoader.ForgivingJson);
        var listed = data.RootElement.GetProperty("legacy_regime_templates").EnumerateObject()
            .Where(item => item.Value.GetBoolean()).Select(item => item.Name);
        var physical = Directory.EnumerateFiles(Path.Combine(root, "gfx", "flags"), "flag_*.png")
            .Where(path => !Path.GetFileName(path).StartsWith("flag_culture_", StringComparison.Ordinal) && WorkshopFile(path))
            .Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.Ordinal);
        Check(physical.SetEquals(listed), $"registry matches all {physical.Count} reviewed non-cultural workshop PNGs");
        return physical.Where(id => SpriteCatalog.TextureOf(id) == $"res://game/gfx/flags/{id}.png").ToHashSet(StringComparer.Ordinal);
    }

    private static void CheckWorkshopMatrix(Campaign world, Nation parent, Nation rebel)
    {
        var suffixes = new[] { "_communism", "_fascism", "_theocracy", "_absolute_monarchy" };
        var retired = ShippedRegimeTemplates();
        var selected = new HashSet<string>();
        var families = new HashSet<string>();
        int leaked = 0, available = 0;
        foreach (var id in retired)
        {
            var suffix = suffixes.Single(end => id.EndsWith(end, StringComparison.Ordinal));
            var stem = id["flag_".Length..^suffix.Length];
            families.Add(stem);
            var formed = stem.StartsWith("formable_", StringComparison.Ordinal);
            parent.FormedNationId = formed ? stem["formable_".Length..] : "";
            rebel.Name = $"rising:peoples_front:{(formed ? parent.Tag : stem.ToUpperInvariant())}:Parent";
            rebel.Ideology = suffix is "_communism" or "_fascism" ? suffix[1..] : "liberalism";
            rebel.Government = suffix is "_theocracy" or "_absolute_monarchy" ? suffix[1..] : "one_party_state";
            var actual = FlagCatalog.Resolve(world, rebel);
            if (retired.Contains(actual)) leaked++;
            if (FlagCatalog.Candidates(world, rebel).Any(retired.Contains)) available++;
            if (actual != "flag_" + stem && !actual.StartsWith("flag_" + stem + "_", StringComparison.Ordinal))
                throw new InvalidDataException($"Lost the parent identity for {id}, got {actual}");
            selected.Add(actual);
        }
        var textures = selected.Select(id => SpriteCatalog.TextureOf(id)).Distinct().Count();
        Console.WriteLine($"Workshop matrix {retired.Count}, selected {leaked}, candidates {available}, " +
            $"families {families.Count}, distinct flags {selected.Count}, textures {textures}");
        Check(families.Count > 90 && leaked == 0 && available == 0,
            "neither the parent nor its proclaimed state supplies workshop pixels to a nationwide rising");
        Check(selected.Count >= families.Count && textures >= families.Count && selected.All(Artwork),
            "national fronts retain distinct artwork across parent identities");
    }

    private static void CheckFactionAtWar(Campaign world, Nation parent)
    {
        var faction = new Nation { Id = 1, Tag = "QZ8", FactionId = "test_front", Ideology = "communism",
            Government = "one_party_state" };
        world.Nations.Add(faction);
        world.Wars.Add(new StrategicWar { Id = 0, AttackerId = parent.Id, DefenderId = faction.Id });
        using var data = System.Text.Json.JsonDocument.Parse("""
            {"factions":[{"id":"test_front","tag":"QZ8","parent":"GRC","claims_state":true}]}
            """);
        try
        {
            Factions.Merge(data.RootElement, new List<string>());
            parent.FormedNationId = "adriatic_union";
            Check(FlagCatalog.ValueOf("war", world, faction) == "at_war" &&
                FlagCatalog.CivilWarParentTag(world, faction) == "grc" &&
                FlagCatalog.Resolve(world, faction) == "flag_formable_adriatic_union",
                "a state-claiming faction at war uses its proclaimed parent's artwork");
            FlagCatalog.Merge("""{"flag_context":{"flag_qz8_communism":{"requires":{"ideology":"liberalism"},"otherwise":"flag_culture_chechen_communism"}}}""");
            Check(FlagCatalog.Resolve(world, faction) == "flag_formable_adriatic_union",
                "a national variant cannot redirect to retired cultural art");
            parent.FormedNationId = "";
            FlagCatalog.Merge("""{"regime_flags":{"grc":[{"requires":{"ideology":"communism"},"sprite":"flag_abz_communism"}]}}""");
            Check(FlagCatalog.Resolve(world, faction) == "flag_abz_communism",
                "an explicit parent rule still applies to its state-claiming faction");
        }
        finally { Factions.ResetCatalog(); FlagCatalog.ResetCatalog(); }
    }

    private static void CheckHistoricalCopies(Campaign world)
    {
        var folder = Path.Combine(GameDataLoader.DataFolder(), "gfx", "flags");
        var credits = File.ReadAllText(Path.Combine(folder, "..", "CREDITS.md"));
        foreach (var (formable, original, regime) in new[] {
            ("georgia_restored", "geo", "communism"), ("moldova_reunited", "mda", "communism"),
            ("syria_reunited", "syr", "absolute_monarchy"), ("yemen_reunited", "yem", "absolute_monarchy"),
            ("yemen_reunited", "yem", "communism") })
        {
            var id = $"flag_formable_{formable}_{regime}";
            var file = $"flag_{original}_{regime}.png";
            var state = new Nation { Tag = original.ToUpperInvariant(), FormedNationId = formable,
                Government = regime == "absolute_monarchy" ? regime : "one_party_state",
                Ideology = regime == "communism" ? regime : "traditionalism" };
            Check(credits.Contains("`" + file + "`", StringComparison.Ordinal) &&
                File.ReadAllBytes(Path.Combine(folder, id + ".png")).SequenceEqual(File.ReadAllBytes(Path.Combine(folder, file))) &&
                FlagCatalog.HasAutomaticVariantArt(id) && FlagCatalog.Resolve(world, state) == id,
                id + " retains its credited historic original");
        }
        const string roman = "flag_formable_roman_restoration_communism";
        Check(SpriteCatalog.TextureOf(roman).EndsWith("/flag_roman_empire_v2.png", StringComparison.Ordinal) &&
            FlagCatalog.HasAutomaticVariantArt(roman), "an existing Roman artwork binding replaces the workshop PNG");
    }

    private static void CheckRegimeOverrides(Campaign world, Nation parent, Nation rebel)
    {
        const string standard = "flag_formable_adriatic_union";
        const string variant = standard + "_communism";
        parent.FormedNationId = "adriatic_union";
        parent.Ideology = "nationalism";
        rebel.Name = "rising:peoples_front:GRC:Parent";
        rebel.Ideology = "communism";
        rebel.Government = "one_party_state";
        try
        {
            Check(FlagCatalog.ResolvePreview(world, rebel, ideology: "socialism") == standard,
                "ideology aliases cannot resurrect a proclaimed state's workshop flag");
            rebel.CustomFlag = variant;
            Check(FlagCatalog.Resolve(world, rebel) == variant &&
                FlagCatalog.DisplayOverride(world, rebel, "flag_qz9", true) == variant, "saved explicit flag remains available");
            rebel.CustomFlag = "";
            FlagCatalog.Merge("""{"flag_context":{"flag_qz9_communism":{"requires":{"ideology":"liberalism"},"otherwise":"flag_hms_theocracy"}}}""");
            Check(FlagCatalog.Resolve(world, rebel) == standard, "context cannot redirect onto an automatic workshop flag");
            FlagCatalog.Merge("""{"regime_flags":{"formable_adriatic_union":[{"sprite":"flag_formable_adriatic_union_communism","requires":{"ideology":"communism"}}]}}""");
            Check(FlagCatalog.Resolve(world, rebel) == variant, "an explicit formable rule is still binding");
            FlagCatalog.ResetCatalog();
            FlagCatalog.Merge("""{"legacy_regime_templates":{"flag_formable_adriatic_union_communism":false}}""");
            Check(FlagCatalog.Resolve(world, rebel) == variant && FlagCatalog.HasAutomaticVariantArt(variant),
                "a mod can opt a specific old file back in");
            FlagCatalog.ResetCatalog();
            var errors = new List<string>();
            SpriteCatalog.Merge("""{"sprites":{"flag_formable_adriatic_union_communism":"flags/flag_formable_adriatic_union_communism.png"}}""",
                "res://mods/qa/gfx", "regime replacement", errors);
            Check(errors.Count == 0 && FlagCatalog.Resolve(world, rebel) == variant, "a same-ID mod PNG wins");
            SpriteCatalog.Load(force: true);
            Check(FlagCatalog.Resolve(world, rebel) == standard, "unloading a mod restores the original decision");
            FlagDesignCatalog.Put(new FlagDesign { Id = variant });
            Check(FlagCatalog.Resolve(world, rebel) == variant, "a same-ID editor design wins");
        }
        finally
        {
            SpriteCatalog.Load(force: true);
            FlagDesignCatalog.ResetCatalog();
            FlagCatalog.ResetCatalog();
        }
    }

    internal static void ScenarioRosterFlagsDoNotMaskProclamations()
    {
        SpriteCatalog.Load();
        FlagCatalog.ResetCatalog();
        var world = new Campaign(1986) { ScenarioId = "1986", HistoryFolder = "1986", OwnWorld = true };
        var pinned = ScenarioWorldBuilder.OpeningRosterFlag(world, "IRQ");
        Check(pinned == "irq_one_party_state" && ScenarioWorldBuilder.OpeningRosterFlag(world, "SYR") == "",
            "actual 1986 roster pins Iraq but not Syria");
        var iraq = new Nation { Id = 1, Tag = "IRQ", Government = "one_party_state",
            Ideology = "nationalism", CustomFlag = pinned };
        Check(FlagCatalog.Resolve(world, iraq) == "flag_irq_one_party_state",
            "before proclamation Iraq still flies its opening flag");
        var preview = FlagCatalog.ResolveFormationPreview(world, iraq, "caliphate");
        Check(preview == "flag_formable_caliphate" && Artwork(preview) &&
            iraq.CustomFlag == pinned && iraq.FormedNationId == "",
            "formable card shows Caliphate, never Iraq, without modifying the founder");
        iraq.FormedNationId = "caliphate";
        Check(FlagCatalog.DisplayOverride(world, iraq, "flag_irq", false) == "" &&
            FlagCatalog.Resolve(world, iraq) == preview && iraq.CustomFlag == pinned,
            "live flag after proclamation matches the card without rewriting the saved sprite");
        iraq.CustomFlag = "flag_can";
        Check(FlagCatalog.DisplayOverride(world, iraq, "flag_irq", false) == "flag_can" &&
            FlagCatalog.Resolve(world, iraq) == "flag_can",
            "an explicit replacement still wins after proclamation");
        var syria = new Nation { Id = 2, Tag = "SYR", Government = "one_party_state", Ideology = "nationalism" };
        Check(FlagCatalog.ResolveFormationPreview(world, syria, "caliphate") == preview,
            "an unpinned Syrian founder gets the same unique Caliphate asset");
        iraq.FormedNationId = "";
        iraq.CustomFlag = pinned;
        var unpinned = iraq.FlagPoliticsPreview("", "");
        unpinned.CustomFlag = "";
        var catalogue = FormableNations.All.Where(d => string.IsNullOrEmpty(d.Restores) &&
            Artwork("flag_formable_" + d.Id)).ToArray();
        Check(catalogue.Length > 40 && catalogue.All(d =>
            FlagCatalog.ResolveFormationPreview(world, iraq, d.Id) == FlagCatalog.ResolveFormationPreview(world, unpinned, d.Id)),
            "1986 roster pin does not leak into any available authored formable card");
        foreach (var year in new[] { "1619", "1854" })
        {
            var historical = new Campaign(int.Parse(year)) { ScenarioId = year, HistoryFolder = year, OwnWorld = true };
            var earlyFounder = iraq.FlagPoliticsPreview("", "");
            earlyFounder.CustomFlag = "";
            Check(FlagCatalog.ResolveFormationPreview(historical, earlyFounder, "caliphate") == preview,
                year + " falls back to actual Caliphate art when dated formable art is missing");
            Check(FlagCatalog.ResolveFormationPreview(historical, earlyFounder, "unlisted_formation_test") == "",
                year + " requests the regional standard rather than using the founder's default art");
        }
    }

    private static void MovementBannersKeepTheirIdentity(Campaign campaign)
    {
        // Either authored answer is the movement's own: its painted insignia, or the sourced
        // regional/homeland flag of the ground it stands for. What must never win is a
        // procedural government or ideology variant.
        foreach (var movement in campaign.Nations.Where(n => n.Movement is { Landless: true, Exile: false }))
        {
            var resolved = FlagCatalog.Resolve(campaign, movement);
            var own = resolved == "flag_" + movement.Tag.ToLowerInvariant() ||
                      resolved == "flag_" + movement.Tag.ToLowerInvariant() + "_regional";
            Check(own, movement.Tag + " keeps its own banner ahead of procedural political variants");
        }
        var hamas = campaign.NationByTag("HMS");
        Check(SpriteCatalog.Has("flag_hms_theocracy") && FlagCatalog.Resolve(campaign, hamas).StartsWith("flag_hms"),
            "the actual theocratic-placeholder regression does not replace Hamas's own flag");
        var before = CampaignFingerprint.Of(campaign);
        FlagCatalog.ResolvePreview(campaign, hamas, "theocracy", "theocratic_rule");
        Check(CampaignFingerprint.Of(campaign) == before, "flag preview does not mutate a movement");
        var landed = hamas.Movement.Landless;
        try
        {
            hamas.Movement.Landless = false;
            Check(FlagCatalog.Resolve(campaign, hamas) == "flag_hms",
                "a territorial movement keeps its authored banner instead of a hypothetical regime template");
            hamas.Movement.Landless = true;
            Check(FlagCatalog.ResolveFormationPreview(campaign, hamas, "benelux_union") != "flag_hms",
                "a proclaimed formable outranks the movement's old banner");
            Check(FlagCatalog.ResolveFormationPreview(campaign, hamas.FlagPoliticsPreview("theocracy", "communism"),
                "adriatic_union") == "flag_formable_adriatic_union", "a movement's formation preview skips workshop variants");
            FlagCatalog.Merge("{\"prefer_movement_base\":false}");
            Check(FlagCatalog.Resolve(campaign, hamas) == "flag_hms_theocracy",
                "mods can explicitly opt into political variants for landless movements");
        }
        finally { hamas.Movement.Landless = landed; FlagCatalog.ResetCatalog(); }
        using var banners = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(
            GameDataLoader.DataFolder(), "..", "Tools", "IconCompiler", "Source", "movement-banners.json")));
        foreach (var banner in banners.RootElement.GetProperty("banners").EnumerateObject())
        {
            var directory = Path.Combine(GameDataLoader.DataFolder(), "gfx", "flags");
            // A later gfx declaration can correct an old tag-named PNG without destroying
            // that source file. Test the image the game actually loads, not the stale file.
            var texture = SpriteCatalog.TextureOf(banner.Name);
            var physical = texture.StartsWith("res://game/", StringComparison.Ordinal)
                ? Path.Combine(GameDataLoader.DataFolder(), texture["res://game/".Length..]) : texture;
            var actual = SHA256.HashData(File.ReadAllBytes(physical));
            var original = SHA256.HashData(File.ReadAllBytes(Path.Combine(directory, banner.Value.GetString() + ".png")));
            Check(actual.SequenceEqual(original) && !WorkshopSized(banner.Name),
                banner.Name + " resolves to its exact authored movement/homeland artwork, not a workshop placeholder");
        }
    }

    private static void HistoricalMovementBindings(Campaign campaign)
    {
        var before = CampaignFingerprint.Of(campaign);
        var democratic = campaign.NationByTag("BDF");
        Check(democratic?.Movement is not null, "BDF is the catalogued Belarusian democratic movement");
        Check(FlagCatalog.Resolve(campaign, democratic) == "flag_bdf" &&
              SpriteCatalog.TextureOf("flag_bdf") == "res://game/gfx/flags/flag_blr_nationalism.png",
            "Belarusian democratic forces use the existing white-red-white artwork");
        Check(SpriteCatalog.TextureOf("flag_bdf") != SpriteCatalog.TextureOf("flag_culture_belarusian"),
            "correcting one opposition banner does not overwrite the Belarusian cultural/state flag");
        var congo = campaign.NationByTag("AFC");
        Check(congo?.Movement is not null && FlagCatalog.Resolve(campaign, congo) == "flag_afc" &&
              SpriteCatalog.TextureOf("flag_afc") == "res://game/gfx/flags/flag_cod.png",
            "AFC has a documented Congolese homeland fallback rather than a fabricated blue-yellow banner");
        Check(before == CampaignFingerprint.Of(campaign), "historical movement flag lookup does not mutate the world");
        try
        {
            var errors = new List<string>();
            SpriteCatalog.Merge("""{"sprites":{"flag_bdf":"res://game/gfx/flags/flag_blr.png"}}""",
                "res://game/gfx", "test movement override", errors);
            Check(errors.Count == 0 && SpriteCatalog.TextureOf(FlagCatalog.Resolve(campaign, democratic)) ==
                  "res://game/gfx/flags/flag_blr.png", "mods can still explicitly replace a corrected movement banner");
        }
        finally { SpriteCatalog.Load(); }
    }

    internal static bool Artwork(string sprite)
    {
        if (string.IsNullOrWhiteSpace(sprite)) return false;
        var texture = SpriteCatalog.TextureOf(sprite);
        if (string.IsNullOrWhiteSpace(texture)) return false;
        if (texture.StartsWith(FlagDesignCatalog.TexturePrefix, StringComparison.Ordinal))
        {
            if (SpriteCatalog.ActiveDesign(sprite) is not { } design) return false;
            var missing = false;
            var badge = design.Render(24, key => { if (!SpriteCatalog.Has(key)) missing = true; return null; });
            return !missing && badge.Height == 24 && badge.Pixels.Any(b => b != 0);
        }
        var physical = texture.StartsWith("res://game/", StringComparison.Ordinal)
            ? Path.Combine(GameDataLoader.DataFolder(), texture["res://game/".Length..]) : texture;
        return File.Exists(physical);
    }
}
