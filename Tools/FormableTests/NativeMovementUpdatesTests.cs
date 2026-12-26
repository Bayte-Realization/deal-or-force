// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeMovementUpdatesTests
{
    [TestSuite("--native-movement-updates-only", Order = 3346, IncludeInDefaultRun = false,
        Description = "Weekly movement reviews agree with the managed rules, including old saves and order-sensitive ties.")]
    public static void Run()
    {
        var old = NativeKernelsLoader.EnableMovementPeople;
        try
        {
            NativeKernelsLoader.EnableMovementPeople = true;
            var native = NativeMovementUpdates.Available;
            if ((!native || !NativeMovementCensus.Available) &&
                Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                throw new Exception("Missing movement review export. " + NativeKernelsLoader.Diagnostic);
            var simulated = NativeKernelsLoader.SimulateUnavailableForTests;
            try
            {
                NativeKernelsLoader.SimulateUnavailableForTests = true;
                Check(!NativeMovementCensus.Available && !NativeMovementUpdates.Available,
                    "the loader can disable both optional exports even after a successful lookup");
            }
            finally { NativeKernelsLoader.SimulateUnavailableForTests = simulated; }
            ExileRanks(native);
            LocalSupport();
            Recognition();
            CampaignSearch();
            Census();
            Console.WriteLine($"PASS movement reviews native={native} census={NativeMovementCensus.Available}");
        }
        finally { NativeKernelsLoader.EnableMovementPeople = old; }
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new Exception("Movement review: " + reason);
    }

    private static void ExileRanks(bool native)
    {
        var c = new Campaign(20261226);
        Nation Add(bool government, string cause, params string[] homes)
        {
            var id = c.Nations.Count;
            var n = new Nation { Id = id, Tag = $"M{id}", GraduatedMovementId = cause,
                Movement = new MovementState { Landless = true, Exile = true,
                    Id = (government ? "exile_" : MovementCatalog.UndergroundPrefix) + id } };
            n.Movement.Homeland.AddRange(homes);
            c.Nations.Add(n);
            return n;
        }

        var junior = Add(false, "People", "a", "a");
        var first = Add(true, "PEOPLE", "a", "b");
        var second = Add(true, "people", "a", "c");
        var half = Add(false, "people", "a", "d");
        var differentCase = Add(false, "people", "A");
        var unrelated = Add(true, "other", "a");
        var named = Add(false, null);
        var namesake = Add(true, "");
        namesake.FoundNameKind = "tag";
        namesake.FoundNameId = named.Tag.ToLowerInvariant();
        var rng = new Random(737);
        string[] names = { "east", "East", "west", "юг", "北", "", null };
        for (var i = 0; i < 160; i++)
        {
            var n = Add(rng.Next(2) != 0, "cause" + rng.Next(4));
            int count = rng.Next(10);
            for (int k = 0; k < count; k++) n.Movement.Homeland.Add(names[rng.Next(names.Length)]);
            if (i % 9 == 0) n.Movement.Dissolved = true;
            if (i % 11 == 0) n.Movement.Landless = false;
            if (i % 15 == 0) { n.FoundNameKind = "tag"; n.FoundNameId = "M" + rng.Next(c.Nations.Count); }
        }

        var review = NativeMovementUpdates.Begin(c, 1);
        Check((review is not null) == native, "optional export availability");
        Check(MovementFall.OutrankedBy(c, junior, review) == first, "first eligible government, repeated homeland");
        Check(MovementFall.OutrankedBy(c, half, review) is null, "exact half is not a majority");
        Check(MovementFall.OutrankedBy(c, differentCase, review) is null, "regional names are ordinal");
        Check(MovementFall.OutrankedBy(c, unrelated, review) is null, "different origins");
        Check(MovementFall.OutrankedBy(c, named, review) == namesake, "a tag match works without territory");
        var calls = review?.Calls ?? 0;
        foreach (var n in c.Nations)
        {
            if (n.Movement is not { Exile: true, Landless: true, Dissolved: false }) continue;
            var expected = MovementFall.OutrankedBy(c, n);
            Check(MovementFall.OutrankedBy(c, n, review) == expected, $"rank of {n.Tag}");
            if (native) Check(review.TryGetElder(c, n, out var elder) && elder == expected, $"native row for {n.Tag}");
        }
        if (native) Check(calls == 1 && review.Calls == calls, "all requests share one call");

        first.Movement.Dissolved = true;
        c.MovementRevision++;
        Check(MovementFall.OutrankedBy(c, junior, review) == second, "dissolved winner leaves the review");
        if (native) Check(review.Calls == calls + 1, "revision invalidates the batch");

        review = NativeMovementUpdates.Begin(c, 7);
        foreach (var n in c.Nations)
        {
            if (n.Movement is not { Exile: true, Landless: true, Dissolved: false }) continue;
            if (native) Check(review.TryGetElder(c, n, out _) == MovementRules.OnItsDay(c, n.Id, 7),
                "only today's movements request an answer");
            Check(MovementFall.OutrankedBy(c, n, review) == MovementFall.OutrankedBy(c, n), "staggered review");
        }
        NativeKernelsLoader.EnableMovementPeople = false;
        Check(NativeMovementUpdates.Begin(c, 1) is null, "disabled kernel uses the managed path");
        NativeKernelsLoader.EnableMovementPeople = true;
    }

    private static void LocalSupport()
    {
        var c = new Campaign(20261227);
        ScenarioState Region(int id, string name, int origin = 0)
        {
            var region = new ScenarioState { Id = name, MapIndex = id, ParentMapIndex = origin, Population = id };
            region.PopulationGroups.Add(new PopulationGroup { Culture = "kurd", Religion = "catholic", Size = id });
            return region;
        }
        for (int i = 100; i >= 1; i--)
            c.States.Add(Region(i, "place" + i, i is 27 or 59 ? 8 : 0));
        var d = new MovementDefinition();
        d.Peoples.Add("kurd");
        d.Homeland.AddRange(new[] { "PLACE59", "place8", "missing", "place2", "place59" });
        var same = new MovementDefinition();
        same.Peoples.AddRange(new[] { "Kurd", "kurd" });
        var all = MovementRules.PeopleIn(c, d);
        Check(ReferenceEquals(all, MovementRules.PeopleIn(c, same)), "ordered equal audiences share counts");
        var multi = new MovementDefinition();
        multi.Peoples.AddRange(new[] { "kurd", "arab" });
        multi.Homeland.AddRange(d.Homeland);
        var reverse = new MovementDefinition();
        reverse.Peoples.AddRange(new[] { "arab", "kurd" });
        Check(!ReferenceEquals(MovementRules.PeopleIn(c, multi), MovementRules.PeopleIn(c, reverse)),
            "different insertion orders are kept separate");

        var selection = new MovementRules.LocalAudience();
        void Compare()
        {
            var world = MovementRules.PeopleIn(c, d);
            Check(selection.TrySelect(c, d, world, out var local), "single culture admits sparse review");
            Check(local.SequenceEqual(world.Where(row => MovementReach.IsHomeland(c, d, row.Key))),
                "partition lookup preserves region order, membership and counts");
        }
        Compare();
        Check(!selection.TrySelect(c, multi, MovementRules.PeopleIn(c, multi), out _),
            "a mixed audience with multiple matches keeps the full walk");
        _ = c.StateByMapIndex(8);
        c.States[100 - 8] = Region(8, "place8");
        c.InvalidateStateIndex();
        Compare();
        c.States[100 - 27] = Region(27, "replacement", 44);
        c.InvalidateStateIndex();
        Compare();
        c.States[100 - 59].Id = "renamed";
        Movements.NoteRegionRenamed(c);
        Compare();
        c.States[100 - 5].Id = "Place8";
        Movements.NoteRegionRenamed(c);
        Check(!selection.TrySelect(c, d, MovementRules.PeopleIn(c, d), out _),
            "duplicate region names retain all direct matches");
    }

    private static void Recognition()
    {
        var c = new Campaign(20261228);
        for (int i = 0; i < 50; i++)
            c.AddNation(new Nation { Tag = $"M{i}", Name = $"Country{i}", MapIndex = i + 1, Population = 100 });
        var movement = c.Nations[0];
        movement.Movement = new MovementState { Id = "speaker" };
        for (int a = 0; a < 50; a++)
            for (int b = a + 1; b < 50; b++)
                CampaignDiplomacy.Get(c, a, b).Opinion = a - b;
        // A new relation can arrive while a reader has suspended the build.
        // The total pair count here stays exactly the same.
        var previous = Campaign.StageOverdueOverride;
        try
        {
            Campaign.StageOverdueOverride = static () => true;
            using var stages = MovementAi.EnsureOpinionIndexStages(c).GetEnumerator();
            Check(stages.MoveNext(), "large index yields");
            c.Relations.Remove(17L);
            CampaignDiplomacy.Get(c, 0, 17).Opinion = 90f;
            while (stages.MoveNext()) { }
        }
        finally { Campaign.StageOverdueOverride = previous; }
        Check(MovementAi.WarmestRecogniser(c, movement, movement.Movement).Asked == c.Nations[17],
            "same-size pair replacement during a slice");

        var later = c.Nations[1];
        later.Movement = new MovementState { Id = "later" };
        var key = (1L << 32) | 31;
        var dormant = c.Relations[key];
        dormant.Opinion = 95f;
        c.Relations.Remove(key);
        c.DormantRelations[key] = dormant;
        Check(MovementAi.WarmestRecogniser(c, later, later.Movement).Asked == c.Nations[31] &&
              c.DormantRelations.ContainsKey(key), "new movement reads existing dormant opinions without waking them");
        c.DormantRelations.Remove(key);
        MovementAi.ForgetRelationIndex(c);
        Check(MovementAi.WarmestRecogniser(c, later, later.Movement).Asked == c.Nations[31],
            "after pruning the absent pair has the best opinion of zero");
        CampaignDiplomacy.Get(c, 1, 31).Opinion = -50f;
        Check(MovementAi.WarmestRecogniser(c, later, later.Movement).Asked == c.Nations[2],
            "recreated pair is tracked without an index rebuild");
    }

    private static void CampaignSearch()
    {
        var c = new Campaign(20261230);
        var host = c.AddNation(new Nation { Tag = "HST", MapIndex = 0 });
        var m = new MovementState { Id = "search", HeadquartersLatitude = -37.25f,
            HeadquartersLongitude = 179.5f, HeadquartersStateMapIndex = -1 };
        var n = c.AddNation(new Nation { Tag = "MOV", MapIndex = 300, Movement = m });
        var place = new ScenarioState { Id = "remote", MapIndex = 19, Population = 1 };
        c.States.Add(place);
        m.InvitedBy.Add(host.Id);
        var definition = new MovementDefinition();
        var boundary = MovementReach.Distance(m.HeadquartersLatitude, m.HeadquartersLongitude, 0f, 0f);
        var lookup = new MovementRules.OwnerLookup();
        foreach (var reach in new[] { MathF.BitDecrement(boundary), boundary, MathF.BitIncrement(boundary) })
        {
            definition.OutreachKm = reach;
            foreach (var index in new[] { -1, -1, 0, 0, 300, 0, -1 })
            {
                place.NationMapIndex = index;
                var owner = lookup.Of(c, place);
                Check(owner == MovementRules.OwnerOf(c, place), "first match for nonpositive owner indices");
                var can = MovementReach.CanOperateWithOwner(c, n, place, definition, owner, out var home);
                Check(!home && can == (owner == host || owner == n || reach >= boundary),
                    "permission, ownership and adjacent float thresholds");
            }
        }
        var cost = MovementActions.Cost(c, n, "campaign", place.MapIndex);
        n.Treasury = MathF.BitDecrement(cost);
        Check(MovementActions.BelowMinimumCampaignCost(c.Defines, n), "just below the lowest possible campaign cost");
        n.Treasury = cost;
        Check(!MovementActions.BelowMinimumCampaignCost(c.Defines, n), "exact campaign cost remains eligible");
        n.Treasury = -1;
        c.Defines.MovementCampaignCost = -1f;
        Check(!MovementActions.BelowMinimumCampaignCost(c.Defines, n), "negative mod prices keep the original search");
    }

    private static void Census()
    {
        static Campaign World()
        {
            var c = new Campaign(20261229);
            string[] cultures = { "kurd", "arab", "Kurd", "armenian", "kurd", "arab" };
            for (int i = 0; i < 128; i++)
            {
                var region = new ScenarioState { Id = $"test{i}", MapIndex = 128 - i };
                for (int j = 0; j < 16; j++)
                {
                    var size = j == 4 ? 0L : 17L * i + j + 1;
                    region.PopulationGroups.Add(new PopulationGroup { Culture = cultures[(j + i) % cultures.Length],
                        Religion = (j & 3) == 1 ? "sunni" : "catholic", Size = size });
                    region.Population += size;
                }
                c.States.Add(region);
            }
            return c;
        }

        static void Change(Campaign c, int count)
        {
            for (int i = 0; i < count; i++)
            {
                var state = c.States[i];
                state.PopulationGroups[0].Size += 7;
                state.Population += 7;
            }
            if (count < c.States.Count)
            {
                c.States[0].PopulationGroups[2].Culture = "newly_arrived";
                c.States[1].PopulationGroups[1].Religion = new string("sunni".ToCharArray());
            }
            c.InvalidateStateIndex();
        }

        var managed = World();
        var fast = World();
        void Compare()
        {
            NativeKernelsLoader.EnableMovementPeople = false;
            foreach (var _ in MovementRules.EnsurePeopleIndexedStages(managed, false)) { }
            NativeKernelsLoader.EnableMovementPeople = true;
            foreach (var _ in MovementRules.EnsurePeopleIndexedStages(fast, false)) { }
            var a = managed.MovementPeople;
            var b = fast.MovementPeople;
            Check(a.CachedPopulationStamp == b.CachedPopulationStamp &&
                a.StateDemographySigs.SequenceEqual(b.StateDemographySigs), "identical per-region population stamps");
            Check(a.CanonicalCultures.SequenceEqual(b.CanonicalCultures) &&
                a.ReligionBucketsById.Count == b.ReligionBucketsById.Count, "same census classes and order");
            for (int i = 0; i < a.CultureBucketsById.Count; i++)
                Check(a.CultureBucketsById[i].Select(t => (t.Region.MapIndex, t.Size))
                    .SequenceEqual(b.CultureBucketsById[i].Select(t => (t.Region.MapIndex, t.Size))),
                    "same ordered culture rows");
            for (int i = 0; i < a.ReligionBucketsById.Count; i++)
                Check(a.ReligionBucketsById[i].Select(t => (t.Region.MapIndex, t.Culture, t.Size))
                    .SequenceEqual(b.ReligionBucketsById[i].Select(t => (t.Region.MapIndex, t.Culture, t.Size))),
                    "same raw spelling and ordered religion rows");
        }
        Compare();
        Change(managed, 128);
        Change(fast, 128);
        managed.Population.EnsureBound(managed.States);
        fast.Population.EnsureBound(fast.States);
        Compare();
        var calls = fast.MovementPeople.NativeCensus?.Calls ?? 0;
        Change(managed, 64);
        Change(fast, 64);
        Compare();
        if (NativeMovementCensus.Available && DeterministicParallel.Enabled(fast) &&
            fast.MovementPeople.StrictMapIndexOrder)
            Check(calls > 0 && fast.MovementPeople.NativeCensus.Calls > calls,
                "native code ran for both the full columnar read and the partial list update");
    }
}
