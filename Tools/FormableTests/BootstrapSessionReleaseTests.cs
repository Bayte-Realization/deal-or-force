using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation;

internal static class BootstrapSessionReleaseTests
{
    [TestSuite("--map-release-only", Order = 3272, IncludeInDefaultRun = false,
        Description = "A closed map and raster can die while published harbour data stays readable.")]
    public static void MapRelease()
    {
        CheckAndroidMenuReturn();
        WorkshopMapReleaseTests.Run();
        var old = OpenTwoMaps();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        if (old.Map.IsAlive || old.Raster.IsAlive || old.Links.IsAlive)
            throw new InvalidOperationException($"Map retained after exit: topology={old.Map.IsAlive}, raster={old.Raster.IsAlive}, links={old.Links.IsAlive}");
        Console.WriteLine("PASS closed map, cell raster and sea graph collected");
        if (!ReferenceEquals(old.Read(), old.Ports))
            throw new InvalidOperationException("Published harbour table lost after map collection");
        Console.WriteLine("PASS previously published harbour data remains readable");
    }

    private static void CheckAndroidMenuReturn()
    {
        var normal = new DealOrForce.Platform.AndroidMenuMemory(12, 5000);
        if (normal.TryConsume(true, 12, 5399) || !normal.Pending ||
            !normal.TryConsume(true, 12, 5400) || normal.Pending || normal.TryConsume(true, 12, 6400))
            throw new InvalidOperationException("The menu must request at most one collection after settling.");

        var quickStart = new DealOrForce.Platform.AndroidMenuMemory(12, 5000);
        if (quickStart.TryConsume(false, 12, 5050) || quickStart.Pending || quickStart.TryConsume(true, 12, 5500))
            throw new InvalidOperationException("Starting a new campaign must cancel the menu collection.");

        var collected = new DealOrForce.Platform.AndroidMenuMemory(12, 5000);
        if (collected.TryConsume(true, 13, 5600) || collected.Pending || collected.TryConsume(true, 12, 5700))
            throw new InvalidOperationException("A full collection during the transition must consume the request.");
        Console.WriteLine("PASS Android menu requests once, skips a quick start and a completed full collection");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Map, WeakReference Raster, WeakReference Links,
        Func<SeaLanes.HarbourTable> Read, SeaLanes.HarbourTable Ports) OpenTwoMaps()
    {
        var campaign = ExclaveSupplyTests.Rack();
        var map = campaign.ProvinceMap;
        var cities = CityCatalog.ProvincesOf(map);
        if (!ReferenceEquals(cities, CityCatalog.ProvincesOf(map)) ||
            ReferenceEquals(cities, CityCatalog.ProvincesOf(map.CloneForOverrides())))
            throw new InvalidOperationException("City cache must distinguish two maps sharing a raster");
        _ = CityCatalog.ProvincesOf(map);
        Console.WriteLine("PASS city cache reuses the active map and distinguishes its clone");

        // Warm both the peace graph and the per-thread coastal index on the island fixture.
        _ = PeaceShape.CanAnchor(campaign, campaign.Nations[0], 1002);
        var ground = LongRangeMovement.GroundOf(campaign, 0);
        var type = new SupportTypeDefinition("probe", "Probe", SupportKind.Ground, "", 1, 0, 0, 0, 0, 0, 0, 1, 1)
            { Movement = SupportMoveMode.Land };
        _ = LongRangeMovement.Plan(ground, type, 1, 2, new(), new(), out _);
        var ports = SeaLanes.Harbours(map);
        var peer = ExclaveSupplyTests.Rack().ProvinceMap;
        var peerPorts = SeaLanes.Harbours(peer);
        SeaLanes.ReleaseFor(map);
        if (!ReferenceEquals(peerPorts, SeaLanes.PublishedHarbours(peer)?.Invoke()))
            throw new InvalidOperationException("Closing a different map unpublished the active harbour table");
        Console.WriteLine("PASS closing a different map leaves the active sea untouched");

        if (!ReferenceEquals(ports, SeaLanes.Harbours(map)))
            throw new InvalidOperationException("Lost the first map's sea on a switch");
        SeaLanes.ReleaseFor(map);
        if (SeaLanes.PublishedHarbours(map) is not null || !ReferenceEquals(ports, SeaLanes.Harbours(map)))
            throw new InvalidOperationException("A still-live map must recover its sea without a rebuild");
        Console.WriteLine("PASS a live owner can reuse the same harbour table after detachment");
        var read = SeaLanes.PublishedHarbours(map) ?? throw new InvalidOperationException("Missing harbour fixture");
        var links = CheckDetachedLinks(map);
        if (ports.Province.Length == 0 || SeaLanes.HarbourBasin(map, ports.Province[0]) != ports.Basin[0])
            throw new InvalidOperationException("Harbour basin changed on reattachment");
        SeaLanes.ReleaseFor(map);
        return (new WeakReference(map), new WeakReference(map.CellToProvince), links, read, ports);
    }

