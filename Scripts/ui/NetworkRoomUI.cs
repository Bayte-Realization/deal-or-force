// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Rooms;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private bool _networkByRoom;
    private VBoxContainer _directFields, _roomFields, _invitationBox;
    private HBoxContainer _routeChoice;
    private Button _roomRoute, _directRoute;
    private LineEdit _roomEndpoint, _roomCode;
    private Label _invitationCode;
    private RoomLink _roomLink;
    private ENetMultiplayerPeer _pendingRoomHost;
    private bool NetworkBusy => _networkPeer is not null || _roomLink is not null;

    private void BuildNetworkRoutes(VBoxContainer rows)
    {
        _routeChoice = new HBoxContainer { Name = "LobbyTransport" };
        rows.AddChild(_routeChoice);
        _directRoute = RouteButton("LobbyDirect", "network.direct", false);
        _roomRoute = RouteButton("LobbyRooms", "network.rooms", true);
        _directFields = new VBoxContainer { Name = "LobbyDirectFields" };
        rows.AddChild(_directFields);
        _directFields.AddChild(Title("network.direct.address", 12, Ui.Colour("text.caption")));
        var endpoint = new HBoxContainer();
        _directFields.AddChild(endpoint);
        _networkAddress = NetworkField("Host IPv4", "127.0.0.1");
        _networkAddress.Name = "LobbyAddress";
        _networkAddress.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        endpoint.AddChild(_networkAddress);
        _networkPort = NetworkField("UDP port", DefaultNetworkPort.ToString());
        _networkPort.Name = "LobbyPort";
        _networkPort.CustomMinimumSize = new Vector2(88, _networkAddress.CustomMinimumSize.Y);
        _networkPort.MaxLength = 5;
        endpoint.AddChild(_networkPort);
        AddRouteHint(_directFields, "network.direct.help");
        BuildRoomFields(rows);
        SetNetworkRoute(_roomEndpoint.Text.Length > 0);
    }

    private Button RouteButton(string name, string key, bool room)
    {
        var button = ActionButton(key, () => SetNetworkRoute(room), 0, 46);
        button.Name = name;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _routeChoice.AddChild(button);
        return button;
    }

    private void AddRouteHint(Container rows, string key)
    {
        var hint = Title(key, 13, Ui.Colour("text.muted"));
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(hint);
    }

    private void BuildRoomFields(VBoxContainer rows)
    {
        _roomFields = new VBoxContainer { Name = "LobbyRoomFields" };
        rows.AddChild(_roomFields);
        _roomFields.AddChild(Title("network.room.server", 12, Ui.Colour("text.caption")));
        var preset = System.Environment.GetEnvironmentVariable("DOF_ROOM_ENDPOINT");
        _roomEndpoint = NetworkField("network.room.server_hint",
            RoomInvite.TryEndpoint(preset, out var address) ? address.GetLeftPart(UriPartial.Authority) : "");
        _roomEndpoint.MaxLength = 320;
        _roomEndpoint.Name = "LobbyRelay";
        _roomFields.AddChild(_roomEndpoint);
        var invitation = new HBoxContainer();
        _roomFields.AddChild(invitation);
        _roomCode = NetworkField("network.room.code", "");
        _roomCode.Name = "LobbyCode";
        _roomCode.MaxLength = 400;
        _roomCode.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _roomCode.TextChanged += ImportInvitation;
        invitation.AddChild(_roomCode);
        var paste = ActionButton("network.paste", PasteInvitation, 80, 46);
        paste.Name = "LobbyPaste";
        invitation.AddChild(paste);
        AddRouteHint(_roomFields, "network.room.help");
    }

    private void BuildNetworkInvitation(VBoxContainer rows)
    {
        _invitationBox = new VBoxContainer { Name = "LobbyInvitation", Visible = false };
        rows.AddChild(_invitationBox);
        _invitationCode = Title("", 18, Ui.Colour("shell.brass_hi"));
        _invitationCode.Name = "RoomCodeLabel";
        _invitationCode.HorizontalAlignment = HorizontalAlignment.Center;
        _invitationBox.AddChild(_invitationCode);
        var copy = ActionButton("network.copy", CopyInvitation, 0, 46);
        copy.Name = "LobbyCopy";
        _invitationBox.AddChild(copy);
        AddRouteHint(_invitationBox, "network.room.private");
    }

    private void SetNetworkRoute(bool room)
    {
        if (NetworkBusy) return;
        _networkByRoom = room;
        _directFields.Visible = !room;
        _roomFields.Visible = room;
        StyleButton(_directRoute, !room);
        StyleButton(_roomRoute, room);
    }

    private void RefreshNetworkRoute()
    {
        bool editing = !NetworkBusy;
        _networkHost.Visible = _networkJoin.Visible = _routeChoice.Visible = editing;
        _networkPlayerName.Editable = _networkAddress.Editable = _networkPort.Editable = editing;
        _roomFields.Visible = _networkByRoom && editing;
        _directFields.Visible = !_networkByRoom && editing;
        _invitationBox.Visible = _networkIsHost && _roomLink?.State == RoomState.Ready;
        if (_invitationBox.Visible) _invitationCode.Text = RoomInvite.Display(_roomLink.Code);
    }

    private void CopyInvitation()
    {
        if (!_networkIsHost || _roomLink?.State != RoomState.Ready) return;
        DisplayServer.ClipboardSet(RoomInvite.CopyText(_roomLink.Endpoint, _roomLink.Code));
        _networkStatus.Text = Tr("network.room.copied");
    }

    private void ImportInvitation(string value)
    {
        if (NetworkBusy || !RoomInvite.TrySplit(value, out var endpoint, out var code)) return;
        _roomEndpoint.Text = endpoint.GetLeftPart(UriPartial.Authority);
        _roomCode.Text = RoomInvite.Display(code);
    }

    private void PasteInvitation()
    {
        if (NetworkBusy) return;
        var text = DisplayServer.ClipboardGet().Trim();
        if (RoomInvite.TrySplit(text, out _, out _)) ImportInvitation(text);
        else if (RoomInvite.Code(text) is { Length: > 0 } code) _roomCode.Text = RoomInvite.Display(code);
        else { _networkStatus.Text = Tr("network.room.invalid_code"); return; }
        _networkStatus.Text = Tr("network.room.review_address");
    }

    private void BeginRoom(bool host)
    {
        if (!RoomInvite.TryEndpoint(_roomEndpoint.Text, out var endpoint))
        {
            _networkStatus.Text = Tr("network.room.invalid_server");
            Ui.FocusInputIfDesktop(_roomEndpoint);
            return;
        }
        var code = host ? "" : RoomInvite.Code(_roomCode.Text);
        if (!host && code.Length == 0)
        {
            _networkStatus.Text = Tr("network.room.invalid_code");
            Ui.FocusInputIfDesktop(_roomCode);
            return;
        }
        int port = host ? BindRoomHost() : 0;
        if (port < 0) return;
        _roomLink = new RoomLink(endpoint, port, code);
        _networkStatus.Text = Tr(host ? "network.room.creating" : "network.room.joining");
        RenderNetworkLobby();
    }

    private int BindRoomHost()
    {
        var peer = new ENetMultiplayerPeer();
        peer.SetBindIP("127.0.0.1");
        var result = peer.CreateServer(0, RoomWire.MaxGuests);
        int port = result == Error.Ok ? peer.Host.GetLocalPort() : 0;
        if (port > 0)
        {
            _pendingRoomHost = peer;
            return port;
        }
        peer.Close();
        peer.Dispose();
        _networkStatus.Text = Tr("network.room.local_failed");
        return -1;
    }

    private void PollRoomLink()
    {
        var link = _roomLink;
        var state = link.State;
        if (state == RoomState.Connecting) return;
        if (state != RoomState.Ready)
        {
            RoomDisconnected(state);
            return;
        }
        if (_networkPeer is not null) return;
        if (!link.Hosting) { ConnectNetworkGuest("127.0.0.1", link.GuestPort); return; }
        var nation = RequestedNetworkNation();
        if (nation is null) { RoomDisconnected(RoomState.Closed); return; }
        var host = _pendingRoomHost;
        _pendingRoomHost = null;
        ActivateNetworkHost(host, nation);
    }

    private void RoomDisconnected(RoomState state)
    {
        if (_networkGameStarted && _campaign is not null) _campaign.IsPaused = true;
        ShutdownNetworkPeer();
        _networkLayer.Visible = true;
        _hudLayer.Visible = false;
        _networkStatus.Text = Tr(state switch
        {
            RoomState.Missing => "network.room.missing",
            RoomState.Full => "network.room.full",
            RoomState.Busy => "network.room.busy",
            RoomState.TimedOut => "network.room.timeout",
            RoomState.Closed => "network.room.closed",
            RoomState.Invalid => "network.room.invalid",
            _ => "network.room.offline"
        });
        PlayStrategicCue("network_disconnected");
    }

    private void CloseRoomLink()
    {
        _roomLink?.Dispose();
        _roomLink = null;
        _pendingRoomHost?.Close();
        _pendingRoomHost?.Dispose();
        _pendingRoomHost = null;
        if (IsInstanceValid(_invitationCode)) _invitationCode.Text = "";
    }
}
