// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading.Tasks;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // The full workspace owns a dynamic detail tree as well as a permanent
    // action column. Toggle a list in the former without buying a programme.
    private async Task CheckLiveWorkspaceSway(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var target = world.NationByTag("DEU");
        game.PressTestShowSway();
        await Wait(.45);
        await Toggle("sway-control", () => { });
        await Toggle("sway-strategic", () =>
        {
            WritePressFixture(world, world.MarkStrategicChange);
            if (!world.TryEnterRead(0)) throw new InvalidOperationException("The paused diplomacy panel cannot read the campaign.");
            try { game.PressTestCabinetRefresh(); }
            finally { world.ExitRead(); }
        });

        async Task Toggle(string name, Action tick)
        {
            if (game.PressTestPartner != target.Id)
                throw new InvalidOperationException("Expected the DEU dossier.");
            var (button, open) = game.PressTestSwayState();
            // The unfocused toggle should not depend on a previously focused
            // search box or action button keeping the entire workspace busy.
            game.GetViewport().GuiGetFocusOwner()?.ReleaseFocus();
            var result = await HoldDiplomacyButton(game, button, name, tick);
            var (_, after) = game.PressTestSwayState();
            Check(result.ReadyAtRelease && result.Presses == 1, $"{name}: one press survives until release");
            Check(after != open && game.PressTestPartner == target.Id, $"{name}: toggled the DEU programme list");
        }
    }
}

public partial class DealOrForceGame
{
    internal void PressTestShowSway()
    {
        CloseDiplomacyScreen();
        OpenDiplomacyScreenFor(_campaign.NationByTag("DEU"), viaOpenScreen: false);
        SelectDiplomacyDossierPage("Overview");
    }

    internal (Button, bool) PressTestSwayState()
    {
        var toggle = _diplomacyDetailBody.FindChild("DiplomacySwayToggle", true, false) as Button;
        var list = _diplomacyDetailBody.FindChild("DiplomacySwayList", true, false) as Control;
        if (toggle is null || list is null)
            throw new InvalidOperationException("Use the stock 2024 scenario with foreign sway programmes enabled.");
        return (toggle, list.Visible);
    }
}
