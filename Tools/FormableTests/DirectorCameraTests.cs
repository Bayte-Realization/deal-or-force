using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;
using DealOrForce.Simulation.Shell;

/// <summary>
/// The camera that chooses where to look: what it goes to, when it stays, how it gets there, and
/// that it never moves while a hand is on the map. And what it is told: that the world's own news
/// reaches it once, off the chronicle and off the map.
/// </summary>
static class DirectorCameraTests
{
    static void Check(bool ok, string note)
    { if (!ok) throw new Exception("director camera: " + note); Console.WriteLine("PASS director camera: " + note); }

    static string Repo => Path.GetFullPath(Path.Combine(GameDataLoader.DataFolder(), ".."));
    static string Source(string relative) => File.ReadAllText(Path.Combine(Repo, relative));

    [TestSuite("--director-camera-only", Order = 2811,
        Description = "The observer's director camera: choice of the next place, hold, hands, path, events, switch and caption")]
    public static void Run()
    {
        AttentionTable.ResetCatalog();
        InterfaceSkin.ResetCatalog();
        SettingsCatalog.ResetCatalog();
        Choice();
        Clock();
        Hands();
        Paths();
        News();
        Screen();
    }

    static readonly DirectorView Home = new(0f, 0f, 12f);

    static DirectorRules Rules() => new()
    {
        SizeFloor = 0.2f, FreshSeconds = 60f, DistanceCost = 0.5f, RevisitSeconds = 200f, PlaceDegrees = 6f, PlaceSeconds = 30f, PlaceCost = 0.8f,
        MinScore = 5f, InterruptRatio = 2f, MinHoldSeconds = 3f, HoldSeconds = 9f, HandsSeconds = 6f, GlideSecondsMin = 1f, GlideSecondsMax = 4f,
        GlideDegreesFull = 120f, GlideLift = 3f, MaxWaiting = 5,
        Weights = new Dictionary<string, float> { ["nuclear"] = 100f, ["war"] = 70f, ["founded"] = 40f, ["dust"] = 1f }
    };

    static DirectorEvent Event(string key, string kind = "war", float size = 1f, float latitude = 10f, float longitude = 10f) =>
        new(key, kind, size, 0, latitude, longitude, 7f, key);

    static float Score(DirectorEvent e, double known = 0, double shown = double.PositiveInfinity, double place = double.PositiveInfinity, DirectorView? view = null) =>
        DirectorCamera.Score(e, known, shown, place, view ?? Home, Rules());

    static void Choice()
    {
        Check(Score(Event("a", size: 1f)) > Score(Event("a", size: 0.2f)), "a war of great powers is worth more than a war of small ones");
        Check(Score(Event("a", "nuclear", 0.3f)) > 0f && Score(Event("a", "nuclear")) > Score(Event("a", "war")), "a nuclear strike is worth more than a war of the same size");
        Check(Score(Event("a"), known: 0) > Score(Event("a"), known: 30) && Score(Event("a"), known: 60) == 0f, "news ages, and then it is none");
        Check(Score(Event("a", latitude: 2f, longitude: 2f)) > Score(Event("a", latitude: 0f, longitude: 170f)), "of two alike the nearer is worth more");
        Check(Score(Event("a", latitude: 0f, longitude: 180f)) > 0f, "and the far side of the world is still worth something");
        Check(Score(Event("a"), shown: 0) == 0f && Score(Event("a"), shown: 100) < Score(Event("a"), shown: 200) && Score(Event("a"), shown: 200) == Score(Event("a")),
            "what was just shown is worth nothing, and comes back with time");
        Check(Score(Event("a"), place: 0) < Score(Event("a"), place: 20) && Score(Event("a"), place: 20) < Score(Event("a")), "so does the ground it stands on");
        Check(Score(Event("a", "no such kind")) == 0f, "a kind nobody weighed is worth nothing");

        var camera = new DirectorCamera { Rules = Rules() };
        camera.Offer(Event("small", size: 0.1f), 0);
        camera.Offer(Event("big", size: 1f, longitude: -20f), 0);
        camera.Offer(Event("bomb", "nuclear", 0.9f, longitude: 30f), 0);
        Check(camera.Tick(0, Home, false, false) is { Phase: DirectorPhase.Gliding, Subject.Key: "bomb" }, "it goes to the weightiest");
        var same = new DirectorCamera { Rules = Rules() };
        foreach (var key in new[] { "c", "b", "a" }) same.Offer(Event(key), 0);
        Check(same.Tick(0, Home, false, false).Subject.Key == "a", "a tie is settled by name, whatever the order of the news");
        var quiet = new DirectorCamera { Rules = Rules() };
        quiet.Offer(Event("dust", "dust"), 0);
        quiet.Offer(Event("nobody's", "no such kind"), 0);
        Check(quiet.Tick(0, Home, false, false) is { Move: false, Subject: null, Phase: DirectorPhase.Idle }, "what is worth less than the least is left alone, and the camera where it is");

        var full = new DirectorCamera { Rules = Rules() };
        for (var i = 0; i < 12; i++) full.Offer(Event("war " + i, size: i / 12f, longitude: i * 12f), 0);
        full.Offer(Event("war 11", size: 1f), 1);
        Check(full.WaitingCount == 5, "it keeps no more news than it may, and one event told twice is one");
        Check(full.Tick(1, Home, false, false).Subject.Key is "war 11" or "war 10" or "war 9", "and drops the least of it");
        full.Offer(new("nowhere", "war", 1f, 0, float.NaN, 0f, 7f, ""), 1);
        Check(full.WaitingCount == 5, "an event that is nowhere is not a place");
    }

