using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

public static class EraAuditTests
{
    // Unmapped 2024 bootstrap. Reproduced 14506536813504070092 with the pre-local-staffing
    // service calculation and the same catalogue. See SERVICE_STAFFING_2026_12_15_RU.md.
    private const ulong Base2024Seed42DayZero = Scenario2024GoldenTests.UnmappedSeed42Day0;

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("EraAudit: " + label);
        Console.WriteLine("PASS era-audit: " + label);
    }

    [TestSuite("--era-audit-only", Order = 3143, IncludeInDefaultRun = false,
        Description = "Read-only neutrality and cause-classification checks for EraAudit (GDP decomposition, gate signals, peaceful union vs war annexation, save breakdown)")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var opening = CampaignFingerprint.Of(Campaign.CreateBootstrap(42));
        try
        {
            CheckReadOnlyNeutrality2024();
            CheckReadOnlyNeutrality1986();
            CheckPeacefulUnionVsWarAnnexationAndBirths();
            CheckSaveBreakdown();
        }
        finally
        {
            ScenarioHistory.UseBase();
        }

        var baseline = Campaign.CreateBootstrap(42);
        var restored = CampaignFingerprint.Of(baseline);
        Check(restored == opening, $"2024 seed 42 bootstrap before and after the scenario switch agrees ({opening}, {restored})");
        Check(restored == Base2024Seed42DayZero,
            "2024 seed 42 day-0 fingerprint restored cleanly after EraAuditTests");
    }

    private static void CheckReadOnlyNeutrality2024()
    {
        var world = Campaign.CreateBootstrap(42);
        var before = CampaignFingerprint.Of(world);
        var window = EraAudit.Begin(world);
        EraAudit.ObserveDay(world, window);
        var econ = EraAudit.MeasureEconomy(world);
        var gates = EraAudit.MeasureGateSignals(world);
        var (summary, events) = EraAudit.ClassifyCountryChanges(world, window);
        var after = CampaignFingerprint.Of(world);

        Check(before == after, "2024 EraAudit read leaves CampaignFingerprint bit-identical");
        Check(econ.Countries > 150 && econ.PopulationBn is > 7.0 and < 9.5 && econ.WorldGdpBn > 50_000,
            $"2024 economy decomposition valid (countries={econ.Countries}, pop={econ.PopulationBn:F3}bn, gdp={econ.WorldGdpBn:F0}B, scale={econ.OutputScaleGdpW:F3}, prod={econ.ProductivityGdpW:F3})");
        Check(gates.LandedCountries == econ.Countries && gates.Poles4PctCount >= 3 && gates.EraId == "-",
            $"2024 gate signals valid (poles4={gates.Poles4PctCount}, pacts={gates.ActiveTradePacts}, lit={gates.WeightedLiteracy:F3})");
        Check(summary.LandedCountries == econ.Countries && events.Count == 0,
            "2024 same-day window reports zero country birth/loss events");
    }

    private static void CheckReadOnlyNeutrality1986()
    {
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), "").First(e => e.Id == "1986");
        var world = ScenarioLibrary.Create(entry, 42);
        var before = CampaignFingerprint.Of(world);
        var window = EraAudit.Begin(world);
        var econ = EraAudit.MeasureEconomy(world);
        var gates = EraAudit.MeasureGateSignals(world);
        var (summary, _) = EraAudit.ClassifyCountryChanges(world, window);
        var after = CampaignFingerprint.Of(world);

        Check(before == after, "1986 EraAudit read leaves CampaignFingerprint bit-identical");
        Check(econ.PopulationBn is > 4.5 and < 5.3 && econ.GdpPerHead is > 2500 and < 5000,
            $"1986 corrected demography economy valid (pop={econ.PopulationBn:F3}bn, gdp/head={econ.GdpPerHead:F0}, eraScale={econ.EraProductivityScale:F2})");
        Check(gates.EraId == "late_cold_war" && gates.NextEraId == "globalisation" && gates.Poles4PctCount >= 4,
            $"1986 gate signals valid (era={gates.EraId}, next={gates.NextEraId}, poles4={gates.Poles4PctCount}, pacts={gates.ActiveTradePacts})");
        Check(summary.LandedCountries > 150, $"1986 landed country summary valid ({summary.LandedCountries})");
    }

    private static void CheckPeacefulUnionVsWarAnnexationAndBirths()
    {
        var rack = Campaign.CreateBootstrap(42);
        bool AtWar(Nation n) => rack.Wars.Any(w => !w.Ended && w.Involves(n.Id));
        var countries = rack.Nations
            .Where(n => rack.HasOwnedLand(n) && n.Movement is null && !AtWar(n) && rack.StatesOf(n).Length >= 2)
            .OrderByDescending(n => rack.StatesOf(n).Length)
            .ToList();
        var peaceful = rack.Nations
            .Where(n => rack.HasOwnedLand(n) && n.Movement is null && !n.IsSubject && !AtWar(n))
            .ToList();
        Check(countries.Count >= 1 && peaceful.Count >= 3, "bootstrap world has enough peaceful landed countries");

        var unionWinner = countries[0];
        var unionPartner = peaceful.First(n => n.Id != unionWinner.Id);
        var warLoser = peaceful.First(n => n.Id != unionWinner.Id && n.Id != unionPartner.Id);

        // 1. Disappearance A: peaceful union (culture_union, no war)
        var w1 = EraAudit.Begin(rack);
        TransferAllStates(rack, unionPartner, unionWinner);
        rack.Chronicle.Record(rack, "culture_union", unionWinner.Id, unionPartner.Id);
        EraAudit.ObserveDay(rack, w1);
        var (s1, e1) = EraAudit.ClassifyCountryChanges(rack, w1);
        Check(s1.LostPeacefulUnion == 1 && s1.LostWarAnnexation == 0 &&
              e1.Any(ev => ev.Direction == "lost" && ev.Cause == "peaceful_union" && ev.NationId == unionPartner.Id && ev.RelatedTag == unionWinner.Tag),
            $"peaceful union classified as peaceful_union (not war_annexation), absorber={unionWinner.Tag}");

        // 2. Disappearance B: war annexation (active war + conquest)
        var w2 = EraAudit.Begin(rack, w1);
        rack.Wars.Add(new StrategicWar
        {
            Id = 99901,
            Name = "Audit Conquest Test",
            AttackerId = unionWinner.Id,
            DefenderId = warLoser.Id,
            StartedDay = rack.ElapsedDays,
            Ended = false
        });
        EraAudit.ObserveDay(rack, w2);
        TransferAllStates(rack, warLoser, unionWinner);
        rack.Fallen.Add(warLoser.Id);
        EraAudit.ObserveDay(rack, w2);
        var (s2, e2) = EraAudit.ClassifyCountryChanges(rack, w2);
        Check(s2.LostWarAnnexation == 1 && s2.LostPeacefulUnion == 0 &&
              e2.Any(ev => ev.Direction == "lost" && ev.Cause == "war_annexation" && ev.NationId == warLoser.Id && ev.RelatedTag == unionWinner.Tag),
            $"war conquest classified as war_annexation, conqueror={unionWinner.Tag}");

        // 3. Appearance A: restoration (warLoser regains land -> EverLanded contains warLoser.Id)
        var w3 = EraAudit.Begin(rack, w2);
        var donorState = rack.StatesOf(unionWinner).First();
        TransferSingleState(rack, donorState, warLoser);
        rack.Fallen.Remove(warLoser.Id);
        rack.Chronicle.Record(rack, "restoration", warLoser.Id, unionWinner.Id);
        EraAudit.ObserveDay(rack, w3);
        var (s3, e3) = EraAudit.ClassifyCountryChanges(rack, w3);
        Check(s3.BornRestoration == 1 && e3.Any(ev => ev.Direction == "born" && ev.Cause == "restoration" && ev.NationId == warLoser.Id),
            "returning previously-landed nation classified as restoration");

        // 4. Appearance B: country_released & movement_secession
        var w4 = EraAudit.Begin(rack, w3);
        var periods = new EraAudit.CountryPeriods(rack);
        var start = periods.ActiveCount;
        var released = rack.AddNation(new Nation
        {
            Tag = "ZRL",
            Iso = "ZRL",
            Name = "Released Auditland",
            Color = "#6699cc",
            MapIndex = SecessionEvents.FreeMapIndex(rack),
            ReleasedFromId = unionWinner.Id,
            Population = 100_000,
            Gdp = 1.0f,
            OutputScale = 1f
        });
        var seceded = rack.AddNation(new Nation
        {
            Tag = "ZSC",
            Iso = "ZSC",
            Name = "Seceded Auditland",
            Color = "#cc6699",
            MapIndex = SecessionEvents.FreeMapIndex(rack),
            SecededFromId = unionWinner.Id,
            GraduatedMovementId = "mov_audit",
            Population = 100_000,
            Gdp = 1.0f,
            OutputScale = 1f
        });
        var winnerStates = rack.StatesOf(unionWinner);
        Check(winnerStates.Length >= 2, "unionWinner holds at least 2 states for birth classification test");
        TransferSingleState(rack, winnerStates[0], released);
        TransferSingleState(rack, winnerStates[1], seceded);
        rack.Chronicle.Record(rack, "country_released", released.Id, unionWinner.Id);
        rack.Chronicle.Record(rack, "movement_statehood", seceded.Id, -1, seceded.Name);
        EraAudit.ObserveDay(rack, w4);
        var (s4, e4) = EraAudit.ClassifyCountryChanges(rack, w4);
        Check(s4.BornCountryReleased == 1 && s4.BornMovementSecession == 1 &&
              e4.Any(ev => ev.Cause == "country_released" && ev.Tag == "ZRL" && ev.RelatedTag == unionWinner.Tag) &&
              e4.Any(ev => ev.Cause == "movement_secession" && ev.Tag == "ZSC" && ev.RelatedTag == unionWinner.Tag),
            "released and movement-seceded births classified accurately with parent tag");
        var fingerprint = CampaignFingerprint.Of(rack);
        periods.Observe(rack, w4, 0);
        Check(periods.ActiveCount == start + 2 && CampaignFingerprint.Of(rack) == fingerprint,
            "country periods observe both births without modifying the world");
        var first = periods.Rows.Single(r => r.NationId == released.Id);
        Check(first.StartKind == "country_released" && first.SourceId == unionWinner.Id &&
              first.Number == 1 && first.EndDay is null, "founding event and source recorded on the observation day");

        void AdvanceDay() => typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!
            .GetSetMethod(true)!.Invoke(rack, new object[] { rack.ElapsedHours + 24 });
        var offset = w4.ChronicleEntries.Count;
        AdvanceDay();
        TransferAllStates(rack, released, unionWinner);
        rack.Chronicle.Record(rack, "reintegration", unionWinner.Id, released.Id);
        EraAudit.ObserveDay(rack, w4);
        periods.Observe(rack, w4, offset);
        var (_, yearly) = EraAudit.ClassifyCountryChanges(rack, w4);
        Check(!yearly.Any(e => e.NationId == released.Id) && first.EndDay == first.StartDay + 1 &&
              first.EndKind == "reintegration" && first.PartnerId == unionWinner.Id,
            "one-day country visible even when both window endpoints lack it");

        var w5 = EraAudit.Begin(rack, w4);
        AdvanceDay();
        TransferSingleState(rack, rack.StatesOf(unionWinner).First(), released);
        rack.Chronicle.Record(rack, "restoration", released.Id, unionWinner.Id);
        EraAudit.ObserveDay(rack, w5);
        periods.Observe(rack, w5, 0);
        var second = periods.Rows.Last(r => r.NationId == released.Id);
        Check(second.Number == 2 && second.StartKind == "restoration" && second.EndDay is null,
            "a return across windows opens a second period for the same ID");
        var w6 = EraAudit.Begin(rack, w5);
        rack.Chronicle.Record(rack, "culture_union", released.Id, seceded.Id);
        EraAudit.ObserveDay(rack, w6);
        AdvanceDay();
        TransferAllStates(rack, released, unionWinner);
        periods.Observe(rack, w5, w5.ChronicleEntries.Count);
        Check(second.EndKind == "unknown" && second.PartnerId == -1 && periods.ActiveCount == start + 1,
            "a previous reintegration is never inferred as a cause of a later disappearance");
        rack.Chronicle.Record(rack, "regime_change", unionWinner.Id, released.Id);
        EraAudit.ObserveDay(rack, w6);
        var (_, mixed) = EraAudit.ClassifyCountryChanges(rack, w6);
        Check(mixed.Any(e => e.NationId == released.Id && e.Direction == "lost" &&
            e.Cause == "civil_war_reintegration" && e.RelatedTag == unionWinner.Tag),
            "a later change of regime supersedes an earlier union in the same year");
    }

    private static void CheckSaveBreakdown()
    {
        var rack = ExclaveSupplyTests.Rack();
        if (rack.Player is null && rack.Nations.Count > 0) rack.SetPlayer(rack.Nations[0].Id);
        var before = CampaignFingerprint.Of(rack);
        var snap = SaveSystem.ExportNetworkSnapshot(rack, "");
        var breakdown = EraAudit.InspectSaveBreakdown(snap);
        Check(CampaignFingerprint.Of(rack) == before, "save breakdown inspection preserves fingerprint");
        var topProp = breakdown.Sections.Count > 0 ? breakdown.Sections[0].PropertyName : "-";
        Check(snap.Length > 0 && breakdown.CompressedBytes == snap.Length && breakdown.RawJsonBytes > breakdown.CompressedBytes &&
              breakdown.Sections.Count > 5,
            $"save breakdown parsed cleanly (compressed={breakdown.CompressedBytes}B, raw={breakdown.RawJsonBytes}B, sections={breakdown.Sections.Count}, top={topProp})");
        long sumSections = breakdown.Sections.Sum(s => (long)s.RawUtf8Bytes);
        Check(sumSections > 0 && sumSections <= breakdown.RawJsonBytes,
            $"top-level JSON section sizes sum cleanly ({sumSections} <= {breakdown.RawJsonBytes})");
    }

    private static void TransferAllStates(Campaign campaign, Nation from, Nation to)
    {
        foreach (var state in campaign.StatesOf(from))
            TransferSingleState(campaign, state, to);
        from.Population = 0;
        from.Gdp = 0f;
    }

    private static void TransferSingleState(Campaign campaign, ScenarioState state, Nation to)
    {
        var previousOwner = campaign.NationByMapIndex(state.NationMapIndex);
        state.NationMapIndex = to.MapIndex;
        state.NationId = to.Tag;
        if (campaign.ProvinceMap is { } map && campaign.ProvinceController is not null)
        {
            for (var p = 1; p <= map.ProvinceCount; p++)
            {
                if (map.ProvinceToState[p] == state.MapIndex)
                    campaign.ProvinceController[p] = (ushort)to.MapIndex;
            }
        }
        if (previousOwner is not null && previousOwner != to)
            previousOwner.Population = Math.Max(0L, previousOwner.Population - state.Population);
        to.Population = Math.Max(1L, to.Population + state.Population);
        campaign.InvalidateStateIndex();
        campaign.MarkMapChanged();
    }
}
