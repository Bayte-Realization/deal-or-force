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
    private async Task VerifyLiveDiplomacyPress(DealOrForceGame game)
    {
        var documents = OS.GetEnvironment("DOF_VERIFICATION_DOCUMENTS");
        if (!System.IO.Path.IsPathFullyQualified(documents) || DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("Live diplomacy requires an absolute isolated profile and a rendered window.");
        game.VerifyWindowSample(true, false);
        try
        {
            await PrepareLiveDiplomacy(game);
            await CheckDossierMission(game);
            await CheckTouchHoldTiming(game);
            await CheckCountryRank(game, RankFocus.Keyboard);
            await CheckCountryRank(game, RankFocus.PointerOnly);
            await CheckCountryRank(game, RankFocus.Cancel);
            await CheckChangedMissionPartner(game);
            await CheckHeldPacts(game);
            await CheckRealMission(game);
            await CheckLiveWorkspaceSway(game);
            GD.Print("LIVE_PRESS complete");
        }
        finally { game.VerifyWindowClear(); }
    }

    private async Task PrepareLiveDiplomacy(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        var world = game.VerificationWorld;
        var player = world.NationByTag("POL");
        WritePressFixture(world, () =>
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(player.Id);
            world.IsPaused = true;
            player.PoliticalPoints = 200;
            player.Treasury = 100;
        });
        game.ApplySettingChoice("ui_shell", "new");
        await Wait(.6);
        game.GetViewport().NotifyMouseExited();
        game.GetViewport().NotifyMouseEntered();
    }

    // Only invalidate the real HUD keys. Do not advance AI or race an
    // unpaused worker, and do not hold the write gate during input or redraw.
    private static void WritePressFixture(Campaign world, Action change)
    {
        world.AccessGate.EnterWrite();
        try { change(); }
        finally { world.AccessGate.ExitWrite(); }
    }

    private async Task CheckDossierMission(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var target = world.NationByTag("DEU");
        game.OpenNewShellCountryDossier(target);
        var shell = game.PressTestShell;
        var saved = shell.Context.SendOrRecallMission;
        var recipients = new List<int>();
        // Keep the real button and signal. Observe delivery without dispatching
        // four actual orders or depending on access to the command queue.
        shell.Context.SendOrRecallMission = choice => { recipients.Add(choice.TargetId); return ""; };
        try
        {
            await DossierCase("control", () => { }, true);
            await DossierCase("strategic", () =>
            {
                WritePressFixture(world, world.MarkStrategicChange);
                if (!world.TryEnterRead(0)) throw new InvalidOperationException("The paused HUD cannot read the campaign.");
                try { shell.WorkPanel.Refresh(); }
                finally { world.ExitRead(); }
            }, true);
            await DossierCase("disabled", () => MissionButton().Disabled = true, false);
            await DossierCase("replaced", () =>
            {
                shell.WorkPanel.OpenCountry(world.NationByTag("FRA"));
                shell.WorkPanel.PressTestDiplomacyTab();
            }, false);
        }
        finally
        {
            shell.Context.SendOrRecallMission = saved;
            shell.WorkPanel.Close();
        }

        Button MissionButton() => game.FindChildren("ShellDipAct_Mission", "Button", true, false)
            .OfType<Button>().Single(b => b.IsVisibleInTree());

        async Task DossierCase(string name, Action tick, bool accepted)
        {
            recipients.Clear();
            shell.WorkPanel.PressTestDiplomacyTab();
            await Wait(.25);
            var result = await HoldDiplomacyButton(game, MissionButton(), name, tick);
            Check(result.RemovedBeforeRelease == (name == "replaced"), $"mission {name}: only explicit replacement removes the button before release");
            var expected = accepted ? new[] { target.Id } : Array.Empty<int>();
            Check(result.ReadyAtRelease == accepted && result.Presses == expected.Length &&
                recipients.SequenceEqual(expected), $"mission {name}: expected [{string.Join(",", expected)}] got [{string.Join(",", recipients)}]");
        }
    }

    private enum RankFocus { Keyboard, PointerOnly, Cancel }

    private async Task CheckCountryRank(DealOrForceGame game, RankFocus focus)
    {
        game.VerificationOpenDiplomacy("DEU");
        await Wait(.45);
        var world = game.VerificationWorld;
        var (row, next) = game.PressTestRankPair();
        var original = row.Nation;
        var name = $"rank-{focus}";
        var saved = (original.Gdp, next.Gdp);
        var previous = game.PressTestPartner;
        var mode = row.Select.FocusMode;
        if (focus == RankFocus.PointerOnly) row.Select.FocusMode = Control.FocusModeEnum.None;
        try
        {
            var result = await HoldDiplomacyButton(game, row.Select, name, () =>
            {
                // Losing an existing keyboard focus actively aborts a press in
                // Godot. A pointer-only row never had that focus to lose.
                if (focus == RankFocus.Cancel) row.Select.ReleaseFocus();
                WritePressFixture(world, () =>
                {
                    (original.Gdp, next.Gdp) = (next.Gdp, original.Gdp);
                    world.MarkMapChanged();
                });
                game.PressTestCabinetRefresh();
                GD.Print($"LIVE_PRESS {name} original={original.Id} rival={next.Id} bound={row.Nation?.Id}");
            });
            var canceled = focus == RankFocus.Cancel;
            var expected = canceled ? previous : original.Id;
            Check(result.Presses == (canceled ? 0 : 1) && game.PressTestPartner == expected,
                $"{name}: expected {expected}, selected {game.PressTestPartner}, rival {next.Id}");
            Check(game.PressTestReranked(original, next), $"{name}: GDP reorder is visible after release");
        }
        finally
        {
            row.Select.FocusMode = mode;
            WritePressFixture(world, () =>
            {
                (original.Gdp, next.Gdp) = saved;
                world.MarkMapChanged();
            });
            game.Call("CloseDiplomacyScreen");
        }
    }

    // An isolated queue has no transport. Refuse to replace an installed one.
    // Count submissions before application, including repeats a cooldown could mask.
    private sealed class MissionSubmissions : IDisposable
    {
        private readonly CampaignCommandQueue _queue;
        private readonly int _issuer;
        private readonly int? _permitted;
        public int Attempts { get; private set; }
        public ImproveRelationsCommand Forwarded { get; private set; }

        public MissionSubmissions(Campaign world, Nation permitted = null)
        {
            _queue = world.Commands;
            _issuer = world.Player.Id;
            _permitted = permitted?.Id;
            if (_queue.SubmitInterceptor != null)
                throw new InvalidOperationException("The live press probe requires an isolated local command queue.");
            _queue.SubmitInterceptor = Intercept;
        }

        private bool Intercept(ICampaignCommand command)
        {
            Attempts++;
            if (command is not ImproveRelationsCommand order) return true;
            GD.Print($"LIVE_PRESS submit attempt={Attempts} issuer={order.IssuerId} target={order.TargetId} active={order.Active}");
            if (!order.Active || Attempts != 1) return true;
            if (order.TargetId != _permitted || order.IssuerId != _issuer) return true;
            Forwarded = order;
            return false;
        }

        public void Dispose()
        {
            if (_queue.SubmitInterceptor == Intercept) _queue.SubmitInterceptor = null;
        }
    }

    private async Task CheckChangedMissionPartner(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var before = world.NationByTag("DEU");
        var replacement = world.NationByTag("FRA");
        game.VerificationOpenDiplomacy(before.Tag);
        await Wait(.45);
        var button = game.PressTestMissionButton();
        await Wait(.25);
        if (game.PressTestPartner != before.Id)
            throw new InvalidOperationException("The initial mission partner must be DEU.");
        using var submissions = new MissionSubmissions(world);
        await HoldDiplomacyButton(game, button, "workspace-changed", () =>
        {
            WritePressFixture(world, world.MarkStrategicChange);
            game.PressTestReplacePartner(replacement);
            Check(game.PressTestPartner == replacement.Id, "partner actually changed while the mission button was held");
        });
        Check(submissions.Attempts == 0, $"changing DEU to FRA cancels the gesture before enqueue, attempts={submissions.Attempts}");
        game.Call("CloseDiplomacyScreen");
    }

    private async Task CheckRealMission(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var player = world.Player;
        var target = world.NationByTag("DEU");
        game.VerificationOpenDiplomacy(target.Tag);
        await Wait(.45);
        var button = game.PressTestMissionButton();
        await Wait(.25);
        if (game.PressTestPartner != target.Id || DiplomaticOutreach.Forecast(world, player, target) != null)
            throw new InvalidOperationException("A fresh DEU partner with no active POL mission is required.");
        var pp = player.PoliticalPoints - world.Defines.DiplomaticMissionPoliticalCost;
        var cash = player.Treasury - DiplomacyPrice.Of(world, player, world.Defines.DiplomaticMissionStartCash);
        using var submissions = new MissionSubmissions(world, target);
        var result = await HoldDiplomacyButton(game, button, "workspace", () =>
        {
            WritePressFixture(world, world.MarkStrategicChange);
            game.PressTestCabinetRefresh();
        });
        Check(result.Presses == 1 && result.ReadyAtRelease && game.PressTestPartner == target.Id,
            "workspace mission accepts the original partner once");
        Check(submissions.Attempts == 1 && submissions.Forwarded is { Changed: true },
            $"exactly one successful POL to DEU order, attempts={submissions.Attempts}");
        Check(DiplomaticOutreach.Forecast(world, player, target) is { Elapsed: 0, NextPaymentIn: 7 } &&
            player.PoliticalPoints == pp && player.Treasury == cash, "one POL to DEU dispatch and one charge");
    }
}