    static void Clock()
    {
        var camera = new DirectorCamera { Rules = Rules() };
        camera.Offer(Event("first", longitude: 30f), 0);
        var start = camera.Tick(0, Home, false, false);
        Check(start.Move && start.View == Home, "a glide begins where the camera is");
        var view = Home;
        double now = 0;
        DirectorFrame frame = start;
        for (; now < 5 && frame.Phase == DirectorPhase.Gliding; now += 1 / 30.0)
        {
            frame = camera.Tick(now, view, false, false);
            if (frame.Move) view = frame.View;
        }
        Check(frame.Phase == DirectorPhase.Holding && MathF.Abs(view.Longitude - 30f) < 0.01f && MathF.Abs(view.Distance - 7f) < 0.01f, $"and ends on the place ({view})");
        var arrived = now;
        frame = camera.Tick(arrived + 5, view, false, false);
        Check(frame is { Move: false, Phase: DirectorPhase.Holding, Subject.Key: "first" }, "it holds there, still, and the caption stays");
        camera.Offer(Event("second", "founded", longitude: -40f), arrived + 5);
        Check(camera.Tick(arrived + 6, view, false, false).Subject.Key == "first", "lesser news waits for the hold to end");
        Check(camera.Tick(arrived + 10, view, false, false) is { Subject.Key: "second", Phase: DirectorPhase.Gliding }, "and is gone to after it");
        camera.Offer(Event("bomb", "nuclear", longitude: 120f), arrived + 10);
        Check(camera.Tick(arrived + 10.2, view, false, false).Subject.Key == "second", "a glide under way is not turned aside");
        view = new(10f, -40f, 7f);
        now = arrived + 20;
        var other = new DirectorCamera { Rules = Rules() };
        other.Offer(Event("minor", "founded", longitude: 5f, latitude: 0f), 0);
        other.Tick(0, Home, false, false);
        other.Tick(4.1, Home, false, false);
        other.Offer(Event("bomb", "nuclear", longitude: 20f), 4.1);
        Check(other.Tick(5, Home, false, false).Subject.Key == "minor", "even a nuclear strike waits for the first seconds of a hold");
        Check(other.Tick(8, Home, false, false).Subject.Key == "bomb", "and then takes the camera from a lesser place");
        var after = new DirectorCamera { Rules = Rules() };
        after.Offer(Event("only"), 0);
        after.Tick(0, Home, false, false);
        after.Tick(5, Home, false, false);
        Check(after.Tick(30, Home, false, false) is { Phase: DirectorPhase.Idle, Move: false, Subject: null }, "with nothing more it stays where it is and says nothing");
        Check(after.Tick(400, Home, false, false).Subject is null, "and does not come back to what it has shown");
        after.Reset();
        after.Offer(Event("only"), 500);
        Check(after.Tick(500, Home, false, false).Subject?.Key == "only", "until it is started afresh");
    }

