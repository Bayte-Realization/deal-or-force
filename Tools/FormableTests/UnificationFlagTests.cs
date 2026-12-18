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
