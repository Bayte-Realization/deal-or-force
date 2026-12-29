// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private static bool AtlasChronicleRequested(string scenario) =>
        scenario == "1854" && OS.GetEnvironment("DOF_ATLAS_CHRONICLE") == "1";

    // The ledger hides unauthorised foreign reports. Choose the tested nation in
    // the real picker, leaving the ordinary Prussian opening check unchanged.
    private static string VerifiedOpeningSeat(string scenario) =>
        scenario == "1619" ? "HAB" : AtlasChronicleRequested(scenario) ? "FRA" : "PRU";

    private async Task VerifyAtlasChronicle(DealOrForceGame game, string scenario)
    {
        if (!AtlasChronicleRequested(scenario)) return;
        var world = game.VerificationWorld;
        var country = world.NationByTag("FRA");
        var language = Loc.Language;
        game.VerificationPause();
        CloseTourScreens(game);
        Check(country is not null && CampaignChronicle.OpeningTitle(world, country).Length == 0,
            "no duplicate opening title before a reform");
        if (country is null) return;
        Check(world.Player?.Id == country.Id && CampaignIntel.PlayerCanInspect(world, country.Id),
            "the player can read the French ledger");
        var changed = world.ChangePolitics(country.Id, "parliamentary_republic", "liberalism", out var refusal);
        Check(changed, "1854 reform accepted " + refusal);
        if (!changed) return;
        var before = CampaignFingerprint.Of(world);
        try
        {
            foreach (var locale in new[] { "english", "russian" })
            {
                await VerifyChronicleLanguage(game, country, locale);
                CloseTourScreens(game);
            }
            Check(before == CampaignFingerprint.Of(world), "reading the opening title leaves the campaign untouched");
        }
        finally { Loc.Language = language; }
    }

    private async Task VerifyChronicleLanguage(DealOrForceGame game, Nation country, string locale)
    {
        Loc.Language = locale;
        game.Call("RefreshLocalisedText");
        game.VerificationOpenLedger();
        var expected = "1854 · " + Loc.TextIn(locale, "country.FRA.name.1854");
        var world = game.VerificationWorld;
        var source = CampaignChronicle.OpeningTitle(world, country);
        Check(source == expected, "confirmed opening title in the model " + locale);
        var tab = game.VerificationChronicleButton(country.Id);
        Check(tab?.IsVisibleInTree() == true && !tab.Disabled, "chronicle tab available " + locale);
        if (tab is null) return;
        for (Node node = tab.GetParent(); node is not null; node = node.GetParent())
            if (node is ScrollContainer strip) strip.EnsureControlVisible(tab);
        await Wait(.25);
        PressEventControl(game, tab);
        await Wait(.4);
        var report = game.FindChild("StrategicReports", true, false) as ScrollContainer;
        var title = report?.FindChild("ChronicleOpeningTitle", true, false) as Label;
        GD.Print($"ATLAS_CHRONICLE_SOURCE language={locale} player={world.Player?.Tag} target={country.Tag} " +
            $"inspect={CampaignIntel.PlayerCanInspect(world, country.Id)} model={source == expected} " +
            $"report={report?.IsVisibleInTree()} label={title?.IsVisibleInTree()} text={title?.Text == expected}");
        Check(title?.IsVisibleInTree() == true && title.Text == expected, "historical title " + locale);
        if (title is not null)
        {
            report.EnsureControlVisible(title);
            await Wait(.2);
            VerifyOpeningTitleFits(title, report, locale);
        }
        await Capture("atlas-chronicle-" + locale);
    }

    private void VerifyOpeningTitleFits(Label title, ScrollContainer report, string locale)
    {
        var rect = title.GetGlobalRect();
        var area = report.GetGlobalRect().Grow(1);
        bool wraps = !title.ClipText && title.AutowrapMode == TextServer.AutowrapMode.WordSmart;
        bool inside = rect.Size.Y > 0 && area.Encloses(rect);
        Check(inside && wraps && title.GetLineCount() <= title.GetVisibleLineCount(), "complete title inside ledger " + locale);
        GD.Print($"ATLAS_CHRONICLE language={locale} width={rect.Size.X:F0} height={rect.Size.Y:F0} " +
            $"lines={title.GetLineCount()} font={title.GetThemeFontSize("font_size") * Ui.PixelScale(title):F1}");
    }
}

public sealed partial class GlobePresentation
{
    // Reconstruct from the current world, not the rows a late placement may have carried.
    // The full title and the displayed caption are independent assertions.
    internal string[] VerificationCaptionErrors(Campaign world, bool checkRendered)
    {
        var current = world.Nations.Where(n => _lastLabelNames.ContainsKey(n.MapIndex))
            .GroupBy(n => n.MapIndex).ToDictionary(g => g.Key, g => ReadLabel(g.First()));
        var choices = new CountryAtlasNames.Choices();
        foreach (var row in current.Values) choices.Reserve(row.MapName, row.AtlasLabel);
        var errors = new List<string>();
        var tags = SettingsCatalog.Flag("show_country_tags");
        var shorter = 0;
        var longBefore = 0;
        var longAfter = 0;
        foreach (var label in _lastLabelNames) VerifyCaption(label);
        if (checkRendered)
            GD.Print($"ATLAS_CAPTIONS language={Loc.Language} count={current.Count} changed={shorter} " +
                $"longBefore={longBefore} longAfter={longAfter} wrong={errors.Count} " + string.Join(" | ", errors.Take(5)));
        return errors.ToArray();

        void VerifyCaption(KeyValuePair<int, string> label)
        {
            var (id, shown) = label;
            if (!current.TryGetValue(id, out var row)) { errors.Add($"missing country {id}"); return; }
            var expected = choices.Choose(row.MapName, row.AtlasLabel);
            var stale = !_labelNationSnapshot.TryGetValue(id, out var delivered) || delivered != row;
            if (stale || shown != expected)
                errors.Add($"{row.Tag} '{shown}' vs '{expected}' from '{row.MapName}'");
            if (checkRendered) VerifyRendered(label, row, expected);
        }

        void VerifyRendered(KeyValuePair<int, string> label, in NationLabelSnapshot row, string expected)
        {
            var (id, shown) = label;
            var text = (tags ? expected + " (" + row.Tag + ")" : expected).ToUpperInvariant();
            if (!_countryLabelCache.TryGetValue(id, out var cache) || cache.Text != text)
                errors.Add($"{row.Tag} rendered '{cache.Text}' vs '{text}'");
            if (shown != row.MapName) shorter++;
            if (row.MapName.Length >= 20) longBefore++;
            if (shown.Length >= 20) longAfter++;
        }
    }
}