    static void Hands()
    {
        var camera = new DirectorCamera { Rules = Rules() };
        camera.Offer(Event("war", longitude: 60f), 0);
        Check(camera.Tick(0, Home, false, false).Move, "a glide is under way");
        camera.Hands(0.5);
        for (var now = 0.5; now < 6.5; now += 0.25)
            Check(camera.Tick(now, Home, false, false) is { Move: false, Subject: null, Phase: DirectorPhase.Idle }, $"a hand on the map stops it at once, and it is still at {now:0.00} s");
        camera.Offer(Event("later", longitude: 20f), 6);
        Check(camera.Tick(6.6, Home, false, false).Subject?.Key == "later", "some seconds after the last touch it goes on");
        var moved = false;
        for (var now = 7.0; now < 20; now += 0.1) { camera.Hands(now); moved |= camera.Tick(now, Home, false, false).Move; }
        Check(!moved, "a hand that stays keeps it still as long as it stays");
        var old = new DirectorCamera { Rules = Rules() };
        old.Hands(-100);
        old.Offer(Event("war"), 0);
        Check(old.Tick(0, Home, false, false).Move, "a touch long ago keeps nobody waiting");
        Check(!old.HandsOn(0) && camera.HandsOn(20), "and it can say whose the camera is");

        var covered = new DirectorCamera { Rules = Rules() };
        covered.Offer(Event("war"), 0);
        Check(!covered.Tick(0, Home, false, true).Move && covered.Tick(1, Home, false, false).Move, "with a window over the map it waits, and goes when the window is closed");
        Check(!covered.Tick(1.5, Home, false, true).Move && covered.Tick(1.6, Home, false, false).Subject is null, "a window that opens stops a glide, which is not begun again");
    }

    static void Paths()
    {
        var rules = Rules();
        var views = new[]
        {
            (From: new DirectorView(10f, 20f, 8f), To: new DirectorView(50f, 100f, 6f)), (From: new DirectorView(0f, 170f, 12f), To: new DirectorView(5f, -170f, 7f)),
            (From: new DirectorView(-60f, 0f, 9f), To: new DirectorView(60f, 179f, 9f)), (From: new DirectorView(80f, -90f, 7f), To: new DirectorView(80f, 90f, 7f)),
            (From: new DirectorView(12f, 34f, 7f), To: new DirectorView(12f, 34f, 7f)), (From: new DirectorView(0f, 0f, 7f), To: new DirectorView(0f, 180f, 7f))
        };
        foreach (var (from, to) in views)
            foreach (var flat in new[] { false, true })
            {
                var path = new DirectorPath(from, to, flat, rules);
                Check(path.Seconds is >= 1f and <= 4f, $"a glide takes its seconds ({path.Seconds:0.0} s over {path.Degrees:0} degrees)");
                var first = path.At(0f);
                Check(DirectorView.Degrees(first.Latitude, first.Longitude, from.Latitude, from.Longitude) < 0.1f && MathF.Abs(first.Distance - from.Distance) < 1e-3f, "it starts where the camera is");
                Check(path.At(path.Seconds) == to && path.At(path.Seconds + 5f) == to, "it ends on the place and stays on it");
                var last = first;
                float longest = 0f, total = 0f;
                var onTheMap = true;
                for (var i = 1; i <= 200; i++)
                {
                    var at = path.At(path.Seconds * i / 200f);
                    onTheMap &= float.IsFinite(at.Latitude) && float.IsFinite(at.Longitude) && MathF.Abs(at.Latitude) <= 90.01f && MathF.Abs(at.Longitude) <= 180.01f && at.Distance > 0f;
                    var step = DirectorView.Degrees(last.Latitude, last.Longitude, at.Latitude, at.Longitude);
                    longest = MathF.Max(longest, step);
                    total += step;
                    last = at;
                }
                Check(onTheMap, "every step of it is on the map");
                if (flat) Check(total <= 360f + 1f, "on the flat map it goes the shorter way round");
                else Check(total <= path.Degrees + 1f, $"on the globe it goes the shortest way ({total:0.0} of {path.Degrees:0.0} degrees)");
                Check(longest <= MathF.Max(0.2f, total / 200f * 2.4f), "evenly, with no jump in it");
            }
        var over = new DirectorPath(new(0f, 170f, 8f), new(0f, -170f, 8f), true, rules);
        Check(MathF.Abs(MathF.Abs(over.At(over.Seconds * 0.5f).Longitude) - 180f) < 0.5f, "the flat map's way crosses the date line where that is nearer");
        var far = new DirectorPath(new(0f, 0f, 8f), new(0f, 120f, 8f), false, rules);
        var near = new DirectorPath(new(0f, 0f, 8f), new(0f, 3f, 8f), false, rules);
        Check(far.At(far.Seconds * 0.5f).Distance > 10f && near.At(near.Seconds * 0.5f).Distance < 8.2f, "a long way rises in the middle and a short one does not");
        Check(far.Seconds > near.Seconds, "and takes longer");
        Check(MathF.Abs(DirectorView.Degrees(0f, 0f, 0f, 90f) - 90f) < 0.01f && MathF.Abs(DirectorView.Degrees(90f, 0f, -90f, 50f) - 180f) < 0.05f, "angles are angles");
    }

