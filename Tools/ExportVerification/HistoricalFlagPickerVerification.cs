using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // One fresh process per year. No writes to countries, flag bindings, dates or picker selection.
    // --verify-build --verify-historical-flags 1619 --verify-build-output DIR
    // --verify-build --verify-historical-flags 1854 --verify-build-output DIR
    private async Task VerifyHistoricalFlagPicker(MainMenuScene menu, string period)
    {
        var tags = period == "1619" ? new[] { "FUL", "HOZ", "SAV", "VLS", "WAL", "MOL", "IRN", "OTT", "EGY", "MUG" } : new[] { "QIN", "IRN", "KOR", "EIC", "TPG", "CAN" };
        var language = Loc.Language;
        SettingsCatalog.Store("language", language);
        menu.Call("ApplyMenuSetting", "language");
        await Wait(.3);
        if (!await ClickCampaignIdentity(menu.FindChild("NewCampaign", true, false) as Button, "New campaign")) return;
        await Wait(.45);
        var list = menu.FindChild("ScenarioList", true, false);
        var card = list?.FindChildren("*", "Button", true, false).OfType<Button>().SingleOrDefault(b =>
            b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == period);
        if (!await ClickCampaignIdentity(card, "select historical bookmark " + period)) return;
        await Wait(.25);
        if (!await ClickCampaignIdentity(menu.FindChild("StartSelectedScenario", true, false) as Button,
            "open map picker " + period)) return;

        var deadline = Time.GetTicksMsec() + 420_000;
        while (Time.GetTicksMsec() < deadline)
        {
            await Wait(.25);
            if (GetTree().CurrentScene is not DealOrForceGame game ||
                game.VerificationGlobe is not { IsMapPresentationReady: true } ||
                game.FindChild("PickerBeginButton", true, false) is not Button begin || !begin.IsVisibleInTree() ||
                game.FindChild("PickerCountrySearch", true, false) is not LineEdit search ||
                !search.Editable || !search.IsVisibleInTree()) continue;

            var world = game.VerificationWorld;
            var correct = world is not null && world.ScenarioId == period && world.HistoryFolder == period &&
                world.Date.Year == int.Parse(period) && world.ElapsedDays == 0 && OpeningBanners.RegionalPeriod(world) == period;
            Check(correct, $"historical map is on day zero of {period}, got {world?.ScenarioId} / {world?.Date.Year}");
            if (!correct) return;

            var random = world.Random.State;
            var expected = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tag in tags)
            {
                var country = world.NationByTag(tag);
                Check(country is not null && world.HasOwnedLand(country), $"{period} {tag} has territory");
                if (country is null) continue;
                var sprite = "flag_" + tag.ToLowerInvariant() + "_court_" + period;
                var opening = OpeningBanners.Find(world, country);
                var catalog = FlagCatalog.Resolve(world, country);
                var cached = DealOrForceGame.FlagSpriteFor(tag);
                GD.Print($"FLAG_PICKER_START period={period} tag={tag} day={world.ElapsedDays} " +
                    $"roster={country.CustomFlag} opening={opening} catalog={catalog} warm={cached}");
                Check(opening == sprite && catalog == sprite && cached == sprite,
                    $"opening binding, catalogue and HUD agree before selecting {period} {tag}");
            }

            // Use the ordinary search handler. The selected nation changes only from a real click.
            foreach (var tag in tags)
            {
                var nation = world.NationByTag(tag);
                if (nation is null) continue;
                search.Text = tag;
                search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
                await Wait(.35);
                var row = game.FindChild("PickerCountryRow0", true, false) as Button;
                var exact = (row?.FindChild("PickerCountryTag", true, false) as Label)?.Text == tag;
                Check(exact, $"picker exact match {period} {tag}");
                if (!exact || !await ClickCampaignIdentity(row, "picker row " + tag)) continue;
                await Wait(.45);

                var sprite = $"flag_{tag.ToLowerInvariant()}_court_{period}";
                var fileName = sprite + ".png";
                var path = GameDataLoader.FindDataFile("common", "flag_pictures", fileName);
                var source = SpriteCatalog.TextureOf(sprite);
                var onDisk = !string.IsNullOrEmpty(path) && File.Exists(path) &&
                    Path.GetFileName(path) == fileName && source == "res://game/common/flag_pictures/" + fileName &&
                    SpriteCatalog.ActiveDesign(sprite) is null && DealOrForceGame.FlagSpriteFor(tag) == sprite;
                Check(onDisk, $"{period} {tag} resolves to loose PNG rather than a drawn fallback: {source}");
                var texture = DealOrForceGame.FlagTextureFor(tag);
                var counter = DealOrForceGame.FlagForCounter(tag, out var pending);
                var small = row.FindChild("PickerFlag", true, false) as TextureRect;
                var large = game.FindChild("PickerFlagPocket", true, false)?.FindChild("FlagTexture", true, false) as TextureRect;
                var selected = game.VerificationPickerUsesNation(nation) &&
                    (game.FindChild("PickerCountryName", true, false) as Label)?.Text == nation.MapName;
                var rowShown = CourtFlagShown(small, texture);
                var dossierShown = CourtFlagShown(large, texture);
                Check(selected && rowShown && dossierShown, $"{period} {tag} map highlight, row and dossier");
                Check(texture is not null && !pending && counter == texture, $"{period} {tag} map counter lookup reuses UI texture");

                var digest = onDisk ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant() : "";
                var pixels = onDisk && HistoricalFlagPixelsMatch(path, texture);
                Check(pixels, $"{period} {tag} full-resolution RGBA matches the PNG or its imported alpha edges");
                if (onDisk) Check(expected.Add(digest), $"unique picture for {period} {tag}");
                var shot = $"historical-flag-{period}-{tag}";
                await Capture(shot);
                var screenshot = Path.Combine(_captureDirectory, "export-" + shot + ".png");
                Check(File.Exists(screenshot) && new FileInfo(screenshot).Length > 0, "picker screenshot " + shot);
                GD.Print($"FLAG_PICKER period={period} tag={tag} sprite={sprite} file={path} sha256={digest} " +
                    $"size={texture?.GetWidth()}x{texture?.GetHeight()} selected={selected} row={rowShown} " +
                    $"dossier={dossierShown} pixels={pixels} counter={counter == texture && !pending} capture={shot}");
            }
            Check(expected.Count == tags.Length, $"{period} {tags.Length} distinct native picker files");
            Check(world.Random.State == random && world.ElapsedDays == 0 && begin.IsVisibleInTree(),
                $"{period} no campaign start or RNG draw");
            return;
        }
        Check(false, period + " map and country picker did not become ready");
    }

    private static bool HistoricalFlagPixelsMatch(string path, Texture2D texture)
    {
        if (texture is null) return false;
        using var source = Image.LoadFromFile(path);
        using var drawn = texture.GetImage();
        if (source is null || drawn is null || source.IsEmpty() || drawn.IsEmpty() ||
            source.GetSize() != drawn.GetSize()) return false;
        if (drawn.IsCompressed() && drawn.Decompress() != Error.Ok) return false;
        // GetRegion preserves the mipmap flag. Strip lower levels from the local readback
        // only, then require exactly one complete RGBA8 plane on both sides.
        var originalBytes = drawn.GetDataSize();
        var mipmaps = drawn.GetMipmapCount();
        if (source.HasMipmaps()) source.ClearMipmaps();
        if (drawn.HasMipmaps()) drawn.ClearMipmaps();
        source.Convert(Image.Format.Rgba8);
        drawn.Convert(Image.Format.Rgba8);
        var required = checked(source.GetWidth() * source.GetHeight() * 4);
        var png = source.GetData();
        var actual = drawn.GetData();
        var exact = png.Length == required && actual.Length == required && png.AsSpan().SequenceEqual(actual);
        // The texture importer can bleed neighbouring colours into transparent edges.
        // Recreate that transform on the reference only. Never mask a channel or use
        // a per-pixel tolerance, and require a byte-for-byte match for loose textures.
        var equal = exact;
        if (!exact && texture is CompressedTexture2D && png.Length == required && actual.Length == required)
        {
            source.FixAlphaEdges();
            png = source.GetData();
            equal = png.AsSpan().SequenceEqual(actual);
        }
        GD.Print($"FLAG_RGBA name={Path.GetFileName(path)} mipmaps={mipmaps} readback={originalBytes} " +
            $"expected={required} file={png.Length} displayed={actual.Length} exact={exact} importedEdges={!exact && equal}");
        if (!equal)
            for (var i = 0; i < Math.Min(png.Length, actual.Length); i++)
                if (png[i] != actual[i])
                {
                    GD.Print($"FLAG_RGBA_DIFF byte={i} x={i / 4 % source.GetWidth()} y={i / 4 / source.GetWidth()} " +
                        $"channel={i % 4} expected={png[i]} actual={actual[i]}");
                    break;
                }
        return equal;
    }
}
