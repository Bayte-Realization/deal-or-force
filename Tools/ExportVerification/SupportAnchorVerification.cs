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
        for(var i=0;i<3;i++)world.SupportFormations.Add(new SupportFormation
        {Id=firstId+i,NationId=player.Id,TypeId="artillery_brigade",BaseProvinceId=province,ProvinceId=province,StateMapIndex=map.ProvinceToState[province]});
        world.MarkStrategicChange();
        bool standalone = OS.GetCmdlineUserArgs().Contains("--verify-support-anchors-only");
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
            Check(result.Visible>=3,"co-located support fixture renders in both projections and zoom levels");
            Check(result.Misplaced==0,"support anchors and rendered centres remain in their actual base province");
            Check(result.Overlaps==0,"uncrowded support cards do not cover land counters; crowded cards stay behind them");
            Check(result.Unpickable==0,"separated support cards retain their real formation hit targets");
            game.VerificationRepeatSupportLayout();var again=game.VerificationSupportAudit();
            Check(result.Positions==again.Positions,"repeated support layout is stable at rest");
            Check(stamp==CampaignFingerprint.Of(world),"support layout does not alter units, commands or RNG");
            await Capture("support-anchored-"+(flat?"flat":"globe")+"-"+distance.ToString("0.00",System.Globalization.CultureInfo.InvariantCulture));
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
    internal bool VerificationReachVisible => _supportRangeNode.Visible;
    internal bool VerificationReachHasGeometry => _supportRangeMesh.GetSurfaceCount() != 0;
    internal void VerificationRepeatSupportLayout()=>LayoutSupportCounters();
    internal void VerificationRefreshSupportLayout()
    {SyncSupportMarkers();ReconcileArmyMarkers(_campaign);SnapArmyMarkerPositions();ReprojectSupportMarkers(true);LayoutSupportCounters();}
    internal (int Visible,int Misplaced,int Overlaps,int Crowded,int Unpickable,int Positions) VerificationSupportAudit()
    {
        var visible=0;var misplaced=0;var overlaps=0;var crowded=0;var unpickable=0;var hash=new HashCode();
        foreach(var marker in _supportMapMarkers.Values)
        {
            if(!TryCounterScreenRoom(marker.Plate,out var room))continue;
            visible++;hash.Add(marker.Formation.Id);hash.Add(marker.Node.Position);
            var standing=LongRangeMovement.At(marker.Formation);
            var centre=LongRangeMovement.Position(_campaign,marker.Formation);
            if(Math.Abs(centre.Latitude-marker.Latitude)>.00001f||Math.Abs(centre.Longitude-marker.Longitude)>.00001f||
               !TryLocate(_camera.UnprojectPosition(marker.Node.GlobalPosition),out _,out _,out _,out var under)||
               under!=standing)misplaced++;
            if(marker.DisplayFaded)
            {
                crowded++;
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
                if(!TryPickSupport(_camera.UnprojectPosition(marker.Node.GlobalPosition),out var picked)||picked.Id!=marker.Formation.Id)unpickable++;
            }
        }
        return(visible,misplaced,overlaps,crowded,unpickable,hash.ToHashCode());
    }
}
