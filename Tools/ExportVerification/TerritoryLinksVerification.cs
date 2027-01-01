// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Private late-save path only. Read one genuine receipt, then add a synthetic
    // dispatch to the disposable copy without changing any borders or issuing orders.
    private async Task VerifyTerritoryLinks(DealOrForceGame game, Campaign c, int province)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Territory links require a private copy.");
        using var shell = new UiShellScope(SettingsCatalog.Chosen("ui_shell"));
        await SelectEventShell(game);
        var original = Loc.Language;
        try
        {
            Loc.Language = OS.GetCmdlineUserArgs().Contains("russian") ? "russian" : "english";
            game.Call("RefreshLocalisedText");
            await Wait(.5);
            var paper = PurchaseReceipt(c, province);
            await CheckSavedLocations(game, c, paper, province);
            await CheckPlaceDispatch(game, c, paper, province);
        }
        finally { Loc.Language = original; }
    }

    private static DealOffer PurchaseReceipt(Campaign c, int province) =>
        c.DealOffers.First(o => o.ToId == c.Player.Id && o.FromProvinces.Contains(province));

    private async Task CheckSavedLocations(DealOrForceGame game, Campaign c, DealOffer paper, int province)
    {
        var region = c.StateByMapIndex(c.ProvinceMap.ProvinceToState[province]);
        var stale = c.StateByMapIndex(paper.From.Regions[0]);
        Check(stale is not null && stale.MapIndex != region.MapIndex, "old deal number now points elsewhere");
        var stamp = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        await CheckReceipt(game, paper, region, stale);
        await CheckRegionSearch(game, region);
        Check(c.IsPaused && stamp == CampaignFingerprint.Of(c) && rng == c.Random.State,
            "jump and search do not change an order, territory, time or random state");
    }

    private async Task<bool> PressPlace(DealOrForceGame game, string id)
    {
        if (game.FindChild(id, true, false) is not Button button)
        {
            Check(false, "map target exists " + id);
            return false;
        }
        await PressRosterTarget(button, id, Platform.GodotPlatformBridge.EmulatedPhone);
        await Wait(.4);
        return true;
    }

    private async Task CheckReceipt(DealOrForceGame game, DealOffer deal, ScenarioState region, ScenarioState stale)
    {
        game.OpenDealInbox();
        await Wait(.55);
        if (!await PressPlace(game, "DiplomaticOffer_" + deal.Id)) return;
        var sentence = (game.FindChild("DiplomaticOfferTerms", true, false) as Label)?.Text ?? "";
        var id = deal.FromProvinces.Single();
        var key = "DealPlace_" + id;
        var link = game.FindChild(key, true, false) as Button;
        Check(link != null && link.Text.Contains(RegionNames.DisplayName(game.VerificationWorld, region)) && !sentence.Contains(stale.DisplayName),
            "receipt and location use current geography rather than a recycled territory number");
        if (link is null) return;
        await EntireRosterButtonVisible(link);
        await Capture("deal-saved-receipt");
        if (!await PressPlace(game, key)) return;
        Check(!DispatchShown(game, "CloseDiplomaticInbox"), "receipt closes after locating land");
        await CheckPlaceMarker(game, id, "deal-purchased-province");
    }

    private async Task CheckPlaceMarker(DealOrForceGame game, int province, string name)
    {
        await Wait(.9);
        var world = game.VerificationWorld;
        var point = world.ProvinceMap.CenterOf(province);
        var label = game.FindChild("LocatedName", true, false) as Label;
        var region = world.StateByMapIndex(world.ProvinceMap.ProvinceToState[province]);
        var at = game.VerificationGlobe.ProjectMapPointToScreen(point.Latitude, point.Longitude);
        var mark = label?.GetParent() as MapPlaceMarker;
        var centre = game.VerificationGlobe.Size * .5f;
        GD.Print($"LAND_LINK {name} province={province} region={region.MapIndex} title={label?.Text} marker={mark?.GlobalPosition} projected={at} centre={centre}");
        Check(mark?.IsVisibleInTree() == true && label.Text == RegionNames.DisplayName(world, region), "point tagged with its current region");
        Check(at.HasValue && at.Value.DistanceTo(centre) < 12f, "camera reaches the exact piece of land");
        Check(mark != null && at.HasValue && mark.GlobalPosition.DistanceTo(at.Value) < 2f &&
            mark.MouseFilter == Control.MouseFilterEnum.Ignore, "locator follows the map without taking clicks");
        await Capture(name);
    }

    private async Task CheckRegionSearch(DealOrForceGame game, ScenarioState region)
    {
        game.VerificationPlaceSearch();
        await Wait(.4);
        if (!await PressPlace(game, "NavigatorRegionsOnly")) return;
        if (game.FindChild("NavigatorSearch", true, false) is not LineEdit input)
        {
            Check(false, "navigator input visible");
            return;
        }
        input.Text = region.Name;
        input.EmitSignal(LineEdit.SignalName.TextChanged, input.Text);
        await Wait(.5);
        var key = "Nav_Region_" + region.MapIndex + "_Action";
        await Capture("deal-name-search");
        if (!await PressPlace(game, key)) return;
        var point = ResourceAtlas.FocusProvince(game.VerificationWorld, region.MapIndex);
        await CheckPlaceMarker(game, point, "deal-region");
    }

    private static NewsFeed.Line TwoPlaceDispatch(Campaign c, DealOffer paper, int p)
    {
        var map = c.ProvinceMap;
        var other = c.States.First(region => region.NationMapIndex == c.Player.MapIndex &&
            region.MapIndex != map.ProvinceToState[p] && ResourceAtlas.FocusProvince(c, region.MapIndex) > 0);
        int q = ResourceAtlas.FocusProvince(c, other.MapIndex);
        var terms = new Ultimatum.Deal(new Ultimatum.Side(), new Ultimatum.Side());
        var record = DealFootprint.Capture(c, terms, new[] { p, q }, Array.Empty<int>());
        c.Chronicle.RecordFact(c, paper.FromId, paper.ToId,
            new("deal_signed", other.DisplayName) { Land = record });
        return NewsFeed.Lines(c).First(l => l.Sequence == c.Chronicle.Entries[^1].Sequence);
    }

    private async Task<bool> FollowDispatchLink(DealOrForceGame game, int target, int index)
    {
        if (index > 0 && !await PressPlace(game, "DealPlaceNext")) return false;
        if (!await PressPlace(game, "DealPlace_" + target)) return false;
        await CheckPlaceMarker(game, target, "deal-news-target-" + index);
        return true;
    }

    private async Task CheckPlaceDispatch(DealOrForceGame game, Campaign c, DealOffer paper, int p)
    {
        var line = TwoPlaceDispatch(c, paper, p);
        var places = DealLocations.For(c, line);
        Check(places.Count == 2, "one dispatch keeps both transferred regions");
        if (places.Count != 2) return;
        var before = CampaignFingerprint.Of(c);
        game.VerificationDispatchFold(false);
        var card = game.VerificationDispatchClipping(line);
        await Wait(.35);
        await Capture("deal-route-news");
        for (int i = 0; i < places.Count; i++)
        {
            int target = places[i].Provinces.Single();
            if (!await FollowDispatchLink(game, target, i)) break;
        }
        game.VerificationDismissClipping(card);
        Check(c.IsPaused && CampaignFingerprint.Of(c) == before, "reading both links leaves the world unchanged");
    }
}

public partial class DealOrForceGame
{
    internal void VerificationPlaceSearch() => ToggleNavigator();
}
