using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-scenario-menu-only --verify-court --verify-court-banners
    // Exercise the existing search, row click, dossier and cabinet. Never assign a flag to a nation here.
    private async Task VerifyCourtBannerPicker(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var random = world.Random.State;
        var search = game.FindChild("PickerCountrySearch", true, false) as LineEdit;
        Check(search is { Editable: true } && search.IsVisibleInTree(), "1619 picker search is available");
        if (search is not { Editable: true } || !search.IsVisibleInTree()) return;

        var ottoman = world.NationByTag("OTT");
        var subjects = SubjectSystem.SubjectsOf(world, ottoman);
        foreach (var tag in new[] { "BOH", "PAP", "PRT", "NAP", "NOG", "KZH", "BSR", "MNN", "BTL", "KZY", "KBT", "MCH", "RUS" })
        {
            var nation = world.NationByTag(tag);
            var subject = tag is "BSR" or "MNN" or "BTL";
            Check(nation is not null && world.HasOwnedLand(nation), $"1619 {tag} has land");
            if (nation is null) continue;
            if (subject)
                Check(ottoman is not null && subjects.Contains(nation) && nation.OverlordId == ottoman.Id,
                    $"1619 {tag} is a direct subject of OTT ({nation.SubjectType})");

            search.Text = tag;
            search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
            await Wait(.15);
            var row = game.FindChild("PickerCountryRow0", true, false) as Button;
            var exact = (row?.FindChild("PickerCountryTag", true, false) as Label)?.Text == tag;
            Check(exact, $"1619 exact search finds {tag} first");
            var small = row?.FindChild("PickerFlag", true, false) as TextureRect;
            var rowShown = CourtFlagShown(small, DealOrForceGame.FlagTextureFor(tag));
            if (!exact || !await ClickCampaignIdentity(row, "picker row " + tag)) continue;
            await Wait(.25);

            var resolved = FlagCatalog.Resolve(world, nation);
            var sprite = DealOrForceGame.FlagSpriteFor(tag);
            var texture = DealOrForceGame.FlagTextureFor(tag);
            var historicalMark = subject || tag is "KZY" or "KBT" or "MCH";
            var expected = historicalMark ? $"flag_{tag.ToLowerInvariant()}_1619" : $"flag_{tag.ToLowerInvariant()}_court_1619";
            Check(!string.IsNullOrEmpty(expected) && resolved == expected && sprite == expected &&
                  texture is not null && (subject || texture.GetHeight() == 480),
                $"1619 {tag} opening art {sprite}, expected {expected}, {texture?.GetWidth()}x{texture?.GetHeight()} mipmaps={texture?.GetImage()?.HasMipmaps()}");

            Check(rowShown && small.Texture == texture && CourtDossierShows(game, nation, texture),
                $"1619 {tag} selected on map, list and dossier show its flag");
            await Capture("court-picker-" + tag);
        }
        Check(random == world.Random.State, "1619 searches and flag previews preserve the campaign RNG");
    }

    private static bool CourtDossierShows(DealOrForceGame game, Nation nation, Texture2D texture)
    {
        var pocket = game.FindChild("PickerFlagPocket", true, false);
        var large = pocket?.FindChild("FlagTexture", true, false) as TextureRect;
        var title = game.FindChild("PickerCountryName", true, false) as Label;
        return title?.Text == nation.MapName && game.VerificationPickerUsesNation(nation) && CourtFlagShown(large, texture);
    }

    private static bool CourtFlagShown(TextureRect rect, Texture2D texture)
    {
        if (texture is null || rect?.Texture != texture || !rect.IsVisibleInTree() ||
            rect.Size.X < 1 || rect.Size.Y < 1) return false;
        var centre = rect.GetGlobalTransformWithCanvas() * (rect.Size * .5f);
        if (!rect.GetViewport().GetVisibleRect().HasPoint(centre)) return false;
        for (Node node = rect.GetParent(); node is not null; node = node.GetParent())
            if (node is Control { ClipContents: true } clip &&
                !new Rect2(Vector2.Zero, clip.Size).HasPoint(clip.GetGlobalTransformWithCanvas().AffineInverse() * centre))
                return false;
        return true;
    }

    private async Task CaptureCourtHud(DealOrForceGame game, string label, string expected)
    {
        var texture = DealOrForceGame.FlagTextureFor("RUS");
        var corner = game.IsNewShellActive
            ? game.FindChild("ShellFlagTexture", true, false) as TextureRect
            : game.FindChild("CampaignFlagMount", true, false)?.FindChildren("*", "TextureRect", true, false)
                .OfType<TextureRect>().FirstOrDefault(t => t.Texture == texture && t.IsVisibleInTree());
        var shown = corner?.Texture;
        var pixels = "not compared";
        if (shown is not null && texture is not null && shown != texture)
        {
            using var a = shown.GetImage();
            using var b = texture.GetImage();
            if (a is not null && b is not null)
                pixels = (a.GetSize() == b.GetSize() && a.GetFormat() == b.GetFormat() &&
                    a.GetData().AsSpan().SequenceEqual(b.GetData())).ToString();
        }
        GD.Print($"COURT_HUD {label} sprite={DealOrForceGame.FlagSpriteFor("RUS")} art={DealOrForceGame.FlagArtRevision} " +
            $"shown={shown?.GetInstanceId()} resolved={texture?.GetInstanceId()} equalPixels={pixels} " +
            $"visible={corner?.IsVisibleInTree()} size={corner?.Size} box={corner?.GetGlobalRect()}");
        Check(DealOrForceGame.FlagSpriteFor("RUS") == expected && CourtFlagShown(corner, texture),
            $"{label} RUS upper-left flag shows {expected} in {(game.IsNewShellActive ? "new" : "classic")} HUD");
        await Capture(label);
    }

    private async Task VerifyEstateOverview(DealOrForceGame game, Nation nation)
    {
        var world = game.VerificationWorld;
        var random = world.Random.State;
        var original = GetTree().Root.Size;
        var originalMode = GetTree().Root.Mode;
        var language = Loc.Language;
        try
        {
            GetTree().Root.Mode = Window.ModeEnum.Windowed;
            await Wait(.25);
            foreach (var lang in new[] { "english", "russian" })
            foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
            {
                Loc.Language = lang;
                GetTree().Root.Size = size;
                game.Call("RefreshLocalisedText");
                game.Call("RefreshStateAffairs");
                await Wait(.4);
                var measured = GetTree().Root.Size;
                Check(measured == size, $"estate requested {size}, actual {measured}");
                var button = game.FindChild("StateAffairsCareers", true, false) as Button;
                var cabinet = game.FindChild("StateAffairsCabinet", true, false) as Button;
                var caption = $"{lang}-{size.X}";
                Check(button?.IsVisibleInTree() == true && cabinet?.IsVisibleInTree() == true &&
                    !button.Disabled && !button.Text.Contains("court.overview") &&
                    button.Text.Contains(Fmt.Percent(EstateCouncil.Read(nation).Majority)) &&
                    !button.GetGlobalRect().Intersects(cabinet.GetGlobalRect()), "estate entry shows live consent " + caption);
                Check(string.IsNullOrEmpty(game.VerificationCentreTooltip()), "no map tooltip in state affairs " + caption);
                await Capture("estate-overview-" + caption);
            }
        }
        finally
        {
            GetTree().Root.Size = original;
            GetTree().Root.Mode = originalMode;
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
            game.Call("RefreshStateAffairs");
        }
        await Wait(.4);
        var entry = game.FindChild("StateAffairsCareers", true, false) as Button;
        if (await ClickCampaignIdentity(entry, "open estates through public entry"))
        {
            await Wait(.45);
            Check(game.FindChild("EstateSupport", true, false) is Control { } panel && panel.IsVisibleInTree(),
                "estate summary opens the council");
            await Capture("estate-overview-detail");
            await AllianceReviewKey(Key.Escape);
            await Wait(.3);
            game.Call("OpenStateAffairs");
            await Wait(.3);
        }
        Check(random == world.Random.State, "estate navigation leaves campaign RNG unchanged");
    }

    private async Task VerifyCourtBannerCampaign(DealOrForceGame game)
    {
        const string court = "flag_rus_court_1619";
        const string shuisky = "flag_moscow_shuisky_standard";
        var world = game.VerificationWorld;
        var rus = world.Player;
        Check(rus?.Tag == "RUS", "1619 picker started a campaign as RUS");
        if (rus?.Tag != "RUS") return;

        var wasPaused = world.IsPaused;
        world.IsPaused = true;
        try
        {
            await CaptureCourtHud(game, "court-hud-rus", court);
            var pskov = CityCatalog.Find("pskov_rus");
            Check(pskov is not null, "Pskov exists in the city catalogue");
            if (pskov is not null)
            {
                var map = world.ProvinceMap;
                var province = CityCatalog.ProvinceUnder(map, pskov.Latitude, pskov.Longitude);
                var owner = province > 0 ? world.NationByMapIndex(map.ProvinceToNation[province]) : null;
                Check(owner == rus, $"Pskov province {province} belongs to RUS, actual {owner?.Tag}");
                game.VerificationContinuityView(false, pskov.Latitude, pskov.Longitude, 5.4f);
                await Wait(.7);
                await CaptureCourtHud(game, "court-pskov", court);
            }

            var random = world.Random.State;
            game.VerificationOpenRecruitmentCatalogue(-1);
            await Wait(.5);
            var cards = game.FindChild("RecruitmentCatalogueScroll", true, false) as Control;
            var visible = cards?.FindChildren("RecruitmentCard_*", "Button", true, false)
                .OfType<Button>().Where(b => b.IsVisibleInTree()).Select(b => b.Name.ToString()).ToArray() ?? Array.Empty<string>();
            Check(visible.Length > 0 && !visible.Any(name => name.Contains("motorized") ||
                name.Contains("armored") || name.Contains("mechanized")), "1619 recruitment " + string.Join(", ", visible));
            Check(string.IsNullOrEmpty(game.VerificationCentreTooltip()), "no geography popup across recruitment");
            await Capture("court-recruitment");
            (game.FindChild("RecruitmentTemplateSearch", true, false) as LineEdit)?.GrabFocus();
            await AllianceReviewKey(Key.Escape);
            await Wait(.3);
            game.Call("OpenStateAffairs");
            await Wait(.3);
            try
            {
                var politics = game.FindChild("StateAffairsPolitics", true, false) as Button;
                Check(politics is not null && politics.IsVisibleInTree() && !string.IsNullOrWhiteSpace(politics.Text),
                    "1619 current political summary " + politics?.Text);
                Check(string.IsNullOrEmpty(game.VerificationCentreTooltip()), "no geography popup across state affairs");
                await Capture("court-state-overview");
                if (OS.GetCmdlineUserArgs().Contains("--verify-estate-overview"))
                    await VerifyEstateOverview(game, rus);
                var cabinet = game.FindChild("StateAffairsCabinet", true, false) as Button;
                if (!await ClickCampaignIdentity(cabinet, "open cabinet")) return;
                await Wait(.3);
                var choice = game.FindChild("CustomCountryFlagPicker", true, false) as OptionButton;
                if (!await ClickCampaignIdentity(choice, "open national flag choices")) return;
                var popup = choice.GetPopup();
                var options = Enumerable.Range(0, choice.ItemCount)
                    .Where(i => choice.GetItemMetadata(i).AsString() == shuisky).ToArray();
                var available = popup.Visible && options.Length == 1 && !popup.IsItemDisabled(options[0]) &&
                    !string.IsNullOrWhiteSpace(choice.GetItemText(options[0]));
                Check(available, "cabinet offers the named Shuisky standard exactly once");
                await Capture("court-cabinet-options");
                popup.Hide();
                if (!available) return;

                // Follow the same OptionButton signal route as the other export probes.
                choice.Select(options[0]);
                choice.EmitSignal(OptionButton.SignalName.ItemSelected, (long)options[0]);
                await Wait(.15);
                await Capture("court-cabinet-selected");
                var apply = game.FindChild("ApplyCountryCosmetics", true, false) as Button;
                if (!await ClickCampaignIdentity(apply, "apply Shuisky standard")) return;
                await Wait(.35);
                Check(rus.CustomFlag == shuisky && string.IsNullOrEmpty(rus.CustomFlagDesignJson) &&
                      FlagCatalog.Resolve(world, rus) == shuisky &&
                      DealOrForceGame.FlagTextureFor("RUS") is { } original && original.GetWidth() == 1000 &&
                      original.GetHeight() == 770, "manual selection uses the original 1000x770 Shuisky picture");
                await Capture("court-cabinet-applied");
            }
            finally
            {
                game.Call("CloseStateAffairs");
            }
            await Wait(.35);
            await CaptureCourtHud(game, "court-hud-shuisky", shuisky);

            // Reopen after the refresh. Applying a choice rebuilds the cabinet controls.
            game.Call("OpenPoliticalAppointments");
            await Wait(.45);
            try
            {
                var saved = game.FindChild("CustomCountryFlagPicker", true, false) as OptionButton;
                Check(saved is { Selected: >= 0 } && saved.GetItemMetadata(saved.Selected).AsString() == shuisky,
                    "cabinet retains the manual choice after reopening");
                var reset = game.FindChild("ResetCountryCosmetics", true, false) as Button;
                if (!await ClickCampaignIdentity(reset, "restore automatic flag")) return;
                await Wait(.35);
                Check(string.IsNullOrEmpty(rus.CustomFlag) && string.IsNullOrEmpty(rus.CustomFlagDesignJson) &&
                      FlagCatalog.Resolve(world, rus) == court, "cabinet reset restores the 1619 court flag");
            }
            finally
            {
                game.Call("CloseStateAffairs");
            }
            await Wait(.35);
            await CaptureCourtHud(game, "court-hud-reset", court);
            Check(random == world.Random.State, "manual flag selection and reset preserve campaign RNG");
        }
        finally
        {
            world.IsPaused = wasPaused;
        }
    }
}
