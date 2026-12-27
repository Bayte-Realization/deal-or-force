using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyDeclarationAndLobby(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var attacker = world.Player; var target = world.NationByTag("RUS"); var ally = world.NationByTag("USA");
        if (target.Id == attacker.Id) target = world.NationByTag("RUS");
        var bond = CampaignDiplomacy.Get(world, attacker.Id, ally.Id); bond.Stance = DiplomaticStance.Allied; bond.Opinion = 100;
        var before = world.Wars.Count;
        foreach (var language in new[] { "english", "russian" })
        foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
        {
            Loc.Language = language; GetTree().Root.Size = size;
            game.Call("RefreshLocalisedText");
            game.VerificationOpenWarReview(target.Id); await Wait(.4);
            Check(world.Wars.Count == before, "opening war review never declares war");
            var confirm = game.FindChild("ConfirmWarDeclaration", true, false) as Button;
            Check(confirm is not null && !confirm.Disabled, "explicit war confirmation available " + language + size.X);
            CheckFits(confirm, "war confirmation " + language + size.X);
            CheckFits(game.FindChild("CancelWarDeclaration", true, false) as Control, "war cancel " + language + size.X);
            Check(game.FindChild("InviteWarPartner_" + ally.Id, true, false) is CheckBox, "offensive ally has a selectable invitation");
            await Capture("war-review-" + language + "-" + size.X);
            game._Input(new InputEventKey { Keycode = Key.Escape, Pressed = true }); await Wait(.1);
            Check(game.FindChild("WarDeclarationReview", true, false) is null && world.Wars.Count == before, "Escape cancels without declaring");
        }
        SettingsCatalog.Store("map_camera_inertia", false); game.VerificationApplyCameraPreference();
        Check(!game.VerificationCameraInertia, "camera inertia disables immediately");
        SettingsCatalog.Store("map_camera_inertia", true); game.VerificationApplyCameraPreference();
        Check(game.VerificationCameraInertia, "camera inertia enables immediately");
        game.VerificationOpenWarReview(target.Id);
        var invitation = game.FindChild("InviteWarPartner_" + ally.Id, true, false) as CheckBox;
        if (invitation is not null && !invitation.Disabled) invitation.ButtonPressed = true;
        (game.FindChild("ConfirmWarDeclaration", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.5);
        Check(world.Wars.Count == before + 1 && CampaignDiplomacy.AtWar(world, attacker.Id, target.Id), "actual confirm button declares exactly one war");
        game.Call("OpenNetworkMultiplayer"); await Wait(.3);
        var scenarios = game.FindChild("LobbyScenario", true, false) as OptionButton;
        Check(scenarios is not null && !scenarios.Disabled && scenarios.ItemCount > 0, "scenario selector is usable before creating a lobby");
        await Capture("multiplayer-scenario-choice");
        game.VerificationLeaveLobbyForCampaign();
    }

    private async Task VerifyScenarioPeer(DealOrForceGame game, string[] args)
    {
        var at = Array.IndexOf(args, "--verify-scenario-peer");
        var host = at + 1 < args.Length && args[at + 1] == "host";
        var port = at + 2 < args.Length ? int.Parse(args[at + 2]) : 17270;
        var room = args.Contains("--verify-room-transport");
        var cabinet = args.Contains("--verify-network-diplomacy");
        var scenario = cabinet ? "verification_cabinet_lobby" : "verification_ancient_lobby";
        var seat = cabinet ? "KOR" : "QAZ";
        if ((room || cabinet) && (!HasIsolatedDocuments || !args.Contains("--verify-development")))
            throw new InvalidOperationException("The private room probe needs an isolated development profile.");
        if (cabinet)
        {
            Loc.Language = host ? "english" : "russian";
            SettingsCatalog.Store("language", Loc.Language);
            game.Call("RefreshLocalisedText");
        }
        if (host)
        {
            game.VerificationPrepareTestLobby(port, room, scenario, cabinet);
            if (room)
            {
                var until = Time.GetTicksMsec() + 20_000;
                while (Time.GetTicksMsec() < until && !game.VerificationRoomReady) await Wait(.05);
                Check(game.VerificationRoomReady, "the owner registered a loopback-only room");
                if (!game.VerificationRoomReady) return;
                var path = Path.Combine(System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS"), "room.txt");
                File.WriteAllText(path, game.VerificationRoomInvitation);
            }
            GD.Print("LOBBY_VERIFY host-ready");
        }
        else game.VerificationJoinAncientLobby(port, room);
        var deadline = Time.GetTicksMsec() + 180_000;
        while (Time.GetTicksMsec() < deadline && !game.VerificationNetworkStarted)
        {
            // A join may reserve the guest's default choice before the lobby paints.
            // Wait for the host to confirm the requested seat before sending Ready.
            if (!host && game.VerificationWorld.ScenarioId == scenario && !game.VerificationHasNetworkSeat(seat))
                game.VerificationSelectGuestSeat(seat);
            else if (game.VerificationNetworkSeats >= 2)
            {
                game.VerificationReadyNetworkSeat();
                if (host) game.VerificationStartNetworkCampaign();
            }
            await Wait(.2);
        }
        Check(game.VerificationNetworkStarted, "two real ENet peers start the chosen scenario: " + (host ? "host" : "client"));
        var edited = game.VerificationWorld.NationByTag(seat);
        if (cabinet)
            Check(game.VerificationWorld.ScenarioId == scenario && game.VerificationWorld.Player?.Tag == (host ? "JPN" : seat),
                $"two modern human seats use the intended countries ({game.VerificationWorld.Player?.Tag})");
        else
        {
            Check(game.VerificationWorld.ScenarioId == scenario && game.VerificationWorld.Date.Year == -3499 &&
                edited is not null, "host's BCE date and custom country roster reach the peer unchanged");
            Check(edited is not null && DemographyCatalog.IsPrimary(edited.Tag, edited.DeclaredCulture),
                "both peers classify the edited country's primary culture before the first review");
        }
        Check(game.VerificationNetworkSeats == 2, "both players keep different reserved countries");
        Check(game.VerificationRoomReady == room, "the requested network route started the campaign");
        if (host && !cabinet) await Wait(4); // let the client acknowledge the start snapshot before closing this owned server
    }
}

public partial class DealOrForceGame
{
    internal bool VerificationNetworkStarted => _networkGameStarted;
    internal int VerificationNetworkSeats => _networkPeerNations.Count;
    internal bool VerificationHasNetworkSeat(string tag) =>
        _networkPeerNations.TryGetValue(NetworkLocalPeer, out var seat) &&
        seat == _networkLocalNationId && _campaign.NationById(seat)?.Tag == tag;
    internal bool VerificationRoomReady => _roomLink?.State == Rooms.RoomState.Ready && _networkPeer != null;
    internal string VerificationRoomInvitation => Rooms.RoomInvite.CopyText(_roomLink.Endpoint, _roomLink.Code);
    internal void VerificationPrepareTestLobby(int port, bool room, string scenario, bool cabinet)
    {
        _campaign.ScenarioId = scenario;
        if (cabinet) VerificationPrepareCabinet();
        else
        {
            _campaign.Date = new GameDate(-3499, 1, 1);
            _campaign.NationByTag("KOR").Tag = "QAZ";
        }
        _campaign.SetPlayer(_campaign.NationByTag("JPN").Id);
        OpenNetworkMultiplayer(); _networkPort.Text = port.ToString(); _networkScenarioTitle = scenario;
        SetNetworkRoute(room);
        if (room) _roomEndpoint.Text = $"ws://127.0.0.1:{port}";
        HostNetworkGame();
    }
    internal void VerificationJoinAncientLobby(int port, bool room = false)
    {
        OpenNetworkMultiplayer();
        _networkPort.Text = port.ToString();
        _networkAddress.Text = "127.0.0.1";
        SetNetworkRoute(room);
        if (room)
        {
            var invitation = System.Environment.GetEnvironmentVariable("DOF_TEST_INVITATION");
            if (!Rooms.RoomInvite.TrySplit(invitation, out var address, out _) ||
                address.AbsoluteUri != $"ws://127.0.0.1:{port}{Rooms.RoomWire.Path}")
                throw new InvalidOperationException("Room QA only uses an isolated localhost endpoint.");
            ImportInvitation(invitation);
        }
        JoinNetworkGame();
    }
    internal void VerificationSelectGuestSeat(string seat)
    {
        var nation = _campaign.NationByTag(seat);
        if (nation is not null && _networkLocalNationId != nation.Id) SelectNetworkCountry(nation, false);
    }
    internal void VerificationReadyNetworkSeat()
    { if (_networkPeerNations.ContainsKey(NetworkLocalPeer) && !_networkReadyPeers.Contains(NetworkLocalPeer)) ToggleNetworkReady(); }
    internal void VerificationStartNetworkCampaign() => StartHostedNetworkCampaign();
    internal void VerificationOpenWarReview(int id) => OpenWarDeclaration(_campaign.NationById(id));
    internal bool VerificationCameraInertia => _globe.CameraInertiaEnabled;
    internal void VerificationApplyCameraPreference() => ApplySetting("map_camera_inertia");
    internal void VerificationLeaveLobbyForCampaign()
    { ShutdownNetworkPeer(); _networkLayer.Visible = false; _globe.CountrySelectionOnly = false; BeginSession(); }
}
