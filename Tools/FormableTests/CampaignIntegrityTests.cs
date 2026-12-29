using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using DealOrForce.Simulation;

/// <summary>Century-campaign failures must be caught before overwriting a useful save.</summary>
static class CampaignIntegrityTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL integrity: " + label);
        Console.WriteLine("PASS integrity: " + label);
    }

    public static void Run()
    {
        ProductionReference();
        CompactDefaults();
        StrictRows();
        SaveProtection();
        MissingMarketQuote();
        FaultedStepRecovery();
        CivilWarRules();
        CrashEnvelopeReplayRing();
        CrashEnvelopeReportsFailedDumpWithoutRecursing();
    }

    static void ProductionReference()
    {
        var nation = new Nation { Tag = "CAP", Population = 1_000_000, Gdp = 100f };
        Check(ProductionCapacity.Of(nation) == 100f, "productive baseline starts at the scenario scale");
        nation.Gdp = 1e30f;
        Check(ProductionCapacity.Of(nation) == 100f, "nominal GDP cannot feed back into physical arms output");
        nation.Population = 2_000_000;
        Check(ProductionCapacity.Of(nation) == 200f, "resident growth changes physical capacity");
        nation.Population = 0;
        Check(ProductionCapacity.Of(nation) == 0f, "an entity without residents has no residual industry");
        var antarctica = new Nation { Tag = "ATA", Population = 0, Gdp = 6.3e35f };
        Check(ProductionCapacity.Of(antarctica) == 0f && antarctica.ProductionReferenceGdp == 0f,
            "a legacy empty geography record cannot manufacture arms");
        var c = Campaign.CreateBootstrap(61008);
        var player = c.Player;
        player.Stability = float.NaN;
        Check(CivilWarOutbreak.Chance(c, player) == 0f, "NaN is not an automatic civil-war lottery win");
    }

    static void FaultedStepRecovery()
    {
        var (world, country, _) = TerritorialRecoveryTests.World();
        world.ConfigureSinglePlayer(country.Id);
        using var fixture = new SaveFixtureDirectory("fault-recovery");
        var folder = fixture.Folder;
        world.Defines.SaveTextFormat = true;
        SaveSystem.Save(folder, SaveSystem.AutoSlot, world, "fault-recovery");
        var path = Path.Combine(folder, SaveSystem.AutoSlot + SaveSystem.Extension);
        var before = File.ReadAllBytes(path);
        world.IsPaused = false;
        Check(!world.StepFor(0) && world.MidStep, "fixture pauses a genuine simulation step between stages");

        var completed = 0;
        world.StepCompleted += _ => completed++;
        world.BlockSimulation("", new InvalidOperationException(""));
        Check(world.IsPaused && world.SimulationFault == typeof(InvalidOperationException).FullName,
            "a blank exception message still latches the simulation fault");
        world.BlockSimulation("second report");
        Check(world.SimulationFault == typeof(InvalidOperationException).FullName, "a follow-up reporter cannot replace the first cause");

        world.IsPaused = false;
        var frozen = CampaignFingerprint.Of(world);
        var hours = world.ElapsedHours;
        Check(!world.StepFor(double.PositiveInfinity), "a blocked suspended iterator cannot be resumed by StepFor");
        world.FinishStep();
        world.Tick();
        world.TickDay();
        Check(world.MidStep && world.ElapsedHours == hours && completed == 0 &&
              CampaignFingerprint.Of(world) == frozen,
            "direct ticks and save's finish-step hook leave the suspended world untouched");

        string report = null;
        try { SaveSystem.Save(folder, SaveSystem.AutoSlot, world, "fault-recovery"); }
        catch (CampaignIntegrityException failure) { report = failure.DiagnosticPath; }
        Check(File.Exists(report) && SaveSystem.List(folder).Count == 1 && completed == 0 &&
              world.ElapsedHours == hours && File.ReadAllBytes(path).SequenceEqual(before),
            "saving a faulted finite world only creates a diagnostic and preserves the playable autosave byte-for-byte");
        var loaded = SaveSystem.Load(folder, SaveSystem.AutoSlot, "fault-recovery");
        Check(loaded.Success && loaded.Campaign.SimulationFault.Length == 0 && !loaded.Campaign.MidStep,
            "the archive's unchanged save remains a playable recovery point");
        fixture.Passed();
    }

    static void MissingMarketQuote()
    {
        var world = ExclaveSupplyTests.Rack();
        MarketSystem.Seed(world);
        using var fixture = new SaveFixtureDirectory("missing-quote");
        var folder = fixture.Folder;
        SaveSystem.Save(folder, SaveSystem.AutoSlot, world, "quotes");
        var path = Path.Combine(folder, SaveSystem.AutoSlot + SaveSystem.Extension);
        var before = File.ReadAllBytes(path);
        var nation = world.Nations[0];
        nation.Market[Commodity.Energy] = null;
        world.IsPaused = false;
        var expected = $"market {nation.Tag}.Energy (null quote)";
        string staged = null;
        foreach (var _ in NumericIntegrity.FirstLiveIssueStages(world, issue => staged = issue)) { }
        Check(NumericIntegrity.FirstLiveIssue(world) == expected && staged == expected,
            "both integrity passes identify the country and missing quote");

        CampaignIntegrityException failure = null;
        try { SaveSystem.Save(folder, SaveSystem.AutoSlot, world, "quotes"); }
        catch (CampaignIntegrityException ex) { failure = ex; }
        Check(failure?.Issue == expected && world.IsPaused, "the failed save stops on the original issue");
        Check(nation.Market.TryGetValue(Commodity.Energy, out var current) && current is null,
            "validation leaves the broken quote available for inspection");
        using var report = JsonDocument.Parse(File.ReadAllBytes(failure.DiagnosticPath));
        var source = report.RootElement.GetProperty("Campaign").GetProperty("Nations")[0].GetProperty("Market");
        Check(source.GetProperty("Energy").ValueKind == JsonValueKind.Null,
            "the separate diagnostic preserves the null quote");
        Check(before.SequenceEqual(File.ReadAllBytes(path)), "the earlier autosave is byte-for-byte unchanged");
        var loaded = SaveSystem.Load(folder, SaveSystem.AutoSlot, "quotes");
        Check(loaded.Success && loaded.Campaign.Nations[0].Market[Commodity.Energy] is not null,
            "the earlier autosave still loads with its valid quote");
        fixture.Passed();
    }

    static void CompactDefaults()
    {
        var options = new JsonSerializerOptions
        {
            IncludeFields = true,
            PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { SaveDefaults.Modify } }
        };
        var n = new Nation { Tag = "SAV", Name = "Save sentinel fixture", WarPlanTargetId = 0 };
        // Zero is an actual country, while most foreign-country targets start at -1.
        var fields = typeof(Nation).GetFields().Where(f => f.FieldType == typeof(int) && (int)f.GetValue(n) == -1).ToArray();
        Check(fields.Length > 0, "fixture contains non-CLR integer sentinels");
        fields[0].SetValue(n, 0);
        n.DomesticCrisis.ResponseId = "public_dialogue";
        n.DomesticCrisis.ResponseUntilDay = 99;
        var json = JsonSerializer.Serialize(n, options);
        var restored = JsonSerializer.Deserialize<Nation>(json, options);
        Check((int)fields[0].GetValue(restored) == 0, "zero does not turn back into a missing target");
        Check(fields.Skip(1).All(f => (int)f.GetValue(restored) == -1), "omitted minus-one sentinels restore exactly");
        Check(restored.DomesticCrisis.ResponseId == "public_dialogue" && restored.DomesticCrisis.ResponseUntilDay == 99,
            "nested non-default institutional state survives elision");
        var fullOptions = new JsonSerializerOptions(options) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
        Check(JsonNode.DeepEquals(JsonNode.Parse(JsonSerializer.Serialize(n, fullOptions)),
                JsonNode.Parse(JsonSerializer.Serialize(restored, fullOptions))),
            "all persisted nation fields survive a compact roundtrip");
        var defaults = new DiplomaticRelation();
        var compact = JsonSerializer.Serialize(defaults, options);
        Check(compact.Length < JsonSerializer.Serialize(defaults, fullOptions).Length,
            "an untouched bilateral relation becomes smaller without deleting live values");
        Check(JsonNode.DeepEquals(JsonNode.Parse(JsonSerializer.Serialize(defaults, fullOptions)),
                JsonNode.Parse(JsonSerializer.Serialize(JsonSerializer.Deserialize<DiplomaticRelation>(compact, options), fullOptions))),
            "every persisted relation field, not just its fingerprint, survives compact roundtrip");
    }

    static void StrictRows()
    {
        var sample = new NationHistorySample(7, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22);
        Check(JsonSerializer.Deserialize<NationHistorySample>(JsonSerializer.Serialize(sample)) == sample,
            "a complete history row remains lossless");
        foreach (var malformed in new[] { "[]", "[7,2,3]", "[7,2,3" })
        {
            try { JsonSerializer.Deserialize<NationHistorySample>(malformed); throw new Exception("accepted short history row"); }
            catch (JsonException) { Check(true, "truncated history cannot read uninitialised stack memory"); }
        }
        var legacy = JsonSerializer.Deserialize<NationHistorySample>("{\"Day\":7,\"Gdp\":2}");
        Check(legacy.Day == 7 && legacy.Gdp == 2 && legacy.Treasury == 0 && legacy.ArmsPriceIndex == 0,
            "omitted legacy object fields have deterministic zeros");
        try { JsonSerializer.Deserialize<PopulationGroup>("[0,0,\"culture\"]"); throw new Exception("accepted short population row"); }
        catch (JsonException) { Check(true, "a truncated people row is refused rather than fabricated"); }
        var broken = sample with { Treasury = float.PositiveInfinity };
        Check(NumericIntegrity.Inspect(new[] { broken }).Single().Contains("Treasury"),
            "numeric validation sees record properties in history");
        var relation = new DiplomaticRelation { A = 0, B = 1, Opinion = float.NaN, Dormant = true };
        relation.Reasons.Add(new OpinionReason { Id = "fear_of_strength", Scale = float.PositiveInfinity });
        var table = new Dictionary<long, DiplomaticRelation>
        {
            [1] = relation,
            [2] = new() { A = 0, B = 2, Tension = float.NegativeInfinity }
        };
        var paths = NumericIntegrity.Inspect(table).Select(issue => issue.Split(" = ")[0]).ToArray();
        Check(paths.SequenceEqual(new[] { "campaign[1].Opinion", "campaign[1].Reasons[0].Scale", "campaign[2].Tension" }) &&
              NumericIntegrity.Inspect(table, 2).Count == 2,
            "deep validation keeps nested floating-point diagnostics in order while skipping integer members");
        try { JsonSerializer.Serialize(broken); throw new Exception("ordinary JSON accepted infinity"); }
        catch (ArgumentException) { Check(true, "ordinary saves still reject named non-finite values"); }
        var diagnosticOptions = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
        Check(JsonSerializer.Serialize(broken, diagnosticOptions).Contains("\"Infinity\""),
            "only an explicitly diagnostic row may represent the original infinity");
    }

    static void SaveProtection()
    {
        var c = Campaign.CreateBootstrap(61009);
        var s = c.States.First(r => r.NationMapIndex == c.Player.MapIndex);
        c.AttachProvinceTopology(ProvinceTopology.Build(Enumerable.Repeat((ushort)s.MapIndex, 512).ToArray(),
            Enumerable.Repeat((ushort)c.Player.MapIndex, 512).ToArray(), 32, 16, _ => false));
        c.Armies.Clear();
        using var fixture = new SaveFixtureDirectory("integrity");
        var folder = fixture.Folder;
        c.Defines.SaveTextFormat = true;
        SaveSystem.Save(folder, SaveSystem.AutoSlot, c, "tests");
        var path = Path.Combine(folder, SaveSystem.AutoSlot + SaveSystem.Extension);
        var good = File.ReadAllBytes(path);
        var scenario = JsonNode.Parse(SaveSystem.ExportScenarioJson(c, "complete_schema"));
        Check(scenario["Nations"].AsArray().All(n => n["MapIndex"] is not null && n["Color"] is not null) &&
            scenario["States"].AsArray().All(r => r["NationMapIndex"] is not null),
            "scenario inspector receives a complete authoring schema even when saves are compact");
        c.Player.Gdp = float.NaN;
        string diagnostic = null;
        try { SaveSystem.Save(folder, SaveSystem.AutoSlot, c, "tests", autosave: true); throw new Exception("saved NaN"); }
        catch (CampaignIntegrityException error) { diagnostic = error.DiagnosticPath; }
        Check(c.IsPaused && File.ReadAllBytes(path).SequenceEqual(good), "invalid autosave pauses and leaves the last good file byte-for-byte unchanged");
        Check(File.Exists(diagnostic) && File.ReadAllText(diagnostic).Contains("NaN"), "original broken value is retained in a separate diagnostic");
        Check(SaveSystem.List(folder).Count == 1, "diagnostics never appear as playable campaign slots");
        var second = SaveSystem.WriteDiagnosticSnapshot(folder, c, "repeat test");
        Check(second != diagnostic && File.Exists(second) && File.Exists(diagnostic), "separate failures cannot overwrite each other's evidence");
        try { TriggerBufferFailure(); }
        catch (ArgumentException error)
        {
            var failed = SaveSystem.WriteDiagnosticSnapshot(folder, c, error.Message, error);
            using var report = JsonDocument.Parse(File.ReadAllBytes(failed));
            var root = report.RootElement;
            Check(root.GetProperty("ExceptionType").GetString() == typeof(ArgumentException).FullName &&
                  root.GetProperty("StackTrace").GetString().Contains(nameof(TriggerBufferFailure), StringComparison.Ordinal) &&
                  root.GetProperty("ExceptionDetails").GetString().Contains("destination", StringComparison.Ordinal),
                "a shared diagnostic includes the exception type, original call site and details");
            Check(SaveSystem.ReadDiagnosticSnapshot(failed) is not null && SaveSystem.List(folder).Count == 1,
                "reports with a stack still replay as diagnostics and stay out of the save list");
        }
        c.Player.Gdp = 1;
        c.History.Restore(new() { [c.Player.Id] = new() { new NationHistorySample(7, float.NaN, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0) } });
        try { SaveSystem.Save(folder, SaveSystem.AutoSlot, c, "tests"); throw new Exception("saved broken history"); }
        catch (CampaignIntegrityException error)
        {
            Check(error.Issue.Contains("History") && File.Exists(error.DiagnosticPath),
                "save protection includes historical record properties and preserves diagnostic rows");
        }
        Check(File.ReadAllBytes(path).SequenceEqual(good), "broken history also cannot replace the last good save");
        c.BlockSimulation("partially executed failed day");
        var before = c.ElapsedDays;
        c.IsPaused = false;
        c.TickDay();
        Check(c.ElapsedDays == before, "unpausing cannot resume a partially failed simulation step");
        fixture.Passed();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void TriggerBufferFailure()
    {
        Span<int> source = stackalloc int[2];
        Span<int> destination = stackalloc int[1];
        source.CopyTo(destination);
    }

    static void CivilWarRules()
    {
        Check(CivilWarOutbreak.Chance(null, null) == 0f && CivilWarOutbreak.Break(null, null) is null,
            "an absent civil-war context is a safe refusal");
        var c = new Campaign(61010) { ScenarioId = "civil_integrity_fixture" };
        var parent = new Nation { Id = 0, MapIndex = 501, Tag = "CWA", Name = "Parent", Population = 7_000_000,
            Gdp = 70, Treasury = 70, ManpowerReserve = 700_000, PublicDebt = 35, DebtArrears = 7,
            PaymentArrears = 3.5f, DebtCondition = DebtCondition.Default, DebtMissedWeeks = 8,
            ProductionReferenceInitialized = true, ProductionReferenceGdp = 35, ProductionReferencePopulation = 7_000_000,
            Stability = .1f, Government = "presidential_republic", Ideology = "liberalism" };
        var observer = new Nation { Id = 1, MapIndex = 502, Tag = "CWB", Name = "Observer", Population = 1_000_000 };
        c.Nations.AddRange(new[] { parent, observer });
        var regions = new ushort[320]; var owners = new ushort[320];
        for (var i = 0; i < 8; i++)
        {
            var n = i < 7 ? parent : observer;
            var s = new ScenarioState { MapIndex = 3001 + i, Id = "civil_" + i, Name = "Region " + i,
                NationMapIndex = n.MapIndex, NationId = n.Tag, Population = 1_000_000,
                Stability = i == 1 ? .05f : .15f, Radicalism = .5f };
            s.PopulationGroups.Add(new PopulationGroup { Culture = "english", Size = s.Population });
            c.States.Add(s);
        }
        for (var y = 0; y < 4; y++)
        for (var x = 1; x < 79; x++)
        {
            var i = Math.Min(7, x / 10);
            regions[y * 80 + x] = (ushort)(3001 + i);
            owners[y * 80 + x] = (ushort)(i < 7 ? parent.MapIndex : observer.MapIndex);
        }
        c.AttachProvinceTopology(ProvinceTopology.Build(regions, owners, 80, 4, state => state == 0));
        c.ConfigureSinglePlayer(observer.Id);
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, 200L * 24);
        parent.CapitalStateMapIndex = 3001;
        Check(CivilWarOutbreak.EligibilityReason(c, parent) == "" && CivilWarOutbreak.Chance(c, parent) > 0,
            "the displayed civil-war warning uses the same eligibility gates as the outbreak");
        var fingerprint = CampaignFingerprint.Of(c);
        parent.Stability = float.NaN;
        Check(CivilWarOutbreak.Break(c, parent) is null && c.Nations.Count == 2,
            "non-finite stability cannot create a territorial opposition");
        parent.Stability = .1f;
        c.Defines.CivilWarRebelShareMax = .05f; c.Defines.CivilWarRebelShareMin = .01f;
        Check(CivilWarOutbreak.Break(c, parent) is null && c.Nations.Count == 2,
            "a single whole region cannot bypass the rebel population ceiling");
        c.Defines.CivilWarRebelShareMax = .4f; c.Defines.CivilWarRebelShareMin = .15f;
        Check(CampaignFingerprint.Of(c) == fingerprint, "refused outbreaks leave no hidden partial founding");
        var report = CivilWarOutbreak.Break(c, parent);
        var born = report?.Seceded;
        Check(born is not null && c.Wars.Any(w => !w.Ended && w.CivilConflict && w.Involves(parent.Id) && w.Involves(born.Id)),
            "a genuine civil outbreak opens a real war against its parent government");
        var ground = c.StatesOf(born).Select(s => s.MapIndex).ToArray();
        Check(ground.Length >= 2 && ground.Max() - ground.Min() + 1 == ground.Length &&
            c.States.First(s => s.MapIndex == 3001).NationMapIndex == parent.MapIndex,
            "armed opposition receives connected ground while the capital remains with the government");
        Check(born.Population <= 7_000_000 * .4 && parent.Population + born.Population == 7_000_000,
            $"the outbreak obeys its population ceiling without duplicating residents (parent={parent.Population}, rebels={born.Population})");
        Check(Math.Abs(parent.Treasury + born.Treasury - 70) < .001 &&
            Math.Abs(parent.Gdp + born.Gdp - 70) < .001 &&
            Math.Abs(parent.ManpowerReserve + born.ManpowerReserve - 700_000) < 1,
            "armed secession divides cash, GDP and reservists instead of copying the parent's accounts");
        Check(Math.Abs(parent.PublicDebt + born.PublicDebt - 35) < .001 &&
            Math.Abs(parent.DebtArrears + born.DebtArrears - 7) < .001 &&
            Math.Abs(parent.PaymentArrears + born.PaymentArrears - 3.5) < .001 &&
            born.DebtCondition == DebtCondition.Default && born.DebtMissedWeeks == 8,
            "a civil war neither creates debt nor erases inherited default and arrears");
        Check(Math.Abs(ProductionCapacity.Of(parent) + ProductionCapacity.Of(born) - 35) < .001,
            "splitting a country conserves physical capacity rather than rebasing it from nominal GDP");
        Check(CivilWarOutbreak.EligibilityReason(c, parent).Length > 0 && CivilWarOutbreak.Break(c, parent) is null,
            "recovery and an existing civil war prevent repeated fragmentation");
    }

    static void CrashEnvelopeReplayRing()
    {
        CrashEnvelope.Clear();
        var c = Campaign.CreateBootstrap(101);
        var player = c.Player;
        var initialTax = player.TaxRate;

        // Issue commands through CampaignCommandQueue
        c.Commands.Enqueue(new SetTaxRateCommand { IssuerId = player.Id, Value = 0.35f });
        c.Commands.ApplyAll(c);

        var recent = CrashEnvelope.GetRecentCommands();
        Check(recent.Count == 1, "recorded single command in CrashEnvelope");
        Check(recent[0].TypeName == nameof(SetTaxRateCommand), "recorded command type matches");
        Check(MathF.Abs(player.TaxRate - 0.35f) < 0.001f, "command applied correctly");

        // Dump crash envelope to temp directory
        var tempDir = Path.Combine(Path.GetTempPath(), "dof_crash_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var dumpPath = CrashEnvelope.Dump(c, new InvalidOperationException("Test crash trigger"), "Test fault", tempDir);
            Check(File.Exists(dumpPath), "crash envelope written to disk");

            var loaded = CrashEnvelope.Load(dumpPath);
            Check(loaded != null && loaded.CampaignSeed == c.Seed, "crash envelope restores valid campaign metadata");
            Check(loaded.ExceptionMessage.Contains("Test fault"), "crash envelope captures fault message");
            Check(loaded.RecentCommands.Count == 1, "crash envelope preserves recorded command tape");

            // Test replay onto a fresh campaign with same seed
            var fresh = Campaign.CreateBootstrap(101);
            Check(MathF.Abs(fresh.Player.TaxRate - initialTax) < 0.001f, "fresh campaign has initial tax rate");
            var replayed = CrashEnvelope.Replay(fresh, loaded);
            Check(replayed == 1, "replayed exactly one command from envelope");
            Check(MathF.Abs(fresh.Player.TaxRate - 0.35f) < 0.001f, "replayed command reproduced target state deterministically");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            CrashEnvelope.Clear();
        }
    }

    /// <summary>A dump that cannot reach the disk must say so, not re-enter the fatal handler
    /// that asked for it: the two used to call each other until the stack ran out.</summary>
    static void CrashEnvelopeReportsFailedDumpWithoutRecursing()
    {
        CrashEnvelope.Clear();
        var root = Path.Combine(Path.GetTempPath(), "dof_crash_dump_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var blocker = Path.Combine(root, "blocker.txt");
        File.WriteAllText(blocker, "a file where the envelope directory was asked to be");
        try
        {
            Check(DiagnosticLogs.Start(Path.Combine(root, "logs")),
                "the diagnostic journal starts, so the fatal handler is live during the check");
            var campaign = new Campaign(707);
            var refused = CrashEnvelope.Dump(campaign, new InvalidOperationException("no room"),
                "failed dump", Path.Combine(blocker, "envelopes"));
            Check(refused.Length == 0, "a dump that cannot reach the disk returns no path");
            Check(CrashEnvelope.LastFailure.Length > 0, "the failed dump records its reason");
            var written = CrashEnvelope.Dump(campaign, null, "second attempt", Path.Combine(root, "envelopes"));
            Check(written.Length > 0 && File.Exists(written), "a later dump still writes after one failure");
            DiagnosticLogs.Stop();
            var errors = File.ReadAllText(Path.Combine(root, "logs", "errors.log"));
            Check(errors.Contains("CRASH_ENVELOPE_FAILED"), "the failed dump is named in the error journal");
            Check(!errors.Contains("FATAL"), "reporting a failed dump does not raise a second fatal error");
        }
        finally
        {
            DiagnosticLogs.Stop();
            CrashEnvelope.Clear();
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
