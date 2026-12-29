// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;
using System;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task CheckHeldPacts(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var player = world.Player;
        var target = world.NationByTag("FRA");
        var relation = CampaignDiplomacy.Get(world, player.Id, target.Id);
        var prior = (relation.Stance, relation.AllianceOfferedBy, relation.AllianceOfferedDay,
            relation.GuaranteeByA, relation.GuaranteeByB, player.PoliticalPoints);
        try
        {
            WritePressFixture(world, () =>
            {
                relation.Stance = DiplomaticStance.Friendly;
                relation.AllianceOfferedBy = target.Id;
                relation.AllianceOfferedDay = world.ElapsedDays;
                relation.GuaranteeByA = relation.GuaranteeByB = false;
                player.PoliticalPoints = 7.11f;
                world.MarkStrategicChange();
            });
            game.VerificationOpenDiplomacy(target.Tag);
            await Wait(.4);
            var mission = game.PressTestMissionButton();
            await Wait(.25);
            var refusal = DiplomaticOutreach.Refusal(world, player.Id, target.Id, true);
            Check(mission.Disabled && refusal.Length > 0 && game.PressTestReason() == refusal,
                "disabled mission explains its live refusal beside the button");
            await CheckPactTransition(game, game.PressTestAlliance(), "ally",
                () => relation.Stance = DiplomaticStance.Allied);
            await CheckPactTransition(game, game.PressTestGuarantee(), "guarantee", () =>
            {
                if (relation.A == player.Id) relation.GuaranteeByA = true;
                else relation.GuaranteeByB = true;
            });
        }
        finally
        {
            game.Call("CloseDiplomacyScreen");
            WritePressFixture(world, () =>
            {
                (relation.Stance, relation.AllianceOfferedBy, relation.AllianceOfferedDay,
                    relation.GuaranteeByA, relation.GuaranteeByB, player.PoliticalPoints) = prior;
                world.MarkStrategicChange();
            });
        }
    }

    private async Task CheckPactTransition(DealOrForceGame game, Button button, string name, Action change)
    {
        var world = game.VerificationWorld;
        using var submissions = new MissionSubmissions(world);
        var result = await HoldDiplomacyButton(game, button, name, () =>
        {
            WritePressFixture(world, () => { change(); world.MarkStrategicChange(); });
            game.PressTestCabinetRefresh();
        });
        Check(result.Presses == 1 && submissions.Attempts == 0,
            $"{name}: stale consent cannot issue an opposite command");
    }
}

public partial class DealOrForceGame
{
    internal string PressTestReason() => _wideOutreachReason.IsVisibleInTree() ? _wideOutreachReason.Text : "";
    internal Button PressTestAlliance() => _diplomacyAllianceButton;
    internal Button PressTestGuarantee() => _diplomacyGuaranteeButton;
}
