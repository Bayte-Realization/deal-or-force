using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// Not a check: the flag every country, faction and movement of a world flies on its first morning,
/// written as a table for a person to look at (Tools/flag-sheet.ps1 lays it out as one picture).
/// Added on 9 December 2026, when 1986 flew Russia's flag over the Soviet Union and the
/// "communist" templates over China, Laos and Czechoslovakia while every check was green.
/// <c>FormableTests --flag-sheet-only [--world 1986|2024] [--out dir]</c>
/// </summary>
public static class FlagSheetDump
{
    [TestSuite("--flag-sheet-only", Order = 3317, IncludeInDefaultRun = false,
        Description = "Writes tag, name, flag sprite and picture of every country and movement of a world on day 0 (tmp_logs/flag-sheet-<world>.tsv).")]
    public static void Run(string[] args)
    {
        var worldAt = Array.IndexOf(args, "--world");
        var worldId = worldAt >= 0 && worldAt + 1 < args.Length ? args[worldAt + 1] : "1986";
        var outAt = Array.IndexOf(args, "--out");
        var folder = outAt >= 0 && outAt + 1 < args.Length ? args[outAt + 1] : Path.Combine("tmp_logs", "flag-sheet");
        Directory.CreateDirectory(folder);
        try
        {
            var entry = ScenarioLibrary.Discover(Array.Empty<string>(), "").First(e => e.Id == worldId);
            var campaign = ScenarioLibrary.Create(entry, 1);
            new ModLoader().ApplyCampaignData(campaign);
            // The factions and the movements without land are founded when the world meets its map.
            ScenarioWorldCheck.AttachMap(campaign, out _);
            var rows = new List<string> { "tag\tname\tkind\tsprite\tpicture\tculture" };
            foreach (var nation in campaign.Nations.OrderBy(n => n.Tag, StringComparer.Ordinal))
            {
                var landed = campaign.HasOwnedLand(nation);
                var movement = nation.Movement is not null || Factions.Of(nation) is not null;
                if (!landed && !movement) continue;
                var sprite = FlagCatalog.DisplayOverride(campaign, nation, "flag_" + nation.Tag.ToLowerInvariant(),
                    !args.Contains("--plain-banners"));
                if (sprite.Length == 0) sprite = FlagCatalog.Resolve(campaign, nation);
                var texture = SpriteCatalog.TextureOf(sprite) ?? "";
                var picture = "";
                if (texture.StartsWith(FlagDesignCatalog.TexturePrefix, StringComparison.Ordinal) &&
                    FlagDesignCatalog.Find(sprite) is { } design)
                {
                    var raster = design.Render(60);
                    picture = Path.GetFullPath(Path.Combine(folder, $"{nation.Tag}_{raster.Width}x{raster.Height}.rgba"));
                    File.WriteAllBytes(picture, raster.Pixels);
                }
                else if (texture.StartsWith("res://game/", StringComparison.Ordinal))
                    picture = Path.Combine(GameDataLoader.DataFolder(), texture["res://game/".Length..]);
                else picture = texture;
                rows.Add(string.Join('\t', nation.Tag, nation.Name, landed ? (movement ? "both" : "country") : "movement",
                    sprite, picture, DemographyCatalog.PrimaryCulture(nation.Tag)));
            }
            Console.WriteLine($"INFO flag sheet {worldId}: {campaign.Nations.Count} nations, " +
                              $"{campaign.Nations.Count(n => n.Movement is not null)} movements, {campaign.Nations.Count(n => Factions.Of(n) is not null)} factions");
            var path = Path.Combine(folder, $"flag-sheet-{worldId}.tsv");
            File.WriteAllLines(path, rows);
            Console.WriteLine($"INFO flag sheet {worldId}: {rows.Count - 1} flags -> {Path.GetFullPath(path)}");
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261207));
        }
    }
}