    static void News()
    {
        var c = new Campaign(20261203) { ScenarioId = "director_fixture" };
        Nation Add(string tag, string name, int index, float latitude, float longitude, float gdp)
        {
            var n = c.AddNation(new Nation { Tag = tag, Name = name, MapIndex = index, Population = 4_000_000, Gdp = gdp, Stability = .6f });
            n.CapitalLatitude = latitude;
            n.CapitalLongitude = longitude;
            return n;
        }
        var red = Add("DCR", "Red", 601, 40f, 10f, 400);
        var blue = Add("DCB", "Blue", 602, 45f, 15f, 80);
        var far = Add("DCF", "Far", 603, -30f, -60f, 80);
        const int width = 48, height = 16;
        var regionOf = new ushort[width * height];
        var ownerOf = new ushort[width * height];
        for (var y = 4; y < 12; y++)
            for (var x = 4; x < 40; x++)
            {
                var column = (x - 4) / 6;
                regionOf[y * width + x] = (ushort)(5001 + column);
                ownerOf[y * width + x] = (ushort)(column < 2 ? 601 : column < 4 ? 602 : 603);
            }
        for (var i = 0; i < 6; i++)
            c.States.Add(new ScenarioState { Id = "dc_" + i, Name = "Region " + i, MapIndex = 5001 + i, NationMapIndex = i < 2 ? 601 : i < 4 ? 602 : 603,
                NationId = i < 2 ? "DCR" : i < 4 ? "DCB" : "DCF", Population = 500_000 });
        c.AttachProvinceTopology(ProvinceTopology.Build(regionOf, ownerOf, width, height, _ => false));
        c.SetPlayer(-1);
        c.ObserverMode = true;
        c.Wars.Clear();
        int Of(int column) => c.ProvinceMap.ProvincesOfState(5001 + column)[0];
        red.CapitalProvinceId = Of(0); blue.CapitalProvinceId = Of(3); far.CapitalProvinceId = Of(5);
        (red.CapitalLatitude, red.CapitalLongitude) = (40f, 10f);
        (blue.CapitalLatitude, blue.CapitalLongitude) = (45f, 15f);
        (far.CapitalLatitude, far.CapitalLongitude) = (-30f, -60f);

        var watch = new WorldEventWatch();
        Check(watch.Due(c) && watch.Fresh(c).Count == 0, "a world met at peace has no news: its countries and capitals are as they were found");
        Check(!watch.Due(c) && watch.Fresh(c).Count == 0, "and asked again at once it has none either");
        c.Chronicle.Record(c, "war_started", red.Id, blue.Id);
        c.Chronicle.Record(c, "law_enacted", red.Id);
        c.Chronicle.Record(c, "war_started", red.Id, blue.Id, isPublic: false);
        Check(watch.Due(c), "a line in the chronicle is worth asking about");
        var news = watch.Fresh(c);
        Check(news.Count == 1 && news[0].Kind == "war" && MathF.Abs(news[0].Latitude - 42.5f) < 0.01f && MathF.Abs(news[0].Longitude - 12.5f) < 0.01f,
            "a war between neighbours is looked at between their capitals; a law and a secret are not looked at");
        Check(news[0].Size > 0f && news[0].Distance is > 4f and < 14f && news[0].Title.Length > 0, "it has a size, a distance and a sentence");
        c.Chronicle.Record(c, "war_started", red.Id, far.Id);
        var away = watch.Fresh(c).Single();
        Check(away.Latitude == -30f && away.Longitude == -60f, "a war across the world is looked at where the blow falls");
        c.Chronicle.Record(c, "nuclear_strike", red.Id, far.Id, "", "Region 2");
        var strike = watch.Fresh(c).Single();
        var fell = Movements.CentreOf(c, c.States[2]);
        Check(strike.Kind == "nuclear" && strike.Latitude == fell.Latitude && strike.Longitude == fell.Longitude, "a nuclear strike is looked at in the region it fell on");
        c.Chronicle.Record(c, "nuclear_strike", red.Id, far.Id, "", "a region nobody knows");
        Check(watch.Fresh(c).All(e => e.Latitude == -30f && e.Longitude == -60f), "or over the country struck, never over the one that struck");
        var late = new WorldEventWatch();
        Check(late.Fresh(c).Count(e => e.Kind == "war") == 2, "a watcher who has just sat down is told the last weeks");

        var war = new StrategicWar { Id = 1, Name = "w", AttackerId = red.Id, DefenderId = blue.Id, StartedDay = 0 };
        c.Wars.Add(war);
        NextDay(c);
        Check(watch.Fresh(c).Count == 0, "a day with nothing in it has no news");
        foreach (var province in c.ProvinceMap.ProvincesOfState(5004)) c.ProvinceController[province] = 601;
        NextDay(c);
        var fall = watch.Fresh(c);
        Check(fall.Count == 1 && fall[0].Kind == "capital" && fall[0].Latitude == 45f, "a capital that falls is news, off the map itself: " + string.Join(", ", fall.Select(e => e.Kind)));
        Check(fall[0].Title.Contains("Blue") && fall[0].Title.Contains("Red"), "and says whose and to whom: " + fall[0].Title);
        NextDay(c);
        Check(watch.Fresh(c).Count == 0, "but only once");
        var loaded = new WorldEventWatch();
        Check(loaded.Fresh(c).All(e => e.Kind != "capital"), "a capital that had fallen before the watcher came is not");

        Check(c.HasOwnedLand(far), "Far stands");
        foreach (var column in new[] { 4, 5 })
            foreach (var province in c.ProvinceMap.ProvincesOfState(5001 + column).ToArray())
                c.ProvinceMap.ProvinceToNation[province] = 601;
        BumpOwnership(c);
        NextDay(c);
        var gone = watch.Fresh(c);
        Check(gone.Any(e => e.Kind == "gone" && e.Key == "gone:" + far.Id && e.Latitude == -30f), "a country with no land left is news where its capital stood");
        foreach (var province in c.ProvinceMap.ProvincesOfState(5006).ToArray()) c.ProvinceMap.ProvinceToNation[province] = 603;
        BumpOwnership(c);
        NextDay(c);
        Check(watch.Fresh(c).Any(e => e.Kind == "founded" && e.Key == "founded:" + far.Id), "and one that appears on the map is too");
        var still = CampaignFingerprint.Of(c);
        new WorldEventWatch().Fresh(c);
        Check(CampaignFingerprint.Of(c) == still, "watching leaves the fingerprint alone");

        Check(WorldPlaces.TryOf(c, red.Id, -1, "coup", out var lat, out var lon) && lat == 40f && lon == 10f, "what concerns one country stands at its capital");
        Check(!WorldPlaces.TryOf(c, -1, -1, "coup", out _, out _) && !WorldPlaces.TryOf(null, 0, 1, "coup", out _, out _), "and what concerns nobody stands nowhere");
        var weights = AttentionTable.Numbers("director_weights");
        Check(AttentionTable.Words("director_events").Values.All(weights.ContainsKey) && new[] { "capital", "gone", "founded" }.All(weights.ContainsKey), "every kind of event has a weight");
    }

