using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyTouchArmyCounters(DealOrForceGame game)
    {
        var globe = game.VerificationGlobe;
        var world = game.VerificationWorld;
        var player = world.Player;
        var setting = SettingsCatalog.Chosen("map_counter_size");
        var country = world.NationByTag("DEU") ?? player;
        void Size(string value)
        {
            SettingsCatalog.Store("map_counter_size", value);
            game.Call("ApplySetting", "map_counter_size");
        }
        try
        {
            // A real, busy roster in the same part of Europe as the phone captures.
            world.ConfigureSinglePlayer(country.Id);
            game.VerificationSelectPlayerCountry();
            world.IsPaused = true;
            await Wait(.6);
            var before = CampaignFingerprint.Of(world);
            Check(GlobePresentation.VerificationStarTies(), "capital stars keep the first matching seat across bands");
            Check(globe.VerificationStarCities(), "each capital star finds the same city as a full catalogue scan");
            Check(GlobePresentation.VerificationTouchArmyClash(),
                "nearby enemies, a moving unit and a transport stay separate while compatible divisions add up");
            foreach (var flat in new[] { false, true })
            {
                var name = flat ? "flat" : "globe";
                Size("auto");
                globe.VerificationTouchView(flat, 10f);
                await Wait(.6);
                await WaitForCounterArt(() => globe.VerificationCounterIdle);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                Check(globe.VerificationSteadyCapitals(), name + " keeps visible capitals steady and hides departing stars");
                var sample = globe.VerificationTouchArmySample(country.Id);
                GD.Print($"TOUCH_ARMY flat={flat} drawn={sample.Drawn} sources={sample.Sources} stacks={sample.Total} " +
                    $"size={sample.Pixels.Size} at={sample.Pixels.Position} count={sample.Count} overlaps={sample.Overlaps}");
                Check(sample.Drawn > 0 && sample.Overlaps == 0 && sample.Pixels.Size.X >= 42f,
                    name + " touch overview keeps the count legible and nearby stacks separate");
                Check(sample.Suppressed && sample.Visible,
                    name + " only near-side cards are drawn and the original meshes are off the render layer");
                Check(sample.Picked && sample.Hover,
                    name + " centre and rim resolve the full visible stack, with the ground outside left free");
                if (DisplayServer.GetName() != "headless" && sample.Pixels.HasArea())
                {
                    using var frame = GetTree().Root.GetTexture().GetImage();
                    VerifyTouchArmyPixels(frame, sample.Pixels, name, country.Tag == "DEU");
                }
                await Capture("touch-army-" + name);
                var regular = 0f;
                foreach (var choice in new[] { ("1.0", 1f), ("1.2", 1.2f), ("1.4", 1.4f), ("1.6", 1.6f) })
                {
                    Size(choice.Item1);
                    await Wait(.12);
                    var changed = globe.VerificationTouchArmySample(country.Id);
                    if (choice.Item2 == 1f) regular = changed.Pixels.Size.X;
                    Check(regular > 0 && Math.Abs(changed.Pixels.Size.X / regular - choice.Item2) < .002f &&
                        changed.Picked && changed.Overlaps == 0, name + " touch size and tap area " + choice.Item1);
                }
                Check(Math.Abs(sample.Pixels.Size.X - regular * 1.2f) < .01f, name + " auto matches 120%");
                await Capture("touch-army-large-" + name);
                Size("auto");
                await Wait(.15);
                var idle = globe.VerificationTouchArmyIdle();
                Check(idle.Layouts == 0, name + " stationary camera reuses its layout");
                var installed = 0;
                var elapsed = 0.0;
                long allocated = 0;
                var draws = 0;
                var drawTime = 0.0;
                long drawBytes = 0;
                globe.VerificationTraceTouchDraw((time, bytes) =>
                {
                    draws++;
                    drawTime += time;
                    drawBytes += bytes;
                });
                for (int step = 1; step <= 16; step++)
                {
                    var cost = globe.VerificationTouchView(flat, 10f - step * (flat ? .9f : 1.8f));
                    elapsed += cost.Microseconds;
                    allocated += cost.Bytes;
                    if (cost.Layouts > 0) installed++;
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                }
                globe.VerificationTraceTouchDraw(null);
                var panned = globe.VerificationTouchArmySample(country.Id);
                GD.Print($"TOUCH_ARMY_MOTION flat={flat} layouts={installed} steps=16 layout_mean_us={elapsed / 16:0.00} " +
                    $"alloc_B={allocated} idle_calls=128 idle_layouts={idle.Layouts} idle_mean_us={idle.Microseconds / 128:0.00} " +
                    $"idle_alloc_B={idle.Bytes} drawn={panned.Drawn} size={panned.Pixels.Size} draws={draws} " +
                    $"draw_mean_us={drawTime / Math.Max(1, draws):0.00} draw_alloc_B={drawBytes}");
                Check(installed == 16 && draws > 0 && panned.Picked && panned.Visible && panned.Overlaps == 0 &&
                    panned.Pixels.Size.IsEqualApprox(sample.Pixels.Size) &&
                    panned.Pixels.GetCenter().DistanceTo(sample.Pixels.GetCenter()) > 10f,
                    name + " swiping moves the same-size hit areas with the map");
                await Capture("touch-army-pan-" + name);
                Check(globe.VerificationTouchArmyToggle(country.Id),
                    name + " selecting a unit, hiding the layer and restoring it leaves no stale pick area");
                if (!flat)
                {
                    game.VerificationContinuityView(false, -51f, -170f, 9.4f);
                    await Wait(.3);
                    Check(!globe.VerificationTouchArmySample(country.Id).Pixels.HasArea(),
                        "Germany has no visible or tappable ghost on the far hemisphere");
                }
                game.VerificationContinuityView(flat, 51f, 10f, 5.35f);
                await Wait(.35);
                Check(globe.VerificationTouchArmyRestored(), name + " near zoom restores original tactical cards and hit geometry");
            }
            Check(CampaignFingerprint.Of(world) == before, "touch display, camera movement and picking leave the campaign untouched");
        }
        finally
        {
            globe.VerificationTraceTouchDraw(null);
            Size(setting);
            if (player is not null) world.ConfigureSinglePlayer(player.Id);
            game.VerificationSelectPlayerCountry();
        }
    }

    private void VerifyTouchArmyPixels(Image frame, Rect2 r, string label, bool german)
    {
        int top = frame.GetHeight(), bottom = -1, bright = 0, dark = 0, red = 0, gold = 0;
        for (var y = Math.Max(0, (int)r.Position.Y); y < Math.Min(frame.GetHeight(), (int)r.End.Y); y++)
        for (var x = Math.Max(0, (int)r.Position.X); x < Math.Min(frame.GetWidth(), (int)r.End.X); x++)
        {
            var at = (new Vector2(x + .5f, y + .5f) - r.Position) / r.Size;
            var pixel = frame.GetPixel(x, y);
            if (at.X is > .39f and < .94f && at.Y is > .14f and < .78f)
            {
                if (pixel.V < .25f) dark++;
                if (pixel.V < .62f) continue;
                bright++;
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
            else if (at.X is > .06f and < .34f && at.Y is > .09f and < .41f)
            {
                if (pixel.R > .55f && pixel.G < .35f && pixel.B < .35f) red++;
                if (pixel.R > .55f && pixel.G > .45f && pixel.B < .35f) gold++;
            }
        }
        var height = bright == 0 ? 0 : bottom - top + 1;
        GD.Print($"TOUCH_ARMY_INK projection={label} glyph_height={height} bright={bright} dark={dark} red={red} gold={gold}");
        Check(height >= 8 && bright >= 8 && dark > bright, label + " rendered count has bright ink in a dark bay");
        if (german) Check(red >= 4 && gold >= 4, label + " rendered plate includes both coloured stripes of the German flag");
    }
}

