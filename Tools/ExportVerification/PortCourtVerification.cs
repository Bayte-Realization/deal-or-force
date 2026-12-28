// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-build --verify-development --verify-port-court-only --verify-build-output <dir>
    // The map and UI are live. Only the opening dispute and the elapsed clock are fixtures.
    private sealed record CourtSeat(Nation Country, ScenarioState Port, ScenarioState Coast, int Province);

    private async Task VerifyPortCourt(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments || DisplayServer.GetName() == "headless" || string.IsNullOrEmpty(_captureDirectory))
            throw new InvalidOperationException("The port court needs isolated documents, a viewport and --verify-build-output.");
        var window = GetTree().Root;
        var mode = window.Mode;
        var size = window.Size;
        var language = Loc.Language;
        var shell = SettingsCatalog.Chosen("ui_shell");
        var print = SettingsCatalog.Chosen(DispatchPrintStyle.Setting);
        bool phone = Platform.GodotPlatformBridge.EmulatedPhone;
        try
        {
            await ConfigureVerificationWindow();
            if (phone)
            {
                window.Mode = Window.ModeEnum.Windowed;
                window.Size = Platform.GodotPlatformBridge.EmulatedCanvas;
                await Wait(.25);
            }
            game.VerificationPause();
            game.VerificationOrderObserver(false);
            CloseTourScreens(game);
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
            var target = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
            game.Call("RefreshLocalisedText");
            game.ApplySettingChoice("ui_shell", target);
            SetDispatchPrint(game, "press");
            await Wait(.4);
            var slug = $"{target}-{Loc.Language}-{window.Size.X}-" + (phone ? "phone" : "desktop");
            Check(game.IsNewShellActive == (target == "new"), slug + " selected interface");

            var c = game.VerificationWorld;
            var first = CourtLocation(c, "FRA");
            var second = CourtLocation(c, "GBR");
            Check(first is not null && second is not null, slug + " two independent coastal leases available");
            if (first is null || second is null) return;
            game.CommitImmediateCampaignWrite(w =>
            {
                w.FinishStep();
                w.ConfigureSinglePlayer(first.Country.Id);
                w.AddHumanSeat(second.Country.Id);
                w.IsPaused = true;
                foreach (var country in new[] { first.Country, second.Country })
                {
                    Delegation.Set(country, Delegation.Cabinet, false);
                    country.Treasury = 10;
                    country.PoliticalPoints = 20;
                }
                CourtClock(w);
            });
            await CourtBranch(game, first, second, false, slug);
            if (c.ScheduledEvents.Any(e => e.Court is not null) || c.PendingEvents.Any(e => e.Court is not null)) return;
            // A second owner and a second lease preserve the first country's decision history.
            await CourtBranch(game, second, first, true, slug);
        }
        finally
        {
            Loc.Language = language;
            Loc.ResetCatalog();
            SettingsCatalog.Store("ui_shell", shell);
            SettingsCatalog.Store(DispatchPrintStyle.Setting, print);
            window.Size = size;
            window.Mode = mode;
        }
    }

    private static CourtSeat CourtLocation(Campaign c, string tag)
    {
        var country = c.NationByTag(tag);
        if (country is null) return null;
        var map = c.ProvinceMap;
        // Use the two familiar Channel and North Sea coastlines when available.
        // A map overlay can replace either region, so keep the water and title tests.
        string coast = tag == "FRA" ? "fr_62" : "gb_nyk";
        var candidates = c.StatesOf(country).Where(s => s.MapIndex != country.CapitalStateMapIndex &&
            !s.Unclaimed && LandArrangementSystem.Covering(c, s.MapIndex) is null &&
            Waterfront.OfRegion(c, s) == WaterAccess.Sea)
            .OrderByDescending(s => s.Id == coast).ThenByDescending(s => s.Buildings.GetValueOrDefault(BuildingKind.Port))
            .ThenByDescending(s => s.Population).ThenBy(s => s.MapIndex);
        CourtSeat seat = null;
        foreach (var s in candidates)
        {
            var land = map.ProvincesOfState(s.MapIndex).ToArray().Where(p => !map.IsWater(p)).ToArray();
            if (land.Length == 0 || !land.All(p => map.ProvinceToNation[p] == country.MapIndex &&
                c.ProvinceController[p] == country.MapIndex)) continue;
            if (seat is not null) return seat with { Coast = s };
            seat = new CourtSeat(country, s, null, land[0]);
        }
        return null;
    }

    private static void CourtClock(Campaign world)
    {
        var meta = world.ScenarioMeta;
        var flags = world.ScenarioFlags;
        try
        {
            world.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = LateModernEra.StageId(0) };
            world.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
            int index = Enumerable.Range(0, LateModernEra.StageCount).Single(k => LateModernEra.StageId(k) == "imperialism");
            world.HistoricalEra = LateModernEra.Restore(world, new EraClock(index, 0, 0, 0, 0), true);
            world.Date = new GameDate(1888, 6, 1);
        }
        finally { world.ScenarioMeta = meta; world.ScenarioFlags = flags; }
    }

    private async Task CourtDesk(DealOrForceGame game, Nation nation)
    {
        CloseTourScreens(game);
        game.Call("CloseSidePanel");
        game.Call("CloseMapSelection");
        game.CommitImmediateCampaignWrite(w => { w.TakeSeat(w.HumanSeats.IndexOf(nation.Id)); });
        game.VerificationSelectPlayerCountry();
        game.VerificationOrderObserver(false);
        game.Call("RefreshEventInterface");
        await Wait(.4);
        Check(game.VerificationWorld.Player == nation && game.VerificationWorld.IsPaused,
            "court changed to the correct paused seat " + nation.Tag);
    }

    private void CourtNames(CourtSeat owner, Nation holder)
    {
        bool ru = Loc.Language == "russian";
        owner.Country.CustomName = ru ? "Союз прибрежных графств и вольных портов Британских островов"
            : "Union of the Coastal Counties and Free Ports of the British Isles";
        holder.CustomName = ru ? "Французская палата торговых гаваней Атлантики и Средиземноморья"
            : "French Chamber of the Trading Harbours of the Atlantic and the Mediterranean";
        owner.Country.ExplicitCampaignName = holder.ExplicitCampaignName = true;
        var names = new Dictionary<string, string>
        {
            [owner.Port.NameLookupKey] = ru ? "Северная гавань у старого королевского арсенала" : "North Harbour by the Old Royal Arsenal",
            [owner.Coast.NameLookupKey] = ru ? "Внешний рейд и маяки у Нижнего пролива" : "Outer Roads and the Lighthouses of the Lower Strait"
        };
        var errors = new List<string>();
        Loc.Merge(Loc.Language, System.Text.Json.JsonSerializer.Serialize(names), errors);
        Check(errors.Count == 0 && owner.Port.DisplayName == names[owner.Port.NameLookupKey] &&
            owner.Country.DisplayName == owner.Country.CustomName && holder.DisplayName == holder.CustomName,
            "long names are the actual names used by the campaign");
    }

    private async Task CourtBranch(DealOrForceGame game, CourtSeat site, CourtSeat other, bool notice, string slug)
    {
        var c = game.VerificationWorld;
        var owner = site.Country;
        var holder = other.Country;
        await CourtDesk(game, owner);
        Check(!c.PendingEvents.Any(p => p.NationId == owner.Id || p.NationId == holder.Id),
            "both court desks are available before this case");
        LandArrangement lease = null;
        game.CommitImmediateCampaignWrite(w =>
        {
            if (notice) CourtNames(site, holder);
            var port = site.Port;
            if (port.Buildings.GetValueOrDefault(BuildingKind.Port) == 0) port.Buildings[BuildingKind.Port] = 1;
            if (!port.Claims.Contains(holder.Tag)) port.Claims.Add(holder.Tag);
            lease = LandArrangementSystem.Grant(w, owner, holder, new[] { port.MapIndex, site.Coast.MapIndex },
                10, .52f, "naval_base", "agreed");
            PortCourt.Consider(w, lease, owner, holder);
        });
        var petition = c.PendingEvents.SingleOrDefault(p => p.Court?.LeaseId == lease.Id && p.NationId == owner.Id);
        Check(petition?.Court is { Hearing: false, PaidOption: 2 } &&
            c.ProvinceController[site.Province] == holder.MapIndex, slug + " port and petition on owner's desk");
        if (petition is null) return;
        int choice = notice ? 1 : petition.Court.PaidOption;
        var cash = (owner.Treasury, holder.Treasury);
        if (!await CourtCard(game, petition, choice, (notice ? "04-owner-long-" : "01-owner-") + slug)) return;
        var booking = c.ScheduledEvents.SingleOrDefault(s => s.Court?.LeaseId == lease.Id);
        if (booking is null)
        {
            Check(false, "missing court referral after the real button press");
            return;
        }
        Check(booking.NationId == holder.Id && booking.Day == c.ElapsedDays + 21 &&
            booking.EventId == petition.Options[choice].Next && cash == (owner.Treasury, holder.Treasury),
            "one referral to the tenant, no advance charge");
        int departure = c.ElapsedDays + LandArrangementSystem.NoticeDays(c);
        if (notice && !await CourtNotice(game, site, lease, slug)) return;

        // Advance only this disposable calendar. Never edit the booking, trigger
        // a verdict through a debug command or run unrelated campaigns for 21 days.
        game.CommitImmediateCampaignWrite(w =>
        {
            var date = w.Date;
            date.Advance((booking.Day - w.ElapsedDays) * 24);
            w.Date = date;
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(w, 24L * booking.Day);
            EventChains.RaiseDue(w);
        });
        await Wait(.3);
        Check(!c.ScheduledEvents.Contains(booking) && !DispatchShown(game, "CampaignEvent"),
            "the owner's window cannot answer the tenant's question");
        if (!notice)
        {
            var reply = c.PendingEvents.SingleOrDefault(p => p.Court?.LeaseId == lease.Id && p.NationId == holder.Id);
            Check(reply?.Court is { Hearing: true, PaidOption: 0 } && reply.Court.Fee == petition.Court.Fee,
                "same quote awaits the holder");
            if (reply is null) return;
            await CourtDesk(game, holder);
            if (!await CourtCard(game, reply, reply.Court.PaidOption, "02-tenant-" + slug)) return;
            float fee = petition.Court.Fee;
            Check(fee > 0 && owner.Treasury == cash.Item1 - fee && holder.Treasury == cash.Item2 - fee &&
                lease.LeavingOnDay < 0 && c.Chronicle.Entries.Count(row => row.Kind == "port_court" &&
                    !row.Public && row.Subject == reply.Options[0].Title && row.Place == site.Port.Name) == 2,
                "two recorded replies and exactly one payment by each side");
            await CourtDesk(game, owner);
        }
        else Check(lease.LeavingOnDay == departure && c.ProvinceController[site.Province] == holder.MapIndex &&
            cash == (owner.Treasury, holder.Treasury) && !c.PendingEvents.Any(p => p.Court?.LeaseId == lease.Id),
            "no consular verdict or charge while the tenant has time to withdraw");
        await CourtHistory(game, petition, choice, notice, slug);
    }

    private static bool CourtVisible(Control item)
    {
        if (item is null || !item.IsVisibleInTree() || item.IsQueuedForDeletion()) return false;
        var bounds = item.GetGlobalRect();
        if (!bounds.HasArea() || !item.GetViewport().GetVisibleRect().Grow(1).Encloses(bounds)) return false;
        for (Node node = item.GetParent(); node is not null; node = node.GetParent())
            if (node is Control { ClipContents: true } clip && !clip.GetGlobalRect().Grow(1).Encloses(bounds)) return false;
        return true;
    }

    private async Task<bool> CourtCard(DealOrForceGame game, PendingCampaignEvent pending, int pick, string slug)
    {
        var world = game.VerificationWorld;
        game.Call("RefreshEventInterface");
        await Wait(.36);
        var panel = game.FindChild("EventDialog", true, false) as PanelContainer;
        Check(panel?.IsVisibleInTree() == true && pending.NationId == world.Player.Id, slug + " question on its own desk");
        if (panel is null) return false;
        var story = (Label)panel.FindChild("EventStory", true, false);
        var heading = (Label)panel.FindChild("EventHeadline", true, false);
        var deadline = (Label)panel.FindChild("EventDeadline", true, false);
        var paper = (Control)panel.FindChild("DispatchPaper", true, false);
        var article = (ScrollContainer)panel.FindChild("EventArticleScroll", true, false);
        var choices = (ScrollContainer)panel.FindChild("EventChoicesScroll", true, false);
        var buttons = Enumerable.Range(0, pending.Options.Length)
            .Select(i => (Button)panel.FindChild("EventChoice" + i, true, false)).ToArray();
        var before = CampaignFingerprint.ForNetwork(world);
        var random = world.Random.State;
        var cutoff = deadline.GetGlobalRect();
        var masthead = game.VerificationMasthead;
        var style = DispatchPrintStyle.Current(pending.Court.Era);
        Check(style.Id == "press" && paper.IsVisibleInTree() && paper.MouseFilter == Control.MouseFilterEnum.Ignore &&
            masthead.HasArea() && !masthead.Intersects(cutoff) && CourtVisible(deadline) &&
            deadline.Text == Loc.Format("event.read.deadline", pending.ExpiresDay - world.ElapsedDays),
            slug + " printed header and live deadline");
        var picture = (TextureRect)panel.FindChild("EventPicture", true, false);
        Check(picture.IsVisibleInTree() && picture.Texture is not null &&
            picture.Texture.ResourcePath == EventPictures.PathFor(EventCatalog.Find(pending.EraEventId)),
            slug + " packed harbour illustration is attached to the live story");
        GD.Print($"PORT_LAYOUT {slug} panel={panel.GetGlobalRect()} min={panel.GetCombinedMinimumSize()} " +
            $"article={article.GetGlobalRect()} choices={choices.GetGlobalRect()} viewport={panel.GetViewport().GetVisibleRect()}");
        Check(heading.Text == Loc.Get(pending.Title) && story.Text == PortCourt.Article(world, pending) &&
            story.Text.Contains(world.NationById(pending.Court.OwnerId).DisplayName) &&
            story.Text.Contains(world.NationById(pending.Court.HolderId).DisplayName) &&
            story.Text.Contains(world.StateByMapIndex(pending.Court.Region).DisplayName) &&
            story.Text.Contains(Loc.Get("port_court.notice")) && !heading.ClipText && !story.ClipText,
            slug + " complete live names and jurisdiction");
        Check(CourtVisible(panel) && CourtVisible(article) && CourtVisible(choices) &&
            !article.GetGlobalRect().Intersects(choices.GetGlobalRect()), slug + " independent reading panes fit in the viewport");
        int expected = pending.Court.Hearing ? 2 : 3;
        Check(buttons.Length == expected && buttons.All(CourtVisible) && choices.ScrollVertical == 0,
            slug + $" all {expected} choices in view before focusing or scrolling");
        var floor = Platform.GodotPlatformBridge.EmulatedPhone ? 16f : 14f;
        for (int i = 0; i < buttons.Length; i++)
        {
            var answer = buttons[i];
            var option = pending.Options[i];
            var title = (Label)answer.FindChild("EventAnswer", true, false);
            var prose = (Label)answer.FindChild("EventConsequence", true, false);
            var price = (Label)answer.FindChild("EventCost", true, false);
            Check(title.Text == Loc.Get(option.Title) && prose.Text == Loc.Get(option.Consequence) &&
                price.Text.Contains(pending.Court.Price()) == (i == pending.Court.PaidOption) &&
                price.Text.Contains(ScriptedEffects.InlineSummary(world, world.Player, option.Effect)) &&
                (option.NextDays <= 0 || price.Text.Contains(option.NextDays.ToString())) &&
                answer.AccessibilityName.Contains(price.Text) && new[] { title, prose, price }.All(row =>
                    !row.ClipText && row.GetThemeFontSize("font_size") * Ui.PixelScale(row) >= floor - .1f &&
                    row.GetLineCount() <= row.GetVisibleLineCount() && answer.GetGlobalRect().Grow(1).Encloses(row.GetGlobalRect())),
                slug + " complete price, delay and reply " + i);
        }

        var target = buttons[pick];
        target.GrabFocus();
        choices.EnsureControlVisible(target);
        await Wait(.18);
        var bounds = buttons.ToDictionary(b => b, b => b.GetGlobalRect());
        var cost = (Label)target.FindChild("EventCost", true, false);
        Check(target.HasFocus() && CourtVisible(cost), slug + " selected price can be read");
        await Capture("port-court-" + slug);
        var bar = article.GetVScrollBar();
        if (bar.MaxValue > bar.Page + 1)
        {
            article.ScrollVertical = (int)Math.Ceiling(bar.MaxValue);
            await Wait(.2);
            var last = story.GetGlobalRect().End.Y;
            Check(last <= article.GetGlobalRect().End.Y + 2 && last > article.GetGlobalRect().Position.Y &&
                SameTarget(deadline, cutoff) && target.HasFocus() && bounds.All(pair => SameTarget(pair.Key, pair.Value)),
                slug + " scroll to the final legal condition without moving an answer");
            await Capture("port-court-terms-" + slug);
        }
        Check(world.IsPaused && world.Random.State == random && CampaignFingerprint.ForNetwork(world) == before &&
            world.PendingEvents.Contains(pending), slug + " reading is free of side effects");
        PressEventControl(game, target);
        await Wait(.35);
        Check(!world.PendingEvents.Contains(pending), slug + " the actual answer was accepted");
        return !world.PendingEvents.Contains(pending);
    }

    private async Task<bool> CourtNotice(DealOrForceGame game, CourtSeat site, LandArrangement lease, string slug)
    {
        var world = game.VerificationWorld;
        var pos = world.ProvinceMap.CenterOf(site.Province);
        CloseTourScreens(game);
        game.Call("CloseSidePanel");
        game.Call("CloseMapSelection");
        await Wait(.15);
        game.VerificationContinuityView(false, pos.Latitude, pos.Longitude, 5.4f);
        game.VerificationInspectPick(new GlobePick(site.Country, site.Port, site.Province, pos.Latitude, pos.Longitude));
        await Wait(.5);
        bool touch = Platform.GodotPlatformBridge.EmulatedPhone;
        if (!game.IsNewShellActive)
        {
            if (!await PressDispatch(game, "RegionDossierLink", touch)) return false;
            await Wait(.35);
        }
        Button Visible(string name) => game.FindChildren(name, "Button", true, false).OfType<Button>()
            .FirstOrDefault(b => b.IsVisibleInTree() && !b.IsQueuedForDeletion());
        async Task<bool> Arm()
        {
            var opener = game.FindChildren("*", "Button", true, false).OfType<Button>()
                .FirstOrDefault(b => b.IsVisibleInTree() && !b.IsQueuedForDeletion() &&
                    b.Text.Contains(Loc.Get("End the lease"), StringComparison.OrdinalIgnoreCase));
            Check(opener is { Disabled: false }, slug + " ordinary lease action is available");
            if (opener is null) return false;
            if (touch)
            {
                for (Node p = opener.GetParent(); p is not null; p = p.GetParent())
                    if (p is ScrollContainer scroll) scroll.EnsureControlVisible(opener);
                await Wait(.2);
                PressEventControl(game, opener);
            }
            else if (!await ClickCampaignIdentity(opener, "owner notice")) return false;
            await Wait(.4);
            var confirm = Visible("ConfirmLandArrangement");
            var cancel = Visible("CancelLandArrangement");
            Check(CourtVisible(confirm) && CourtVisible(cancel), slug + " confirm and cancel in view on the first review");
            return confirm is not null && cancel is not null;
        }
        var original = CampaignFingerprint.ForNetwork(world);
        if (!await Arm()) return false;
        var preview = LandArrangementSystem.ExitPreview(world, lease, "end_lease", site.Port);
        var scope = LandArrangementSystem.AgreementScope(world, lease);
        var labels = game.FindChildren("*", "Label", true, false).OfType<Label>()
            .Where(l => l.IsVisibleInTree() && !l.IsQueuedForDeletion()).ToArray();
        var warning = labels.FirstOrDefault(l => l.Text.Contains(preview));
        Check(lease.LeavingOnDay < 0 && CampaignFingerprint.ForNetwork(world) == original &&
            preview.Contains(Loc.Get("port_court.exit")) &&
            preview.Contains(LandArrangementSystem.DateOfDay(world, world.ElapsedDays + LandArrangementSystem.NoticeDays(world))) &&
            scope.Contains(site.Port.DisplayName) && scope.Contains(site.Coast.DisplayName) &&
            labels.Any(l => l.Text.Contains(scope)) && warning is not null && !warning.ClipText &&
            warning.GetLineCount() <= warning.GetVisibleLineCount(), slug + " both regions, exact deadline and court warning before notice");
        await Capture("port-court-05-notice-" + slug);
        if (warning is not null && !CourtVisible(warning))
        {
            // The dossier can be shorter than the combined area names and notice.
            // Verify that the warning itself can be brought into view.
            for (Node node = warning.GetParent(); node is not null; node = node.GetParent())
                if (node is ScrollContainer area) area.EnsureControlVisible(warning);
            await Wait(.2);
            Check(CourtVisible(warning), slug + " court warning can be read in the regional dossier");
            await Capture("port-court-notice-terms-" + slug);
        }
        if (!await PressDispatch(game, "CancelLandArrangement", touch)) return false;
        await Wait(.18);
        Check(Visible("ConfirmLandArrangement") is null && lease.LeavingOnDay < 0 &&
            CampaignFingerprint.ForNetwork(world) == original, slug + " cancelling preserves the live referral");
        if (!await Arm() || !await PressDispatch(game, "ConfirmLandArrangement", touch)) return false;
        await Wait(.25);
        CloseTourScreens(game);
        game.Call("CloseSidePanel");
        game.Call("CloseMapSelection");
        return true;
    }

    private async Task CourtHistory(DealOrForceGame game, PendingCampaignEvent petition, int pick, bool notice, string slug)
    {
        var world = game.VerificationWorld;
        string result = notice ? "port_court.local" : EventCatalog.Find(petition.Options[pick].Next).Options[0].Title;
        var note = world.DeferredDecisions.Read(world, world.Player).SingleOrDefault(n => n.Question == petition.Title);
        Check(note is not null && note.Owner == petition.NationId && note.Choice == petition.Options[pick].Title &&
            note.Reply == result && note.State == (notice ? FollowUpState.Changed : FollowUpState.Answered),
            slug + " exact private outcome after the country change");
        var before = CampaignFingerprint.ForNetwork(world);
        game.Call("Refresh");
        game.Call("OpenScreen", "Decisions");
        await Wait(.4);
        var section = game.FindChild("AgendaSection", true, false) as OptionButton;
        Check(section?.IsVisibleInTree() == true, slug + " agenda opens on the active seat");
        if (section is null) return;
        section.Select((int)AgendaWorkspace.Section.History);
        section.EmitSignal(OptionButton.SignalName.ItemSelected, (int)AgendaWorkspace.Section.History);
        game.Call("ShowDecisionsScreen");
        await Wait(.35);
        var details = game.FindChild("AgendaSelectedDetail", true, false) as Control;
        var title = details?.FindChild("AgendaTitle", true, false) as Label;
        var choice = details?.FindChild("AgendaDescription", true, false) as Label;
        var outcome = details?.FindChild("AgendaEffects", true, false) as Label;
        if (outcome is not null && !CourtVisible(outcome))
        {
            for (Node node = outcome.GetParent(); node is not null; node = node.GetParent())
                if (node is ScrollContainer area) area.EnsureControlVisible(outcome);
            await Wait(.2);
        }
        Check(title?.Text == Loc.Get(petition.Title) && choice?.Text.Contains(Loc.Get(petition.Options[pick].Title)) == true &&
            outcome?.Text.Contains(Loc.Get(result)) == true && CourtVisible(outcome) &&
            outcome.GetLineCount() <= outcome.GetVisibleLineCount() && !outcome.Text.Contains("port_court.") &&
            world.IsPaused && CampaignFingerprint.ForNetwork(world) == before,
            slug + " the history screen displays this country's decision and the actual reply");
        GD.Print($"PORT_COURT {slug} actor={world.Player.Tag} lease={petition.Court.LeaseId} state={note?.State} day={world.ElapsedDays} fee={(notice ? 0 : petition.Court.Fee):R}");
        await Capture("port-court-" + (notice ? "06-closed-" : "03-joint-") + slug);
    }
}
