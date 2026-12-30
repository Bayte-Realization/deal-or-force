// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private const int FirstBriefingWar = 913411;

    private static (Nation[] Seats, Nation Enemy, Nation Sender, int[] Near) OpenBriefingFronts(DealOrForceGame game)
    {
        var c = game.VerificationWorld;
        var seats = new[] { "POL", "DEU", "FRA" }.Select(c.NationByTag).ToArray();
        var home = seats[0];
        var enemy = c.NationByTag("BRA");
        var ally = c.NationByTag("ARG");
        var sender = c.NationByTag("URY");
        int[] near = new int[3];
        const int first = FirstBriefingWar;
        game.CommitImmediateCampaignWrite(world =>
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(home.Id);
            world.IsPaused = true;
            for (int i = 0; i < seats.Length; i++)
            {
                var country = seats[i];
                near[i] = world.ProvinceMap.Neighbors[country.CapitalProvinceId].First(p =>
                    world.ProvinceMap.ProvinceToNation[p] == country.MapIndex && world.ProvinceController[p] == country.MapIndex);
                world.Wars.Add(new StrategicWar { Id = first + i, AttackerId = enemy.Id, DefenderId = country.Id,
                    Name = "Front " + (i + 1), StartedDay = world.ElapsedDays, WarScore = i == 0 ? -58f : 0f });
                world.SetProvinceController(near[i], (ushort)enemy.MapIndex);
            }
            var other = new StrategicWar { Id = first + 3, AttackerId = ally.Id, DefenderId = home.Id,
                Name = "Front 4", StartedDay = world.ElapsedDays, WarScore = 23f };
            other.Join(enemy.Id, attacking: true);
            world.Wars.Add(other);
            world.MarkWarsChanged();
            world.MarkMapChanged();
            var paper = CampaignDiplomacy.Get(world, sender.Id, home.Id);
            paper.AgreementOfferedBy = sender.Id;
            paper.AgreementOfferedDay = world.ElapsedDays;
            paper.AgreementOfferedKind = AgreementKind.TradeAgreement;
            game.InvalidateInboxCountCache();
        }, refreshHud: false);
        return (seats, enemy, sender, near);
    }

    private void VerifyWarBadge(Button row, string expected)
    {
        var badge = row?.FindChild("ShellWarScore", true, false) as Label;
        var width = badge?.GetThemeFont("font").GetStringSize(badge.Text,
            fontSize: badge.GetThemeFontSize("font_size")).X ?? 0;
        Check(badge != null && badge.Text.Contains(expected, StringComparison.Ordinal) &&
            row.AccessibilityName.Contains(expected, StringComparison.Ordinal) &&
            badge.Size.X >= width - 1 && badge.GetGlobalRect().End.X <= row.GetGlobalRect().End.X + 1,
            $"war shows its leader and points in the row, including overflow: {expected} ({badge?.Text})");
    }

    // One isolated 2024 client. All changes to the paused test world stay
    // inside synchronous write sections. The clicks use the live controls.
    private async Task VerifyCapitalBriefing(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments || DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("Capital briefing requires an isolated rendered client.");
        await ConfigureVerificationWindow();
        bool touch = PlatformProfile.Current?.IsTouchPrimary == true;
        if (touch && GodotPlatformBridge.EmulatedPhone) GetTree().Root.Size = GodotPlatformBridge.EmulatedCanvas;
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        SettingsCatalog.Store("language", Loc.Language);
        game.Call("RefreshLocalisedText");
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.ApplySettingChoice("ui_shell", "new");
        var c = game.VerificationWorld;
        var (seats, enemy, sender, near) = OpenBriefingFronts(game);
        var home = seats[0];
        const int first = FirstBriefingWar;
        game.Call("Refresh");
        await Wait(.6);
        Button Find(string id) => game.FindChild(id, true, false) as Button;
        bool Showing(string id) => game.FindChild(id, true, false) is Control ui && ui.IsVisibleInTree();
        async Task Press(Button button, string id)
        {
            Check(button is { Disabled: false } && button.IsVisibleInTree(), "available " + id);
            if (button is null || !button.IsVisibleInTree()) throw new InvalidOperationException("Missing " + id);
            await PressRosterTarget(button, id, touch);
            await Wait(.25);
        }
        async Task Expand()
        {
            if (touch && !Showing("ShellBriefingDetails")) await Press(Find("ShellBriefingToggle"), "open briefing");
            if (!Showing("ShellMattersRest") && Showing("ShellMattersMore"))
                await Press(Find("ShellMattersMore"), "open other matters");
            if (!touch) return;
            var caption = game.FindChild("ShellBriefingLead", true, false) as Label;
            Check(caption?.Text == Loc.Get("capital.briefing.map") && VisibleWithoutScroll(caption) &&
                caption.GetThemeFont("font").GetStringSize(caption.Text, fontSize: caption.GetThemeFontSize("font_size")).X <= caption.Size.X + 1 &&
                Find("ShellBriefingToggle").Size.Y >= 44, "the map return action is legible while the sheet is expanded");
        }
        Button Row(string id) => Find("ShellMatter_" + id) ?? Find("ShellMatterRest_" + id);
        Button City(Nation n) => Row("obs_capital_" + n.Id);
        void CheckPrioritySpace(string reader)
        {
            if (game.FindChild("ShellMatterPriorities", true, false) is not ScrollContainer area)
            {
                Check(false, "priority scroll found for " + reader);
                return;
            }
            var rows = area.FindChildren("ShellMatter_*", "Button", true, false).OfType<Button>().ToArray();
            var bounds = area.GetGlobalRect();
            bool Inside(Control item) => item.GetGlobalRect().Position.Y >= bounds.Position.Y - 1 &&
                item.GetGlobalRect().End.Y <= bounds.End.Y + 1;
            GD.Print($"CAPITAL_ROWS {reader} viewport={bounds.Size.Y} heights={string.Join(",", rows.Select(b => b.Size.Y))}");
            Check(rows.Length == 3 && rows.All(Inside), "all three " + reader + " priorities fit above the expanded list");
        }
        bool Read(Button row) => row?.FindChild("ShellMatterViewed", true, false) is Control tick && tick.IsVisibleInTree();
        var slug = Loc.Language + "-" + GetTree().Root.Size.X;
        await Expand();
        CheckPrioritySpace("player");
        VerifyWarBadge(Row("war_" + first), Loc.Format("war.badge.ours", Fmt.Pc("+58%")));
        VerifyWarBadge(Row("war_" + (first + 3)), Loc.Format("war.badge.theirs", Fmt.Pc("+23%")));
        Check(Row("war_" + first) is { } own &&
            own.AccessibilityDescription.Contains(Loc.Get("capital.briefing.war")) &&
            Row("war_" + (first + 3)) is { } second && !second.AccessibilityDescription.Contains(Loc.Get("capital.briefing.war")),
            "the warning belongs to one of the two wars and the second remains present");
        var mail = Find(touch ? "ShellBriefingMail" : "ShellDiplomaticInboxButton");
        Check(mail?.FindChild("InboxTitle", true, false) is Label title && title.Text == Loc.Get("capital.briefing.reply") &&
            VisibleWithoutScroll(title) && title.GetThemeFont("font").GetStringSize(title.Text, fontSize: title.GetThemeFontSize("font_size")).X <= title.Size.X + 1,
            "the envelope offers a reply separately from reading");
        await Capture("capital-player-" + slug);
        await Press(mail, "open letters");
        await Press(Find("Letter_Agreement_" + sender.Id), "choose the actual agreement");
        Check(Showing("AcceptLetter") && Showing("DeclineLetter") && AgreementSystem.OfferedBy(c, home, sender.Id, out _),
            "viewing the terms neither signs nor declines");
        await Press(Find("CloseDiplomaticInbox"), "return from letters");
        await Expand();
        await Press(Row("war_" + first), "open the threatened front");
        Check(game.VerificationCapitalWar == first, "opens this war, not the general list");
        game.Call("CloseWarLedger");
        game.Call("Refresh");
        await Wait(.4);
        await Expand();
        Check(Read(Row("war_" + first)) && !Read(Row("war_" + (first + 3))), "only the visited occurrence has a checkmark");

        game.VerificationOrderObserver(true);
        await Wait(.4);
        await Expand();
        Check(seats.All(n => City(n)?.IsVisibleInTree() == true && !Read(City(n))) &&
            !Showing("ShellBriefingMail") && !Showing("ShellDiplomaticInboxButton") &&
            Enumerable.Range(first, 4).All(i => Row("obs_war_" + i) is not null), "the watcher has three cities and four wars without private mail");
        VerifyWarBadge(Row("obs_war_" + first), "POL " + Fmt.Pc("+58%"));
        VerifyWarBadge(Row("obs_war_" + (first + 1)), Loc.Get("war.badge.even"));
        VerifyWarBadge(Row("obs_war_" + (first + 3)), "ARG " + Fmt.Pc("+23%"));
        await Press(Find("ShellMattersMore"), "close other matters");
        await Press(Find("ShellOutlinerToggle"), "expand Watching");
        var watch = game.FindChildren("Watch_obs_war_*", "Button", true, false).OfType<Button>().Where(b => b.IsVisibleInTree()).ToArray();
        Check(watch.Length > 0 && watch.All(b => !touch || b.Size.Y >= 44), "watching exposes war links of usable height");
        await Expand();
        Check(!game.FindChildren("Watch_obs_war_*", "Button", true, false).OfType<Button>().Any(b => b.IsVisibleInTree()) &&
            Enumerable.Range(first, 4).All(i => Row("obs_war_" + i) is not null), "no repeated war between the two open lists");
        await Press(Find("ShellOutlinerToggle"), "close Watching");
        var before = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        foreach (var n in seats)
        {
            await Press(City(n), "show capital " + n.Tag);
            var view = game.VerificationCameraTarget;
            Check(Math.Abs(view.Latitude - n.CapitalLatitude) < .1f && Math.Abs(view.Longitude - n.CapitalLongitude) < .1f &&
                Read(City(n)), "the city opens and stays confirmed " + n.Tag);
        }
        Check(seats.All(n => Read(City(n))) && CampaignFingerprint.Of(c) == before && c.Random.State == random,
            "reading the three notices changes no campaign data");
        CheckPrioritySpace("observer");
        Check(game.FindChild("ShellObserverCaption", true, false) is Label caption && caption.IsVisibleInTree() &&
            caption.GetThemeFont("font").GetStringSize(caption.Text, fontSize: caption.GetThemeFontSize("font_size")).X <= caption.Size.X + 1,
            "observer badge displays a complete caption");
        await Capture("capital-observer-" + slug);

        var legal = home.CapitalProvinceId;
        async Task SetGround(bool taken, bool nearby)
        {
            game.CommitImmediateCampaignWrite(world =>
            {
                world.SetProvinceController(legal, (ushort)(taken ? enemy.MapIndex : home.MapIndex));
                world.SetProvinceController(near[0], (ushort)(nearby ? enemy.MapIndex : home.MapIndex));
                world.MarkMapChanged();
                CapitalCore.Tick(world);
            }, refreshHud: false);
            game.Call("Refresh");
            await Wait(.45);
            await Expand();
        }
        await SetGround(true, true);
        Check(home.GovernmentSeatProvinceId > 0 && home.GovernmentSeatProvinceId != legal &&
            home.CapitalProvinceId == legal && !Read(City(home)), "evacuation makes this fall a fresh report");
        await Press(City(home), "show occupied capital");
        var target = game.VerificationCameraTarget;
        Check(Math.Abs(target.Latitude - home.CapitalLatitude) < .1f && Math.Abs(target.Longitude - home.CapitalLongitude) < .1f,
            "the alert points to the reported city after the government leaves");
        await SetGround(false, false);
        Check(City(home) is null && seats.Skip(1).All(n => Read(City(n))), "relief removes just the affected warning");
        await SetGround(false, true);
        Check(City(home) is not null && !Read(City(home)) && seats.Skip(1).All(n => Read(City(n))),
            "a renewed threat starts unread without resetting the other marks");
        await Capture("capital-renewed-" + slug);
        if (touch)
        {
            await Press(Find("ShellBriefingToggle"), "return to map");
            Check(!Showing("ShellBriefingDetails") && Showing("ShellBriefingNews"), "back to the map with the journal available");
        }
    }
}

public partial class DealOrForceGame
{
    internal int VerificationCapitalWar => _warLedgerLayer is { Visible: true } ? _warLedgerOpenWarId : -1;
}
