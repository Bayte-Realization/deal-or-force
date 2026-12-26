using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-succession-brief-only, with an optional DOF_EMULATE_PHONE canvas.
    // The exported probe owns this isolated campaign. Use the same command, succession
    // and ledger tab the player uses, without adding a single example to the live game.
    private async Task VerifySuccessionBrief(DealOrForceGame game)
    {
        Check(DisplayServer.GetName() != "headless", "succession journal needs a rendered viewport");
        if (DisplayServer.GetName() == "headless") return;
        var c = game.VerificationWorld;
        var country = c.NationByTag("POL") ?? c.Player;
        var initialLanguage = Loc.Language;
        var observing = c.ObserverMode;
        var window = GetTree().Root;
        var oldSize = window.Size;
        var oldMode = window.Mode;
        var phone = Platform.GodotPlatformBridge.EmulatedPhone;
        CloseTourScreens(game);
        try
        {
            await ConfigureVerificationWindow();
            if (phone)
            {
                window.Mode = Window.ModeEnum.Windowed;
                window.Size = Platform.GodotPlatformBridge.EmulatedCanvas;
                await Wait(.25);
            }
            c.ObserverMode = false;
            c.ConfigureSinglePlayer(country.Id);
            c.IsPaused = true;
            country.PoliticalPoints = 100;
            country.Treasury = 100;
            var before = Rulers.HeadOfState(c, country).Name;
            var decision = DecisionCatalog.Find("anti_corruption").Value;
            Check(DecisionCatalog.BlockReason(c, country, decision).Length == 0, "anti-corruption decision available");
            new TakeDecisionCommand { IssuerId = country.Id, DecisionId = decision.Id }.Apply(c);
            Rulers.ReplaceHeadOfState(c, country, "ruler_died");
            var record = c.Chronicle.Entries.LastOrDefault(e => e.Handover is not null && e.ActorId == country.Id);
            Check(record is { Public: false } && record.Handover.Previous == before &&
                  record.Handover.Incoming == country.HeadOfStateName &&
                  record.Handover.Expires == record.Day + 270 && !NewsFeed.Lines(c).Any(l => l.Kind == SuccessionBrief.Kind),
                  "the first day inherits the audit privately, with its deadline");
            if (record is null) return;
            var stamp = CampaignFingerprint.Of(c);
            foreach (var language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                game.Call("RefreshLocalisedText");
                game.VerificationOpenLedger();
                var tab = game.VerificationChronicleButton(country.Id);
                Check(tab?.IsVisibleInTree() == true && !tab.Disabled, "chronicle tab available " + language);
                if (tab is null) return;
                for (Node node = tab.GetParent(); node is not null; node = node.GetParent())
                    if (node is ScrollContainer strip) strip.EnsureControlVisible(tab);
                await Wait(.25);
                PressEventControl(game, tab);
                await Wait(.35);
                var report = game.FindChild("StrategicReports", true, false) as ScrollContainer;
                var label = report?.FindChild("SuccessionBrief", true, false) as Label;
                var name = $"succession-{language}-{window.Size.X}" + (phone ? "-phone" : "-desktop");
                Check(label?.IsVisibleInTree() == true && report.IsVisibleInTree(), name + " reached from the ledger");
                if (label is null || report is null) return;
                if (phone)
                {
                    var ledger = game.FindChild("NationalLedger", true, false);
                    var purpose = ledger?.FindChild("LedgerPolicyLine", true, false) as Label;
                    var exposure = ledger?.FindChildren("*", "Button", true, false).OfType<Button>()
                        .FirstOrDefault(b => b.Text == Loc.Get("ledger.touch.import"));
                    Check(purpose?.Text == Loc.Get("ledger.touch.purpose") &&
                          purpose.GetLineCount() <= purpose.GetVisibleLineCount() && exposure?.IsVisibleInTree() == true &&
                          exposure.GetThemeFont("font").GetStringSize(exposure.Text,
                              fontSize: exposure.GetThemeFontSize("font_size")).X + 10 <= exposure.Size.X,
                        name + " language-specific heading and import tab fit");
                }
                var expected = CampaignChronicle.Read(c, country).Single(l => l.Sequence == record.Sequence).Text;
                Check(label.Text == expected && label.Text.Contains(before) && label.Text.Contains(country.HeadOfStateName) &&
                      label.Text.Contains(Loc.Get(decision.Name)) && label.Text.Contains(Loc.Get("Tax efficiency")) &&
                      label.Text.Contains(Loc.Get("Construction cost")) && !label.Text.Contains("succession."),
                    name + " translated names, policy and actual trade-off");
                report.EnsureControlVisible(label);
                await Wait(.18);
                var navigation = game.FindChild("CampaignNavigation", true, false) as Control;
                Check(navigation?.IsVisibleInTree() != true ||
                      !navigation.GetGlobalRect().Intersects(report.GetGlobalRect()),
                    name + " translated navigation stays clear of the ledger");
                var visibleLines = report.FindChildren("*", "Label", true, false).OfType<Label>()
                    .Where(l => l.IsVisibleInTree() && l.GetParent() == label.GetParent()).ToArray();
                Check(visibleLines.Length >= 4 && visibleLines.All(l => !l.ClipText &&
                      l.AutowrapMode == TextServer.AutowrapMode.WordSmart && l.GetLineCount() <= l.GetVisibleLineCount()),
                    name + " the public history and the private handover both wrap");
                float pixels = label.GetThemeFontSize("font_size") * Ui.PixelScale(label);
                Check(label.AutowrapMode == TextServer.AutowrapMode.WordSmart && !label.ClipText &&
                      label.GetLineCount() <= label.GetVisibleLineCount() && pixels >= (phone ? 15.9f : 12.9f) &&
                      report.GetGlobalRect().Grow(1).Encloses(label.GetGlobalRect()),
                    name + $" visible wrapped report ({pixels:F1}px)");
                CheckFits(report, name + " report");
                await Capture(name);
                c.ObserverMode = true;
                game.VerificationChronicleButton(country.Id);
                await Wait(.15);
                Check(report.FindChild("SuccessionBrief", true, false) is null,
                    name + " observer cannot read a former player's private decision");
                c.ObserverMode = false;
                game.VerificationCloseLedger();
            }
            Check(stamp == CampaignFingerprint.Of(c), "reading in two languages leaves the campaign untouched");
        }
        finally
        {
            c.ObserverMode = observing;
            game.VerificationCloseLedger();
            Loc.Language = initialLanguage;
            window.Size = oldSize;
            window.Mode = oldMode;
        }
    }
}

public partial class DealOrForceGame
{
    internal Button VerificationChronicleButton(int countryId)
    {
        _ledgerViewedNationId = countryId;
        RefreshLedger();
        return _ledgerTabButtons.TryGetValue("Chronicle", out var button) ? button : null;
    }
}
