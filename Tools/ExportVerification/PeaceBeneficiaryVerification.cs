using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyFrontier(DealOrForceGame game)
    {
        var c = game.VerificationWorld;
        var own = c.Player;
        var enemy = c.Nations.First(n => n.Id != own.Id && n.Population > 0 &&
            c.StatesOf(n).Count() == 1 && c.StatesOf(n).Any(s => c.ProvinceMap.ProvincesOfState(s.MapIndex).ToArray()
                .Any(p => c.ProvinceMap.ProvinceToNation[p] == n.MapIndex && !c.ProvinceMap.IsWater(p))));
        var war = new StrategicWar { Id = 880041, AttackerId = own.Id, DefenderId = enemy.Id,
            Limited = true, Justification = "border_war", WarScore = 100, DefenderWarSupport = 0 };
        c.IsPaused = true;
        c.Wars.Add(war);
        var before = CampaignFingerprint.Of(c);
        game.VerificationOpenPeace(war);
        await Wait(.45);
        var review = game.FindChild("ConferenceAnnex", true, false) as Button;
        var note = game.FindChild("PeaceBorderNote", true, false) as Label;
        Check(review?.IsVisibleInTree() == true && review.Text == Loc.Get("peace.frontier.review"),
            "limited settlement shows review instead of promising annexation");
        review?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.55);
        Check(note?.IsVisibleInTree() == true && note.Text.Contains(Loc.Get("peace.frontier.kept")) &&
              note.Text.Contains(Loc.Format("peace.frontier.payment", BudgetBreakdownAdapter.WeeklyMoney(
                  PeaceAnnexation.Indemnity(c, war, enemy, .03f), full: true))), "cash substitution is visible before a signature");
        Check(!war.Ended && before == CampaignFingerprint.Of(c), "frontier preview is read only");
        await Capture("limited-frontier");
        war.Limited = false;
        game.VerificationRefreshPeace();
        Check(review?.Text == Loc.Get("peace.annex.btn") && !note.Text.Contains(Loc.Get("peace.frontier.kept")),
            "escalation restores normal conference controls");
        game.VerificationCloseFrontier();
        c.Wars.Remove(war);
    }

    private async Task VerifyPeaceBeneficiary(DealOrForceGame game)
    {
        var c = game.VerificationWorld;
        var own = c.NationByTag("POL"); var enemy = c.NationByTag("DEU"); var ally = c.NationByTag("CZE");
        Check(own is not null && enemy is not null && ally is not null && c.ProvinceMap is not null,
            "peace fixture uses real countries and the loaded map");
        if (own is null || enemy is null || ally is null || c.ProvinceMap is null) return;
        c.ConfigureSinglePlayer(own.Id); c.IsPaused = true; enemy.IsHuman = ally.IsHuman = false;
        c.Wars.Clear(); c.Battles.Clear();
        await VerifyOccupiedPeace(game, own, ally);
        var war = new StrategicWar { Id = 880040, AttackerId = own.Id, DefenderId = enemy.Id,
            WarScore = 100, DefenderWarSupport = 0, StartedDay = c.ElapsedDays - 1000 };
        war.AttackerAllies.Add(ally.Id); c.Wars.Add(war);
        c.Defines.PeaceWholeRegions = true; c.Defines.PeaceCostPerProvince = .001f;
        var map = c.ProvinceMap;
        var region = Enumerable.Range(1, map.ProvinceCount).Where(p => !map.IsWater(p) && map.ProvinceToNation[p] == enemy.MapIndex)
            .GroupBy(p => map.ProvinceToState[p]).OrderBy(g => g.Count()).ThenBy(g => g.Key).First();
        var ground = region.ToArray(); var province = ground[0];
        var fp = CampaignFingerprint.Of(c); var random = c.Random.State;
        game.VerificationOpenPeace(war);
        await Wait(.3);
        game.VerificationFocusProvince(province);
        var picker = game.FindChild("PeaceBeneficiary", true, false) as OptionButton;
        Check(picker is not null && picker.GetItemIndex(ally.Id) >= 0 && picker.GetItemIndex(enemy.Id) < 0,
            "real recipient picker includes the ally and excludes the enemy");
        if (picker is null) return;
        var index = picker.GetItemIndex(ally.Id); picker.Select(index);
        picker.EmitSignal(OptionButton.SignalName.ItemSelected, (long)index);
        game.VerificationPaintPeace(province);
        game.VerificationPeaceTerm("reparations").EmitSignal(BaseButton.SignalName.Pressed);
        game.VerificationPeaceTerm("trade").EmitSignal(BaseButton.SignalName.Pressed);
        Check(game.VerificationPeaceDraft.BeneficiaryId == ally.Id && game.VerificationPeacePreviewOwner == ally.MapIndex,
            "real picker and brush preview land in the actual recipient's colour");
        Check(ground.All(p => map.ProvinceToNation[p] == enemy.MapIndex) && CampaignFingerprint.Of(c) == fp && c.Random.State == random,
            "opening, selecting, painting and pricing change no campaign authority");
        foreach (var (language, width, height) in new[] { ("english",1920,1080), ("english",1280,720), ("russian",1920,1080), ("russian",1280,720) })
        {
            Loc.Language = language; GetTree().Root.Size = new(width,height); game.Call("RefreshLocalisedText");
            game.VerificationRefreshPeace(); await Wait(.35);
            var award = game.FindChild("PeaceOutcome", true, false) as Label;
            Check(award?.IsVisibleInTree() == true && award.Text.Contains(Loc.Format("peace.outcome.ally",
                enemy.DisplayName, ally.DisplayName)),
                "award names the current holder and allied recipient " + language + width);
            var propose = game.FindChild("ConferencePropose", true, false) as Button;
            var leave = game.FindChild("ConferenceLeave", true, false) as Button;
            Check(propose is { Disabled:false } && propose.Text == Loc.Get("Propose") && leave is not null,
                "localized signing controls are reachable: " + language + width);
            foreach (var control in new Control[] { picker, propose, leave })
                if (control is not null)
                {
                    var rect = control.GetGlobalRect();
                    var viewport = game.GetViewportRect(); // canvas_items keeps logical coordinates at the design size.
                    Check(viewport.Grow(1).Encloses(rect),
                        "recipient and fixed footer fit viewport: " + control.Name + language + width);
                }
            await Capture("peace-beneficiary-" + language + "-" + width);
            if (width == 1280)
            {
                (game.FindChild("PeaceTreatyTab", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
                await Wait(.1);
                var body = game.FindChild("PeaceBodyScroll",true,false) as ScrollContainer;
                var lastTerm = game.VerificationLastPeaceTerm;
                body?.EnsureControlVisible(lastTerm); await Wait(.2);
                Check(body!.GetGlobalRect().Grow(1).Encloses(lastTerm.GetGlobalRect()),
                    "treaty page scroll reaches all additional terms in 720p");
                foreach (var control in new Control[] { picker, propose, leave,
                             game.FindChild("PeaceBudgetSummary", true, false) as Control,
                             game.FindChild("PeaceSigningStatus", true, false) as Control })
                    Check(control is not null && control.IsVisibleInTree() && !body.IsAncestorOf(control) &&
                        game.GetViewportRect().Grow(1).Encloses(control.GetGlobalRect()),
                        "recipient, totals, status and signing remain fixed while reading the last term: " + control?.Name);
                await Capture("peace-beneficiary-terms-" + language + "-" + width);
                (game.FindChild("PeaceTerritoryTab", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
                await Wait(.1);
            }
            Check(CampaignFingerprint.Of(c) == fp && c.Random.State == random,
                "language, scrolling and preview capture preserve campaign authority");
        }
        var submit = game.FindChild("ConferencePropose",true,false) as Button;
        c.Commands.SubmitInterceptor = _ => true;
        submit!.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.1);
        Check(CampaignFingerprint.Of(c) == fp && game.VerificationPeaceVerdict == Loc.Get("Order sent to the host. Awaiting confirmation."),
            "intercepted client signing stays pending without local settlement");
        c.Commands.SubmitInterceptor = null;
        enemy.IsHuman = true; game.VerificationRefreshPeace();
        Check(game.VerificationPeaceVerdict == Loc.Get("These terms can be offered; a human player must confirm."),
            "human opponent preview never falsely promises automatic signature");
        enemy.IsHuman = false; ally.IsHuman = true; game.VerificationRefreshPeace();
        Check(submit.Disabled && game.VerificationPeaceVerdict == PeaceOffers.DeliveryBlockReason(c,war,own,enemy),
            "real signing control uses the same human-coalition refusal as execution");
        ally.IsHuman = false; c.Defines.PeaceAlliedBenefits = false; game.VerificationRefreshPeace();
        Check(submit.Disabled && game.VerificationPeaceDraft.BeneficiaryId == ally.Id,
            "a now-invalid recipient is refused instead of silently changed to the proposer");
        c.Defines.PeaceAlliedBenefits = true; game.VerificationRefreshPeace();
        var ownCash = own.Treasury; var allyCash = ally.Treasury;
        submit.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.3);
        Check(war.Ended && war.WinnerId == own.Id && ground.All(p => map.ProvinceToNation[p] == ally.MapIndex),
            "actual Propose button awards the selected region to the ally");
        Check(ally.Treasury > allyCash && own.Treasury == ownCash && CampaignDiplomacy.Peek(c,ally.Id,enemy.Id).TradeAgreement,
            "actual signing gives cash and trade to the named beneficiary, not the author");
    }

    private async Task VerifyOccupiedPeace(DealOrForceGame game, Nation own, Nation ally)
    {
        var c = game.VerificationWorld;
        var enemy = c.NationByTag("UKR");
        var region = c.States.Find(state => state.Id == "ua_51");
        var map = c.ProvinceMap;
        Check(enemy is not null && region is not null, "2024 Odesa region is available for a peace preview");
        if (enemy is null || region is null) return;
        var ground = map.ProvincesOfState(region.MapIndex).ToArray();
        var offer = Enumerable.Range(1, map.ProvinceCount).First(p => map.ProvinceToNation[p] == own.MapIndex &&
            !map.IsWater(p) && map.ProvinceToState[p] != own.CapitalStateMapIndex);
        var war = new StrategicWar { Id = 880042, AttackerId = enemy.Id, DefenderId = own.Id,
            StartedDay = c.ElapsedDays - 1000, WarScore = -100 };
        war.AttackerAllies.Add(ally.Id);
        var whole = c.Defines.PeaceWholeRegions; var human = enemy.IsHuman;
        var language = Loc.Language; var size = GetTree().Root.Size;
        c.Wars.Add(war); c.MarkWarsChanged();
        try
        {
            enemy.IsHuman = true;
            c.Defines.PeaceWholeRegions = false;
            foreach (var province in ground)
            {
                war.OriginalController[province] = c.ProvinceController[province];
                c.SetProvinceController(province, (ushort)own.MapIndex);
            }
            var fingerprint = CampaignFingerprint.Of(c);
            Loc.Language = "russian"; GetTree().Root.Size = new(1280, 720);
            game.Call("RefreshLocalisedText");
            game.VerificationOpenPeace(war);
            game.VerificationFocusProvince(ground[0]); await Wait(.3);
            var result = game.FindChild("PeaceOutcome", true, false) as Label;
            var returned = Loc.Format("peace.outcome.return", enemy.DisplayName);
            Check(result?.IsVisibleInTree() == true && result.Text.Contains(region.DisplayName) &&
                result.Text.Contains(returned) && result.Text.Contains(Loc.Get("peace.outcome.white")) &&
                result.Text.Contains(Loc.Get("Claim held")), "unclaimed Odesa goes back and the claim action is named");
            await Capture("peace-odesa-return");

            game.VerificationPaintPeace(ground[0]); await Wait(.15);
            var previewScroll = game.FindChild("PeaceBodyScroll", true, false) as ScrollContainer;
            Check(previewScroll is not null && result is not null &&
                previewScroll.GetGlobalRect().Grow(2).Encloses(result.GetGlobalRect()),
                "the split and white peace reminder fit together above the signing controls");
            Check(result is not null && result.Text.Contains(Loc.Format("peace.outcome.control", region.DisplayName, own.DisplayName)) &&
                result.Text.Contains(Loc.Format("peace.outcome.part", 1, ground.Length)) &&
                result.Text.Contains(returned) && result.Text.Contains(Loc.Format("peace.outcome.held", ground.Length, 1)) &&
                game.VerificationGlobe.VerificationPeaceOwnerAt(ground[0]) == own.MapIndex &&
                game.VerificationGlobe.VerificationPeaceOwnerAt(ground[1]) == 0,
                "one province is kept while the rest return under province rules");
            await Capture("peace-odesa-split");
            game.VerificationPeaceDraft.OfferProvinces.Add(offer); game.VerificationRefreshPeace();
            var expand = game.FindChild("PeaceOutcomeToggle", true, false) as Button;
            Check(expand?.IsVisibleInTree() == true, "long peace preview exposes its details on touch");
            expand?.EmitSignal(BaseButton.SignalName.Pressed);
            (game.FindChild("PeaceTreatyTab", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.15);
            Check(result?.IsVisibleInTree() == true && result.Text.Contains(Loc.Format("peace.outcome.offer",
                own.DisplayName, enemy.DisplayName)) &&
                game.VerificationGlobe.VerificationPeaceOwnerAt(offer) == enemy.MapIndex &&
                game.VerificationGlobe.VerificationPeaceOwnerAt(ground[0]) == own.MapIndex &&
                CampaignFingerprint.Of(c) == fingerprint, "terms page shows both sides of the exchange without signing");
            game.VerificationCloseFrontier();

            war.WarScore = 100;
            var terms = new PeaceDemand { WarId = war.Id, ProposerId = enemy.Id, BeneficiaryId = ally.Id };
            terms.Provinces.Add(offer); terms.OfferProvinces.Add(ground[0]);
            var delivered = PeaceOffers.Put(c, war, enemy, own, terms);
            Check(delivered, "incoming allied exchange is available");
            if (!delivered) return;
            fingerprint = CampaignFingerprint.Of(c);
            foreach (var locale in new[] { "english", "russian" })
            {
                Loc.Language = locale; game.Call("RefreshLocalisedText");
                game.VerificationReadPeaceOffer(war.Id); await Wait(.3);
                var body = game.FindChild("PeaceOfferTerms", true, false) as Label;
                var accept = game.VerificationPeaceAccept;
                var scroll = game.FindChild("PeaceOfferScroll", true, false) as ScrollContainer;
                Check(body?.IsVisibleInTree() == true && body.Text.Contains(region.DisplayName) &&
                    body.Text.StartsWith(Loc.Format("peace.outcome.held", ground.Length, 1), StringComparison.Ordinal) &&
                    body.Text.Contains(Loc.Format("peace.outcome.ally", own.DisplayName, ally.DisplayName)) &&
                    body.Text.Contains(Loc.Format("peace.outcome.offer", enemy.DisplayName, own.DisplayName)) &&
                    scroll is not null && scroll.GetGlobalRect().Grow(2).Encloses(body.GetGlobalRect()) &&
                    game.VerificationGlobe.VerificationPeaceOwnerAt(offer) == ally.MapIndex &&
                    game.VerificationGlobe.VerificationPeaceOwnerAt(ground[0]) == own.MapIndex &&
                    accept.IsVisibleInTree() && game.GetViewportRect().Grow(1).Encloses(accept.GetGlobalRect()),
                    "incoming letter names and colours the actual recipients, with signing in view " + locale);
                await Capture("peace-odesa-offer-" + locale);
            }
            Check(!war.Ended && CampaignFingerprint.Of(c) == fingerprint, "reading both localized letters preserves the war");
        }
        finally
        {
            game.VerificationClosePeaceOffer();
            if (game.VerificationPeaceDraft is not null) game.VerificationCloseFrontier();
            foreach (var (province, controller) in war.OriginalController) c.SetProvinceController(province, controller);
            c.Wars.Remove(war); c.MarkWarsChanged();
            c.Defines.PeaceWholeRegions = whole; enemy.IsHuman = human;
            Loc.Language = language; GetTree().Root.Size = size; game.Call("RefreshLocalisedText");
        }
    }
}

public partial class DealOrForceGame
{
    internal void VerificationCloseFrontier() => ClosePeaceConference();
    internal void VerificationOpenPeace(StrategicWar war) => OpenPeaceConference(war);
    internal void VerificationRefreshPeace() => RefreshPeaceConference();
    internal void VerificationReadPeaceOffer(int warId)
    {
        EnsureScreen("peace_offer", BuildPeaceOfferInterface);
        OpenPeaceOffer(warId);
    }
    internal void VerificationClosePeaceOffer() => ClosePeaceOffer();
    internal Button VerificationPeaceAccept => _peaceOfferAccept;
    internal PeaceDemand VerificationPeaceDraft => _peaceDemand;
    internal int VerificationPeacePreviewOwner => _globe.VerificationPeacePreviewOwner;
    internal string VerificationPeaceVerdict => _peaceVerdict.Text;
    internal Button VerificationPeaceTerm(string term) => _peaceTermButtons[term];
    internal Button VerificationLastPeaceTerm => _peaceTermButtons.Values.Last();
    internal void VerificationPaintPeace(int province)
    {
        var point = _campaign.ProvinceMap.CenterOf(province);
        OnProvincePainted(new GlobePick(null,null,province,point.Latitude,point.Longitude), true);
    }
}

public sealed partial class GlobePresentation
{
    internal int VerificationPeacePreviewOwner => _peacePreviewOwner;
    internal int VerificationPeaceOwnerAt(int province) => !_peacePreview.Contains(province) ? 0 :
        _peacePreviewOwners.TryGetValue(province, out var owner) ? owner : _peacePreviewOwner;
}