internal sealed partial class ShellWorkPanelView
{
    internal void PressTestDiplomacyTab() => SelectFolderTab(3);
}

public partial class DealOrForceGame
{
    internal ShellOrchestrator PressTestShell => _shell;
    internal int PressTestPartner => _diplomacySelectedId;
    internal void PressTestReplacePartner(Nation nation) => SelectDiplomacyNation(nation);

    internal void PressTestCabinetRefresh()
    {
        GD.Print($"LIVE_PRESS cabinet guard={InterfaceInteractionGuard.Busy(_diplomacyLayer)}");
        RefreshCabinetPanels();
    }

    internal Button PressTestMissionButton()
    {
        if (SingleDiplomacyPane) SelectDiplomacyMobilePane(DiplomacyMobilePane.Actions);
        return _diplomacyImproveButton;
    }

    internal (DiplomacyRow, Nation) PressTestRankPair()
    {
        if (_diplomacyFilter != DiplomacyFilter.All)
            throw new InvalidOperationException("The rank check requires the All filter.");
        var pair = _diplomacyRows.Where(row => row.Select.IsVisibleInTree() && row.Nation != null &&
            row.Nation.Id != _diplomacySelectedId).Take(2).ToArray();
        if (pair.Length != 2 || pair[0].Nation.Gdp <= pair[1].Nation.Gdp)
            throw new InvalidOperationException("Need two distinct ranked countries in All.");
        return (pair[0], pair[1].Nation);
    }

    internal bool PressTestReranked(Nation first, Nation second)
    {
        RebuildDiplomacyList();
        int i = Array.IndexOf(_countries, first), j = Array.IndexOf(_countries, second);
        return j >= 0 && i > j;
    }
}