    static void NextDay(Campaign c) => typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!
        .GetSetMethod(true)!.Invoke(c, new object[] { (c.ElapsedDays + 1L) * 24L });

    static void BumpOwnership(Campaign c)
    {
        var revision = typeof(Campaign).GetProperty("OwnershipRevision", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!;
        revision.GetSetMethod(true)!.Invoke(c, new object[] { (int)revision.GetValue(c)! + 1 });
    }

    static void Screen()
    {
        Check(SettingsCatalog.Of("director_camera") is { Default: false } && SettingsCatalog.Of("director_hold_seconds") is not null, "the director has its switch and its seconds in the settings, and is off until asked for");
        var key = HotkeyCatalog.Find("toggle_director_camera");
        Check(key is { PhysicalKey: "F", Ctrl: false, Shift: false, Alt: false }, "it has a key of its own");
        Check(HotkeyCatalog.FindCollisions().Count == 0, "which nothing else answers to");
        var rules = DirectorRules.FromTable(9f);
        Check(rules.HoldSeconds == 9f && rules.HandsSeconds >= 3f && rules.Weights.Count >= 10, "the game's own numbers are read");
        Check(DirectorRules.FromTable(0f).HoldSeconds >= 2f && DirectorRules.FromTable(9999f).HoldSeconds <= 120f, "and a hold that is none is given a least one");

        var ui = Source("Scripts/ui/DirectorCameraUI.cs");
        Check(ui.Contains("_globe.HandOnMap") && ui.Contains("_globe.LastHandMsec") && ui.Contains("DirectorFocusOn("), "the hand on the map is asked every frame, and the camera moved by the globe's focus");
        Check(ui.Contains("DirectorWatching =>") && ui.Contains("IsAnyShellModalOpen()") && ui.Contains("ShowcasePan"), "it is a watcher's, stands still behind a window, and gives way to the other cameras");
        var camera = Source("Scripts/gfx/GlobePresentation.Camera.cs");
        Check(camera.Contains("if (!_directorFocusing) NoteHand();") && camera.Contains("if (keyOrEdgeMoved) NoteHand();"), "keys and every other focus count as a hand");
        Check(Source("Scripts/gfx/GlobePresentation.Input.cs").Contains("InputEventMouseButton or InputEventScreenTouch or InputEventScreenDrag or InputEventGesture) NoteHand();"),
            "so do a press, a wheel, a finger and a pinch");
        var bar = Source("Scripts/ui/Shell/ShellMapBarDirector.cs");
        Check(bar.Contains("_showcasePanMedallion.Button.Visible = !observing;") && bar.Contains("_directorMedallion.Button.Visible = observing;"),
            "the bar keeps its eight medallions: a watcher's has the director in place of the turning Earth");
        Check(bar.Contains("touch ? 44 : 30"), "the chip in the panel is finger-sized on a phone");
        foreach (var file in new[] { "ShellMapBarDirector.cs", "ShellDirectorCaptionView.cs", "ShellAlertColumnMatters.cs" })
            Check(File.Exists(System.IO.Path.Combine(Repo, "Scripts", "ui", "Shell", file + ".uid")), file + " has its uid");

        foreach (var (w, h, touch) in new[] { (1920f, 1080f, false), (1280f, 720f, false), (1280f, 720f, true), (1600f, 720f, true), (2400f, 1080f, true) })
            foreach (var war in new[] { false, true })
            {
                var p = ShellLayout.ForViewport(w, h, war, touch);
                var caption = ShellLayout.DirectorCaptionRect(p);
                var named = new[] { p.AlertColumn with { H = 160f }, p.MapBar, p.DatePlate, p.LeftPanel, p.Strip, p.NewsCard, p.LeftRail, ShellLayout.MinimapRect(p) };
                Check(caption.X >= 0f && caption.Right <= w && caption.Y >= 0f && caption.Bottom <= h && caption.W >= 240f, $"the caption is on the screen at {w:0}x{h:0}");
                Check(named.All(r => !r.Intersects(caption)), $"and over nothing else of it at {w:0}x{h:0} touch={touch}");
            }
        Check(Source("Scripts/ui/Shell/ShellDirectorCaptionView.cs").Contains("MouseFilter = Control.MouseFilterEnum.Ignore"), "the caption catches no click: the map under it stays the map");
    }
}
