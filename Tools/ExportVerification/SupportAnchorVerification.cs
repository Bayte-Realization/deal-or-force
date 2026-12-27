using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifySupportProvinceAnchors(DealOrForceGame game)
    {
        var world=game.VerificationWorld;var player=world.Player;var map=world.ProvinceMap;
        var army=world.Armies.First(a=>a.NationId==player.Id&&a.ProvinceId>0);
        var province=army.ProvinceId;var centre=map.CenterOf(province);
        var firstId=world.SupportFormations.Select(f=>f.Id).DefaultIfEmpty(0).Max()+1;
        bool standalone = OS.GetCmdlineUserArgs().Contains("--verify-support-anchors-only");
        var group = standalone && HasIsolatedDocuments ? System.Environment.GetEnvironmentVariable("DOF_SUPPORT_SYMBOLS") : null;
        var examples = group switch
        {
            "guns" => new[] { "artillery_brigade", "mlrs_battalion", "strike_missile_brigade" },
            "air" => new[] { "fighter_wing", "attack_aircraft_wing", "attack_helicopter_regiment" },
            "heavy" => new[] { "fighter_wing", "strategic_bomber_regiment", "sam_brigade" },
            "drones" => new[] { "recon_drone_group", "strike_drone_group", "long_range_drone_group" },
            _ => null
        };
        for(var i=0;i<3;i++)world.SupportFormations.Add(new SupportFormation
        {Id=firstId+i,NationId=player.Id,TypeId=examples?[i] ?? "artillery_brigade",BaseProvinceId=province,ProvinceId=province,StateMapIndex=map.ProvinceToState[province]});
        world.MarkStrategicChange();
        if (standalone && HasIsolatedDocuments)
        {
            await ConfigureVerificationWindow();
            if (System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") is "new" or "classic")
            {
                SettingsCatalog.Store("ui_shell", System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL"));
                game.Call("ApplySetting", "ui_shell");
                await Wait(.25);
            }
        }
        if (standalone && HasIsolatedDocuments && System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        if (!standalone) GetTree().Root.Size = new Vector2I(1920,1080);
        foreach(var flat in new[]{false,true})
        foreach(var distance in new[]{5.35f,7.4f})
        {
            game.VerificationContinuityView(flat,centre.Latitude,centre.Longitude,distance);
            await Wait(.5);game.VerificationRefreshSupportLayout();await Wait(.1);
            var stamp=CampaignFingerprint.Of(world);
            var result=game.VerificationSupportAudit();
            GD.Print($"SUPPORT_LAYOUT flat={flat} distance={distance} nodes={result.Visible} misplaced={result.Misplaced} overlaps={result.Overlaps} crowded={result.Crowded}");
            Check(result.Visible >= 3 && game.VerificationGlobe.VerificationSupportGroup(firstId),
                "all three planted formations render at this location, in both projections and zoom levels");
            Check(result.Misplaced==0,"support anchors remain at the real base and displaced cards have leader lines");
            Check(result.Overlaps==0 && result.Crowded==0,"every on-screen support card fits beside land counters without fading");
            Check(result.Unpickable==0,"every support card can be picked and box-selected without hitting an army or fleet");
            game.VerificationRepeatSupportLayout();var again=game.VerificationSupportAudit();
            Check(result.Positions==again.Positions,"repeated support layout is stable at rest");
            Check(stamp==CampaignFingerprint.Of(world),"support layout does not alter units, commands or RNG");
            await Capture("support-anchored-"+(flat?"flat":"globe")+"-"+distance.ToString("0.00",System.Globalization.CultureInfo.InvariantCulture));
            if (examples is not null && DisplayServer.GetName() != "headless")
            {
                var count = game.VerificationGlobe.VerificationSupportShapes(firstId);
                GD.Print($"SUPPORT_SYMBOLS group={group} flat={flat} distance={distance} shapes={count}/3");
                if (System.Environment.GetEnvironmentVariable("DOF_SUPPORT_EXPECT_DISTINCT") == "1")
                    Check(count == 3, $"three distinct ink silhouettes for {group} at {flat}/{distance}");
            }
            if (standalone)
            {
                if (DisplayServer.GetName() != "headless")
                    await VerifySupportPan(game.VerificationGlobe, firstId, flat, centre.Latitude, centre.Longitude, distance);
                foreach (float pan in new[] { .04f, -.06f, .11f, 0f })
                {
                    game.VerificationContinuityView(flat, centre.Latitude, centre.Longitude + pan, distance);
                    await Wait(.22);
                    var moved = game.VerificationSupportAudit();
                    Check(moved.Visible >= 3 && game.VerificationGlobe.VerificationSupportGroup(firstId) &&
                        moved is { Misplaced: 0, Crowded: 0, Overlaps: 0, Unpickable: 0 },
                        $"pan {flat}/{distance}/{pan} retains separate selectable cards {moved}");
                }
            }
            if (standalone && distance == 5.35f)
                await VerifySupportDeselection(game, world.SupportFormations.First(f => f.Id == firstId), flat);
        }
        var next=map.Neighbors[province].FirstOrDefault(p=>!map.IsWater(p)&&map.ProvinceToNation[p]==player.MapIndex);
        Check(next>0,"support fixture has a neighbouring home province");
        if(next>0)
        {
            var formation=world.SupportFormations.First(f=>f.Id==firstId);
            formation.BaseProvinceId=next;formation.ProvinceId=next;formation.StateMapIndex=map.ProvinceToState[next];world.MarkStrategicChange();
            game.VerificationRefreshSupportLayout();await Wait(.2);
            Check(game.VerificationSupportAudit().Misplaced==0,"visual base follows a changed BaseProvinceId without stale geographic offsets");
        }
    }
    private async Task VerifySupportDeselection(DealOrForceGame game, SupportFormation formation, bool flat)
    {
        var world = game.VerificationWorld;
        var before = CampaignFingerprint.Of(world);
        var projection = flat ? "flat" : "globe";
        game.VerificationPickSupport(formation);
        await Wait(.12);
        Check(game.VerificationSupportSelection() is (true, 1, true, true),
            $"{projection} picking artillery opens the roster and draws its reach");
        await Capture("support-selected-" + projection);
        game.VerificationClearSupport();
        Check(game.VerificationSupportSelection() is (true, 0, false, false),
            $"{projection} clear removes every range surface immediately with roster open");
        await Wait(.42);
        Check(game.VerificationSupportSelection() is (true, 0, false, false),
            $"{projection} roster refresh does not resurrect a cleared range");
        game.VerificationToggleCoverage();
        await Wait(.12);
        Check(game.VerificationSupportSelection() is (true, 0, true, true),
            $"{projection} coverage is available by request without selecting or arming troops");
        game.VerificationPickSupport(formation);
        await Wait(.12);
        Check(game.VerificationSupportSelection() is (true, 1, true, true),
            $"{projection} picking the same formation draws its reach again");
        game.VerificationCloseSupport();
        Check(game.VerificationSupportSelection() is (false, 0, false, false),
            $"{projection} closing the roster clears selection and reach before the next frame");
        await Wait(.42);
        Check(game.VerificationSupportSelection() is (false, 0, false, false),
            $"{projection} stale formation cannot take a map order after closing");
        await Capture("support-cleared-" + projection);
        game.VerificationPickSupport(formation);
        game.VerificationMixedSelection(formation);
        await Wait(.12);
        Check(game.VerificationSupportSelection() is (false, 1, true, true),
            $"{projection} a mixed box keeps both types of units selected outside the roster");
        await VerifyClearingDuringWriter(game, formation.Id);
        game.VerificationClearSupport();
        game.VerificationClearMixedArmies();
        Check(before == CampaignFingerprint.Of(world), "Selecting and clearing artillery never issues a command");
    }

    private async Task VerifyClearingDuringWriter(DealOrForceGame game, int id)
    {
        var gate = game.VerificationWorld.AccessGate;
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = Task.Run(() =>
        {
            gate.EnterWrite();
            try
            {
                entered.SetResult();
                if (!release.Wait(TimeSpan.FromSeconds(4))) throw new TimeoutException("Support probe writer timeout");
            }
            finally { gate.ExitWrite(); }
        });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            game.VerificationSelectSupportView(-1);
            Check(game.VerificationSupportSelection() is (_, _, false, false), "Writer cannot delay erasing a stale range");
            game.VerificationSelectSupportView(id);
            Check(game.VerificationSupportSelection() is (_, _, false, false), "Pending selection never shows the old mesh");
        }
        finally { release.Set(); await writer; }
        await Wait(.55);
        Check(game.VerificationSupportSelection() is (_, 1, true, true), "Reach redraw resumes after the writer exits");
    }
}

public partial class DealOrForceGame
{
    internal void VerificationPickSupport(SupportFormation formation) => OnSupportPicked(formation);
    internal void VerificationClearSupport() => ClearSupportMapSelection();
    internal void VerificationCloseSupport() => CloseSupportScreen();
    internal void VerificationToggleCoverage()
    {
        _supportCoverage.SetPressedNoSignal(!_supportCoverage.ButtonPressed);
        _supportCoverage.EmitSignal(BaseButton.SignalName.Pressed);
    }
    internal void VerificationSelectSupportView(int id) => _globe.SelectSupportFormation(id);
    internal void VerificationMixedSelection(SupportFormation formation) =>
        OnSelectionBoxPicked(new[] { _campaign.Armies.First(a => a.NationId == _campaign.Player.Id && a.ProvinceId > 0) },
            new() { formation });
    internal void VerificationClearMixedArmies() => ClearArmySelectionAndClose();
    internal (bool Open, int Selected, bool Visible, bool HasGeometry) VerificationSupportSelection() =>
        (_supportLayer is { Visible: true }, _supportSelected.Count,
            _globe.VerificationReachVisible, _globe.VerificationReachHasGeometry);
    internal void VerificationRefreshSupportLayout()=>_globe.VerificationRefreshSupportLayout();
    internal void VerificationRepeatSupportLayout()=>_globe.VerificationRepeatSupportLayout();
    internal (int Visible,int Misplaced,int Overlaps,int Crowded,int Unpickable,int Positions) VerificationSupportAudit()=>_globe.VerificationSupportAudit();
}

public sealed partial class GlobePresentation
{
    internal bool VerificationSupportGroup(int firstId) => Enumerable.Range(firstId, 3).All(id =>
        _supportMapMarkers.TryGetValue(id, out var marker) && !marker.DisplayFaded &&
        TryCounterScreenRoom(marker.Plate, out var room) && new Rect2(Vector2.Zero, Size).Encloses(room));

    // Test only. Count binary ink masks inside the icon bay, without the
    // flag, frame colour or mission label. Both stock plate sizes crop the
    // same physical 24x24 icon, shifted (-4,-14) on the compact badge.
    internal int VerificationSupportShapes(int firstId)
    {
        var shapes = new System.Collections.Generic.HashSet<string>();
        foreach (var id in Enumerable.Range(firstId, 3))
        {
            if (!_supportMapMarkers.TryGetValue(id, out var marker) || marker.Plate.Texture is null) continue;
            using var card = marker.Plate.Texture.GetImage();
            if (card is null || card.GetWidth() is not (68 or 96)) continue;
            var origin = card.GetWidth() == 68 ? new Vector2I(6, 8) : new Vector2I(10, 22);
            var mask = new char[24 * 24];
            var ink = 0;
            for (var y = 0; y < 24; y++)
            for (var x = 0; x < 24; x++)
            {
                var light = card.GetPixel(origin.X + x, origin.Y + y).V > .64f;
                if (light) ink++;
                mask[y * 24 + x] = light ? '1' : '0';
            }
            if (ink is > 30 and < 480) shapes.Add(new string(mask));
        }
        return shapes.Count;
    }

    internal bool VerificationReachVisible => _supportRangeNode.Visible;
    internal bool VerificationReachHasGeometry => _supportRangeMesh.GetSurfaceCount() != 0;
    internal void VerificationRepeatSupportLayout()=>LayoutSupportCounters();
    internal void VerificationRefreshSupportLayout()
    {SyncSupportMarkers();ReconcileArmyMarkers(_campaign);SnapArmyMarkerPositions();ReprojectSupportMarkers(true);LayoutSupportCounters();}
    internal (int Visible,int Misplaced,int Overlaps,int Crowded,int Unpickable,int Positions) VerificationSupportAudit()
    {
        var visible=0;var misplaced=0;var overlaps=0;var crowded=0;var unpickable=0;var hash=new HashCode();
        var rooms = new System.Collections.Generic.List<Rect2>();
        foreach(var marker in _supportMapMarkers.Values)
        {
            if(!TryCounterScreenRoom(marker.Plate,out var room))continue;
            visible++;hash.Add(marker.Formation.Id);hash.Add(marker.Node.Position);
            hash.Add(marker.Plate.Position);
            var standing=LongRangeMovement.At(marker.Formation);
            var centre=LongRangeMovement.Position(_campaign,marker.Formation);
            var origin = _camera.UnprojectPosition(marker.Node.GlobalPosition);
            var target = _camera.UnprojectPosition(marker.Plate.GlobalPosition);
            if (marker.DisplayOffset != Vector2.Zero && (!_supportLeaders.Contains(marker) ||
                !TrySupportLeader(marker, out var from, out var edge) ||
                from.DistanceTo(origin) >= 1f || !room.Grow(1).HasPoint(edge))) misplaced++;
            if(Math.Abs(centre.Latitude-marker.Latitude)>.00001f||Math.Abs(centre.Longitude-marker.Longitude)>.00001f||
               !TryLocate(_camera.UnprojectPosition(marker.Node.GlobalPosition),out _,out _,out _,out var under)||
               under!=standing)misplaced++;
            if(marker.DisplayFaded)
            {
                crowded++;
                GD.Print($"SUPPORT_CROWD id={marker.Formation.Id} at={origin} bounds={room} viewport={Size}");
                // Both counters rise with local terrain. Measure the actual separation
                // at this anchor and check the whole intended bias, including on hills.
                var landPoint = PresentationPoint(marker.Latitude, marker.Longitude, SurfaceMarkerRadius);
                var landDepth = _flatMap ? landPoint.Z : landPoint.Length();
                var actual = _flatMap ? marker.Node.Position.Z : marker.Node.Position.Length();
                var bias = _flatMap ? SupportMarkerDepthBias : SurfaceMarkerRadius * (1f - SupportSurfaceDepthFactor);
                if (marker.Plate.NoDepthTest || marker.Readiness.NoDepthTest ||
                    marker.Plate.AlphaCut == SpriteBase3D.AlphaCutMode.Discard ||
                    marker.Plate.Modulate.A is <= 0f or >= 1f || !(landDepth > actual) ||
                    Math.Abs(landDepth - actual - bias) > .00001f) overlaps++;
            }
            else
            {
                foreach(var army in _armyStacks.Values)
                    if(TryCounterScreenRoom(army.Plate,out var ground)&&room.Intersects(ground)){overlaps++;break;}
                if (rooms.Any(other => room.Intersects(other))) overlaps++;
                rooms.Add(room);
                var hits = SupportInScreenRect(new Rect2(target - Vector2.One * 2, Vector2.One * 4));
                if (TryPickArmyStack(target, out _) || TryPickFleet(target, out _) ||
                    !TryPickSupport(target, out var picked) || picked.Id != marker.Formation.Id ||
                    hits.Count != 1 || hits[0].Id != marker.Formation.Id) unpickable++;
            }
        }
        return(visible,misplaced,overlaps,crowded,unpickable,hash.ToHashCode());
    }
}
