using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

static class PopulationSoATests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL population-soa: " + label);
        Console.WriteLine("PASS population-soa: " + label);
    }

    [TestSuite("--population-soa-only", Order = 2705, IncludeInDefaultRun = true,
        Description = "Verifies PopulationSoA lazy sync, BDF3 SavePopulationTable round-trip, micro-folding cap, and EraNorms/CharacterPool/SchemaEditor foundations.")]
    public static void Run()
    {
        TestReorderedDetachedRegions();
        TestSoaLazySyncAndBdf3RoundTrip();
        TestDemographyBudgetAndInterleaving();
        TestMicroFoldingCap();
        TestEraNormsFoundation();
        TestCharacterPoolFoundation();
        TestSchemaEditorFoundation();
        TestBorderFrontsAndHierarchicalPathNativeFallbackParity();
    }

    private static void TestReorderedDetachedRegions()
    {
        var world = new Campaign(42);
        var map = world.Population;
        var a = new ScenarioState { MapIndex = 5 };
        var b = new ScenarioState { MapIndex = 18 };
        var c = new ScenarioState { MapIndex = 26 };
        a.PopulationGroups.Add(new PopulationGroup { Size = 11 });
        b.PopulationGroups.Add(new PopulationGroup { Size = 22 });
        c.PopulationGroups.Add(new PopulationGroup { Size = 33 });
        map.BindAndImportFromStates(new[] { a, b, c });
        map.AppendRowToState(2, 0, 0, 0, 0, 44, .7f, .5f, .4f, .1f);
        a.PopulationGroups[0].Size = 12;
        map.BindAndImportFromStates(new[]{ c, a });
        Check(c.PopulationGroups.Select(g=>g.Size).SequenceEqual(new long[]{33,44}) &&
            a.PopulationGroups.Single().Size == 12, "remove middle slot and preserve displaced native and exposed rows");
        map.MarkStateModifiedBySoa(0);
        map.MarkStateModifiedBySoa(1);
        map.BindAndImportFromStates(new[]{ a, c });
        Check(a.PopulationGroups.Single().Size == 12 && c.PopulationGroups.Sum(g=>g.Size)==77,
            "detached slices keep their owners after a swap");
    }

    private static void TestDemographyBudgetAndInterleaving()
    {
        static Campaign Prepare()
        {
            var campaign = Campaign.CreateBootstrap(20261215);
            foreach (var state in campaign.States)
            {
                if (state.Unclaimed || state.Population <= 0) continue;
                state.LastDemographyDay = -1;
                state.LastHouseholdReviewDay = 0;
                _ = state.PopulationGroups;
            }
            return campaign;
        }

        var staged = Prepare();
        var eager = Prepare();
        var first = staged.States.FindIndex(s => !s.Unclaimed && s.Population > 0);
        var last = staged.States.FindLastIndex(s => !s.Unclaimed && s.Population > 0);
        Check(last - first >= 64 && staged.Population.IsStateExposed(first) && staged.Population.IsStateExposed(last),
            "two distant regions expose legacy population lists");
        var previous = Campaign.StageOverdueOverride;
        try
        {
            Campaign.StageOverdueOverride = static () => true;
            using var cycle = DemographicCycle.Stages(staged).GetEnumerator();
            while (staged.Population.IsStateExposed(first) && cycle.MoveNext()) { }
            Check(!staged.Population.IsStateExposed(first) && staged.Population.IsStateExposed(last)
                && staged.States[first].LastDemographyDay == -1, "overdue flush yields before scanning the whole world");
            // The second campaign must not clear or replace the suspended iterator's work list.
            Campaign.StageOverdueOverride = static () => false;
            using var other = DemographicCycle.Stages(eager).GetEnumerator();
            Check(!other.MoveNext(), "demography does not yield with budget left");
            Campaign.StageOverdueOverride = static () => true;
            while (cycle.MoveNext()) { }
        }
        finally
        {
            Campaign.StageOverdueOverride = previous;
        }
        Check(staged.States[first].LastDemographyDay == 0 && staged.States[last].LastDemographyDay == 0
            && CampaignFingerprint.Of(staged) == CampaignFingerprint.Of(eager),
            "interleaved bounded and eager demographic cycles finish with identical worlds");
    }

    private static void TestSoaLazySyncAndBdf3RoundTrip()
    {
        var campaign = Campaign.CreateBootstrap(20261214);
        var state = campaign.States.First(s => s.Population > 0);
        campaign.AttachProvinceTopology(ProvinceTopology.Build(
            Enumerable.Repeat((ushort)state.MapIndex, 256).ToArray(),
            Enumerable.Repeat((ushort)campaign.Player.MapIndex, 256).ToArray(),
            16, 16, _ => false));
        campaign.Armies.Clear();

        Check(campaign.Population.IsBound && campaign.Population.Count > 0, "CreateBootstrap binds Campaign.Population SoA");
        var workersOrig = MarketSystem.WorkersAvailable(state);
        Check(workersOrig > 0f, $"WorkersAvailable positive ({workersOrig:0.###})");
        var origCount = state.PopulationGroups.Count;

        // BDF3 save & load zero-PopulationGroup-materialization roundtrip + exact fingerprint.
        var dir = Path.Combine(Path.GetTempPath(), "dof-soa-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var fpOrig = CampaignFingerprint.Of(campaign);
            campaign.Defines.SaveTextFormat = false;
            var saveMeta = SaveSystem.Save(dir, "soa_test", campaign, "tests");
            Check(saveMeta is not null && File.Exists(Path.Combine(dir, "soa_test.dofsave")), "SaveSystem.Save BDF3 created file");

            var loadRes = SaveSystem.Load(dir, "soa_test", "tests");
            Check(loadRes.Success, "SaveSystem.Load BDF3 succeeded: " + loadRes.Warning);
            var restored = loadRes.Campaign;

            // Check unexposed SoA slice BEFORE CampaignFingerprint or UI inspection touches PopulationGroups.
            var restoredState = restored.States.First(s => s.MapIndex == state.MapIndex);
            Check(restoredState.TryGetUnexposedSoASlice(out var rSoa, out _, out var rCnt) && rCnt == origCount,
                $"BDF3 ReadBinary populates PopulationSoA directly with unexposed ScenarioState slices ({rCnt} == {origCount})");
            Check(restored.Population.LiveCount == campaign.Population.LiveCount, "LiveCount preserved across BDF3 round-trip");
            Check(rSoa.Count > 0 && restoredState.ReadRawListUnchecked().Count == 0,
                "restored ScenarioState allocates 0 managed PopulationGroup objects before UI inspection");

            // Check workers reading stays zero-alloc on SoA slice before materialization
            var wRestoredSoa = MarketSystem.WorkersAvailable(restoredState);
            Check(restoredState.TryGetUnexposedSoASlice(out _, out _, out _) && restoredState.ReadRawListUnchecked().Count == 0,
                "MarketSystem.WorkersAvailable reads PopulationSoA directly without materializing PopulationGroups");
            Check(MathF.Abs(wRestoredSoa - workersOrig) < 1e-4f, "restored SoA WorkersAvailable matches original");

            var fpRestored = CampaignFingerprint.Of(restored);
            Check(fpOrig == fpRestored, $"BDF3 PopulationSection preserves exact CampaignFingerprint (0x{fpRestored:X16} == 0x{fpOrig:X16})");

            // Lazy bridge: reading state.PopulationGroups materializes on demand and matches workers identically.
            var matList = restoredState.PopulationGroups;
            Check(matList.Count == rCnt, $"lazy PopulationGroups count matches SoA slice ({matList.Count} == {rCnt})");
            var wMat = MarketSystem.WorkersAvailable(restoredState);
            Check(MathF.Abs(wMat - wRestoredSoa) < 1e-5f, "WorkersAvailable matches across SoA and materialized list");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    private static void TestMicroFoldingCap()
    {
        var campaign = Campaign.CreateBootstrap(7711);
        campaign.Defines.LongCampaignEnabled = true;
        campaign.Defines.FoldSliverGroups = true;
        campaign.Defines.FoldTradeSliverPeople = 5000;
        campaign.Defines.FoldTradeSliverShare = 0.05f;
        campaign.Defines.FoldPeopleSliverPeople = 5000;
        campaign.Defines.FoldPeopleSliverShare = 0.05f;
        var st = campaign.States.First();
        var list = st.PopulationGroups;
        list.Clear();
        long sum = 0;
        for (var i = 0; i < 96; i++)
        {
            var sz = i < 20 ? 500_000L + i * 1000L : 50L + i; // 76 tiny micro-groups
            list.Add(new PopulationGroup
            {
                Culture = "cult_" + (i % 12),
                Religion = "rel_" + (i % 3),
                Profession = "prof_" + i,
                Class = i % 3 == 0 ? SocialClass.Middle : SocialClass.Lower,
                Sector = i % 2 == 0 ? Sector.Agriculture : Sector.Services,
                Size = sz,
                Employment = 0.85f,
                Wealth = 1.1f,
                StandardOfLiving = 0.5f,
                Radicalism = 0.05f,
            });
            sum += sz;
        }
        st.Population = sum;
        campaign.Population.BindAndImportFromStates(campaign.States);

        var folded = PopulationFolding.FoldWorld(campaign);
        Check(folded > 0, $"FoldWorld folded groups ({folded})");
        var slot = campaign.Population.GetStateSlotByMapIndex(st.MapIndex);
        var finalCount = campaign.Population.GetStateGroupCount(slot);
        Check(finalCount <= 64,
            $"micro-folding caps state cohorts <= 64 (actual={finalCount})");
        Check(st.PopulationGroups.Sum(g => g.Size) == sum, "micro-folding preserves exact total state population");
    }

    private static void AttachMinimalTopology(Campaign campaign)
    {
        var st = campaign.States.First(s => s.Population > 0);
        campaign.AttachProvinceTopology(ProvinceTopology.Build(
            Enumerable.Repeat((ushort)st.MapIndex, 64).ToArray(),
            Enumerable.Repeat((ushort)campaign.Player.MapIndex, 64).ToArray(),
            8, 8, _ => false));
        campaign.Armies.Clear();
    }

    private static void TestEraNormsFoundation()
    {
        var baseCampaign = Campaign.CreateBootstrap(5001);
        AttachMinimalTopology(baseCampaign);
        var fpBase = CampaignFingerprint.Of(baseCampaign);
        Check(!baseCampaign.EraNorms.Active && baseCampaign.EraNorms.ExportForSave() is null,
            "EraNorms inactive and omitted from saves by default");
        var neutral = baseCampaign.EraNorms.EvaluateCurrent(2024f, baseCampaign.ElapsedDays);
        Check(MathF.Abs(neutral.AnnexInfamyMult - 1.60f) < 1e-6f && MathF.Abs(neutral.NukeDeterrenceMult - 1.00f) < 1e-6f,
            "inactive EraNorms returns exact 2024 neutral multipliers");

        var cold = EraNormsState.EvaluateAtYear(1946f);
        Check(MathF.Abs(cold.NukeDeterrenceMult - 0.85f) < 1e-6f && MathF.Abs(cold.SponsorshipMult - 1.40f) < 1e-6f,
            "1946 anchor matches 95_era_norms.json exact values");

        var mid = EraNormsState.EvaluateAtYear((1619f + 1854f) * 0.5f);
        Check(MathF.Abs(mid.RuralSupplyMult - 0.40f) < 1e-5f && MathF.Abs(mid.NukeDeterrenceMult) < 1e-6f,
            "linear midpoint between 1619 and 1854 matches exact interpolation");

        baseCampaign.EraNorms.Enable(1914f, followCalendar: false, smoothstepCurve: true);
        baseCampaign.EraNorms.ScheduleTransition(1914f, 1946f, startDay: 10, durationDays: 100);
        var fpActive = CampaignFingerprint.Of(baseCampaign);
        Check(fpActive != fpBase, "active EraNorms mixes cleanly into CampaignFingerprint");

        var cur60 = baseCampaign.EraNorms.EvaluateCurrent(1920f, 60);
        Check(cur60.NukeDeterrenceMult > 0f && cur60.NukeDeterrenceMult < 0.85f,
            "scheduled transition blends smoothly mid-window");

        // Save/load preservation
        var dir = Path.Combine(Path.GetTempPath(), "dof-era-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            baseCampaign.Defines.SaveTextFormat = false;
            SaveSystem.Save(dir, "era_test", baseCampaign, "tests");
            var loaded = SaveSystem.Load(dir, "era_test", "tests");
            Check(loaded.Success, "EraNorms save/load succeeded");
            Check(CampaignFingerprint.Of(loaded.Campaign) == fpActive, "EraNorms exact fingerprint preserved across save/load");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    private static void TestCharacterPoolFoundation()
    {
        var size = Unsafe.SizeOf<CharacterRecord>();
        Check(size == 32, $"CharacterRecord strictly 32 bytes (actual={size})");

        var campaign = Campaign.CreateBootstrap(5002);
        AttachMinimalTopology(campaign);
        var fpClean = CampaignFingerprint.Of(campaign);
        Check(campaign.Characters.Count == 0 && campaign.Characters.ExportForSave() is null,
            "CharacterPool empty and omitted from 2024 saves by default");

        var pId = campaign.Player.Id;
        var idx1 = campaign.Characters.Allocate("Marshal Ivan", pId, 1968, 1234, cultureId: 1, traitId: 3, skillLevel: 5, role: CharacterRole.Commander);
        var idx2 = campaign.Characters.Allocate("Envoy Elena", pId, 1979, 5678, cultureId: 1, traitId: 7, skillLevel: 4, role: CharacterRole.Envoy);
        var idx3 = campaign.Characters.Allocate("Marshal Victor", pId, 1974, 9999, cultureId: 1, traitId: 2, skillLevel: 6);
        Check(campaign.Characters.TryGetRoleHolder(pId, CharacterRole.Commander, out var cmd, out var cmdName) &&
              cmdName == "Marshal Ivan" && cmd.CharacterId == 1, "role slot assignment resolves in O(1)");

        Check(campaign.Characters.AssignRole(pId, CharacterRole.Commander, idx3, 12), "re-assigning Commander slot updates holder");
        Check(campaign.Characters.TryGetRoleHolder(pId, CharacterRole.Commander, out var cmd2, out var cmdName2) &&
              cmdName2 == "Marshal Victor" && (campaign.Characters.Records[idx1].Flags & CharacterRecord.FlagAssigned) == 0,
            "previous holder is cleanly unmarked when replaced in role slot");
        Span<int> roles = stackalloc int[CharacterPool.RolesPerNation];
        campaign.Characters.GetNationRoleIndices(pId, roles);
        Check(roles[(int)CharacterRole.Commander] == idx3 && roles[(int)CharacterRole.Envoy] == idx2,
            "nation 6-role array reflects active slot holders");

        var fpPopulated = CampaignFingerprint.Of(campaign);
        Check(fpPopulated != fpClean, "populated CharacterPool changes CampaignFingerprint cleanly");

        var dir = Path.Combine(Path.GetTempPath(), "dof-char-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            campaign.Defines.SaveTextFormat = false;
            SaveSystem.Save(dir, "char_test", campaign, "tests");
            var loaded = SaveSystem.Load(dir, "char_test", "tests");
            Check(loaded.Success, "CharacterPool save/load succeeded");
            Check(CampaignFingerprint.Of(loaded.Campaign) == fpPopulated, "CharacterPool exact fingerprint preserved across save/load");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    private static void TestSchemaEditorFoundation()
    {
        Check(SchemaEditorRegistry.Descriptors.Length >= 10, "SchemaEditorRegistry built-in descriptors exposed");
        var campaign = Campaign.CreateBootstrap(5003);
        AttachMinimalTopology(campaign);
        var fpClean = CampaignFingerprint.Of(campaign);
        Check(campaign.EditorSchema.OverrideCount == 0 && campaign.EditorSchema.ExportForSave() is null,
            "SchemaEditorRegistry empty by default");
        Check(!campaign.EditorSchema.ValidateNumericBounds(SchemaCategory.Defines, "combat_fortune", 5f) &&
               campaign.EditorSchema.ValidateNumericBounds(SchemaCategory.Defines, "combat_fortune", 0.25f),
            "numeric schema bounds validated cleanly");

        campaign.EditorSchema.SetOverride(SchemaCategory.Defines, "global", "combat_fortune", "0.25");
        var fpActive = CampaignFingerprint.Of(campaign);
        Check(fpActive != fpClean, "active schema override changes CampaignFingerprint");

        var dir = Path.Combine(Path.GetTempPath(), "dof-schema-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            campaign.Defines.SaveTextFormat = false;
            SaveSystem.Save(dir, "schema_test", campaign, "tests");
            var loaded = SaveSystem.Load(dir, "schema_test", "tests");
            Check(loaded.Success, "SchemaEditor save/load succeeded");
            Check(CampaignFingerprint.Of(loaded.Campaign) == fpActive, "SchemaEditor exact fingerprint preserved");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    private static void TestBorderFrontsAndHierarchicalPathNativeFallbackParity()
    {
        // Build a 16x16 synthetic topology split left/right between two nations across 4 states.
        var provCount = 16 * 16;
        var states = new ushort[provCount];
        var owners = new ushort[provCount];
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                var idx = y * 16 + x;
                states[idx] = (ushort)((y / 8) * 2 + (x / 8) + 1); // 4 states: 1..4
                owners[idx] = (ushort)(x < 8 ? 1 : 2);
            }
        }
        var topo = ProvinceTopology.Build(states, owners, 16, 16, _ => false);
        var campaign = Campaign.CreateBootstrap(5004);
        campaign.Nations.Clear();
        campaign.Nations.Add(new Nation { Id = 0, MapIndex = 0, Tag = "Z00", Name = "Dummy", Population = 0 });
        campaign.Nations.Add(new Nation { Id = 1, MapIndex = 1, Tag = "N01", Name = "Left", Population = 1_000_000 });
        campaign.Nations.Add(new Nation { Id = 2, MapIndex = 2, Tag = "N02", Name = "Right", Population = 1_000_000 });
        campaign.AttachProvinceTopology(topo);

        var prevWide = NativeKernelsLoader.EnableWideMigrationDefault;
        try
        {
            NativeKernelsLoader.EnableWideMigrationDefault = true;
            var nativeSet = BorderFronts.Candidates(campaign, 1, 2);
            NativeKernelsLoader.EnableWideMigrationDefault = false;
            var managedSet = BorderFronts.Candidates(campaign, 1, 2);
            NativeKernelsLoader.EnableWideMigrationDefault = true;
            Check(nativeSet.Count > 0 && nativeSet.SetEquals(managedSet),
                $"BorderFronts.Candidates native/C# exact match ({nativeSet.Count} == {managedSet.Count})");

            if (NativeProvinceGraph.ForMap(topo) is { } graph)
            {
                var ptn = topo.ProvinceToState;
                var ctrl = campaign.ProvinceController ?? topo.ProvinceToNation;
                var passBits = new ulong[4];
                passBits[0] = 1UL << 1;
                var start = -1;
                var goal = -1;
                for (var p = 1; p <= topo.ProvinceCount; p++)
                {
                    if (ctrl[p] == 1 && !topo.IsWater(p))
                    {
                        if (start < 0) start = p;
                        goal = p;
                    }
                }
                var regionCount = ptn.Length > 0 ? ptn.Max() + 1 : 8;
                var outPath = new int[topo.ProvinceCount + 1];
                Check(start > 0 && goal > 0 && start != goal, $"found distinct start={start} goal={goal} provinces");
                Check(graph.TryHierarchicalPath(ptn, regionCount, ctrl, passBits, 1, start, goal, false, true, outPath, out var len, out var cost),
                    "NativeProvinceGraph.TryHierarchicalPath executes on synthetic multi-state map");
                Check(len >= 2 && outPath[0] == start && outPath[len - 1] == goal && cost > 0f,
                    $"hierarchical path connects {start}->{goal} in {len} hops, cost={cost:0.0} km");
            }
        }
        finally
        {
            NativeKernelsLoader.EnableWideMigrationDefault = prevWide;
        }
    }
}
