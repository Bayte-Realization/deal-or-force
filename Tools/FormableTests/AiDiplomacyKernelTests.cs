// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

/// <summary>
/// Parity, edge-case fuzzing, and 3-way campaign fingerprint verification for the
/// batched AI diplomacy precheck + additive pair-scoring kernel (<c>dof_dip_ai_precheck_batch_v1</c>).
/// </summary>
internal static class AiDiplomacyKernelTests
{
    private static int _passed;

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception("FAIL ai diplomacy kernel: " + label);
        _passed++;
        Console.WriteLine("PASS ai diplomacy kernel: " + label);
    }

    private static void AssertFloatBitExact(float expected, float actual, string label)
    {
        var eb = BitConverter.SingleToInt32Bits(expected);
        var ab = BitConverter.SingleToInt32Bits(actual);
        if (eb != ab)
        {
            if (float.IsNaN(expected) && float.IsNaN(actual)) return;
            throw new Exception(
                $"FAIL ai diplomacy kernel: {label} native={actual:R} (0x{ab:X8}) != csharp={expected:R} (0x{eb:X8})");
        }
    }

    private static void AssertOutExact(in NativeDiplomacyKernels.AiDipPrecheckOut expected,
        in NativeDiplomacyKernels.AiDipPrecheckOut actual, string label)
    {
        if (expected.OutFlags != actual.OutFlags)
            throw new Exception($"FAIL ai diplomacy kernel: {label} OutFlags native=0x{actual.OutFlags:X} != csharp=0x{expected.OutFlags:X}");
        AssertFloatBitExact(expected.Strength, actual.Strength, label + ".Strength");
        AssertFloatBitExact(expected.Fear, actual.Fear, label + ".Fear");
        AssertFloatBitExact(expected.Politics, actual.Politics, label + ".Politics");
        AssertFloatBitExact(expected.Identity, actual.Identity, label + ".Identity");
        AssertFloatBitExact(expected.Social, actual.Social, label + ".Social");
        AssertFloatBitExact(expected.Claims, actual.Claims, label + ".Claims");
        AssertFloatBitExact(expected.Geopolitics, actual.Geopolitics, label + ".Geopolitics");
    }

    [TestSuite("--ai-diplomacy-kernel-only", Order = 2705, IncludeInDefaultRun = true,
        Description = "Fuzz/edge-case bit-exact parity and 3-way campaign fingerprint parity for ai_diplomacy precheck kernel.")]
    public static void Run()
    {
        _passed = 0;
        var prevSim = NativeKernelsLoader.SimulateUnavailableForTests;
        var prevEnable = NativeKernelsLoader.EnableAiPrecheck;
        NativeKernelsLoader.SimulateUnavailableForTests = false;
        NativeKernelsLoader.EnableAiPrecheck = true;
        try
        {
            var nativeAvailable = NativeKernelsLoader.IsAvailable &&
                                  NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapAiDiplomacyPrecheck);
            Console.WriteLine($"AI_DIP_KERNEL available={NativeKernelsLoader.IsAvailable} cap31={nativeAvailable} " +
                              $"caps=0x{NativeKernelsLoader.Capabilities:X} diag=\"{NativeKernelsLoader.Diagnostic}\"");

            var requireNative = string.Equals(Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS"), "1", StringComparison.Ordinal);
            if (requireNative && !nativeAvailable)
                throw new Exception("DOF_REQUIRE_NATIVE_KERNELS=1 set, but CapAiDiplomacyPrecheck is unavailable: " +
                                    NativeKernelsLoader.Diagnostic);

            VerifyInvalidGuardsAndZeroNoOp(nativeAvailable);
            VerifyFuzzAndEdgeCaseBitExactParity(nativeAvailable);
            VerifyCircleBatchMatchesSinglePairPrecheck();
            VerifyThreeWayCampaignFingerprintParity(nativeAvailable);

            Console.WriteLine($"ai diplomacy kernel suite: {_passed} PASS");
        }
        finally
        {
            NativeKernelsLoader.SimulateUnavailableForTests = prevSim;
            NativeKernelsLoader.EnableAiPrecheck = prevEnable;
        }
    }

    private static NativeDiplomacyKernels.AiDipCountry MakeCountry(
        uint tag, float econ, float auth, float latDeg, float lonDeg,
        int faithCode, int cultureCode, bool gp, float strength)
    {
        const float DegToRad = MathF.PI / 180f;
        var latRad = latDeg * DegToRad;
        return new NativeDiplomacyKernels.AiDipCountry
        {
            Tag = tag,
            FaithCode = faithCode,
            CultureCode = cultureCode,
            Flags = gp ? NativeDiplomacyKernels.AiDipCountryGreatPower : 0u,
            Econ = econ,
            Auth = auth,
            LatRad = latRad,
            LonRad = lonDeg * DegToRad,
            CosLat = MathF.Cos(latRad),
            CachedStrength = strength,
        };
    }

    private static void VerifyInvalidGuardsAndZeroNoOp(bool nativeAvailable)
    {
        var policy = new NativeDiplomacyKernels.AiDipPolicy
        {
            Seed = 42, Today = 3650, Year = 10, EraMode = 0, StandingMultiMask = 0,
            Flags = NativeDiplomacyKernels.AiDipPolIdentityOn | NativeDiplomacyKernels.AiDipPolImagesOn | NativeDiplomacyKernels.AiDipPolMissionsEnabled,
            EraShift = 0.12f, IdeologyWeight = 18f, IdentityWeight = 9f, SocialWeight = 12f,
            IntelError = 0.25f, IntelInspect = 0.35f, IntelAssessDays = 180,
            WitnessNearKm = 1500f, WitnessRegionKm = 4000f, FearFarShare = 0.15f,
            TradeThreshold = 10f, PactThreshold = 25f, AllianceThreshold = 55f,
            FriendshipThreshold = 10f, EmbargoReconcileOp = 0f, AidFriendshipThreshold = 50f,
        };
        var actor = new NativeDiplomacyKernels.AiDipActor
        {
            ActorId = 0, MyStrength = 50f, Sociability = 1f, Treasury = 10f, PoliticalPoints = 50f
        };
        var countries = new[]
        {
            MakeCountry(0x41414100u, 0.2f, -0.1f, 48f, 2f, 1, 1, true, 50f),
            MakeCountry(0u, 0f, 0f, 52f, 13f, 1, 2, false, 80f), // tag == 0 with ramp > 0
        };

        // 0 pairs succeeds in both managed and native
        var emptyPairs = ReadOnlySpan<NativeDiplomacyKernels.AiDipPrecheckPair>.Empty;
        var emptyOut = Span<NativeDiplomacyKernels.AiDipPrecheckOut>.Empty;
        Check(NativeDiplomacyKernels.ManagedAiPrecheckBatch(in policy, in actor, countries, emptyPairs, emptyOut),
            "managed 0-pair batch succeeds");
        if (nativeAvailable)
        {
            Check(NativeDiplomacyKernels.TryNativeAiPrecheckBatch(in policy, in actor, countries, emptyPairs, emptyOut),
                "native 0-pair batch succeeds");
        }

        // Unsupported tag when ramp > 0 must reject without partial writes
        var pair = new NativeDiplomacyKernels.AiDipPrecheckPair
        {
            OtherId = 1, PairFlags = NativeDiplomacyKernels.AiDipPfWantAdditives,
            OtherAssessedDay = 3600, OtherAssessedStrength = 80f
        };
        var sentinel = new NativeDiplomacyKernels.AiDipPrecheckOut { OutFlags = 0xDEADBEEFu, Strength = 777f };
        var outCs = new[] { sentinel };
        Check(!NativeDiplomacyKernels.ManagedAiPrecheckBatch(in policy, in actor, countries, new[] { pair }, outCs),
            "managed rejects missing ASCII tag when ramp > 0");
        Check(outCs[0].OutFlags == 0xDEADBEEFu, "managed writes nothing on rejection");

        if (nativeAvailable)
        {
            var outNv = new[] { sentinel };
            Check(!NativeDiplomacyKernels.TryNativeAiPrecheckBatch(in policy, in actor, countries, new[] { pair }, outNv),
                "native rejects missing ASCII tag when ramp > 0");
            Check(outNv[0].OutFlags == 0xDEADBEEFu, "native writes nothing on rejection");
        }

        // Out-of-bounds other_id rejected without partial writes
        var badPair = pair;
        badPair.OtherId = 99;
        Check(!NativeDiplomacyKernels.ManagedAiPrecheckBatch(in policy, in actor, countries, new[] { badPair }, outCs),
            "managed rejects out-of-bounds other_id");
        if (nativeAvailable)
        {
            var outNv = new[] { sentinel };
            Check(!NativeDiplomacyKernels.TryNativeAiPrecheckBatch(in policy, in actor, countries, new[] { badPair }, outNv),
                "native rejects out-of-bounds other_id");
            Check(outNv[0].OutFlags == 0xDEADBEEFu, "native writes nothing on out-of-bounds rejection");
        }
    }

    private static void VerifyFuzzAndEdgeCaseBitExactParity(bool nativeAvailable)
    {
        var rng = new Random(20261221);
        int[] counts = { 0, 1, 2, 7, 8, 15, 64, 257 };
        int[] days = { 0, 365, 366, 1460, 3650, 73049 };
        int[] eras = { 0, 1, 2 };
        int[] multiMasks = { 0, 1, 8, 15 };

        var totalChecked = 0;
        for (var ci = 0; ci < counts.Length; ci++)
        {
            var n = counts[ci];
            var countryCount = Math.Max(4, n + 2);
            var countries = new NativeDiplomacyKernels.AiDipCountry[countryCount];
            for (var c = 0; c < countryCount; c++)
            {
                var c0 = (uint)('A' + (c % 26));
                var c1 = (uint)('A' + ((c / 26) % 26));
                var c2 = (uint)('0' + (c % 10));
                var tag = (c0 << 24) | (c1 << 16) | (c2 << 8);
                var faith = (c % 5) switch { 0 => 0, 1 => -1, 2 => -2, 3 => 1, _ => 2 };
                var culture = c % 4;
                var econ = -1.2f + (float)rng.NextDouble() * 2.4f;
                var auth = -1.2f + (float)rng.NextDouble() * 2.4f;
                var lat = -80f + (float)rng.NextDouble() * 160f;
                var lon = -180f + (float)rng.NextDouble() * 360f;
                var str = c == 1 ? 0.001f : (c == 2 ? 1e6f : 1f + (float)rng.NextDouble() * 500f);
                countries[c] = MakeCountry(tag, econ, auth, lat, lon, faith, culture, (c % 7) == 0, str);
            }

            var day = days[ci % days.Length];
            var era = eras[ci % eras.Length];
            var mask = multiMasks[ci % multiMasks.Length];
            var policy = new NativeDiplomacyKernels.AiDipPolicy
            {
                Seed = (uint)(42 + ci * 1337),
                Today = day,
                Year = day / 365,
                EraMode = era,
                StandingMultiMask = mask,
                Flags = (ci % 2 == 0 ? NativeDiplomacyKernels.AiDipPolIdentityOn : 0u) |
                        (ci % 3 != 0 ? NativeDiplomacyKernels.AiDipPolImagesOn : 0u) |
                        (ci % 4 != 0 ? NativeDiplomacyKernels.AiDipPolMissionsEnabled : 0u),
                EraShift = era == 1 ? 0.12f : (era == 2 ? -0.14f : 0.04f),
                IdeologyWeight = ci == 1 ? 0f : 18f,
                IdentityWeight = ci == 2 ? 0f : 9f,
                SocialWeight = 12f,
                IntelError = 0.25f,
                IntelInspect = 0.35f,
                IntelAssessDays = 180,
                WitnessNearKm = 1500f,
                WitnessRegionKm = 4000f,
                FearFarShare = 0.15f,
                TradeThreshold = 10f,
                PactThreshold = 25f,
                AllianceThreshold = 55f,
                FriendshipThreshold = ci == 3 ? -100f : 10f,
                EmbargoReconcileOp = -5f,
                AidFriendshipThreshold = 50f,
            };
            var actor = new NativeDiplomacyKernels.AiDipActor
            {
                ActorId = 0,
                MyStrength = ci == 1 ? 0.01f : 42.5f,
                Sociability = 0.2f + (ci % 5) * 0.6f,
                Treasury = ci % 2 == 0 ? 50f : 0.05f,
                PoliticalPoints = ci % 3 == 0 ? 40f : 5f,
            };

            var pairs = new NativeDiplomacyKernels.AiDipPrecheckPair[n];
            for (var i = 0; i < n; i++)
            {
                var oid = (uint)((i + 1) % countryCount);
                uint pf = 0u;
                if ((i & 1) != 0) pf |= NativeDiplomacyKernels.AiDipPfBorders;
                if ((i % 3) != 0) pf |= NativeDiplomacyKernels.AiDipPfHasRelation | NativeDiplomacyKernels.AiDipPfAwake;
                if ((i % 4) == 0) pf |= NativeDiplomacyKernels.AiDipPfStampMatches;
                if ((i % 5) == 0) pf |= NativeDiplomacyKernels.AiDipPfIsAllied;
                if ((i % 17) == 0) pf |= NativeDiplomacyKernels.AiDipPfTruceExpired;
                if ((i % 6) == 0) pf |= NativeDiplomacyKernels.AiDipPfHeldBorder;
                if ((i % 7) == 0) pf |= NativeDiplomacyKernels.AiDipPfHeldAlliance;
                if ((i % 8) == 0) pf |= NativeDiplomacyKernels.AiDipPfHeldFaith;
                if ((i % 9) == 0) pf |= NativeDiplomacyKernels.AiDipPfHeldFear;
                if ((i % 19) == 0) pf |= NativeDiplomacyKernels.AiDipPfAnyDecayExpiry;
                if ((i % 23) == 0) pf |= NativeDiplomacyKernels.AiDipPfSwayChanged;
                if ((i % 11) == 0) pf |= NativeDiplomacyKernels.AiDipPfEmbargoByUs;
                if ((i % 13) == 0) pf |= NativeDiplomacyKernels.AiDipPfIsRival;
                else if ((i % 5) != 0) pf |= NativeDiplomacyKernels.AiDipPfIsNeutral;
                if ((i % 14) == 0) pf |= NativeDiplomacyKernels.AiDipPfHasMission;
                if ((i % 2) == 0) pf |= NativeDiplomacyKernels.AiDipPfLastActionCool;
                if ((i % 3) == 0) pf |= NativeDiplomacyKernels.AiDipPfCheckFriendly;
                if ((i % 2) == 0) pf |= NativeDiplomacyKernels.AiDipPfWantAdditives;

                var opinion = i switch
                {
                    0 => -100f,
                    1 => -0.01f,
                    2 => 0f,
                    3 => 100f,
                    4 => float.NaN,
                    _ => -120f + (float)rng.NextDouble() * 240f
                };
                var assessedStr = i == 5 ? float.PositiveInfinity : (i == 6 ? float.NaN : (float)rng.NextDouble() * 400f);

                pairs[i] = new NativeDiplomacyKernels.AiDipPrecheckPair
                {
                    OtherId = oid,
                    PairFlags = pf,
                    OtherAssessedDay = (i % 7 == 0) ? -1 : day - (i % 220),
                    OtherAssessedStrength = assessedStr,
                    IntelNetwork = (i % 5 == 0) ? 0.5f : (float)rng.NextDouble() * 0.4f,
                    Opinion = opinion,
                    TradeDep = (float)rng.NextDouble() * 0.1f,
                    HeldBorderScale = (i % 12 == 0) ? 0.5f : 1f,
                    HeldAllianceScale = 1f,
                    HeldFaithScale = 1f,
                    HeldFearScale = (float)rng.NextDouble() * 1.5f,
                    EsteemAb = -1f + (float)rng.NextDouble() * 2f,
                    EsteemBa = -1f + (float)rng.NextDouble() * 2f,
                    ClaimLeft = (i % 4 == 0) ? (float)rng.NextDouble() : 0f,
                    ClaimRight = (i % 6 == 0) ? (float)rng.NextDouble() : 0f,
                    ClaimBonus = (i % 4 == 0) ? 0.15f : 0f,
                    StampPolitics = -10f + (float)rng.NextDouble() * 20f,
                    StampIdentity = (i % 3) * 4.5f,
                    StampSocial = -5f + (float)rng.NextDouble() * 10f,
                    StampClaims = (i % 4 == 0) ? -25f : 0f,
                    StampGeopolitics = -8f + (float)rng.NextDouble() * 16f,
                };
            }

            var csOut = new NativeDiplomacyKernels.AiDipPrecheckOut[n];
            var nvOut = new NativeDiplomacyKernels.AiDipPrecheckOut[n];
            Check(NativeDiplomacyKernels.ManagedAiPrecheckBatch(in policy, in actor, countries, pairs, csOut),
                $"managed fuzz batch n={n} day={day}");

            // Force stamp-matching unchanged roundtrip on every 4th pair
            for (var i = 0; i < n; i += 4)
            {
                if ((csOut[i].OutFlags & NativeDiplomacyKernels.AiDipOutHasAdditives) != 0)
                {
                    pairs[i].StampPolitics = csOut[i].Politics;
                    pairs[i].StampIdentity = csOut[i].Identity;
                    pairs[i].StampSocial = csOut[i].Social;
                    pairs[i].StampClaims = csOut[i].Claims;
                    pairs[i].StampGeopolitics = csOut[i].Geopolitics;
                    pairs[i].HeldFearScale = csOut[i].Fear;
                }
            }
            Check(NativeDiplomacyKernels.ManagedAiPrecheckBatch(in policy, in actor, countries, pairs, csOut),
                $"managed fuzz roundtrip n={n}");

            if (nativeAvailable)
            {
                Check(NativeDiplomacyKernels.TryNativeAiPrecheckBatch(in policy, in actor, countries, pairs, nvOut),
                    $"native fuzz roundtrip n={n}");
                for (var i = 0; i < n; i++)
                {
                    AssertOutExact(in csOut[i], in nvOut[i], $"fuzz[n={n},day={day},i={i}]");
                    totalChecked++;
                }
            }
        }
        Check(!nativeAvailable || totalChecked == 354, $"bit-exact parity verified on {totalChecked} fuzz/edge pairs");
    }

    private static void VerifyCircleBatchMatchesSinglePairPrecheck()
    {
        var c = new Campaign(20261221);
        var nations = new List<Nation>();
        var religions = new[] { "", "irreligion", "catholic", "lutheran", "baptist", "sunni" };
        var cultures = new[] { "", "french", "german", "polish" };
        var ideologies = new[] { "liberalism", "conservatism", "socialism", "nationalism" };

        for (var i = 0; i < 16; i++)
        {
            nations.Add(c.AddNation(new Nation
            {
                Tag = $"N{i:00}",
                Name = $"Nation {i}",
                MapIndex = i + 1,
                Population = i < 4 ? 40_000_000 : 3_000_000,
                Gdp = i < 4 ? 1500f : 50f,
                Treasury = i % 2 == 0 ? 20f : 0.05f,
                PoliticalPoints = 30f,
                Stability = 0.7f,
                Ideology = ideologies[i % ideologies.Length],
                DeclaredReligion = religions[i % religions.Length],
                DeclaredCulture = cultures[i % cultures.Length],
                CapitalLatitude = -30f + i * 6f,
                CapitalLongitude = -60f + i * 15f,
                Region = $"reg{i % 3}",
                AssessedDay = i % 4 == 0 ? -1 : 1000,
                AssessedStrength = 10f + i * 8f,
            }));
        }

        // Advance day past geopolitics ramp (day 1095)
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 1095L * 24L);
        var actor = nations[2];
        var circle = new List<Nation>();
        for (var i = 0; i < nations.Count; i++)
            if (nations[i].Id != actor.Id) circle.Add(nations[i]);

        var memory = new AiStatecraft.WeeklyScanMemory();
        var identityOn = c.FeatureEnabled("state_identity");
        var intelligenceOn = c.FeatureEnabled("intelligence");
        var multiMask = AiStatecraft.ComputeStandingMultiMask();
        var neighbours = new HashSet<int> { 1, 4, 7 };

        // Prime stamps on half the pairs
        for (var i = 0; i < circle.Count; i += 2)
        {
            var partner = circle[i];
            var rel = CampaignDiplomacy.Get(c, actor.Id, partner.Id);
            rel.Opinion = -30f + i * 7f;
            if (i == 4) rel.Stance = DiplomaticStance.Allied;
            if (i == 6) rel.Stance = DiplomaticStance.AtWar;
            if (i == 8) { rel.Stance = DiplomaticStance.Truce; rel.TruceUntil = 1090; }
            var preInit = AiStatecraft.PrecheckWeeklyPair(c, memory, actor, partner,
                neighbours.Contains(partner.MapIndex), 40f, identityOn, intelligenceOn, multiMask);
            AiStatecraft.CommitWeeklyPair(c, memory, actor, partner, 40f, identityOn, preInit, out _);
        }

        foreach (var mode in new[] { "full", "balanced", "world", "player_focus" })
        {
            c.Defines.AiDiplomacyLodMode = mode;
            var lod = mode == "full" ? null : AiStatecraft.AcquireDiplomaticLod(c);
            var cadence = lod is null ? 1 : AiStatecraft.BackgroundCadenceWeeks(c, actor, lod);
            var policy = new AiStatecraft.WeeklyPolicy(identityOn, intelligenceOn, multiMask);
            var context = new AiStatecraft.CircleContext(c, memory, policy, lod)
            {
                Scan = AiStatecraft.EnsureDipScanTable(c, policy, forceRebuild: true)
            };
            var batchOut = new AiStatecraft.WeeklyPairPrecheck[circle.Count];
            var participant = new AiStatecraft.CircleActor(actor, neighbours, 40f, cadence);
            AiStatecraft.PrecheckWeeklyCircleBatch(context, participant, circle, batchOut);

            for (var i = 0; i < circle.Count; i++)
            {
                var partner = circle[i];
                var borders = neighbours.Contains(partner.MapIndex);
                var single = AiStatecraft.PrecheckWeeklyPair(c, memory, actor, partner, borders, 40f,
                    identityOn, intelligenceOn, multiMask, lod, cadence);
                var b = batchOut[i];
                if (b.Unchanged != single.Unchanged ||
                    b.SkipFriendly != single.SkipFriendly ||
                    b.Awake != single.Awake ||
                    b.Borders != single.Borders ||
                    !ReferenceEquals(b.Peeked, single.Peeked))
                {
                    throw new Exception($"Circle batch mismatch mode={mode} partner={partner.Id}: " +
                                        $"batch(unch={b.Unchanged},skip={b.SkipFriendly}) != single(unch={single.Unchanged},skip={single.SkipFriendly})");
                }
                if (single.HasComputed)
                {
                    if (!b.HasComputed || b.Faith != single.Faith || b.AssessmentDue != single.AssessmentDue)
                        throw new Exception($"Circle batch computed flag mismatch mode={mode} partner={partner.Id}");
                    if (!single.AssessmentDue)
                    {
                        AssertFloatBitExact(single.Strength, b.Strength, $"circle[{mode},{i}].Strength");
                        AssertFloatBitExact(single.Fear, b.Fear, $"circle[{mode},{i}].Fear");
                    }
                }
            }
        }
        Check(true, "PrecheckWeeklyCircleBatch matches single-pair PrecheckWeeklyPair across all LOD modes");
    }

    private static (ulong Fingerprint, uint RngState) RunDays(int seed, int days, bool disableAllKernels, bool enableAiPrecheck)
    {
        var prevSim = NativeKernelsLoader.SimulateUnavailableForTests;
        var prevEnable = NativeKernelsLoader.EnableAiPrecheck;
        NativeKernelsLoader.SimulateUnavailableForTests = disableAllKernels;
        NativeKernelsLoader.EnableAiPrecheck = enableAiPrecheck;
        try
        {
            var c = Scenario2024GoldenTests.MappedBootstrap(seed);
            c.IsPaused = false;
            for (var d = 1; d <= days; d++)
            {
                c.TickDay();
                if (c.SimulationFault.Length > 0)
                    throw new Exception($"Simulation fault on day {d}: {c.SimulationFault}");
            }
            return (CampaignFingerprint.Of(c), c.Random.State);
        }
        finally
        {
            NativeKernelsLoader.SimulateUnavailableForTests = prevSim;
            NativeKernelsLoader.EnableAiPrecheck = prevEnable;
        }
    }

    private static void VerifyThreeWayCampaignFingerprintParity(bool nativeAvailable)
    {
        const int seed = 42;
        const int days = 14;
        var (fpNativeOn, rngNativeOn) = RunDays(seed, days, disableAllKernels: false, enableAiPrecheck: true);
        var (fpPrecheckOff, rngPrecheckOff) = RunDays(seed, days, disableAllKernels: false, enableAiPrecheck: false);
        var (fpAllOff, rngAllOff) = RunDays(seed, days, disableAllKernels: true, enableAiPrecheck: false);

        Check(fpNativeOn == fpPrecheckOff && rngNativeOn == rngPrecheckOff,
            $"14d 2024 seed {seed}: Native ON ({fpNativeOn:X16}) == DOF_NATIVE_AI_PRECHECK=0 ({fpPrecheckOff:X16}) [native={nativeAvailable}]");
        Check(fpNativeOn == fpAllOff && rngNativeOn == rngAllOff,
            $"14d 2024 seed {seed}: Native ON ({fpNativeOn:X16}) == DOF_KERNELS_DISABLE=1 ({fpAllOff:X16})");
    }
}
