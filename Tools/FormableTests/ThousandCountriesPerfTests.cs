using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DealOrForce.Simulation;

static class ThousandCountriesPerfTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL 1000-perf: " + label);
        Console.WriteLine("PASS 1000-perf: " + label);
    }

    [TestSuite("--thousand-countries-perf-only", Order = 2710, IncludeInDefaultRun = true,
        Description = "Verifies O(1)/O(N) scaling across 1,000+ nations in AllianceCore, IntelNetworks, AiFiscalPolicy, ForeignAssistance, TerritorialDisputeIndex, and WorldChronicle ring buffer.")]
    public static void Run()
    {
        TestWorldChronicleRingBuffer();
        TestThousandCountryLinearScalingAndCaches();
    }

    private static void TestWorldChronicleRingBuffer()
    {
        var campaign = Campaign.CreateBootstrap(8001);
        var baseSeq = campaign.Chronicle.Entries.Count > 0 ? campaign.Chronicle.Entries[^1].Sequence : 0;
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 6000; i++)
            campaign.Chronicle.Record(campaign, "stress_tick", i % 100, (i + 1) % 100);
        sw.Stop();
        Check(campaign.Chronicle.Entries.Count == WorldChronicle.Capacity,
            $"WorldChronicle capped at ring capacity {WorldChronicle.Capacity} (actual={campaign.Chronicle.Entries.Count})");
        var first = campaign.Chronicle.Entries[0];
        var last = campaign.Chronicle.Entries[^1];
        Check(last.Sequence - first.Sequence == WorldChronicle.Capacity - 1 && last.Sequence >= baseSeq + 6000,
            $"WorldChronicle ring preserved contiguous sequence {first.Sequence}..{last.Sequence} in {sw.Elapsed.TotalMilliseconds:0.0} ms");
    }

    private static void TestThousandCountryLinearScalingAndCaches()
    {
        var campaign = Campaign.CreateBootstrap(8002);
        campaign.Nations.Clear();
        campaign.Wars.Clear();
        campaign.Relations.Clear();
        campaign.States.Clear();

        const int nationCount = 1050;
        for (var i = 0; i < nationCount; i++)
        {
            var c1 = (char)('A' + (i / 676) % 26);
            var c2 = (char)('A' + (i / 26) % 26);
            var c3 = (char)('A' + (i % 26));
            var tag = new string(new[] { c1, c2, c3 });
            campaign.Nations.Add(new Nation
            {
                Id = i,
                MapIndex = i + 1,
                Tag = tag,
                Name = "Nation " + i,
                Population = 1_000_000 + i * 1000L,
                Gdp = i < 40 ? 2500f : 12f,
                Treasury = i < 40 ? 800f : 0.2f,
                Stability = 0.6f,
                WeeklyBalance = i >= 100 ? -5f : 2f,
            });
            campaign.States.Add(new ScenarioState
            {
                MapIndex = i + 1,
                NationMapIndex = i + 1,
                Id = "ST_" + i,
                Name = "State " + i,
                Population = 1_000_000,
            });
        }
        campaign.InvalidateStateIndex();

        // Add 60 live wars + ~2000 relations
        for (var w = 0; w < 60; w++)
        {
            campaign.Wars.Add(new StrategicWar
            {
                Id = w + 1,
                AttackerId = w * 2,
                DefenderId = w * 2 + 1,
                StartedDay = 1,
            });
        }
        campaign.MarkWarsChanged();

        for (var i = 0; i < nationCount; i += 2)
        {
            var r = CampaignDiplomacy.Get(campaign, i, (i + 3) % nationCount);
            r.Stance = DiplomaticStance.Allied;
            r.Opinion = 75f;
        }
        for (var i = 0; i < nationCount; i++)
        {
            var r = CampaignDiplomacy.Get(campaign, i, (i + 5) % nationCount);
            r.Opinion = -20f;
        }
        campaign.NoteAllianceChange();

        // 1. Verify O(1) TerritorialDisputeIndex stability across mid-tick MarkStrategicChange()
        var disputes = campaign.Caches.TerritorialDisputes;
        disputes.WarmForTick(campaign);
        Check(disputes.IsActiveFor(campaign), "TerritorialDisputeIndex active after WarmForTick");
        campaign.MarkStrategicChange(); // Simulated mid-tick alliance or intel network event
        Check(disputes.IsActiveFor(campaign), "TerritorialDisputeIndex stays active across mid-tick StrategicRevision bump");
        disputes.EndTick();

        // 2. Benchmark AllianceSystem.AlliesOf / AllyCount / OfferedTo across all 1,050 nations
        var swAlliance = Stopwatch.StartNew();
        long allySum = 0;
        for (var i = 0; i < nationCount; i++)
        {
            var n = campaign.Nations[i];
            allySum += AllianceSystem.AllyCount(campaign, n);
            allySum += AllianceSystem.AlliesOf(campaign, n).Count;
            if (AllianceSystem.OfferedTo(campaign, n) is not null) allySum++;
        }
        swAlliance.Stop();
        Check(allySum > 0 && swAlliance.Elapsed.TotalMilliseconds < 250.0,
            $"AllianceSystem AlliesOf/AllyCount/OfferedTo x{nationCount} took {swAlliance.Elapsed.TotalMilliseconds:0.0} ms");

        // 3. Benchmark O(1) war checks (IntelNetworks, AiFiscalPolicy) across all 1,050 nations
        var swWar = Stopwatch.StartNew();
        float ciSum = 0;
        var warTrue = 0;
        for (var i = 0; i < nationCount; i++)
        {
            var n = campaign.Nations[i];
            ciSum += IntelNetworks.CounterIntelligence(campaign, n);
            if (AiFiscalPolicy.AtWar(campaign, n)) warTrue++;
        }
        swWar.Stop();
        Check(warTrue == 120 && ciSum > 0f && swWar.Elapsed.TotalMilliseconds < 80.0,
            $"IntelNetworks + AiFiscalPolicy war queries x{nationCount} (120 fighting) took {swWar.Elapsed.TotalMilliseconds:0.0} ms");

        // 4. Benchmark ForeignAssistance.ReviewDonors with 1,050 nations + capped 1024 cooldowns
        for (var cIdx = 0; cIdx < 1000; cIdx++)
        {
            campaign.AssistanceCooldowns.Add(new ForeignAssistanceCooldown
            {
                RequesterId = (cIdx % 50) + 100,
                DonorId = cIdx % 40,
                ReadyOnDay = campaign.ElapsedDays + 30,
            });
        }
        var swAid = Stopwatch.StartNew();
        foreach (var _ in ForeignAssistance.ReviewDonorsStages(campaign, 1, 0.25f)) { }
        swAid.Stop();
        Check(swAid.Elapsed.TotalMilliseconds < 500.0,
            $"ForeignAssistance.ReviewDonorsStages across {nationCount} nations + 1000 cooldowns took {swAid.Elapsed.TotalMilliseconds:0.0} ms");
    }
}
