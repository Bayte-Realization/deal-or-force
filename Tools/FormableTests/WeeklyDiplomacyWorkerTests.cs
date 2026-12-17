using System;
using DealOrForce.Simulation;

internal static class WeeklyDiplomacyWorkerTests
{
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
        Console.WriteLine($"PASS weekly worker {cases} pairs, {deferred} deferred, {dirty} live rechecks, stamped friendly");
    }
}
