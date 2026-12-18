using System;
using System.IO;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class UnificationFlagTests
{
    [TestSuite("--unification-flags-only", Order = 4693, IncludeInDefaultRun = false,
        Description = "1854 formation preview, live banner, republics, dynasties and the transition beyond imperialism")]
    public static void Run()
    {
        try
        {
            SpriteCatalog.Load();
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
            new ModLoader().ApplyCampaignData(c);
            Require(ScenarioWorldCheck.AttachMap(c, out var error), "attach 1854 map " + error);
            var random = c.Random.State;
            foreach (var (index, era) in new[] { (3, "industrial"), (4, "imperialism"), (5, "total_war") })
            {
                c.HistoricalEra = LateModernEra.Restore(c, new EraClock(index, index == 3 ? -1 : 0, 0, 0, 0));
                Require(c.HistoricalEra.Id == era && c.HistoryFolder == "1854", "continuing campaign in " + era);
                var hash = CampaignFingerprint.Of(c);
                Check("PAP", "italian_unification", "theocracy", "_papal");
                Check("SAR", "italian_unification", "constitutional_monarchy", "_savoy");
                Check("TSI", "italian_unification", "absolute_monarchy", "");
                Check("PRU", "german_unification", "constitutional_monarchy", "_imperial");
                Check("BAV", "german_unification", "constitutional_monarchy", "");
                Check("SAU", "arabian_unification", "absolute_monarchy", "_najd");
                Check("JAB", "arabian_unification", "absolute_monarchy", "_rashidi");
                Check("ASL", "arabian_unification", "theocracy", "_najd");
                Require(CampaignFingerprint.Of(c) == hash && c.Random.State == random,
                    "flag previews leave campaign state and RNG unchanged in " + era);
                Console.WriteLine("PASS 1854 unification flags " + era);
            }

            void Check(string tag, string id, string government, string suffix)
            {
                var country = c.NationByTag(tag) ?? throw new InvalidOperationException("Missing " + tag);
                var founder = country.FlagPoliticsPreview(government, "");
                var baseFlag = "flag_formable_" + id;
                var expected = baseFlag + suffix;
                var preview = FlagCatalog.ResolveFormationPreview(c, founder, id);
                Require(preview == expected && string.IsNullOrEmpty(founder.FormedNationId),
                    $"{tag} preview expected {expected}, got {preview}");
                var formed = founder.FlagPoliticsPreview("", "");
                formed.FormedNationId = id;
                var live = FlagCatalog.Resolve(c, formed);
                var direct = FlagCatalog.DisplayOverride(c, formed, "flag_" + tag.ToLowerInvariant(), true, out var regional);
                Require(live == preview && !regional && (direct.Length == 0 || direct == preview),
                    $"{tag} live {live}, overlay {direct}, preview {preview}");
                Picture(live);
                var republic = FlagCatalog.ResolvePreview(c, formed, "parliamentary_republic");
                Require(republic == baseFlag, $"{tag} republic expected {baseFlag}, got {republic}");
                Picture(republic);
                formed.CustomFlag = "flag_fra";
                Require(FlagCatalog.Resolve(c, formed) == "flag_fra", tag + " explicit workshop choice survives");
            }

            // 1619 unifications: Saxony, Brandenburg-Prussia, Savoy, England/Scotland, Denmark/Sweden
            // must see their unification routes on all three map formats with affordable early-modern costs.
            var oldMap = MapCatalog.ActiveMapId;
            try
            {
                foreach (var map in new[] { MapCatalog.StandardId, MapCatalog.TacticalId, MapCatalog.CompactId })
                {
                    Require(MapCatalog.SetActiveMap(map), "activate " + map);
                    ProvinceOwnership.ResetCatalog();
                    var c1619 = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
                    new ModLoader().ApplyCampaignData(c1619);
                    Require(ScenarioWorldCheck.AttachMap(c1619, out var err1619), $"attach 1619 {map} {err1619}");
                    var sax = c1619.NationByTag("SAX") ?? throw new InvalidOperationException("Missing SAX");
                    var ger = FormableNations.Find("german_unification") ?? throw new InvalidOperationException("Missing german_unification in 1619");
                    Require(FormableNations.Eligible(c1619, sax, ger), $"1619 {map}: SAX eligible for german_unification");
                    var st = FormableNations.Evaluate(c1619, sax, ger);
                    Require(st.Total > 0 && st.Cost < 0.01f, $"1619 {map}: SAX Germany total={st.Total} cost={st.Cost}");
                    foreach (var (founderTag, fid) in new[] { ("SAV", "italian_unification"), ("HDJ", "arabian_unification"), ("ENG", "british_isles"), ("DNK", "kalmar_union") })
                    {
                        var fn = c1619.NationByTag(founderTag) ?? throw new InvalidOperationException("Missing " + founderTag);
                        var fd = FormableNations.Find(fid) ?? throw new InvalidOperationException("Missing " + fid);
                        Require(FormableNations.Eligible(c1619, fn, fd) && FormableNations.Evaluate(c1619, fn, fd).Total > 0,
                            $"1619 {map}: {founderTag} -> {fid}");
                    }
                    Require(FlagCatalog.ResolveFormationPreview(c1619, c1619.NationByTag("BRG")!.FlagPoliticsPreview("absolute_monarchy", ""), "german_unification")
                        == "flag_formable_german_unification_imperial", "1619 BRG imperial German flag");
                    Require(FlagCatalog.ResolveFormationPreview(c1619, sax.FlagPoliticsPreview("absolute_monarchy", ""), "german_unification")
                        == "flag_formable_german_unification", "1619 SAX German flag");
                    Require(FlagCatalog.ResolveFormationPreview(c1619, c1619.NationByTag("SAV")!.FlagPoliticsPreview("absolute_monarchy", ""), "italian_unification")
                        == "flag_formable_italian_unification_savoy", "1619 SAV Savoy Italian flag");
                    Console.WriteLine($"PASS 1619 unifications and founding costs on {map}");
                }
            }
            finally
            {
                MapCatalog.SetActiveMap(oldMap);
                ProvinceOwnership.ResetCatalog();
            }
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            FlagDesignCatalog.ResetCatalog();
        }
    }

    private static void Picture(string sprite)
    {
        string file = sprite + ".png";
        Require(SpriteCatalog.TextureOf(sprite) == "res://game/common/flag_pictures/" + file &&
            File.Exists(GameDataLoader.FindDataFile("common", "flag_pictures", file)), "loose flag missing " + sprite);
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Unification flag: " + detail);
    }
}
