using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Call before ANY army-panel fixture. Only the first sample in a fresh
    // process is cold. DOF_FIRST_SELECTION_SIZE chooses that sample's size.
    private async Task VerifyFirstArmySelection(DealOrForceGame game)
    {
        if (System.Environment.GetEnvironmentVariable("DOF_VERIFY_FIRST_SELECTION") != "1") return;
        if (DisplayServer.GetName() == "headless") { Check(false, "army selection needs a rendered viewport"); return; }
        var sizes = new[] { 1, 3, 12, 60, 120 };
        var first = int.TryParse(System.Environment.GetEnvironmentVariable("DOF_FIRST_SELECTION_SIZE"), out var requested) ? requested : 1;
        if (!sizes.Contains(first)) { Check(false, "first selection must be 1, 3, 12, 60 or 120"); return; }
        var world = game.VerificationWorld;
        game.VerificationPause();
        world.ConfigureSinglePlayer(world.NationByTag("CHN").Id);
        game.VerificationFirstSelectionSetup();
        CloseTourScreens(game);
        game.VerificationResetArmyOrdersPanel();
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        game.Call("RefreshLocalisedText");
        await Wait(.3);

        // Same initial location and lead formation as VerifyArmyOrderBar.
        // All selections are prefixes of a single list of real CHN divisions.
        var map = world.ProvinceMap;
        var seat = world.Player;
        bool Ours(int p) => p > 0 && p <= map.ProvinceCount && !map.IsWater(p) &&
            map.ProvinceToNation[p] == seat.MapIndex && world.ProvinceController[p] == seat.MapIndex;
        var own = world.Armies.Where(a => a.NationId == seat.Id).ToArray();
        var destinations = own.Where(a => !a.InBattle && a.EmbarkedFleetId < 0 && a.Personnel > 0 && Ours(a.ProvinceId))
            .SelectMany(a => map.LandNeighbors[a.ProvinceId].Where(Ours).Select(p => (Unit: a, Target: p)))
            .GroupBy(pair => pair.Target).OrderByDescending(group => group.Count());
        var point = game.GetViewport().GetVisibleRect().Size * .5f;
        int target = -1;
        Army[] lead = Array.Empty<Army>();
        foreach (var group in destinations.Take(20))
        {
            var centre = map.CenterOf(group.Key);
            game.VerificationContinuityView(false, centre.Latitude, centre.Longitude, 5.4f);
            if (!game.VerificationGlobe.VerificationPickAt(point, out var pick) || pick.ProvinceId != group.Key) continue;
            lead = group.Select(x => x.Unit).Distinct().Take(3).ToArray();
            target = group.Key;
            break;
        }
        var units = lead.Concat(own).Distinct().Take(120).ToArray();
        if (target <= 0 || units.Length != 120 || !world.IsPaused || game.VerificationArmyOrdersVisible)
        {
            Check(false, $"expected closed orders, paused CHN, 120 divisions and a visible target: {units.Length}, {target}");
            return;
        }
        var initial = CampaignFingerprint.Of(world);
        var location = map.CenterOf(target);
        var viewport = game.GetViewport().GetVisibleRect().Size;
        GD.Print($"ARMY_FIRST_SETUP scenario={world.ScenarioId} seed={world.Seed} day={world.ElapsedDays} fp={initial:X16} " +
            $"renderer={RenderingServer.GetCurrentRenderingMethod()} lang={Loc.Language} window={GetTree().Root.Size} viewport={viewport} " +
            $"target={target} lat={location.Latitude:R} lon={location.Longitude:R} distance=5.4 first={first} ids={string.Join(",", units.Select(a => a.Id))}");
        // Detailed instrumentation is optional even in the cold-process probe.
        var trace = System.Environment.GetEnvironmentVariable("DOF_TRACE_ARMY_PANEL") == "1";
        int samples = 0;
        foreach (int count in sizes.OrderByDescending(n => n == first))
        {
            var selection = units.Take(count).ToArray();
            for (int pass = 0; pass < 5; pass++)
            {
                if (samples > 0) game.VerificationResetArmyOrdersPanel();
                await Wait(.15);
                var phase = samples == 0 ? "cold" : pass == 0 ? "first_size" : pass == 1 ? "repeat" : "warm";
                // Start at the same process boundary, after a settled closed frame.
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                var timing = trace ? new ArmyPickSample() : null;
                var frame = Engine.GetFramesDrawn();
                int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                var start = Time.GetTicksUsec();
                if (timing is null) game.VerificationFirstSelectionPick(selection);
                else
                {
                    var previous = ArmyPickSample.Current;
                    ArmyPickSample.Current = timing;
                    try { game.VerificationFirstSelectionPick(selection); }
                    finally { ArmyPickSample.Current = previous; }
                }
                var sync = Time.GetTicksUsec() - start;
                var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                ulong pre = 0;
                if (timing is not null)
                {
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePreDraw);
                    pre = Time.GetTicksUsec() - start;
                }
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                var draw = Time.GetTicksUsec() - start;
                var valid = game.VerificationFirstSelectionMatches(selection) && game.VerificationArmyOrdersVisible &&
                    !game.VerificationArmyBookPrepared && world.IsPaused && world.Commands.Count == 0;
                GD.Print($"ARMY_FIRST_SELECTION count={count} pass={pass} phase={phase} sync_us={sync} draw_us={draw} " +
                    $"wait_us={draw - sync} bytes={bytes} frame={frame} gc={GC.CollectionCount(0) - gen0}/{GC.CollectionCount(1) - gen1}/{GC.CollectionCount(2) - gen2} valid={valid}");
                if (timing is not null)
                {
                    // Both real handlers select on the map first, then refresh the panel.
                    // Never subtract unsigned timestamps for an interrupted selection.
                    var complete = timing.ReadOk && timing.MapStart >= start && timing.Read >= timing.Gather &&
                        timing.Markers >= timing.Read && timing.PanelStart >= timing.Markers &&
                        timing.Header >= timing.PanelStart && timing.PanelEnd >= timing.Header &&
                        timing.PanelEnd <= start + sync && (count != 1 || timing.Recorded >= timing.PanelEnd);
                    var linked = game.VerificationPickedArmies(selection);
                    var stages = complete ? timing.ToString() : $"read_ok={timing.ReadOk}";
                    var single = complete && count == 1 ? " " + timing.SingleDetails(start, sync) : "";
                    GD.Print($"ARMY_FIRST_DETAIL count={count} pass={pass} phase={phase} complete={complete} linked={linked} " +
                        $"wait_draw_us={pre - sync} render_us={draw - pre} {stages}{single}");
                    Check(complete && linked, $"timed selection {count}/{pass} covers map, roster and enabled orders");
                }
                Check(valid, $"real CHN selection {count}/{pass} reaches orders with doctrines deferred");
                samples++;
            }
        }

        // Keep PNG compression, browsing and doctrine preparation out of timing.
        game.VerificationResetArmyOrdersPanel();
        game.VerificationContinuityView(false, location.Latitude, location.Longitude, 5.4f);
        game.VerificationFirstSelectionPick(new[] { units[0] });
        await Wait(.3);
        Check(game.VerificationCentrePick().ProvinceId == target && game.VerificationArmyOrdersVisible,
            "single-selection photograph matches the reference camera");
        await Capture("army-first-chn-single");
        game.VerificationOpenArmyDoctrines();
        await Wait(.3);
        var hub = game.VerificationFirstDoctrineHub();
        if (hub is not null) game.VerificationRevealDoctrineButton(hub);
        await Wait(.2);
        var accessible = hub is { Disabled: false } && hub.IsVisibleInTree() && hub.Size.X > 0 && hub.Size.Y > 0 &&
            game.GetViewport().GetVisibleRect().HasPoint(hub.GetGlobalTransformWithCanvas() * (hub.Size * .5f));
        Check(accessible && game.VerificationArmyBookPrepared, "army doctrine tab exposes an enabled doctrine hub control");
        await Capture("army-first-chn-doctrines");
        var final = CampaignFingerprint.Of(world);
        Check(samples == 25 && final == initial && world.Commands.Count == 0 && world.IsPaused, "all 25 selections and doctrine inspection are read-only");
        GD.Print($"ARMY_FIRST_END samples={samples} doctrines={accessible} fp={final:X16} failures={_failures}");
    }
}

public partial class DealOrForceGame
{
    internal void VerificationFirstSelectionSetup() => SetObserverMode(false);
    internal void VerificationFirstSelectionPick(Army[] units)
    {
        if (units.Length == 1) OnArmyPicked(units[0]);
        else OnArmiesBoxPicked(units);
    }
    internal bool VerificationFirstSelectionMatches(Army[] units) =>
        _armyPanel.IsVisibleInTree() && _selectedArmies.Select(a => a.Id).SequenceEqual(units.Select(a => a.Id));
    internal Button VerificationFirstDoctrineHub() =>
        _armyCommandTabs.CurrentTab != _armyDoctrineTab || !_armyDoctrineRows.IsVisibleInTree() ? null :
        _armyDoctrineRows.FindChild("OpenDoctrineScreen", true, false) as Button;
}