public sealed partial class GlobePresentation
{
    private int _touchArmyLayoutRevision;
    private Action<double, long> _traceTouchArmyDraw;
    private long _touchDrawStarted, _touchDrawAllocated;

    partial void ObserveTouchArmyLayout() => _touchArmyLayoutRevision++;
    partial void ObserveTouchArmyDraw(bool begin)
    {
        if (_traceTouchArmyDraw is null) return;
        if (begin)
        {
            _touchDrawStarted = Stopwatch.GetTimestamp();
            _touchDrawAllocated = GC.GetAllocatedBytesForCurrentThread();
        }
        else _traceTouchArmyDraw(Stopwatch.GetElapsedTime(_touchDrawStarted).TotalMicroseconds,
            GC.GetAllocatedBytesForCurrentThread() - _touchDrawAllocated);
    }

    internal void VerificationTraceTouchDraw(Action<double, long> observe) => _traceTouchArmyDraw = observe;

    internal static bool VerificationStarTies()
    {
        var seats = new StarNormalIndex();
        var north = new Vector3(1f, .006f, 0f).Normalized();
        var south = new Vector3(north.X, -north.Y, 0f);
        seats.Add(north, 0);
        seats.Add(south, 1);
        if (seats.Nearest(Vector3.Right, .9999f) != 0) return false;
        if (seats.Nearest(Vector3.Right, north.X) != -1) return false;
        seats.Clear();
        seats.Add(Vector3.Up, 2);
        seats.Add(Vector3.Down, 3);
        return seats.Nearest(Vector3.Right, .9999f) < 0 &&
               seats.Nearest(Vector3.Up, .9999f) == 2 && seats.Nearest(Vector3.Down, .9999f) == 3;
    }

