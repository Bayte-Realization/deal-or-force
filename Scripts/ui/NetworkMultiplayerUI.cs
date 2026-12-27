using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The same authoritative ENet session serves direct addresses and private rooms.
/// Commands use the deterministic campaign queue; peers never receive arbitrary CLR payload types.
/// </summary>
public partial class DealOrForceGame
{
    private const int DefaultNetworkPort = 7270;
    private Control _networkLayer = null!;
    private PanelContainer _networkHud = null!;
    private Label _networkHudStatus = null!;
    private Label _networkStatus = null!;
    private VBoxContainer _networkRoster = null!;
    private VBoxContainer _networkCountries = null!;
    private LineEdit _networkSearch = null!;
    private Label _networkSelection = null!;
    private Button _networkReady = null!;
    private Button _networkHost = null!;
    private Button _networkJoin = null!;
    private readonly Dictionary<long, string> _networkNames = new();
    private readonly HashSet<long> _networkReadyPeers = new();
    private LineEdit _networkAddress = null!;
    private LineEdit _networkPort = null!;
    private LineEdit _networkPlayerName = null!;
    private LineEdit _networkCountryTag = null!;
    private Button _networkStart = null!;
    private ENetMultiplayerPeer _networkPeer;
    private readonly Dictionary<long, int> _networkPeerNations = new();
    private bool _networkIsHost;
    private bool _networkConnected;
    private bool _networkGameStarted;
    private bool _applyingNetworkCommand;
    private int _networkLocalNationId = -1;
    private double _networkClockAccumulator;

    private bool IsNetworkClient => _networkConnected && !_networkIsHost;

    /// <summary>
    /// How far behind the host a client may fall before it stops trying to catch up and
    /// asks for the world again.
    ///
    /// Catching up is normal and cheap - a client that stalls for a second replays the days
    /// it missed. Catching up forever is not: a client that is simply slower than the host
    /// falls further behind every day, and every order it receives is then applied to a
    /// world several days younger than the one the order was given in. That is a silent
    /// divergence, and it is worse than a pause, so past this many days it takes a
    /// snapshot instead.
    /// </summary>
    private const int NetworkResyncGapDays = 20;

    /// <summary>How often the host says what its world looks like, in days.</summary>
    private const int NetworkChecksumEveryDays = 10;

    private readonly NetworkRecoveryThrottle _networkRecoveryRequests = new();
    private readonly NetworkCatchUp _networkCatchUp = new();
    private bool _networkResyncPending;
    private string _networkSyncNotice = "";
    private int _networkHostDay;
    private (int Mode, long Days, int HostDay, string Tag, string Notice)? _networkClientStatus;
    private int _networkLastChecksumDay;

    /// <summary>
    /// Orders that arrived before the client had reached the day they were given on.
    ///
    /// Peers exchange orders, not state, and each replays the same simulation - which works
    /// exactly as long as an order is applied on the same day everywhere. A client that has
    /// fallen a few days behind was applying every order the moment it arrived, to a world
    /// several days younger than the one the order was given in: the host raises a tax on
    /// day 400 and the client raises it on day 396, and from then on the two worlds are
    /// quietly different. Nothing errors. The checksum notices ten days later and asks for
    /// the world again, which is a repair rather than a fix.
    ///
    /// So an order now carries the day it was given, and a client that is behind holds it
    /// until it gets there.
    /// </summary>
    private readonly NetworkHeldOrders _networkDeferred = new();

    /// <summary>Connected machines that have not yet said which build they are, with when they connected.</summary>
    private readonly Dictionary<long, double> _networkAwaitingHello = new();
    private double _networkSessionClock;

    /// <summary>
    /// How long a peer may go silent before ENet gives up on it, in milliseconds. ENet's own
    /// floor is five seconds, and a client unpacking a whole world - or a host packing one for
    /// a late joiner - holds its main thread for longer than that on a slow machine: the
    /// connection was dropped by the very load that was meant to bring the player in.
    /// </summary>
    private const int NetworkTimeoutMinimumMs = 20000;
    private const int NetworkTimeoutMaximumMs = 60000;

