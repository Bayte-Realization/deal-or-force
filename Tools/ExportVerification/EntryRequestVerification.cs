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
    // Private rendered 2024 campaign. The fixture supplies troops and legal
    // grounds. Only normal orders and the owner's real controls may settle it.
    private async Task VerifyEntryRequest(DealOrForceGame game)
    {
        if (!System.IO.Path.IsPathFullyQualified(OS.GetEnvironment("DOF_VERIFICATION_DOCUMENTS")) ||
            DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("Entry requests need an isolated rendered campaign.");
        var pause = SettingsCatalog.Flag("pause_on_event");
        var shell = SettingsCatalog.Chosen("ui_shell");
        var language = Loc.Language;
        var used = new HashSet<int>();
        try
        {
            await ConfigureVerificationWindow();
            if (Platform.GodotPlatformBridge.EmulatedPhone) GetTree().Root.Size = Platform.GodotPlatformBridge.EmulatedCanvas;
            game.VerificationPause();
            game.ApplySettingChoice("language", VerificationArgument(OS.GetCmdlineUserArgs(), "--verify-language") ?? language);
            game.VerificationOrderObserver(false);
            SettingsCatalog.Store("pause_on_event", true);
            foreach (var mode in new[] { "classic", "new" })
                await EntryShell(game, mode, used);
            GD.Print("ENTRY_REQUEST complete");
        }
        finally
        {
            if (!game.VerificationInputState.Paused) game.Call("TogglePause");
            SettingsCatalog.Store("pause_on_event", pause);
            game.ApplySettingChoice("ui_shell", shell);
            game.ApplySettingChoice("language", language);
        }
    }

    private async Task EntryShell(DealOrForceGame game, string mode, HashSet<int> used)
    {
        CloseTourScreens(game);
        game.ApplySettingChoice("ui_shell", mode);
        await Wait(.4);
        EntryCheck(game.IsNewShellActive == (mode == "new"), "active shell " + mode);
        await EntryBorder(game, mode, used, refuse: true);
        await EntryBorder(game, mode, used, refuse: false);
        await EntryFromLease(game, mode, used);
    }

    private void EntryCheck(bool pass, string detail)
    {
        Check(pass, "ENTRY_REQUEST " + detail);
        if (!pass) throw new InvalidOperationException(detail);
    }

    private async Task EntryWait(Func<bool> ready, string condition)
    {
        var start = Time.GetTicksMsec();
        while (!ready() && Time.GetTicksMsec() - start < 8000)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        EntryCheck(ready(), condition);
    }

    private static bool EntryClock(DealOrForceGame game, bool paused)
    {
        if (game.VerificationClockSpeed != 8 || game.VerificationInputState.Paused != paused) return false;
        var c = game.VerificationWorld;
        if (!game.VerificationBackgroundSimulation) return c.IsPaused == paused;
        var snapshot = game.VerificationFirstPlayRunner.ReadHudSnapshot(c);
        return snapshot is { Speed: 8 } && snapshot.IsPaused == paused;
    }

    private async Task EntryBorder(DealOrForceGame game, string mode, HashSet<int> used, bool refuse)
    {
        var site = await EntryPrepare(game, used, lease: false);
        var draft = refuse ? null : await EntryDraft(game, site.Sender);
        if (refuse)
        {
            game.VerificationSetSpeed(8);
            await EntryWait(() => EntryClock(game, false), mode + " running at x8");
        }
        game.CommitImmediateCampaignWrite(c => site.Send(c, refuse), refreshHud: false);
        if (refuse)
        {
            await EntryWait(() => DispatchShown(game, "EntryRegion"), mode + " prompt opened without touching mail");
            await EntryWait(() => EntryClock(game, true), mode + " paused automatically at x8");
        }
        else await EntryFromDraft(game, mode, draft);
        await EntryAnswer(game, site, mode + (refuse ? "-refuse" : "-permit"), !refuse);
    }

    private async Task<SpinBox> EntryDraft(DealOrForceGame game, Nation partner)
    {
        game.OpenDealComposer(partner);
        await Wait(.25);
        var cash = game.FindChild("DealGiveCash", true, false) as SpinBox;
        EntryCheck(cash is { MaxValue: > 0 }, "editable live draft");
        cash.Value = Math.Min(.1, cash.MaxValue);
        await Wait(.15);
        return cash;
    }

    private async Task EntryFromDraft(DealOrForceGame game, string mode, SpinBox draft)
    {
        await EntryWait(() => DispatchShown(game, "EntryRequestAlert"), mode + " alert over draft");
        EntryCheck(DispatchShown(game, "DealPanel") && !DispatchShown(game, "DiplomaticInbox"),
            "arrival does not replace the composer");
        EntryCheck(IsInstanceValid(draft) && draft.Value > 0, "existing cash draft retained until explicit navigation");
        await Capture("entry-" + mode + "-draft");
        await EntryPress(game, "EntryRequestAlert");
    }

    private async Task EntryFromLease(DealOrForceGame game, string mode, HashSet<int> used)
    {
        var site = await EntryPrepare(game, used, lease: true);
        var world = game.VerificationWorld;
        var point = world.ProvinceMap.CenterOf(site.Place);
        game.VerificationContinuityView(false, point.Latitude, point.Longitude, 5.4f);
        game.VerificationInspectPick(new GlobePick(site.Owner, site.Region, site.Place, point.Latitude, point.Longitude));
        await Wait(.48);
        if (!game.IsNewShellActive)
            await EntryClick(game, game.FindChild("RegionDossierLink", true, false) as Button, "region details");
        var ask = game.FindChildren("*", "Button", true, false).OfType<Button>()
            .FirstOrDefault(b => b.IsVisibleInTree() && !b.IsQueuedForDeletion() && b.Text == Loc.Get("presence.reply.ask"));
        await EntryClick(game, ask, "lease request from region");
        EntryCheck(site.Pending(world) == null && site.Unchanged(world), "opening the review did not send or deploy");
        var confirm = game.FindChild("ConfirmLandArrangement", true, false) as Button;
        EntryCheck(confirm?.Text == Loc.Get("presence.reply.send"), "explicit send label");
        await Capture("entry-" + mode + "-send");
        await EntryClick(game, confirm, "send from leased base");
        var offer = site.Pending(world);
        EntryCheck(offer?.EntryClaim == "lease" && offer.ArrangementId == site.Lease.Id, "real lease and real pending request");
        EntryCheck(!DispatchShown(game, "EntryRegion"), "sender cannot read the owner's letter");

        ClearEntryScreens(game);
        game.CommitImmediateCampaignWrite(c => { c.TakeSeat(1); });
        await EntryAnswer(game, site, mode + "-lease", true);
    }

    private async Task<EntrySite> EntryPrepare(DealOrForceGame game, HashSet<int> used, bool lease)
    {
        ClearEntryScreens(game);
        var site = game.CommitImmediateCampaignWrite(c => EntrySite.Create(c, used, lease), wakeGlobe: true);
        await Wait(.35);
        EntryCheck(game.VerificationInputState.Paused && site.Unchanged(game.VerificationWorld),
            $"fixture {site.Sender.Tag} > {site.Owner.Tag} region={site.Region.MapIndex} lease={lease}");
        return site;
    }

    private static void ClearEntryScreens(DealOrForceGame game)
    {
        CloseTourScreens(game);
        game.Call("CloseSidePanel");
        game.Call("CloseMapSelection");
    }

    private async Task EntryClick(DealOrForceGame game, Button button, string name)
    {
        EntryCheck(button is { Disabled: false } && button.IsVisibleInTree(), name + " available");
        if (!Platform.GodotPlatformBridge.EmulatedPhone)
        {
            EntryCheck(await ClickCampaignIdentity(button, name), name + " clicked");
            return;
        }
        for (Node node = button.GetParent(); node != null; node = node.GetParent())
            if (node is ScrollContainer scroll) scroll.EnsureControlVisible(button);
        await Wait(.15);
        EntryCheck(CourtVisible(button), name + " within touch viewport");
        PressEventControl(game, button);
        await Wait(.3);
    }

    private async Task EntryPress(DealOrForceGame game, string name)
    {
        var ok = await PressDispatch(game, name, Platform.GodotPlatformBridge.EmulatedPhone);
        EntryCheck(ok, name + " pressed in viewport");
    }

    private async Task EntryAnswer(DealOrForceGame game, EntrySite site, string slug, bool allow)
    {
        var c = game.VerificationWorld;
        await EntryWait(() => DispatchShown(game, "EntryRegion"), slug + " sees entry terms");
        await Wait(.18);
        var offer = site.Pending(c);
        EntryCheck(offer is not null && offer.ExpiresDay - offer.CreatedDay == 7, slug + " seven-day live offer");
        EntryCheck(PlayerCorrespondence.Inspect(c, site.Owner.Id).Urgent, slug + " urgent at arrival");
        EntryCheck(site.Unchanged(c), slug + " control and garrison unchanged while reading");
        CheckEntryTerms(game, site, offer);
        await Capture("entry-" + slug);
        if (allow) await EntryConfirm(game, site, slug);
        else await EntryPress(game, "DeclineLetter");
        EntryCheck(site.Resolved(c, offer, allow), slug + " owner, controller, garrison, lease and peace after reply");
        EntryCheck(DispatchShown(game, "LetterOutcome") && !DispatchShown(game, "Letter_TroopEntry_" + offer.Id),
            slug + " receipt replaces the request");
        await Capture("entry-" + slug + "-done");
        await EntryPress(game, "CloseDiplomaticInbox");
    }

    private void CheckEntryTerms(DealOrForceGame game, EntrySite site, LeaseOffer offer)
    {
        string Text(string name) => (game.FindChild(name, true, false) as Label)?.Text ?? "";
        EntryCheck(Text("EntryRegion") == Loc.Format("presence.reply.where", site.Sender.DisplayName, site.Region.DisplayName),
            "correct sender and region");
        EntryCheck(Text("EntryClaim") == Loc.Get("presence.reply.why." + offer.EntryClaim) &&
            DispatchShown(game, "DiplomaticOfferDates"), "stated grounds and deadline");
        EntryCheck(Text("EntryRefusal") == Loc.Get("presence.reply.refusal") &&
            Text("EntryConsent") == Loc.Get("presence.reply.consent"), "consequences before answer");
        EntryCheck(DispatchShown(game, "EntryLeaseRisk") == (site.Lease != null), "lease warning only at a base");
        foreach (var name in new[] { "AcceptLetter", "DeclineLetter" })
            EntryCheck(CourtVisible(game.FindChild(name, true, false) as Control), name + " fully visible");
    }

    private async Task EntryConfirm(DealOrForceGame game, EntrySite site, string slug)
    {
        await EntryPress(game, "AcceptLetter");
        EntryCheck(site.Unchanged(game.VerificationWorld) && DispatchShown(game, "ReconsiderLetter"),
            "first press does not transfer control");
        if (site.Lease != null)
        {
            var risk = game.FindChild("EntryLeaseRisk", true, false) as Control;
            var terms = game.FindChild("DiplomaticTermsScroll", true, false) as ScrollContainer;
            terms?.EnsureControlVisible(risk);
            await Wait(.15);
            EntryCheck(CourtVisible(risk), "lease consequence can be scrolled into view");
        }
        await Capture("entry-" + slug + "-confirm");
        await EntryPress(game, "ReconsiderLetter");
        EntryCheck(site.Unchanged(game.VerificationWorld), "cancellation leaves the map untouched");
        await EntryPress(game, "AcceptLetter");
        await EntryPress(game, "ConfirmLetter");
    }

    private sealed class EntrySite
    {
        internal Nation Owner { get; private init; }
        internal Nation Sender { get; private init; }
        internal ScenarioState Region { get; private init; }
        internal int Place { get; private init; }
        private int Approach { get; init; }
        private Army _garrison;
        private int _other;
        internal LandArrangement Lease { get; private set; }

        internal static EntrySite Create(Campaign c, HashSet<int> used, bool lease)
        {
            c.FinishStep();
            var site = Find(c, used);
            used.Add(site.Owner.Id);
            used.Add(site.Sender.Id);
            c.ConfigureSinglePlayer(lease ? site.Sender.Id : site.Owner.Id);
            c.AddHumanSeat(lease ? site.Owner.Id : site.Sender.Id);
            if (lease) site.PrepareLease(c);
            else site.PrepareBorder(c);
            var reason = LandArrangementSystem.PresenceRefusal(c, site.Sender, site.Region);
            if (reason.Length > 0) throw new InvalidOperationException("Entry fixture blocked. " + reason);
            return site;
        }

        private static EntrySite Find(Campaign c, HashSet<int> used)
        {
            foreach (var owner in c.Nations.Where(n => Eligible(n, used) && n.Treasury >= .1f))
                if (FindFrontier(c, owner, used) is { } found) return found;
            throw new InvalidOperationException("No independent frontier with two free regions.");
        }

        private static EntrySite FindFrontier(Campaign c, Nation owner, HashSet<int> used)
        {
            var free = c.StatesOf(owner).Where(s => Available(c, owner, s)).ToArray();
            if (free.Length < 2) return null;
            foreach (var region in free)
                if (FindCrossing(c, region, used) is { } found) return found;
            return null;
        }

        private static EntrySite FindCrossing(Campaign c, ScenarioState region, HashSet<int> used)
        {
            foreach (var p in c.ProvinceMap.ProvincesOfState(region.MapIndex))
                if (Frontier(c, used, region, p) is { } found) return found;
            return null;
        }

        private static bool Eligible(Nation n, HashSet<int> used) =>
            n is { Population: > 0, Movement: null, IsSubject: false } && !used.Contains(n.Id);

        private static bool Available(Campaign c, Nation owner, ScenarioState region) =>
            owner.CapitalStateMapIndex != region.MapIndex &&
            LandArrangementSystem.Covering(c, region.MapIndex) is null &&
            !c.Armies.Any(a => a.StateMapIndex == region.MapIndex);

        private static EntrySite Frontier(Campaign c, HashSet<int> used, ScenarioState region, int p)
        {
            var map = c.ProvinceMap;
            var owner = c.NationByMapIndex(region.NationMapIndex);
            if (!OnOwnGround(c, owner, p)) return null;
            foreach (var q in map.LandNeighbors[p])
            {
                var sender = c.NationByMapIndex(map.ProvinceToNation[q]);
                if (!Eligible(sender, used) || owner == sender) continue;
                var site = new EntrySite { Owner = owner, Sender = sender, Region = region, Place = p, Approach = q };
                if (site.Independent(c)) return site;
            }
            return null;
        }

        private static bool OnOwnGround(Campaign c, Nation owner, int p) =>
            !c.ProvinceMap.IsWater(p) && c.ProvinceController[p] == owner.MapIndex &&
            c.ProvinceMap.ProvinceToNation[p] == owner.MapIndex;

        private bool ApproachOpen(Campaign c) =>
            c.ProvinceController[Approach] == Sender.MapIndex && !c.DestroyedProvinces.Contains(Approach) &&
            !LandCrossings.StepClosed(c, Sender.Id, Approach, Place) &&
            TerritorialCoherence.TouchesOwnedGround(c, Sender, Region.MapIndex);

        private bool Independent(Campaign c) =>
            ApproachOpen(c) && !LandArrangementSystem.AtWar(c, Owner.Id, Sender.Id) &&
            CampaignDiplomacy.Peek(c, Owner.Id, Sender.Id)?.Stance != DiplomaticStance.Allied;

        private void PrepareBorder(Campaign c)
        {
            if (!Region.Claims.Contains(Sender.Tag)) Region.Claims.Add(Sender.Tag);
            _garrison = Station(c, Owner, Place, 1);
            Station(c, Sender, Approach, 6);
        }

        private void PrepareLease(Campaign c)
        {
            _other = c.StatesOf(Owner).First(s => s != Region && Available(c, Owner, s)).MapIndex;
            Lease = LandArrangementSystem.Grant(c, Owner, Sender, new[] { Region.MapIndex, _other },
                5, .2f, "military_base", "agreed");
            Station(c, Sender, Place, 6);
        }

        private static Army Station(Campaign c, Nation nation, int province, int divisions)
        {
            var point = c.ProvinceMap.CenterOf(province);
            var army = new Army
            {
                Id = c.Armies.Max(a => a.Id) + 1, NationId = nation.Id, ProvinceId = province,
                StateMapIndex = c.ProvinceMap.ProvinceToState[province], OrderKind = ArmyOrder.Manual,
                Personnel = divisions * 10000, MaxPersonnel = divisions * 10000, Divisions = divisions,
                Latitude = point.Latitude, Longitude = point.Longitude, Equipment = 1f
            };
            c.Armies.Add(army);
            return army;
        }

        internal LeaseOffer Pending(Campaign c)
        {
            var notice = PlayerCorrespondence.Inspect(c, Owner.Id);
            if (notice.LatestEntry is not { } entry) return null;
            if ((entry.From, entry.Detail) != (Sender.Id, Region.MapIndex)) return null;
            return LandArrangementSystem.EntryRequest(c, Owner.Id, entry.Id);
        }

        internal void Send(Campaign c, bool requireRunning)
        {
            if (requireRunning && c.IsPaused) throw new InvalidOperationException("The request must arrive while running.");
            var cmd = new LandArrangementCommand
            {
                Action = "send_troops", IssuerId = Sender.Id, RegionMapIndex = Region.MapIndex
            };
            ImmediateCampaignCommands.Commit(c, cmd);
            if (cmd.Done || Pending(c) == null)
                throw new InvalidOperationException("Expected a pending request. " + cmd.Result);
            if (!Unchanged(c)) throw new InvalidOperationException("Control changed before the answer.");
        }

        private bool Sovereignty(Campaign c) =>
            Region.NationMapIndex == Owner.MapIndex && c.ProvinceMap.ProvinceToNation[Place] == Owner.MapIndex &&
            !LandArrangementSystem.AtWar(c, Owner.Id, Sender.Id);

        internal bool Unchanged(Campaign c)
        {
            if (!Sovereignty(c) || LandArrangementSystem.Covering(c, Region.MapIndex) != Lease) return false;
            if (Lease != null) return Lease.Regions.Count == 2 && c.ProvinceController[Place] == Sender.MapIndex;
            return c.ProvinceController[Place] == Owner.MapIndex && c.Armies.Contains(_garrison) && _garrison.ProvinceId == Place;
        }

        internal bool Resolved(Campaign c, LeaseOffer offer, bool allow)
        {
            if (offer.State != (allow ? "accepted" : "refused") || Pending(c) != null) return false;
            return allow ? Transferred(c) : Unchanged(c);
        }

        private bool Transferred(Campaign c)
        {
            if (!Sovereignty(c) || c.ProvinceController[Place] != Sender.MapIndex) return false;
            var hold = LandArrangementSystem.Covering(c, Region.MapIndex);
            if (hold?.Kind != LandArrangementSystem.Presence || hold.HolderId != Sender.Id) return false;
            if (Lease is null) return c.Armies.Contains(_garrison) && _garrison.StateMapIndex != Region.MapIndex;
            return Lease.Regions.SequenceEqual(new[] { _other }) && LandArrangementSystem.Covering(c, _other) == Lease;
        }
    }
}
