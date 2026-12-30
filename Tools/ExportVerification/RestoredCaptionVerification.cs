// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyStoredCaption(DealOrForceGame game, Campaign c, int province)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("The caption probe needs a private copy.");
        var map = c.ProvinceMap;
        var state = c.StateByMapIndex(map.ProvinceToState[province]);
        var owner = c.NationByMapIndex(map.ProvinceToNation[province]);
        var location = map.CenterOf(province);
        var hit = new GlobePick(owner, state, province, location.Latitude, location.Longitude);
        using var shell = new UiShellScope(SettingsCatalog.Chosen("ui_shell"));
        game.ApplySettingChoice("ui_shell", "new");
        var original = Loc.Language;
        var stamp = CampaignFingerprint.Of(c);
        try
        {
            var wide = owner.FoundNameKind is "culture" or "culture_adj";
            game.VerificationContinuityView(false, location.Latitude, location.Longitude, wide ? 9f : 5.55f);
            GD.Print($"RESTORED_FLAG country={owner.Tag} displayed={game.VerificationMapFlag(owner.Tag)}");
            await ReadCaption(game, owner, hit, "english");
            await ReadCaption(game, owner, hit, "russian");
            Check(c.IsPaused && stamp == CampaignFingerprint.Of(c), "reading map names preserves the campaign");
        }
        finally { Loc.Language = original; }
    }

    private async Task ReadCaption(DealOrForceGame game, Nation owner, GlobePick hit, string language)
    {
        Loc.Language = language;
        game.Call("RefreshLocalisedText");
        await Wait(.5);
        Check(await CountryLabelsReady(game), "restored country labels ready " + language);
        var globe = game.VerificationGlobe;
        var title = globe.VerificationVisibleTitle(owner.MapIndex);
        var expected = owner.DisplayName;
        Check(globe.VerificationCaptionErrors(game.VerificationWorld, true).Length == 0, "lettering follows the world");
        if (owner.FoundNameKind is "culture" or "culture_adj")
            Check(title == expected, "a country named for a people keeps its full name on the map");
        game.VerificationInspectPick(hit);
        await Wait(.45);
        var panel = game.VerificationRegionWorkspace;
        Check(panel.IsVisible && panel.TargetNationId == owner.Id, "opened the region for its actual owner");
        GD.Print($"RESTORED_TITLE language={language} country={owner.Tag} card={expected} map={title}");
        await Capture("restored-title-" + language);
    }
}

public sealed partial class GlobePresentation
{
    internal string VerificationVisibleTitle(int mapId) => _lastLabelNames.GetValueOrDefault(mapId);
}

public partial class DealOrForceGame
{
    internal string VerificationMapFlag(string tag) => FlagSprite(tag, out _);
}