    private void BuildNetworkMultiplayerInterface()
    {
        _networkHud = TexturedPanel(_hudLayer);
        Ui.Place(_networkHud, "hud.network");
        _networkHud.Visible = false;
        var hudRows = PanelRows(_networkHud, 10, 7, 2);
        _networkHudStatus = Title("NETWORK", 11, Ui.Colour("state.info"));
        hudRows.AddChild(_networkHudStatus);

        _networkLayer = FullLayer("NetworkMultiplayer");
        _networkLayer.Visible = false;
        _networkLayer.MouseFilter = MouseFilterEnum.Ignore;
        AddChild(_networkLayer);
        var panel = TexturedPanel(_networkLayer);
        panel.AddThemeStyleboxOverride("panel", ShellPanelStyle());
        Ui.Place(panel, "multiplayer.connection");
        var touch = SettingsCatalog.TouchDevice;
        var outer = touch ? PanelRows(panel, 12, 9, 5) : PanelRows(panel, 16, 16, 8);
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        outer.AddChild(scroll);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", touch ? 5 : 8);
        scroll.AddChild(rows);
        if (!touch) rows.AddChild(Title("MULTIPLAYER", 24, Ui.Colour("text.accent")));
        BuildNetworkScenarioChoice(rows);

        if (!touch) rows.AddChild(Title("1 · Connect", 16, Ui.Colour("text.accent")));
        var playerLine = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        playerLine.AddThemeConstantOverride("separation", 10);
        rows.AddChild(playerLine);
        playerLine.AddChild(Title("Player name", 12, Ui.Colour("text.caption")));
        _networkPlayerName = NetworkField("Player name", "Player");
        _networkPlayerName.MaxLength = 32;
        _networkPlayerName.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        playerLine.AddChild(_networkPlayerName);
        _networkCountryTag = NetworkField("Country tag", "SRB");
        _networkCountryTag.Visible = false;
        rows.AddChild(_networkCountryTag);
        BuildNetworkRoutes(rows);

        var connection = new HBoxContainer();
        connection.AddThemeConstantOverride("separation", 8);
        rows.AddChild(connection);
        _networkHost = ActionButton("Create lobby", HostNetworkGame, 0, 46, true);
        _networkJoin = ActionButton("Join lobby", JoinNetworkGame, 0, 46);
        _networkHost.Name = "LobbyHost";
        _networkJoin.Name = "LobbyJoin";
        _networkHost.SizeFlagsHorizontal = _networkJoin.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        connection.AddChild(_networkHost);
        connection.AddChild(_networkJoin);
        BuildNetworkInvitation(rows);

        _networkStart = ActionButton("START CAMPAIGN", StartHostedNetworkCampaign, 0, 44, true);
        _networkStart.Disabled = true;
        _networkReady = ActionButton("Ready", ToggleNetworkReady, 0, touch ? 46 : 38);
        _networkReady.Name = "LobbyReady";
        _networkStart.Name = "LobbyStart";
        outer.AddChild(_networkReady);
        outer.AddChild(_networkStart);
        _networkStatus = Title("Not connected.", 13, Ui.Colour("text.body_soft"));
        _networkStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        outer.AddChild(_networkStatus);
        rows.AddChild(Title("3 · Players and countries", 16, Ui.Colour("text.accent")));
        _networkRoster = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddChild(_networkRoster);
        var lobbyActions = new HBoxContainer();
        lobbyActions.AddThemeConstantOverride("separation", 6);
        outer.AddChild(lobbyActions);
        var disconnect = ActionButton(touch ? "Back" : "DISCONNECT / BACK", CloseNetworkMultiplayer, 0, touch ? 46 : 36);
        disconnect.Name = "LobbyBack";
        disconnect.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        lobbyActions.AddChild(disconnect);
        // Same reason as the country picker: a player waiting in a lobby has time to change
        // their language and nowhere to do it.
        lobbyActions.AddChild(ActionButton("Settings", ShowSettings, 120, touch ? 46 : 36));

        var countryPanel = TexturedPanel(_networkLayer);
        countryPanel.AddThemeStyleboxOverride("panel", ShellPanelStyle());
        Ui.Place(countryPanel, "multiplayer.countries");
        var countryRows = touch ? PanelRows(countryPanel, 12, 9, 5) : PanelRows(countryPanel, 16, 16, 8);
        countryRows.AddChild(Title("2 · Choose your country", 18, Ui.Colour("text.accent")));
        var mapHelp = Title(touch ? "network.touch.country" :
            "Click a country on the globe, or search below. Drag to rotate; scroll to zoom.", 12, Ui.Colour("text.muted"));
        mapHelp.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        countryRows.AddChild(mapHelp);
        _networkSelection = Title("", 16, Ui.Colour("text.accent"));
        _networkSelection.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        countryRows.AddChild(_networkSelection);
        _networkSearch = NetworkField("Country name or tag", "");
        _networkSearch.Name = "LobbyCountrySearch";
        _networkSearch.TextChanged += _ => RenderNetworkCountries();
        countryRows.AddChild(_networkSearch);
        var countryScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        countryRows.AddChild(countryScroll);
        _networkCountries = new VBoxContainer { Name = "LobbyCountries", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        if (touch) _networkCountries.AddThemeConstantOverride("separation", 3);
        countryScroll.AddChild(_networkCountries);

        Multiplayer.PeerConnected += OnNetworkPeerConnected;
        Multiplayer.PeerDisconnected += OnNetworkPeerDisconnected;
        Multiplayer.ConnectedToServer += OnConnectedToNetworkServer;
        Multiplayer.ConnectionFailed += OnNetworkConnectionFailed;
        Multiplayer.ServerDisconnected += OnNetworkServerDisconnected;
    }

    private static LineEdit NetworkField(string placeholder, string value) => Placeholder(new LineEdit
    {
        Text = value,
        CustomMinimumSize = new Vector2(0, SettingsCatalog.TouchDevice ? 46 : 38),
        ClearButtonEnabled = true
    }, placeholder);

    private void OpenNetworkMultiplayer()
    {
        EnsureScreen("network", BuildNetworkMultiplayerInterface);
        _campaign.IsPaused = true;
        _menuLayer.Visible = false;
        // The picker is lazy-built only on the single-player route. A cold direct
        // Multiplayer launch must not assume the player visited that screen first.
        if (IsInstanceValid(_pickerLayer)) _pickerLayer.Visible = false;
        _hudLayer.Visible = false;
        _networkLayer.Visible = true;
        _networkCountryTag.Text = _campaign.Player?.Tag ?? "SRB";
        _globe.CountrySelectionOnly = true;
        _networkStatus.Text = Tr("Choose a country on the map, then create or join a lobby.");
        RenderNetworkLobby();
    }

    private int RequestedNetworkPort() => int.TryParse(_networkPort.Text.Trim(), out var port)
        ? Math.Clamp(port, 1024, 65535) : DefaultNetworkPort;

    private void HostNetworkGame()
    {
        if (_isLoading || NetworkBusy || !_networkByRoom && !ValidateNetworkPort()) return;
        ShutdownNetworkPeer();
        var nation = RequestedNetworkNation();
        if (nation is null)
        {
            _networkStatus.Text = Tr("Unknown country tag. Use a three-letter tag such as KOR, USA or DEU.");
            return;
        }
        if (_networkByRoom) { BeginRoom(host: true); return; }
        var peer = new ENetMultiplayerPeer();
        var error = peer.CreateServer(RequestedNetworkPort(), 8);
        if (error != Error.Ok)
        {
            _networkStatus.Text = Simulation.Loc.Format("Could not host UDP {0}: {1}.", RequestedNetworkPort(), error);
            peer.Close();
            return;
        }
        ActivateNetworkHost(peer, nation);
    }

    private void ActivateNetworkHost(ENetMultiplayerPeer peer, Nation nation)
    {
        // A guest rehydrates the scenario's cultural identities on snapshot import.
        // Do the same once on the host for edited rosters and newly founded tags.
        ScenarioWorldBuilder.ReapplyDemography(_campaign);
        _networkPeer = peer;
        Multiplayer.MultiplayerPeer = peer;
        _networkIsHost = true;
        _networkConnected = true;
        _networkGameStarted = false;
        _networkLocalNationId = nation.Id;
        _networkPeerNations[1] = nation.Id;
        _networkNames[1] = NetworkPlayerName();
        PlayStrategicCue("network_connected");
        _networkStart.Disabled = true;
        _networkStatus.Text = _networkByRoom ? Tr("network.room.waiting") :
            Simulation.Loc.Format("network.direct.waiting", RequestedNetworkPort());
        RefreshNetworkRoster();
    }

    private void JoinNetworkGame()
    {
        if (_isLoading || NetworkBusy || !_networkByRoom && !ValidateNetworkPort()) return;
        ShutdownNetworkPeer();
        if (RequestedNetworkNation() is null)
        {
            _networkStatus.Text = Tr("Unknown country tag. Use a three-letter tag such as KOR, USA or DEU.");
            return;
        }
        if (_networkByRoom) { BeginRoom(host: false); return; }
        var address = _networkAddress.Text.Trim();
        if (string.IsNullOrWhiteSpace(address)) address = "127.0.0.1";
        ConnectNetworkGuest(address, RequestedNetworkPort());
    }

    private void ConnectNetworkGuest(string address, int port)
    {
        var peer = new ENetMultiplayerPeer();
        if (_networkByRoom) peer.SetBindIP("127.0.0.1");
        var error = peer.CreateClient(address, port);
        if (error != Error.Ok)
        {
            _networkStatus.Text = Simulation.Loc.Format("Could not start connection: {0}.", error);
            peer.Close();
            ShutdownNetworkPeer();
            return;
        }
        _networkPeer = peer;
        Multiplayer.MultiplayerPeer = peer;
        _networkIsHost = false;
        _networkConnected = false;
        _networkGameStarted = false;
        _networkStatus.Text = _networkByRoom ? Tr("network.room.joining") :
            Simulation.Loc.Format("Connecting to {0}:{1}…", address, port);
        RenderNetworkLobby();
    }

    private Nation RequestedNetworkNation()
    {
        var tag = _networkCountryTag.Text.Trim().ToUpperInvariant();
        return _campaign?.NationByTag(tag);
    }

    private void OnConnectedToNetworkServer()
    {
        _networkConnected = true;
        LengthenNetworkTimeout(1);
        PlayStrategicCue("network_connected");
        _networkStatus.Text = Tr("Connected. Receiving the host's scenario before country selection.");
        // Say which build this is before anything else: the host sends its world only to a
        // machine that can read it and speaks the same messages.
        RpcId(1, nameof(ServerNetworkHello), NetworkProtocol.Version, SaveSystem.GameVersion, SaveSystem.MapDataVersion);
    }

    private void LengthenNetworkTimeout(long peerId)
    {
        if (_networkPeer is null) return;
        try { _networkPeer.GetPeer((int)peerId)?.SetTimeout(0, NetworkTimeoutMinimumMs, NetworkTimeoutMaximumMs); }
        catch (System.Exception exception) { GD.Print($"[net] could not lengthen the timeout of peer {peerId}: {exception.Message}"); }
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ServerNetworkHello(int protocol, string gameVersion, string mapDataVersion)
    {
        if (!_networkIsHost) return;
        long peerId = Multiplayer.GetRemoteSenderId();
        if (!_networkAwaitingHello.Remove(peerId)) return;
        var refusal = NetworkProtocol.Refusal(protocol, gameVersion, mapDataVersion);
        if (refusal is not null)
        {
            TurnAwayNetworkPeer(peerId, refusal);
            return;
        }
        NetworkSnapshotDelivery.Send(new[] { peerId },
            () => SaveSystem.ExportNetworkSnapshot(_campaign, ModFingerprint),
            (peer, snapshot) => RpcId(peer, nameof(ClientReceiveLobbyScenario), snapshot, _networkScenarioTitle));
    }

    /// <summary>Tell a machine why it cannot play, then let it go once the message has had time to arrive.</summary>
    private void TurnAwayNetworkPeer(long peerId, string reason)
    {
        GD.Print($"[net] turning away peer {peerId}: {reason}");
        _networkStatus.Text = Simulation.Loc.Format("A player could not join: {0}", reason);
        RpcId(peerId, nameof(ClientNetworkLobbyRefusal), reason);
        var peer = _networkPeer;
        GetTree().CreateTimer(1.5, true).Timeout += () =>
        {
            if (ReferenceEquals(peer, _networkPeer) && _networkPeer is not null) _networkPeer.DisconnectPeer((int)peerId);
        };
    }

    private void OnNetworkConnectionFailed()
    {
        PlayStrategicCue("action_denied");
        _networkStatus.Text = Tr(_networkByRoom ? "network.room.closed" : "Connection failed. Check IPv4 address, UDP port and firewall.");
        ShutdownNetworkPeer();
    }

    private void OnNetworkServerDisconnected()
    {
        PlayStrategicCue("network_disconnected");
        _networkStatus.Text = Tr("Host disconnected.");
        ShutdownNetworkPeer();
        _networkLayer.Visible = true;
        _hudLayer.Visible = false;
    }

    private void OnNetworkPeerConnected(long peerId)
    {
        if (!_networkIsHost) return;
        LengthenNetworkTimeout(peerId);
        _networkStatus.Text = Simulation.Loc.Format("Peer {0} connected; waiting for country registration.", peerId);
        // The world goes out once the peer has said which build it is (ServerNetworkHello).
        _networkAwaitingHello[peerId] = _networkSessionClock;
    }

    private void OnNetworkPeerDisconnected(long peerId)
    {
        if (!_networkIsHost) return;
        _networkAwaitingHello.Remove(peerId);
        _networkRecoveryRequests.Forget(peerId);
        var hadCountry = _networkPeerNations.TryGetValue(peerId, out var leftNation);
        var leftName = _networkNames.GetValueOrDefault(peerId, Simulation.Loc.Format("Player {0}", peerId));
        _networkPeerNations.Remove(peerId);
        _networkNames.Remove(peerId);
        _networkReadyPeers.Clear();
        if (_networkGameStarted && hadCountry && leftNation != _networkLocalNationId &&
            !_networkPeerNations.ContainsValue(leftNation))
        {
            // A country whose player has gone is run by the AI until somebody takes it again,
            // on every machine at the same hour - left human, it stood still on the host and,
            // with nobody to give it orders, simply waited out the war.
            SetNetworkSeat(leftNation, false);
            var tag = _campaign?.NationById(leftNation)?.Tag ?? "?";
            _networkStatus.Text = Simulation.Loc.Format("{0} left; the AI runs {1} until a player takes it again.", leftName, tag);
            if (_networkHudStatus is not null) _networkHudStatus.Text = _networkStatus.Text;
        }
        _networkRosterRevision++;
        RefreshNetworkRoster();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ServerRegisterNetworkPlayer(string playerName, string requestedTag)
    {
        if (!_networkIsHost) return;
        var peerId = Multiplayer.GetRemoteSenderId();
        if (_networkGameStarted && _networkPeerNations.ContainsKey(peerId))
        {
            RpcId(peerId, nameof(ClientNetworkLobbyRefusal), "This campaign has already started.");
            return;
        }
        var requested = _campaign.NationByTag(requestedTag);
        if (requested is null || _networkPeerNations.Any(pair => pair.Key != peerId && pair.Value == requested.Id))
        {
            RpcId(peerId, nameof(ClientNetworkLobbyRefusal), "That country is occupied. Choose another country.");
            RefreshNetworkRoster();
            return;
        }
        var assigned = requested;
        if (_networkPeerNations.TryGetValue(peerId, out var previous) && previous == assigned.Id)
        {
            RpcId(peerId, nameof(ClientAssignedNetworkNation), assigned.Tag);
            RefreshNetworkRoster();
            return;
        }
        _networkPeerNations[peerId] = assigned.Id;
        _networkNames[peerId] = string.IsNullOrWhiteSpace(playerName)
            ? Simulation.Loc.Format("Player {0}", peerId)
            : playerName.Trim()[..Math.Min(32, playerName.Trim().Length)];
        _networkReadyPeers.Clear();
        _networkRosterRevision++;
        RpcId(peerId, nameof(ClientAssignedNetworkNation), assigned.Tag);
        var joiner = string.IsNullOrWhiteSpace(playerName)
            ? Simulation.Loc.Format("Peer {0}", peerId)
            : playerName;
        _networkStatus.Text = Simulation.Loc.Format("{0} joined as {1}.", joiner, assigned.Tag);
        RefreshNetworkRoster();
        if (_networkGameStarted)
        {
            // A late joiner must become a human seat before the authoritative
            // snapshot is made, otherwise its country would continue to run AI - and on
            // every other machine too: told only to the joiner, the others went on running
            // the country by AI while the host did not, and the worlds parted on the spot.
            SetNetworkSeat(assigned.Id, true);
            SendNetworkSnapshot(peerId);
        }
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientAssignedNetworkNation(string tag)
    {
        var nation = _campaign.NationByTag(tag);
        _networkLocalNationId = nation?.Id ?? -1;
        _networkCountryTag.Text = tag;
        PlayStrategicCue("country_selected");
        _networkStatus.Text = Simulation.Loc.Format("Registered as {0}. Waiting for host.", tag);
        RenderNetworkLobby();
    }

    private void RefreshNetworkRoster()
    {
        if (!_networkIsHost) return;
        RenderNetworkLobby();
        var ids = _networkPeerNations.Keys.OrderBy(id => id).ToArray();
        Rpc(nameof(ClientReceiveNetworkRoster), ids,
            ids.Select(id => _networkPeerNations[id]).ToArray(),
            ids.Select(id => _networkNames.GetValueOrDefault(id,
                Simulation.Loc.Format("Player {0}", id))).ToArray(),
            ids.Select(id => _networkReadyPeers.Contains(id) ? 1 : 0).ToArray(), _networkRosterRevision);
    }

    private void StartHostedNetworkCampaign()
    {
        if (!_networkIsHost || _networkGameStarted || _networkPeerNations.Count < 2 ||
            !_networkPeerNations.Keys.All(id => _networkReadyPeers.Contains(id))) return;
        _campaign.ConfigureSinglePlayer(_networkLocalNationId);
        foreach (var nationId in _networkPeerNations.Values.Where(id => id != _networkLocalNationId).Distinct())
            _campaign.AddHumanSeat(nationId);
        _networkGameStarted = true;
        AttachNetworkCommandTransport();
        _globe.CountrySelectionOnly = false;
        _networkLayer.Visible = false;
        BeginSession();
        PlayStrategicCue("campaign_start");
        UpdateNetworkHud();
        SendNetworkSnapshots(_networkPeerNations.Keys);
    }

    private void SendNetworkSnapshot(long peerId)
    {
        SendNetworkSnapshots(new[] { peerId });
    }

    private void SendNetworkSnapshots(IEnumerable<long> peers) => NetworkSnapshotDelivery.Send(peers,
        () => SaveSystem.ExportNetworkSnapshot(_campaign, ModFingerprint),
        (peer, snapshot) => RpcId(peer, nameof(ClientReceiveNetworkSnapshot), snapshot));

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceiveNetworkSnapshot(byte[] compressed)
    {
        if (_networkIsHost) return;
        var result = SaveSystem.ImportNetworkSnapshot(compressed, ModFingerprint);
        if (!result.Success)
        {
            _networkStatus.Text = result.Warning;
            return;
        }
        var firstStart = !_networkGameStarted;
        // Everything held was sent before this world was packed, so it is in it already:
        // applied again, an order raised a tax twice or bought the same division twice.
        _networkDeferred.Clear();
        _networkCatchUp.Clear();
        _networkResyncPending = false;
        _networkSyncNotice = "";
        AdoptNetworkCampaign(result.Campaign);
        _globe.CountrySelectionOnly = false;
        _networkGameStarted = true;
        _networkLayer.Visible = false;
        if (firstStart) PlayStrategicCue("campaign_start");
        _menuLayer.Visible = false;
        if (IsInstanceValid(_pickerLayer)) _pickerLayer.Visible = false;
        if (_pauseMenuLayer is not null) _pauseMenuLayer.Visible = false;
        if (_handoverLayer is not null) _handoverLayer.Visible = false;
        _hudLayer.Visible = true;
        UpdateNetworkHud();
        _networkStatus.Text = string.IsNullOrWhiteSpace(result.Warning) ? Tr("Campaign synchronised.") : result.Warning;
    }

    private void AdoptNetworkCampaign(Campaign campaign)
    {
        if (_campaign is not null) _campaign.Changed -= Refresh;
        _campaign = campaign;
        ApplySkinOverlay();
        BindStepCompletion();
        _campaignSeed = campaign.Seed;
        _pickerScenarioEntry = null;
        if (_pickerSeed is not null) _pickerSeed.Text = _campaignSeed.ToString();
        var local = _campaign.NationById(_networkLocalNationId) ?? _campaign.Player;
        _campaign.SetPlayer(local.Id);
        _campaign.Changed += Refresh;
        _selectedNation = local;
        _selectedState = _campaign.States.FirstOrDefault(state => state.NationMapIndex == local.MapIndex);
        _pickerNation = local;
        // The host's world, already set up: the same mods must run here, or the passes they replace desync.
        RebindCodeMods(fromSave: true);
        // Flags are chosen against the world they fly in; left on the last one, a country born
        // in this one - a secession, a rising - has no flag, only an empty frame.
        BindFlags(_campaign);
        _globe.BindCampaign(_campaign);
        // A formation selection made in the world this one replaces is not a selection in this one.
        ClearSupportMapSelection();
        ResetStrategicAudioState();
        AttachNetworkCommandTransport();
        _pause.Text = _campaign.IsPaused ? "▶" : "II";
        Refresh();
    }

    private void AttachNetworkCommandTransport()
    {
        if (!_networkConnected || _campaign is null) return;
        if (_networkIsHost)
        {
            _campaign.Commands.SubmitInterceptor = command =>
            {
                if (!_networkGameStarted || _applyingNetworkCommand) return false;
                if (NetworkCommandCodec.TryEncode(command, out var type, out var json))
                    Rpc(nameof(ClientApplyNetworkCommand), type, json, _campaign.ElapsedHours);
                return false;
            };
        }
        else
        {
            _campaign.Commands.SubmitInterceptor = command =>
            {
                if (_applyingNetworkCommand) return false;
                if (NetworkCommandCodec.TryEncode(command, out var type, out var json))
                    RpcId(1, nameof(ServerSubmitNetworkCommand), type, json);
                return true;
            };
        }
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ServerSubmitNetworkCommand(string typeName, string json)
    {
        if (!_networkIsHost || !_networkGameStarted ||
            !NetworkCommandCodec.TryDecode(typeName, json, out var command)) return;
        var sender = Multiplayer.GetRemoteSenderId();
        if (!_networkPeerNations.TryGetValue(sender, out var nationId) || command.IssuerId != nationId)
        {
            // Somebody sent an order for a country they do not play. It is refused, and the
            // refusal is said out loud: a client whose order vanished used to go on believing
            // it had happened, which looks exactly like a desynchronisation and is not one.
            RpcId(sender, nameof(ClientNetworkCommandRefused), typeName);
            return;
        }
        _campaign.Commands.Enqueue(command);
        _campaign.Commands.ApplyAll(_campaign);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientNetworkCommandRefused(string typeName)
    {
        if (_networkIsHost) return;
        var name = typeName ?? "order";
        var cut = name.LastIndexOf('.');
        if (cut >= 0 && cut < name.Length - 1) name = name[(cut + 1)..];
        _networkHudStatus.Text = Simulation.Loc.Format("REFUSED · the host did not accept your {0}", name);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientApplyNetworkCommand(string typeName, string json, long hostHours)
    {
        // A machine still in the lobby has no campaign of the host's yet: whatever the host
        // does now is in the world it will be sent.
        if (_networkIsHost || _campaign is null || !_networkGameStarted || _networkResyncPending ||
            !NetworkCommandCodec.TryDecode(typeName, json, out var command)) return;

        // At the hour it was given, or held until we get there. Applying it early is the
        // silent divergence this whole exchange exists to avoid.
        ApplyAtNetworkBoundary(hostHours, () => ApplyNetworkCommand(command));
    }

    /// <summary>
    /// Make a country human or AI on the host, and on every client at the same hour of the
    /// same world. Who the AI runs is part of the world, not of the lobby.
    /// </summary>
    private void SetNetworkSeat(int nationId, bool human)
    {
        if (!_networkIsHost || _campaign is null) return;
        _campaign.FinishStep();
        var changed = ChangeNetworkSeat(nationId, human);
        if (!changed) return;
        Rpc(nameof(ClientSetNetworkSeat), nationId, human, _campaign.ElapsedHours);
        Refresh();
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientSetNetworkSeat(int nationId, bool human, long hostHours)
    {
        if (_networkIsHost || _campaign is null || !_networkGameStarted || _networkResyncPending) return;
        ApplyAtNetworkBoundary(hostHours, () => ChangeNetworkSeat(nationId, human));
    }

    /// <summary>
    /// The seat change itself, keeping this machine's own country. Giving up a seat re-takes
    /// the active one (Campaign.TakeSeat), which is the hotseat rule: on a client it handed
    /// the player the host's country the moment somebody else left.
    /// </summary>
    private bool ChangeNetworkSeat(int nationId, bool human)
    {
        var mine = _networkLocalNationId >= 0 ? _networkLocalNationId : _campaign.Player?.Id ?? -1;
        // Taking a seat also pauses (it is the hotseat hand-over); here time is the host's.
        var paused = _campaign.IsPaused;
        var changed = human ? _campaign.AddHumanSeat(nationId) : _campaign.RemoveHumanSeat(nationId);
        if (changed && mine >= 0 && _campaign.Player?.Id != mine) _campaign.SetPlayer(mine);
        _campaign.IsPaused = paused;
        return changed;
    }

    private void ApplyNetworkCommand(DealOrForce.Simulation.ICampaignCommand command)
    {
        var wasApplying = _applyingNetworkCommand;
        _applyingNetworkCommand = true;
        try
        {
            _campaign.Commands.Enqueue(command);
            _campaign.Commands.ApplyAll(_campaign);
        }
        finally { _applyingNetworkCommand = wasApplying; }
    }

    private void ApplyAtNetworkBoundary(long hour, Action apply)
    {
        if (_campaign.MidStep) _networkDeferred.Hold(hour, apply);
        else _networkDeferred.ApplyOrHold(hour, _campaign.ElapsedHours, apply);
    }

    /// <summary>
    /// Everything that was waiting for today. Held orders are applied in the order they
    /// arrived, which is the order the host applied them in.
    /// </summary>
    private void ApplyDeferredNetworkCommands()
    {
        if (_networkDeferred.Count == 0 || _campaign is null || _campaign.MidStep || _networkResyncPending) return;
        _networkDeferred.ApplyDue(_campaign.ElapsedHours);
    }

    private void NetworkProcess(double delta)
    {
        if (_roomLink is not null) PollRoomLink();
        _networkSessionClock += delta;
        if (_networkIsHost && _networkAwaitingHello.Count > 0)
        {
            // A machine that never says which build it is, is an older one: it does not know
            // the question. It is told so rather than left waiting for a world.
            foreach (var (peer, since) in _networkAwaitingHello.ToArray())
            {
                if (_networkSessionClock - since < NetworkProtocol.HelloSeconds) continue;
                _networkAwaitingHello.Remove(peer);
                TurnAwayNetworkPeer(peer, Tr("That game is a different version. Install the same version as the host."));
            }
        }
        if (!_networkConnected || !_networkGameStarted) return;
        if (!_networkIsHost) { AdvanceNetworkClientFrame(); return; }
        _networkClockAccumulator += delta;
        if (_networkClockAccumulator < 0.50) return;
        _networkClockAccumulator = 0;
        Rpc(nameof(ClientReceiveNetworkClock), _campaign.ElapsedDays, _campaign.IsPaused, _speed,
            _campaign.TickHours);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientAdvanceNetworkHours(long hostHours, int hostTickHours)
    {
        if (_networkIsHost || _campaign is null || !_networkGameStarted || _networkResyncPending) return;
        // Receipt is cheap. All messages in this frame share ONE frame budget below.
        if (!_networkCatchUp.Offer(hostHours, hostTickHours, _campaign.ElapsedHours))
            RequestNetworkResync("unreachable clock target or excessive cadence changes");
    }

    private void AdvanceNetworkClientFrame()
    {
        var world = _campaign;
        if (world is null || world.SimulationFault.Length > 0) return;
        if (_networkCatchUp.NeedsSnapshot(world.ElapsedHours, NetworkResyncGapDays))
            RequestNetworkResync("client beyond the catch-up horizon");
        if (_networkResyncPending) { RequestNetworkResync("waiting for recovery"); RefreshNetworkClientStatus(); return; }
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var slice = NetworkCatchUp.FrameBudget(world.Defines.FrameSimulationBudgetMs);
        var completed = 0;
        var wasPaused = world.IsPaused;
        var wasApplying = _applyingNetworkCommand;
        try
        {
            world.IsPaused = false; // only the host's reliable targets authorise steps, not the pause heartbeat
            _applyingNetworkCommand = true;
            while (_networkCatchUp.TryNext(world.ElapsedHours, world.MidStep, out var next))
            {
                if (!world.MidStep) world.Defines.HoursPerTick = next.StepHours;
                var remaining = slice - System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (completed > 0 && remaining <= 0) break;
                if (!world.StepFor(Math.Max(0, remaining))) break;
                if (world.SimulationFault.Length > 0 || _networkResyncPending) break;
                if (++completed >= Math.Max(1, world.Defines.MaxDaysPerFrame)) break;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && exception is not AccessViolationException)
        {
            _networkCatchUp.Clear();
            world.BlockSimulation(exception.Message, exception);
            DiagnosticLogs.Write("errors", "SIMULATION_STOPPED " + exception);
            var path = SaveSystem.WriteDiagnosticSnapshot(SaveRoot, world, exception.Message, exception);
            ShowCampaignFault(Simulation.Loc.Format(
                "Simulation stopped at {0}. The last good save is unchanged. Load it before continuing.", world.Date.Display()),
                path, exception.Message);
        }
        finally
        {
            _applyingNetworkCommand = wasApplying;
            world.IsPaused = world.SimulationFault.Length > 0 || wasPaused;
        }
        RefreshNetworkClientStatus();
    }

    private void RefreshNetworkClientStatus()
    {
        if (_networkHudStatus is null || _campaign is null) return;
        var behind = Math.Max(0, _networkCatchUp.LatestHours - _campaign.ElapsedHours);
        var mode = _networkResyncPending ? 2 : _campaign.MidStep || behind > 0 ? 1 : 0;
        var days = mode == 1 ? Math.Max(1, (behind + 23) / 24) : (behind + 23) / 24;
        var key = (mode, days, _networkHostDay, _campaign.Player.Tag, _networkSyncNotice);
        if (_networkClientStatus is { } old && old == key) return;
        _networkClientStatus = key;
        if (mode == 2)
            _networkHudStatus.Text = _networkSyncNotice.Length > 0 ? _networkSyncNotice :
                Simulation.Loc.Format("RESYNCHRONISING · {0:N0} day(s) behind", days);
        else if (mode == 1)
            _networkHudStatus.Text = Simulation.Loc.Format("CATCHING UP · {0:N0} day(s) behind the host", days);
        else _networkHudStatus.Text = Simulation.Loc.Format("CLIENT · {0} · host day {1:N0}", _campaign.Player.Tag, _networkHostDay);
    }

    /// <summary>
    /// Ask the host for the world again, at most once per real-time recovery interval.
    ///
    /// Rate-limited because the trigger conditions repeat: a client that is behind is still
    /// behind on the next message, and a snapshot of a world this size is not something to
    /// send several times a second while it arrives.
    /// </summary>
    private void RequestNetworkResync(string reason)
    {
        if (_networkIsHost || !_networkConnected || !_networkGameStarted || _campaign is null) return;
        _networkResyncPending = true;
        if (!_networkRecoveryRequests.TryAcquire(1, _networkSessionClock)) return;
        RpcId(1, nameof(ServerRequestNetworkResync), reason ?? "");
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ServerRequestNetworkResync(string reason)
    {
        if (!_networkIsHost || !_networkGameStarted) return;
        var peer = Multiplayer.GetRemoteSenderId();
        if (!_networkPeerNations.ContainsKey(peer)) return;
        // Enforce before preparing/compressing a snapshot, not after paying its cost.
        if (!_networkRecoveryRequests.TryAcquire(peer, _networkSessionClock)) return;
        var summary = reason ?? "";
        if (summary.Length > 160) summary = summary[..160];
        GD.Print($"[net] resynchronising peer {peer}: {summary}");
        SendNetworkSnapshot(peer);
    }

    /// <summary>
    /// What the host's world looks like, said out loud every few days.
    ///
    /// Without it a divergence is invisible until somebody notices the front is in two
    /// different places, by which time neither save can be trusted. With it the client
    /// finds out within ten days and fixes itself.
    /// </summary>
    private void BroadcastNetworkChecksum()
    {
        if (!_networkIsHost || !_networkGameStarted || _campaign is null) return;
        if (!NetworkSyncCadence.Due(_campaign.ElapsedDays, _networkLastChecksumDay, NetworkChecksumEveryDays)) return;
        _networkLastChecksumDay = _campaign.ElapsedDays;
        Rpc(nameof(ClientCheckNetworkSync), _campaign.ElapsedHours,
            CampaignFingerprint.ForNetwork(_campaign).ToString());
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientCheckNetworkSync(long hostHours, string hostFingerprint)
    {
        if (_networkIsHost || _campaign is null || !_networkGameStarted || _networkResyncPending) return;
        ApplyAtNetworkBoundary(hostHours, () => CompareNetworkChecksum(hostHours, hostFingerprint));
    }

    private void CompareNetworkChecksum(long hostHours, string hostFingerprint)
    {
        if (_networkResyncPending || _campaign.MidStep || _campaign.ElapsedHours != hostHours) return;
        var hostElapsedDays = (int)(hostHours / 24);
        if (CampaignFingerprint.ForNetwork(_campaign).ToString() == hostFingerprint) return;
        _networkSyncNotice = Simulation.Loc.Format("DESYNCHRONISED on day {0:N0} · asking the host for the world", hostElapsedDays);
        RequestNetworkResync($"checksum mismatch on day {hostElapsedDays}");
        RefreshNetworkClientStatus();
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
    private void ClientReceiveNetworkClock(int elapsedDays, bool paused, int speed, int hostTickHours)
    {
        if (_networkIsHost || _campaign is null) return;
        // A heartbeat may overtake reliable messages. Never let it change a staged step
        // or an older pending cadence: the reliable target owns the simulation's step size.
        _networkHostDay = elapsedDays;
        _campaign.IsPaused = paused;
        _speed = Math.Clamp(speed, 1, _campaign?.Defines?.MaxSpeed ?? 8);
        _pause.Text = paused ? "▶" : "II";
        // The host's pace and pause, onto the date plate's marks and the reach of "−" and "+":
        // a paused client takes no day steps, so no refresh would carry them there otherwise.
        UpdateSpeedButtons();
        RefreshNetworkClientStatus();
    }

    private void UpdateNetworkHud()
    {
        if (_networkHud is null) return;
        _networkHud.Visible = _hudLayer.Visible && _networkConnected && _networkGameStarted;
        if (!_networkHud.Visible) return;
        if (!_networkIsHost) { _networkClientStatus = null; RefreshNetworkClientStatus(); return; }
        _networkHudStatus.Text = Simulation.Loc.Format("HOST · {0:N0} PLAYERS · UDP {1}",
            _networkPeerNations.Count, RequestedNetworkPort());
    }

    private void CloseNetworkMultiplayer()
    {
        if (_networkConnected) PlayStrategicCue("network_disconnected");
        ShutdownNetworkPeer();
        _networkLayer.Visible = false;
        _globe.CountrySelectionOnly = false;
        ShowMainMenu();
    }

    private void ShutdownNetworkPeer()
    {
        CloseRoomLink();
        if (_campaign is not null) _campaign.Commands.SubmitInterceptor = null;
        _networkPeer?.Close();
        _networkPeer = null;
        Multiplayer.MultiplayerPeer = null;
        _networkPeerNations.Clear();
        _networkNames.Clear();
        _networkReadyPeers.Clear();
        _networkDeferred.Clear();
        _networkCatchUp.Clear();
        _networkResyncPending = false;
        _networkSyncNotice = "";
        _networkHostDay = 0;
        _networkClientStatus = null;
        _networkAwaitingHello.Clear();
        _networkIsHost = false;
        _networkConnected = false;
        _networkGameStarted = false;
        _networkLocalNationId = -1;
        _networkRecoveryRequests.Clear();
        _networkLastChecksumDay = 0;
        _networkClockAccumulator = 0;
        if (_networkHud is not null) _networkHud.Visible = false;
        if (_networkStart is not null) _networkStart.Disabled = true;
        if (_networkCountries is not null) RenderNetworkLobby();
    }
}
