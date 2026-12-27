using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-battle-workspace-only. Use an isolated paused campaign, keeping
    // the world's army list so the two telemetry paths see the usual workload.
    private async Task VerifyBattleWorkspace(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Battle workspace needs isolated documents.");
        await ConfigureVerificationWindow();
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        var world = game.VerificationWorld;
        game.VerificationPause();
        world.AccessGate.EnterWrite();
        LandBattle battle;
        try
        {
            world.FinishStep();
            battle = SeedBattleWorkspace(world);
        }
        finally { world.AccessGate.ExitWrite(); }
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationResetArmyOrdersPanel();
        game.VerificationSelectPlayerCountry();
        SettingsCatalog.Store("ui_shell", shell);
        game.Call("ApplySetting", "ui_shell");
        await Wait(.4);
        game.VerificationSelectBattleOrders(world.Armies.First(a => a.Id == battle.Defenders[0]));
        await Wait(.25);
        Check(game.VerificationArmyOrdersVisible, "enter the battle report from an active army order strip");
        if (shell == "new")
        {
            world.AccessGate.EnterWrite();
            try { world.Chronicle.Record(world, "war_started", battle.AttackerId, battle.DefenderId, isPublic: true); }
            finally { world.AccessGate.ExitWrite(); }
        }
        var touch = PlatformProfile.Current?.IsTouchPrimary == true;
        var viewport = game.GetViewport();
        var attacker = battle.Attackers[0];
        var defender = battle.Defenders[0];
        var last = battle.Defenders[^1];
        var before = CampaignFingerprint.Of(world);
        var clock = world.ElapsedHours;
        var rng = world.Random.State;
        CompareBattleReads(game, world, battle);
        Control Find(string name) => game.FindChild(name, true, false) as Control;
        Button Btn(string name) => Find(name) as Button;
        Rect2 Bounds(Control target) => target.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, target.Size);
        async Task OpenReport(string title)
        {
            game.VerificationShowOrderBattle(battle);
            await Wait(.35);
            await SettleBattleDossierControls(game, title);
        }
        await OpenReport("workspace");
        var actions = Find("BattleActions");
        var report = Find("BattleDossier");
        ScrollContainer scroll = null;
        for (Node node = report?.GetParent(); node is not null; node = node.GetParent())
            if (node is ScrollContainer area) { scroll = area; break; }
        bool ready = game.IsNewShellActive == (shell == "new") && actions?.IsVisibleInTree() == true &&
            report?.IsVisibleInTree() == true && scroll is not null;
        Check(ready, $"battle workspace shell={shell} canvas={viewport.GetVisibleRect().Size} touch={touch} language={Loc.Language}");
        if (!ready) return;
        bool InReport(Control target) => target?.IsVisibleInTree() == true &&
            Bounds(scroll).Grow(1).Encloses(Bounds(target));
        async Task Press(string name)
        {
            var button = Btn(name);
            if (touch) await PressRosterTarget(button, name, true);
            else await ClickCampaignIdentity(button, name);
            await Wait(.18);
        }
        void CanRead(Button b)
        {
            var actual = Bounds(b);
            var extent = b.GetThemeFont("font").GetStringSize(b.Text, fontSize: b.GetThemeFontSize("font_size"));
            bool fits = extent.X <= b.Size.X - b.GetThemeStylebox("normal").GetMinimumSize().X + 1;
            Check(fits && actual.Size.Y >= (touch ? 43 : 31) && viewport.GetVisibleRect().Grow(1).Encloses(actual),
                $"full battle action {b.Name} '{b.Text}' at {actual} width={extent.X:0}");
        }
        GD.Print($"BATTLE_WORKSPACE report={Bounds(scroll)} controls={Bounds(actions)} content={report.Size}");
        void CheckDock(string stage)
        {
            var frame = Bounds(Find("CampaignDossier"));
            Check(viewport.GetVisibleRect().Grow(1).Encloses(frame) && frame.End.X < viewport.GetVisibleRect().Size.X * .5f,
                $"{stage} battle dock fits and preserves centre {frame}");
            foreach (var name in new[] { "PlanningBar", "ArmyBar", "ShellBottomStrip", "ShellAlertColumn",
                "ShellNewspaperCard", "ShellMapBar", "ShellMinimap", "ShellDatePlate" })
            {
                var other = Find(name);
                if (other?.IsVisibleInTree() == true)
                    Check(!frame.Intersects(Bounds(other)) && (name != "ArmyBar" || Bounds(other).Size.X >= 160),
                        $"{stage} battle dock stays clear of {name} {Bounds(other)}");
            }
        }
        CheckDock("opened");
        foreach (var name in new[] { "BattleAttackerCountry", "BattleAttackerStrength", "BattleDefenderCountry", "BattleDefenderStrength" })
        {
            var label = Find(name) as Label;
            var font = label.LabelSettings?.Font ?? label.GetThemeFont("font");
            var width = font.GetStringSize(label.Text, fontSize: label.LabelSettings?.FontSize ?? label.GetThemeFontSize("font_size")).X;
            Check(width <= label.Size.X + 1 && InReport(label), $"battle header fits {label.Text} width={width:0} available={label.Size.X}");
        }
        Check(!Bounds(scroll).Intersects(Bounds(actions)) && Bounds(scroll).Size.Y >= 146,
            "scrollable battle report is separate from the pinned controls");
        foreach (var b in actions.FindChildren("*", "Button", true, false).OfType<Button>().Where(b => b.IsVisibleInTree()))
            CanRead(b);
        Check(Find("BattleQueued_" + attacker) is null && Find("BattleQueued_" + defender) is Label queued &&
            (!touch || !queued.Text.Contains("Alt+H", StringComparison.Ordinal)),
            "orders stay private and touch instructions do not require a keyboard");
        Check(Find("WithdrawFormation_" + attacker) is null && Btn("WithdrawFormation_" + defender) is { Disabled: false } &&
            Btn("WithdrawHalf_" + defender) is { Disabled: false }, "own direct and split retreat controls only");
        var quote = BattleWithdrawalPreview.Read(world, battle.DefenderId, defender);
        Check(quote.Available && Find("BattleRetreatTo_" + defender) is Label destination &&
            destination.Text.Contains(quote.Destination.ToString()) && Find("BattleRetreatTo_" + attacker) is null,
            "retreat shows the exact friendly province even if it shares a town name");
        Check(Find("BattleRegroup_" + defender) is Label rest && rest.Text ==
            Loc.Format("battle.nav.regroup", quote.ReadyDay - world.ElapsedDays) &&
            Find("BattleRegroup_" + attacker) is null && Btn("WithdrawHalf_" + defender).TooltipText.Contains(rest.Text),
            "both controls explain recovery time only to the owner of the formation");
        await Capture("battle-workspace-overview");
        if (shell == "new")
        {
            var folded = PlayerSettings.Bool(ShellAlertColumnView.FoldPreference, false);
            try
            {
                game.VerificationDispatchFold(false);
                if (touch) await Press("ShellBriefingToggle");
                await Wait(.35);
                Check(!touch || Find("ShellBriefingDetails")?.IsVisibleInTree() == true, "briefing expands beside the report");
                Check(Find("ShellNewspaperCard")?.IsVisibleInTree() == true, "a live dispatch is visible above the battlefield");
                CheckDock("expanded");
                await Capture("battle-workspace-dispatch");
                game.VerificationDispatchFold(true);
                await Wait(.25);
                Check(!Find("ShellNewspaperCard").IsVisibleInTree(), "dispatch is folded");
                CheckDock("folded");
                if (touch) await Press("ShellBriefingToggle");
            }
            finally { game.VerificationDispatchFold(folded); }
        }
        var holdout = Find("BattleDefenceHoldout") as Label;
        if (holdout is not null)
        {
            scroll.EnsureControlVisible(holdout);
            await Wait(.15);
            await Capture("battle-workspace-holdout");
        }
        Check(InReport(holdout) && holdout.Text.Contains('%'), "defender sees the actual holdout readout");
        await Press("BattleToRoster");
        Check(InReport(Btn("BattleDefenceNext")) && scroll.ScrollVertical > 0, "jump to the player's own roster");
        await Capture("battle-workspace-formations");
        await Press("BattleDefenceNext");
        await SettleBattleDossierControls(game, "second page");
        Check(Find("WithdrawFormation_" + defender) is null && Btn("WithdrawFormation_" + last) is { Disabled: false } &&
            Btn("BattleDefenceNext")?.Disabled == true && InReport(Btn("BattleDefencePrevious")),
            "the last defender is reachable beyond the original row limit");
        await Capture("battle-workspace-next");
        await Press("BattleDefencePrevious");
        await SettleBattleDossierControls(game, "first page");
        var both = Btn("WithdrawFormation_" + defender);
        var half = Btn("WithdrawHalf_" + defender);
        Check(both is not null && half is not null, "previous restores the first defender");
        if (both is null || half is null) return;
        await RevealBattleOrderControl(both, "retreat");
        CanRead(both);
        await RevealBattleOrderControl(half, "split");
        CanRead(half);
        Check(!Bounds(half).Intersects(Bounds(both)), "full and partial retreat have distinct controls");
        await Capture("battle-workspace-retreat");
        await Press("BattleToFactors");
        Check(InReport(Find("BattleFactorsAnchor")), "jump to the combat modifiers");
        await Capture("battle-workspace-factors");
        await Press("BattleToTop");
        Check(scroll.ScrollVertical == 0, "return to the opening assessment");
        await Press("BattleRosterToggle");
        await SettleBattleDossierControls(game, "folded");
        Check(Btn("BattleRosterToggle")?.Text == Loc.Get("Show formations") && Find("WithdrawFormation_" + defender) is null,
            "folding preserves the report while hiding individual orders");
        await Press("BattleToRoster");
        await SettleBattleDossierControls(game, "reopened");
        Check(Btn("BattleRosterToggle")?.Text == Loc.Get("Hide formations") && InReport(Btn("BattleDefenceNext")),
            "the direct roster shortcut reopens the formations");
        await Press("BattleOnMap");
        Check(CampaignFingerprint.Of(world) == before && world.Random.State == rng && world.ElapsedHours == clock && world.IsPaused,
            "all navigation and roster paging is read-only");
        await Press("WithdrawBattleSide");
        var confirm = game.GetNodeOrNull<ConfirmationDialog>("ConfirmLastDefenderWithdrawal");
        Check(confirm?.Visible == true && !battle.Ended && CampaignFingerprint.Of(world) == before,
            "last-defender warning still precedes every withdrawal");
        if (confirm?.Visible != true) return;
        ClickBattleControl(confirm.GetCancelButton(), "leave defenders in place");
        await Wait(.25);
        Check(CampaignFingerprint.Of(world) == before && world.Random.State == rng && world.Commands.Count == 0 &&
            world.ElapsedHours == clock && world.IsPaused, "cancel leaves every defender and route in place");

        game.Call("CloseSidePanel");
        world.AccessGate.EnterWrite();
        try { world.ConfigureSinglePlayer(battle.AttackerId); }
        finally { world.AccessGate.ExitWrite(); }
        await OpenReport("attacker");
        Check(Find("BattleDefenceHoldout") is null && Find("BattleQueued_" + defender) is null &&
            Find("BattleQueued_" + attacker) is Label && Find("WithdrawFormation_" + defender) is null &&
            Btn("WithdrawFormation_" + attacker)?.Text == Loc.Get("Stop attack"),
            "changing sides reveals only the attacker's queue and orders");
        game.Call("CloseSidePanel");
        game.VerificationOrderObserver(true);
        await OpenReport("observer");
        Check(Find("BattleQueued_" + defender) is null && Find("BattleQueued_" + attacker) is null &&
            Find("WithdrawBattleSide") is null && Find("WithdrawFormation_" + attacker) is null &&
            Find("BattleDefenceHoldout")?.IsVisibleInTree() == true, "observer sees combat samples but no private routes or commands");
    }

    private static LandBattle SeedBattleWorkspace(Campaign world)
    {
        var own = world.NationByTag("POL");
        var enemy = world.NationByTag("DEU");
        world.ConfigureSinglePlayer(own.Id);
        world.IsPaused = true;
        var map = world.ProvinceMap;
        var source = BorderFronts.Candidates(world, own.Id, enemy.Id)
            .First(p => map.Neighbors[p].Any(n => world.ProvinceController[n] == own.MapIndex && !map.IsWater(n)) &&
                !world.Armies.Any(a => a.ProvinceId == p));
        var origin = map.Neighbors[source].First(p => world.ProvinceController[p] == enemy.MapIndex);
        var home = map.Neighbors[source].First(p => world.ProvinceController[p] == own.MapIndex && !map.IsWater(p));
        int war = world.Wars.Select(w => w.Id).DefaultIfEmpty().Max() + 1;
        world.Wars.Add(new StrategicWar { Id = war, AttackerId = enemy.Id, DefenderId = own.Id });
        var battle = new LandBattle
        {
            Id = world.Battles.Select(b => b.Id).DefaultIfEmpty().Max() + 1, WarId = war,
            ProvinceId = source, AttackerId = enemy.Id, DefenderId = own.Id, StartedDay = world.ElapsedDays,
            AttackerInLine = 2, DefenderInLine = 2, AttackerWidth = 40, DefenderWidth = 40,
            LastHoldout = new BattleReadout.Holdout(2, .07f, .13f)
        };
        battle.Rounds.Add(new LandBattle.Round { Day = world.ElapsedDays, AttackerOrganisation = .78f,
            DefenderOrganisation = .84f, AttackerDamage = .04f, DefenderDamage = .06f, Note = "Fighting" });
        int first = world.Armies.Select(a => a.Id).DefaultIfEmpty().Max() + 1;
        int n = Math.Clamp((int)InterfaceSkin.Metric("combat.roster_rows", 6), 1, 30) + 2;
        foreach (bool attacking in new[] { true, false })
        {
            int province = attacking ? origin : source;
            var nation = attacking ? enemy : own;
            var side = attacking ? battle.Attackers : battle.Defenders;
            var line = attacking ? battle.LastAttackerLine : battle.LastDefenderLine;
            for (int i = 0; i < n; i++)
            {
                var unit = new Army
                {
                    Id = first++, Name = (i + 1) + ". " + nation.Tag + " Division", NationId = nation.Id,
                    ProvinceId = province, StateMapIndex = map.ProvinceToState[province], AssignedWarId = war,
                    BattleId = battle.Id, Strength = .94f, Organisation = .9f - .01f * i, SupplyLevel = .8f,
                    Divisions = i == 0 ? 2 : 1, Personnel = i == 0 ? 30000 : 15000, MaxPersonnel = i == 0 ? 30000 : 15000,
                    OrderKind = attacking ? ArmyOrder.AdvanceFront : ArmyOrder.DefendFront
                };
                (unit.Latitude, unit.Longitude) = map.CenterOf(province);
                if (i == 0) unit.PostBattleWaypoints.Add(attacking ? source : home);
                if (i < 2) line.Add(unit.Id);
                side.Add(unit.Id);
                world.Armies.Add(unit);
            }
        }
        // An older report can retain a withdrawn ID after the formation has gone.
        battle.WithdrawnAttackers.Add(first + 20);
        world.Battles.Add(battle);
        return battle;
    }

    private void CompareBattleReads(DealOrForceGame game, Campaign world, LandBattle battle)
    {
        static bool Side(BattleSideSnapshot a, BattleSideSnapshot b) =>
            a.Modifiers.SequenceEqual(b.Modifiers) && a.Formations.SequenceEqual(b.Formations) &&
            (a with { Modifiers = b.Modifiers, Formations = b.Formations }) == b;
        var index = game.VerificationBattleIndex(battle);
        var direct = BattleTelemetry.Build(world, battle);
        var indexed = BattleTelemetry.Build(world, battle, index);
        Check(index.Count == battle.Attackers.Count + battle.Defenders.Count &&
            Side(indexed.Attacker, direct.Attacker) && Side(indexed.Defender, direct.Defender) &&
            (indexed with { Attacker = direct.Attacker, Defender = direct.Defender }) == direct,
            "indexed telemetry matches both full formation lists, factors and estimates with a missing withdrawn ID");
        const int samples = 12;
        foreach (var fast in new[] { false, true })
        {
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < samples; i++)
            {
                var lookup = fast ? game.VerificationBattleIndex(battle) : world.Armies.ToDictionary(a => a.Id);
                _ = fast ? BattleTelemetry.Build(world, battle, lookup) : BattleTelemetry.Build(world, battle);
                GC.KeepAlive(lookup);
            }
            double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            GD.Print($"BATTLE_READ indexed={fast} armies={world.Armies.Count} participants={index.Count} " +
                $"samples={samples} total_ms={elapsed:0.000} bytes={bytes}");
        }
    }
}

public partial class DealOrForceGame
{
    internal Dictionary<int, Army> VerificationBattleIndex(LandBattle battle) =>
        IndexBattleArmies(battle, _campaign.Player?.Id ?? -1);
}
