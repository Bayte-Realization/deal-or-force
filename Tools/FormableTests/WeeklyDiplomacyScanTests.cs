using System;
using DealOrForce.Simulation;

/// <summary>
/// The weekly diplomacy pass remembers a pair by its border, opinion and stance.
/// An unchanged pair is not walked again. A pair that has never been walked is.
/// A second campaign does not read the first campaign's memory.
/// </summary>
static class WeeklyDiplomacyScanTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("weekly diplomacy scan: " + label);
        Console.WriteLine("PASS weekly diplomacy scan: " + label);
    }

    public static void Run()
    {
        ClaimTermsMatchSeparateScans();
        StandingGrantSurvivesReload();
        var identity = false;
        var first = World(out var left, out var right);
        identity = first.FeatureEnabled("state_identity");
        Check(first.NationById(0) == left && first.NationById(1) == right, "nation id is the list index");
        Check(CampaignDiplomacy.Peek(first, 0, 1) is null, "the pair starts with no relation");

        var walked = AiStatecraft.ReviewWeeklyPair(first, left, right, false, 50f, identity, out var relation);
        Check(walked && AiStatecraft.WeeklyPairWalks(first) == 1 && relation is not null,
            "a pair that has never been walked is walked");
        Check(first.Relations.Count == 1, "the walk opens the relation it is about to write");
        var opinion = relation.Opinion;
        var stance = relation.Stance;
        Check(left.AssessedStrength == 4f && right.AssessedStrength == 4f && right.AssessedDay == 0,
            "the first walk does not refresh a current strength estimate");

        var again = AiStatecraft.ReviewWeeklyPair(first, left, right, false, 50f, identity, out var same);
        Check(!again && AiStatecraft.WeeklyPairWalks(first) == 1 && ReferenceEquals(same, relation),
            "a pair with no change is not walked again");
        Check(first.Relations.Count == 1 && same.Opinion == opinion && same.Stance == stance,
            "the skipped walk does not open a second relation or move the pair");
        Check(right.AssessedStrength == 4f && right.AssessedDay == 0,
            "the skipped walk does not refresh the strength estimate");

        var second = World(out var otherLeft, out var otherRight);
        var copied = CampaignDiplomacy.Get(second, otherLeft.Id, otherRight.Id);
        copied.Opinion = opinion;
        copied.Stance = stance;
        Check(!AiStatecraft.SameWeeklyPair(second, otherLeft.Id, otherRight.Id, false, opinion, stance),
            "two campaigns do not share the scan memory");
        var otherWalked = AiStatecraft.ReviewWeeklyPair(second, otherLeft, otherRight, false, 50f,
            second.FeatureEnabled("state_identity"), out _);
        Check(otherWalked && AiStatecraft.WeeklyPairWalks(second) == 1,
            "the other campaign walks its own pair");
        Check(AiStatecraft.WeeklyPairWalks(first) == 1,
            "the other campaign does not add a walk to the first");
        var firstAgain = AiStatecraft.ReviewWeeklyPair(first, left, right, false, 50f, identity, out _);
        Check(!firstAgain && AiStatecraft.WeeklyPairWalks(first) == 1,
            "the other campaign does not erase the first campaign's memory");

        relation.Opinion = opinion + 4f;
        var opinionMoved = AiStatecraft.ReviewWeeklyPair(first, left, right, false, 50f, identity, out relation);
        Check(opinionMoved && AiStatecraft.WeeklyPairWalks(first) == 2, "a moved opinion is walked");

        relation.Stance = relation.Stance == DiplomaticStance.Rival
            ? DiplomaticStance.Neutral
            : DiplomaticStance.Rival;
        var stanceMoved = AiStatecraft.ReviewWeeklyPair(first, left, right, false, 50f, identity, out _);
        Check(stanceMoved && AiStatecraft.WeeklyPairWalks(first) == 3, "a changed stance is walked");

        var bordered = AiStatecraft.ReviewWeeklyPair(first, left, right, true, 50f, identity, out _);
        Check(bordered && AiStatecraft.WeeklyPairWalks(first) == 4, "a gained border is walked");

        var probe = World(out var asking, out var asked);
        var before = probe.Relations.Count;
        AllianceSystem.Willingness(probe, asked, asking, refreshAssessment: false);
        Check(probe.Relations.Count == before && CampaignDiplomacy.Peek(probe, asked.Id, asking.Id) is null,
            "a willingness probe does not insert a relation");
    }

    static void StandingGrantSurvivesReload()
    {
        static void Day(Campaign c, int day) => c.RestoreRuntimeState(c.Date, day, true, c.Random.State,
            0, null, 0, 1, 0, true, null, null, null, null);
        static bool Review(Campaign c, out DiplomaticRelation r) =>
            AiStatecraft.ReviewWeeklyPair(c, c.Nations[0], c.Nations[1], false, 50f, false, out r);

        // TWN/E01 had permanent fear at 0.15. Only a loaded pair was walked again a week later.
        var live = new Campaign(1130310635);
        var left = live.AddNation(new Nation { Tag = "TWN", MapIndex = 11, Gdp = 400, Population = 8_000_000 });
        var right = live.AddNation(new Nation
        {
            Tag = "E01", MapIndex = 12, Gdp = 40, Population = 2_000_000,
            CapitalLongitude = 140f, AssessedDay = 7301, AssessedStrength = 250f
        });
        Day(live, 7301);
        CampaignDiplomacy.Get(live, left.Id, right.Id).Stance = DiplomaticStance.Allied;
        Check(Review(live, out var pair), "establish the standing reasons");
        var fear = pair.Reasons.Find(r => r.Id == "fear_of_strength");
        Check(fear is { GrantedDay: 7301, ExpiresDay: 0, Stacks: 1, Scale: .15f }, "a distant stronger ally causes permanent fear");

        Day(live, 7305);
        using var file = new System.IO.MemoryStream();
        SaveSystem.WriteBinary(file, SaveSystem.CampaignSave.Capture(live, ""), null, SaveContainer.BrotliCodec, 1);
        file.Position = 0;
        var loaded = SaveSystem.ReadBinary(file).Restore();
        var copy = CampaignDiplomacy.Peek(loaded, 0, 1)?.Reasons.Find(r => r.Id == fear.Id);
        Check(copy?.GrantedDay == 7301, "the original grant date survives the save itself");

        Day(live, 7308);
        Day(loaded, 7308);
        Check(!Review(live, out var warm), "unchanged pair reuses its weekly scan");
        Check(Review(loaded, out var cold), "a cold weekly scan recomputes the same pair");
        Check(warm.Opinion == cold.Opinion && fear.Scale == copy.Scale && copy.GrantedDay == fear.GrantedDay,
            $"unchanged fear keeps its grant date across a rescan ({fear.GrantedDay}, {copy.GrantedDay})");
        OpinionSystem.RememberStanding(loaded, cold, fear.Id, .25f, copy);
        Check(copy.GrantedDay == 7308 && copy.Scale == .25f, "a changed scale still refreshes a standing reason");
    }

    [TestSuite("--weekly-claim-scan-only", IncludeInDefaultRun = false)]
    public static void CheckClaimScan()
    {
        var c = World(out var a, out var b);
        var region = new ScenarioState { MapIndex = 41, ParentMapIndex = 40, NationMapIndex = b.MapIndex };
        c.States.Add(region);
        var cases = 0;
        foreach (var population in new[] { 0, 250000 })
        foreach (var weight in new[] { 0f, .3f })
        foreach (var parent in new[] { 0, 40 })
        foreach (var tag in new[] { "none", "claim", "core" })
        foreach (var home in new[] { 0, 40, 41 })
        foreach (var renounced in new[] { false, true })
        foreach (var unclaimed in new[] { false, true })
        {
            region.Population = population;
            c.Defines.TerritorialClaimWeight = weight;
            region.ParentMapIndex = parent;
            region.Unclaimed = unclaimed;
            region.Claims.Clear();
            region.CoreTags.Clear();
            if (tag == "claim") region.Claims.Add(a.Tag.ToLowerInvariant());
            if (tag == "core") region.CoreTags.Add(a.Tag.ToLowerInvariant());
            c.Homelands.Clear();
            if (home != 0) c.Homelands[a.Id] = new() { home };
            a.RenouncedTerritoryOrigins.Clear();
            if (renounced) a.RenouncedTerritoryOrigins.Add(parent == 0 ? 41 : parent);

            var homeland = tag == "core" || home == 41 || (parent == 40 && home == 40);
            var expected = !unclaimed && !renounced &&
                (homeland || (population > 0 && weight > 0f && tag == "claim"));
            var actual = LostLands.HasClaimedLand(c, a, b, includeEmptyHomeland: true);
            var separate = TerritorialClaims.HoldsOurHomeland(c, a, b) || LostLands.HasClaimedLand(c, a, b);
            if (expected != actual || actual != separate)
                throw new Exception($"Weekly claim mismatch {population}/{weight}/{parent}/{tag}/{home}/{renounced}/{unclaimed}");
            cases++;
        }
        Check(cases == 288, "single diplomatic claim scan covers 288 title combinations");
        ClaimTermsMatchSeparateScans();
    }

    static void ClaimTermsMatchSeparateScans()
    {
        var c = World(out var a, out var b);
        var heldByA = new ScenarioState { MapIndex = 41, NationMapIndex = a.MapIndex, Population = 3_000_000 };
        var heldByB = new ScenarioState { MapIndex = 42, NationMapIndex = b.MapIndex, Population = 0 };
        var alsoB = new ScenarioState { MapIndex = 43, NationMapIndex = b.MapIndex, Population = 1_234_567 };
        c.States.AddRange(new[] { heldByA, heldByB, alsoB });
        void Compare(string label)
        {
            var index = c.Caches.TerritorialDisputes;
            index.Invalidate();
            bool ab = LostLands.HasClaimedLand(c, a, b), ba = LostLands.HasClaimedLand(c, b, a);
            float left = ab ? MathF.Max(.25f, LostLands.Weight(c, a, b)) : TerritorialClaims.HoldsOurHomeland(c, a, b) ? .5f : 0f;
            float right = ba ? MathF.Max(.25f, LostLands.Weight(c, b, a)) : TerritorialClaims.HoldsOurHomeland(c, b, a) ? .5f : 0f;
            var bonus = ab || ba ? Math.Clamp(c.Defines.TerritorialClaimWeight, 0f, 1f) * .35f : 0f;
            var total = Math.Clamp(MathF.Max(left, right) + MathF.Min(left, right) * .5f + bonus, 0f, 1f);
            var expected = left == 0f && right == 0f ? 0f : -(22f + 13f * total);
            OpinionSystem.StandingClaimAndCycle(c, a, b, out var direct, out _);
            index.WarmForTick(c);
            OpinionSystem.StandingClaimAndCycle(c, a, b, out var indexed, out _);
            index.EndTick();
            Check(direct == expected && indexed == expected, label);
        }
        heldByB.Claims.Add(a.Tag);
        Compare("an empty ordinary claim gives no friction");
        heldByB.CoreTags.Add(a.Tag);
        Compare("an unpopulated homeland keeps its title");
        alsoB.Claims.Add(a.Tag);
        heldByA.Claims.Add(b.Tag);
        Compare("opposing claims count both directions");
        c.Defines.TerritorialClaimWeight = 0f;
        Compare("zero claim weight keeps homeland friction");
        heldByB.Population = 350_000;
        Compare("a populated homeland uses its weighted population");
        c.Defines.TerritorialClaimWeight = .3f;
        b.SubjectType = "vassal";
        b.OverlordId = a.Id;
        Compare("a subject does not count claims against its overlord");
    }

    static Campaign World(out Nation left, out Nation right)
    {
        var campaign = new Campaign(61112);
        left = campaign.AddNation(new Nation
        {
            Tag = "ASK", Name = "Asker", MapIndex = 11, Population = 8_000_000, Gdp = 400,
            Treasury = 0, PoliticalPoints = 0, Stability = 0.7f, Ideology = "liberalism",
            AssessedDay = 0, AssessedStrength = 4f
        });
        right = campaign.AddNation(new Nation
        {
            Tag = "ANS", Name = "Answer", MapIndex = 12, Population = 2_000_000, Gdp = 40,
            Treasury = 0, PoliticalPoints = 0, Stability = 0.7f, Ideology = "liberalism",
            AssessedDay = 0, AssessedStrength = 4f
        });
        return campaign;
    }
}
