// SPDX-License-Identifier: GPL-3.0-only
using System.Linq;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyRoomMenu(DealOrForceGame game)
    {
        if (DisplayServer.GetName() == "headless") { Check(false, "network menu requires a rendered window"); return; }
        await ConfigureVerificationWindow();
        game.VerificationPause();
        CloseTourScreens(game);
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") ?? "english";
        game.Call("RefreshLocalisedText");
        game.VerificationOpenRoomMenu();
        await Wait(.35);
        Button Find(string id) => game.FindChild(id, true, false) as Button;
        var direct = Find("LobbyDirect");
        var room = Find("LobbyRooms");
        var endpoint = (LineEdit)game.FindChild("LobbyRelay", true, false);
        var code = (LineEdit)game.FindChild("LobbyCode", true, false);
        Check(direct.IsVisibleInTree() && room.IsVisibleInTree() && direct.Size.Y >= 42 && room.Size.Y >= 42,
            "direct and invitation buttons are large enough");
        ClickBattleControl(direct, "direct route");
        await Wait(.25);
        await Capture("network-direct");
        Check(!endpoint.IsVisibleInTree() && !code.IsVisibleInTree() &&
            ((LineEdit)game.FindChild("LobbyAddress", true, false)).IsVisibleInTree(), "direct fields remain available");
        ClickBattleControl(room, "invitation route");
        await Wait(.25);
        Check(endpoint.IsVisibleInTree() && code.IsVisibleInTree() && Find("LobbyPaste").IsVisibleInTree(), "room fields are visible");
        var countries = game.FindChild("LobbyCountries", true, false);
        var countryPage = ((ScrollContainer)countries.GetParent()).GetGlobalRect();
        int visibleRows = countries.GetChildren().OfType<Button>().Count(b => countryPage.Encloses(b.GetGlobalRect()));
        Check(visibleRows >= 8, $"country list shows at least eight whole rows ({visibleRows})");
        Check(GetViewport().GetVisibleRect().Encloses(Find("LobbyBack").GetGlobalRect()), "leaving the lobby needs no scrolling");
        await Capture("network-room");
        game.VerificationImportInvitation("wss://rooms.example.org#2345-6789-ABCD-EFGH");
        Check(endpoint.Text == "wss://rooms.example.org" && code.Text == "2345-6789-ABCD-EFGH" &&
              !game.VerificationNetworkBusy, "pasting displays the destination without connecting");
        code.Text = "";
        ClickBattleControl(Find("LobbyJoin"), "refuse empty code");
        await Wait(.2);
        Check(!game.VerificationNetworkBusy && game.VerificationStatus == Loc.Get("network.room.invalid_code"),
            "invalid input stays offline with a reason");
        await Capture("network-missing-code");
    }
}

public partial class DealOrForceGame
{
    internal void VerificationOpenRoomMenu() => OpenNetworkMultiplayer();
    internal bool VerificationNetworkBusy => NetworkBusy;
    internal void VerificationImportInvitation(string value) => ImportInvitation(value);
    internal string VerificationStatus => _networkStatus.Text;
}