    private static WeakReference CheckDetachedLinks(ProvinceTopology map)
    {
        // The published port reader deliberately keeps some harbour data, but
        // it must not keep the route graph or depend on static scratch arrays.
        var field = typeof(SeaLanes).GetField("_links",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        var links = field?.GetValue(null) as int[] ?? throw new InvalidOperationException("Missing sea graph");
        var node = Enumerable.Range(0, SeaLanes.NodeCount(map)).First(n => SeaLanes.Links(map, n).Take(2).Count() == 2);
        var expected = SeaLanes.Links(map, node).ToArray();
        using var iterator = SeaLanes.Links(map, node).GetEnumerator();
        for (var i = 0; i < expected.Length; i++)
        {
            if (!iterator.MoveNext() || iterator.Current != expected[i])
                throw new InvalidOperationException("A suspended route iterator changed with the active sea");
            if (i == 0) SeaLanes.ReleaseFor(map);
        }
        if (iterator.MoveNext() || ReferenceEquals(links, field.GetValue(null)))
            throw new InvalidOperationException("The active sea still holds a detached graph");
        Console.WriteLine("PASS suspended link reader finishes on the original graph");
        return new WeakReference(links);
    }

    [TestSuite("--market-release-only", Order = 3273, IncludeInDefaultRun = true,
        Description = "Interleaved market weeks keep their own army totals and prices, then release the countries.")]
    public static void MarketRelease()
    {
        var before = Campaign.StageOverdueOverride;
        try
        {
            Campaign.StageOverdueOverride = static () => true;
            var nation = InterleavedMarkets();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (nation.IsAlive) throw new InvalidOperationException("Pricing retained a country on the worker thread");
            Console.WriteLine("PASS pricing releases the closed market's country");
        }
        finally { Campaign.StageOverdueOverride = before; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference InterleavedMarkets()
    {
        static Campaign OpenMarket(int divisions)
        {
            var c = ExclaveSupplyTests.Rack();
            c.Armies[0].Divisions = divisions;
            MarketSystem.Seed(c);
            c.RestoreRuntimeState(c.Date, c.Defines.EconomyTickDays, false, c.Random.State, 0,
                new[] { 0 }, 0, c.NextBattleId, c.MapRevision, c.InitialDeploymentCompleted,
                c.ProvinceController, c.ProvinceOccupation, c.ProvinceMap.ProvinceToNation, c.ProvinceMap.ProvinceToState);
            // A missed price batch must be observable even if production stays constant.
            foreach (var q in c.Nations[0].Market.Values) q.Satisfaction = .12345f;
            return c;
        }

        var control = OpenMarket(2);
        var other = OpenMarket(9);
        MarketSystem.Tick(control);
        MarketSystem.Tick(other);
        if (control.Nations[0].Market[Commodity.Arms].Demand == other.Nations[0].Market[Commodity.Arms].Demand)
            throw new InvalidOperationException("Fixture must distinguish the two armies' orders");

        var a = OpenMarket(2);
        var b = OpenMarket(9);
        using var first = MarketSystem.TickStages(a).GetEnumerator();
        using var second = MarketSystem.TickStages(b).GetEnumerator();
        if (!first.MoveNext() || !second.MoveNext())
            throw new InvalidOperationException("Expected both markets to pause after counting their armies");
        // Finish the first price batch, then run the peer to completion on this thread.
        while (a.TradeRoutesDay != a.ElapsedDays && first.MoveNext()) { }
        if (a.TradeRoutesDay != a.ElapsedDays || !a.Nations[0].Market.Values.Any(q => q.Satisfaction == .12345f) ||
            !a.Nations[0].Market.Values.Any(q => q.Satisfaction != .12345f))
            throw new InvalidOperationException("Expected a yield between price batches");
        while (second.MoveNext()) { }
        while (first.MoveNext()) { }
        foreach (var (actual, expected) in new[] { (a, control), (b, other) })
        {
            foreach (var n in expected.Nations)
                foreach (var (key, quote) in n.Market)
                {
                    var result = actual.Nations[n.Id].Market[key];
                    if (result.Demand != quote.Demand || result.Price != quote.Price || result.Satisfaction != quote.Satisfaction)
                        throw new InvalidOperationException($"Interleaved market changed {n.Tag} {key}");
                }
            if (CampaignFingerprint.Of(actual) != CampaignFingerprint.Of(expected) || actual.Random.State != expected.Random.State)
                throw new InvalidOperationException("Interleaved market changed the campaign or RNG");
        }
        Console.WriteLine("PASS two suspended markets agree with isolated weeks");
        return new WeakReference(b.Nations[0]);
    }

    [TestSuite("--bootstrap-release-only", Order = 3270, IncludeInDefaultRun = false,
        Description = "2024 bootstrap, map and save capture must release a campaign without UI.")]
    public static void Run()
    {
        try
        {
            foreach (var phase in new[] { "world", "map", "prepare" })
            {
                var old = Open(phase);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                if (old.IsAlive)
                    throw new InvalidOperationException("2024 retains the previous campaign after " + phase);
                Console.WriteLine("PASS 2024 campaign released after " + phase);
            }
        }
        finally { ScenarioHistory.UseBase(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Open(string phase)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 20260830);
        if (phase != "world")
        {
            if (!ScenarioWorldCheck.AttachMap(c, out _))
                throw new InvalidOperationException("2024 session release map");
            c.ConfigureSinglePlayer(c.NationByTag("RUS").Id);
        }
        if (phase == "prepare")
        {
            // Exercise the snapshot, never commit it or touch a user's slot.
            _ = SaveSystem.Prepare(Path.Combine(Path.GetTempPath(), "dof-release-" + Guid.NewGuid().ToString("N")),
                "probe", c, "");
        }
        return new WeakReference(c);
    }
}