    internal bool VerificationStarCities()
    {
        if (_capitalMarkers.Count == 0 || _cityNormals.Length == 0) return false;
        foreach (var (_, normal) in _capitalMarkers)
        {
            var nearest = -1;
            var best = .99995f;
            for (var i = 0; i < _cityNormals.Length; i++)
            {
                var dot = _cityNormals[i].Dot(normal);
                if (dot > best) { best = dot; nearest = i; }
            }
            if (NearestStarCity(normal) != nearest) return false;
        }
        return true;
    }

    internal bool VerificationSteadyCapitals()
    {
        void Refresh() => UpdateMarkerVisibility(_capitalRoot, _capitalMarkers, true, CityHorizon());
        var wasVisible = _capitalRoot.Visible;
        _capitalBucketKey = default;
        Refresh();
        var expected = _capitalPrevVisible.ToHashSet();
        var changes = 0;
        void Changed() => changes++;
        foreach (var star in expected) star.VisibilityChanged += Changed;
        try
        {
            Refresh();
            VerificationSeedCapitalRebuild();
            Refresh();
            GD.Print($"CAPITAL_REFRESH flat={_flatMap} visible={expected.Count} total={_capitalMarkers.Count} changes={changes}");
            return changes == 0 && expected.Count > 0 && expected.SetEquals(_capitalPrevVisible) &&
                _capitalMarkers.All(m => m.Node.Visible == expected.Contains(m.Node));
        }
        finally
        {
            foreach (var star in expected) star.VisibilityChanged -= Changed;
            _capitalRoot.Visible = wasVisible;
        }
    }

    // BuildCapitalMarkers registers every star before the first visibility pass.
    private void VerificationSeedCapitalRebuild()
    {
        foreach (var (node, _) in _capitalMarkers)
            if (_capitalPrevVisible.Add(node)) node.Visible = true;
        _capitalBucketKey = default;
    }

    internal static bool VerificationTouchArmyClash()
    {
        var fixture = new GlobePresentation
        {
            _touchArmyView = new Vector2(1280, 720), _touchArmyScreenScale = 1f,
            _touchCardSize = new Vector2(50, 29), _touchCardStep = new Vector2(53, 32)
        };
        var markers = Enumerable.Range(0, 5).Select(i => new ArmyStackMarker
        {
            NationId = i == 2 ? 11 : 10, Plate = new Sprite3D(), DisplayDivisions = i + 1,
            CachedIsMoving = i == 3, LiveCondition = (true, 8, 7, 0, 0)
        }).ToArray();
        try
        {
            fixture._touchArmyTransports.Add(markers[4]);
            foreach (var m in markers) fixture.PlaceTouchArmyCard(m, new Vector2(640, 360));
            var cards = fixture._touchCards;
            return cards.Count == 4 && cards[0].Members.Count == 2 && cards[0].Divisions == 3 &&
                cards.Sum(c => c.Divisions) == 15 && cards.All(c => c.Members.All(m => m.NationId == c.Host.NationId) &&
                cards.All(other => other == c || !c.Room.Intersects(other.Room)));
        }
        finally
        {
            foreach (var marker in markers) marker.Plate.Free();
            fixture.Free();
        }
    }

    internal bool VerificationTouchArmyToggle(int nation)
    {
        var sample = _touchCards.FirstOrDefault(c => c.Host.NationId == nation);
        if (sample is null || !TryPickArmyStack(sample.Room.GetCenter(), out var units) || units.Count == 0) return false;
        var previous = _selectedArmyIds.ToArray();
        try
        {
            SelectArmy(units[0].Id);
            PositionTouchArmyCounters();
            var selected = _touchCards.FirstOrDefault(c => c.Selected && c.Host.NationId == nation);
            if (selected is null) return false;
            var at = selected.Room.GetCenter();
            MilitaryMarkersEnabled = false;
            var clear = !_touchArmyOverview && _touchCardForPlate.Count == 0 && _touchCards.Count == 0 &&
                !TryPickArmyStack(at, out _);
            MilitaryMarkersEnabled = true;
            RefreshArmyMarkerVisibility();
            PositionTouchArmyCounters();
            return clear && _touchArmyOverview && _touchCards.Any(c => c.Host.NationId == nation);
        }
        finally
        {
            MilitaryMarkersEnabled = true;
            SelectArmies(previous);
            PositionTouchArmyCounters();
        }
    }

