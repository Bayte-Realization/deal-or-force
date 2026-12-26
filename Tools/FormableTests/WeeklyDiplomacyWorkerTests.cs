using System;
using DealOrForce.Simulation;

internal static class WeeklyDiplomacyWorkerTests
{
    private static void CheckPortOccupation()
    {
        // Two single-pixel islands, both inside the same sea neighbourhood.
        const int width = 720, height = 360, a = 180 * width + 200, b = a + 10;
        var cells = new ushort[width * height];
        cells[a] = 1;
        cells[b] = 2;
        var owners = new ushort[] { 0, 1, 2 };
        var map = (ProvinceTopology)Activator.CreateInstance(typeof(ProvinceTopology),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            null, new object[] { cells, new ushort[] { 0, 1, 2 }, owners, new[] { 0, a, b },
                new int[][] { Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>() }, width, height }, null);
        var c = new Campaign(504);
        foreach (int flag in new[] { 1, 2, 5100 })
            c.AddNation(new Nation { Tag = $"P{flag}", MapIndex = flag, Population = 10000 });
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap))!.SetValue(c, map);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController))!.SetValue(c, owners.Clone());
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceOccupation))!.SetValue(c, new float[3]);

        int ownership = c.OwnershipRevision;
        var before = AiStatecraft.AcquireDiplomaticLod(c);
        if (!before.SeaZoneNeighbors.SetEquals(new long[] { 1 }))
            throw new Exception("Missing initial island neighbours");
        c.SetProvinceController(1, 5100);
        var occupied = AiStatecraft.AcquireDiplomaticLod(c);
        if (!occupied.SeaZoneNeighbors.SetEquals(new[] { (1L << 32) | 2 }) ||
            !before.SeaZoneNeighbors.SetEquals(new long[] { 1 }) || c.OwnershipRevision != ownership)
            throw new Exception("Port occupation must move the sea pair without changing the old snapshot or owner");
        c.SetProvinceController(1, 5200);
        if (AiStatecraft.AcquireDiplomaticLod(c).SeaZoneNeighbors.Count != 0)
            throw new Exception("Unknown controller borrowed the first country's ports");
        c.SetProvinceController(1, 1);
        if (!AiStatecraft.AcquireDiplomaticLod(c).SeaZoneNeighbors.SetEquals(before.SeaZoneNeighbors))
            throw new Exception("Releasing an occupied port did not restore the original sea pair");
        Console.WriteLine("PASS diplomatic ports: occupation, sparse controller, release and retained snapshot");
    }

    private static void CheckRepeatedReasons()
    {
        var c = new Campaign(927);
        c.Defines.AiDiplomacyLodMode = "full";
        var a = c.AddNation(new Nation { Tag = "WT1", Population = 10_000, MapIndex = 1, AssessedDay = 0 });
        var b = c.AddNation(new Nation { Tag = "WT2", Population = 10_000, MapIndex = 2,
            AssessedDay = 0, AssessedStrength = 4f });
        var bond = CampaignDiplomacy.Get(c, 0, 1);
        var first = new OpinionReason { Id = "SHARED_BORDER", Scale = .25f };
        var later = new OpinionReason { Id = "shared_border", Scale = .75f };
        bond.Reasons.Add(first);
        bond.Reasons.Add(later);
        bool Review() => AiStatecraft.ReviewWeeklyPair(c, a, b, true, 50f, false, out _);
        if (!Review() || first.Scale != 1f || later.Scale != .75f)
            throw new Exception("Commit must refresh the first standing reason in save order");
        if (Review()) throw new Exception("Duplicate standing reason changed the weekly precheck");
        first.Scale = .5f;
        if (!Review() || first.Scale != 1f || later.Scale != .75f)
            throw new Exception("An edit to the first duplicate was missed by the weekly scan");
        Console.WriteLine("PASS first weekly reason survives duplicates in save order");
    }

    private static void CheckDefenceReplacement()
    {
        var c = new Campaign(581);
        for (int i = 0; i < 3; i++)
            c.AddNation(new Nation { Tag = $"P{i}", MapIndex = i + 1, Population = 10_000 });
        var pact = InternationalOrganizations.Seed(c, "Test pact", "collective_defence", new[] { 0, 1 });
        if (pact is null) throw new Exception("Missing defence pact fixture");
        var before = AiStatecraft.AcquireDiplomaticLod(c);
        if (!before.DefencePartners.Contains(1L)) throw new Exception("Missing original defence partner");

        // Two membership edits can leave the same count and cohesion. The
        // live partner list and the next worker snapshot must agree.
        pact.Members[1] = 2;
        InternationalOrganizations.InvalidateDefencePartners();
        c.MarkStrategicChange();
        var live = InternationalOrganizations.DefencePartners(c, 0);
        var after = AiStatecraft.AcquireDiplomaticLod(c);
        if (live.Count != 1 || live[0] != 2 || !after.DefencePartners.Contains(2L) ||
            after.DefencePartners.Contains(1L) || !before.DefencePartners.Contains(1L) ||
            before.DefencePartners.Contains(2L))
            throw new Exception("Same-size member replacement left stale or mutated defence partners");
        Console.WriteLine("PASS defence partners after same-size replacement and retained snapshot");
    }

    [TestSuite("--weekly-diplomacy-worker-only", IncludeInDefaultRun = false,
        Description = "Worker scheduling vs live diplomacy, including delegated cadence and dirty pairs.")]
    public static void Run()
    {
        var c = new Campaign(72401);
        Nation Add(int i, bool major) => c.AddNation(new Nation
        {
            Tag = $"A{i}", Name = $"Country{i}", MapIndex = i + 1,
            Population = major ? 50_000_000 : 300_000, Gdp = major ? 2000f : 5f,
            Stability = .75f, Ideology = "liberalism", Region = $"area{i}",
            AssessedDay = 0, AssessedStrength = 4f
        });
        for (var i = 0; i < 12; i++) Add(i, true);
        var actor = Add(12, false);
        var peers = new[] { Add(13, false), Add(14, false), Add(15, false), Add(16, false) };
        foreach (var other in peers)
            CampaignDiplomacy.Get(c, actor.Id, other.Id).Opinion = 22f;

        var cases = 0;
        var deferred = 0;
        var dirty = 0;
        var day = typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!;
        foreach (var mode in new[] { "world", "balanced", "player_focus", "full" })
        foreach (var days in new[] { 1, 7, 11, 14 })
        foreach (var planning in new[] { false, true })
        foreach (var week in new[] { 0, 1, 2, 3 })
        {
            c.Defines.AiDiplomacyLodMode = mode;
            c.Defines.AiCalmCadenceDays = days;
            actor.WarPlanTargetId = planning ? peers[0].Id : -1;
            day.SetValue(c, week * 7 * 24L);
            var fingerprint = CampaignFingerprint.Of(c);
            var rng = c.Random.State;
            var lod = mode == "full" ? null : AiStatecraft.AcquireDiplomaticLod(c);
            var cadence = lod is null ? 1 : AiStatecraft.BackgroundCadenceWeeks(c, actor, lod);
            var expected = mode == "full" || planning || days <= 1 ? 1 : Math.Max(14, days * 2) / 7;
            if (cadence != expected) throw new Exception($"Cadence mismatch {mode}/{days}/{planning}");

            foreach (var other in peers)
            foreach (var borders in new[] { false, true })
            {
                var bond = CampaignDiplomacy.Peek(c, actor.Id, other.Id);
                var due = AiStatecraft.IsPairDueThisCycle(c, actor, other, bond, true, borders, true, lod);
                var worker = AiStatecraft.PrecheckWeeklyPair(c, null, actor, other, borders, 50f,
                    false, false, 0, lod, cadence);
                if (worker.Unchanged == due || worker.SkipFriendly == due ||
                    !ReferenceEquals(worker.Peeked, bond) || !worker.Awake || (borders && !due))
                    throw new Exception($"Worker mismatch {mode}/{days}/{planning}/{week}/{other.Id}/{borders}");
                cases++;
                if (!due)
                {
                    deferred++;
                    bond.TradeAgreement = true;
                    if (AiStatecraft.SkipUnchangedFriendly(c, actor, other, borders))
                        throw new Exception("Live recheck ignored new agreement");
                    bond.TradeAgreement = false;
                    dirty++;
                }
            }
            if (CampaignFingerprint.Of(c) != fingerprint || c.Random.State != rng)
                throw new Exception("Worker evaluation changed campaign or RNG");
        }
        if (deferred == 0) throw new Exception("No background pairs exercised");

        // Delegated players use a weekly outer schedule but retain the same
        // background rule as the live pair precheck in world mode.
        actor.IsHuman = true;
        actor.Delegated.Add(Delegation.Diplomacy);
        actor.WarPlanTargetId = -1;
        c.Defines.AiDiplomacyLodMode = "world";
        c.Defines.AiCalmCadenceDays = 7;
        var delegated = AiStatecraft.AcquireDiplomaticLod(c);
        if (!Delegation.Holds(actor, Delegation.Diplomacy) ||
            AiStatecraft.BackgroundCadenceWeeks(c, actor, delegated) != 2)
            throw new Exception("Delegated country lost its pair cadence");
        actor.IsHuman = false;
        actor.Delegated.Remove(Delegation.Diplomacy);

        // A stamped pair is due but unchanged. Exercise the fused friendly check.
        c.Defines.AiDiplomacyLodMode = "full";
        c.Defines.AiFriendshipThreshold = -100f;
        actor.WarPlanTargetId = -1;
        day.SetValue(c, 0L);
        var friend = peers[0];
        var memory = new AiStatecraft.WeeklyScanMemory();
        var initial = AiStatecraft.PrecheckWeeklyPair(c, memory, actor, friend, false, 50f, false);
        AiStatecraft.CommitWeeklyPair(c, memory, actor, friend, 50f, false, initial, out _);
        AiStatecraft.ReviewWeeklyPair(c, actor, friend, false, 50f, false, out _);
        var pre = AiStatecraft.PrecheckWeeklyPair(c, memory, actor, friend, false, 50f, false,
            c.FeatureEnabled("intelligence"), AiStatecraft.ComputeStandingMultiMask(), null, 1);
        if (!pre.Unchanged || pre.SkipFriendly != AiStatecraft.SkipUnchangedFriendly(c, actor, friend, false))
            throw new Exception("Unchanged friendly mismatch");
        CheckPortOccupation();
        CheckDefenceReplacement();
        CheckRepeatedReasons();
        Console.WriteLine($"PASS weekly worker {cases} pairs, {deferred} deferred, {dirty} live rechecks, stamped friendly");
    }
}