    internal (int Layouts, double Microseconds, long Bytes) VerificationTouchView(bool flat, float longitude)
    {
        VerificationContinuityView(flat, 51f, longitude, flat ? DistanceForFlatZoom(4.6f) : 9.4f);
        UpdateCounterScale();
        RefreshArmyMarkerVisibility();
        return MeasureTouchArmyLayout(1);
    }

    internal (int Layouts, double Microseconds, long Bytes) VerificationTouchArmyIdle() => MeasureTouchArmyLayout(128);

    private (int Layouts, double Microseconds, long Bytes) MeasureTouchArmyLayout(int calls)
    {
        var before = _touchArmyLayoutRevision;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var at = Stopwatch.GetTimestamp();
        for (var i = 0; i < calls; i++) PositionTouchArmyCounters();
        return (_touchArmyLayoutRevision - before, Stopwatch.GetElapsedTime(at).TotalMicroseconds,
            GC.GetAllocatedBytesForCurrentThread() - allocated);
    }

    internal bool VerificationTouchArmyRestored() => !_touchArmyOverview && _touchCards.Count == 0 &&
        _touchCardForPlate.Count == 0 && _touchArmySources.Count > 0 &&
        _touchArmySources.All(m => !m.OnTouchCanvas && m.Plate.Layers != 0 && m.Count.Layers != 0);

    internal (int Drawn, int Sources, int Total, Rect2 Pixels, int Count, int Overlaps,
        bool Suppressed, bool Visible, bool Picked, bool Hover) VerificationTouchArmySample(int nation)
    {
        var sample = _touchCards.Where(c => c.Host.NationId == nation)
            .OrderBy(c => c.Room.GetCenter().DistanceSquaredTo(Size * .5f)).FirstOrDefault();
        int overlaps = 0;
        for (int i = 0; i < _touchCards.Count; i++)
        for (int j = 0; j < i; j++)
            if (_touchCards[i].Room.Intersects(_touchCards[j].Room)) overlaps++;
        var suppressed = _touchArmyOverview && _touchArmySources.All(m => m.OnTouchCanvas &&
            m.Plate.Layers == 0 && m.Count.Layers == 0 && (m.Glow is null || m.Glow.Layers == 0) &&
            (m.ConditionBars is null || m.ConditionBars.Layers == 0));
        var view = _camera.GlobalPosition.Normalized();
        var visible = _touchCards.All(c => c.Members.All(m => m.Plate.IsVisibleInTree() &&
            (_flatMap || m.Node.GlobalPosition.Normalized().Dot(view) > 0f) &&
            m.NationId == c.Host.NationId && m.FlagVisualId != ulong.MaxValue));
        if (sample is null)
            return (_touchCards.Count, _touchArmySources.Count, _armyStacks.Count, default, 0, overlaps, suppressed, visible, false, false);
        var room = sample.Room;
        // The viewport texture excludes window letterboxing. Transform the extent
        // as a vector to avoid subtracting two rounded screen positions after a pan.
        var transform = GetViewport().GetStretchTransform() * GetGlobalTransformWithCanvas();
        var pixels = new Rect2(transform * room.Position, transform.BasisXform(room.Size));
        var centre = room.GetCenter();
        var count = Mathf.CeilToInt(sample.Divisions);
        var picked = TryPickArmyStack(centre, out var units, false) && units.Count > 0 &&
            units.All(a => a.NationId == nation) && Mathf.CeilToInt(units.Sum(a => a.Divisions)) == count &&
            TryPickArmyStack(centre + Vector2.Right * (room.Size.X * .47f), out var edge, false) &&
            edge.Count == units.Count && !TryHitSurfaceArmyCard(sample.Host,
                centre + Vector2.Right * (room.Size.X * .53f), out _);
        // Touch phones deliberately suppress the passive mouse popup. Its hit
        // geometry must still yield the correct stack for a mouse on a hybrid.
        var popup = _GetTooltip(centre);
        var hover = false;
        if (_campaign.TryEnterRead(0, true))
        {
            try
            {
                var name = _campaign.NationById(nation).DisplayName;
                hover = BuildHoverTooltip(centre).Contains(name, StringComparison.Ordinal) &&
                    (Platform.PlatformProfile.Current?.IsMobile == true ? popup.Length == 0 : popup.Length > 0);
            }
            finally { _campaign.ExitRead(); }
        }
        return (_touchCards.Count, _touchArmySources.Count, _armyStacks.Count, pixels, count, overlaps, suppressed, visible,
            picked, hover);
    }
}
