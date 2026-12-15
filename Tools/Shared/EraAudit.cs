using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// Read-only, fingerprint-neutral deep diagnostic companion to <see cref="EraTrace"/>.
/// Decomposes GDP &amp; value-added drivers, weekly productivity conditions, LateModernEra gate
/// signal continuous values, per-country birth/disappearance causes (separating peaceful unions
/// from war annexations and civil-war reintegrations), and GZip save JSON section sizes.
/// Never mutates <see cref="Campaign"/>, caches, ledgers, or RNG.
/// </summary>
public static class EraAudit
{
    public readonly record struct NationWindowSnapshot(
        int Id,
        string Tag,
        string Name,
        int MapIndex,
        long Population,
        float Gdp,
        bool IsSubject);

    public sealed class Window
    {
        public int StartDay;
        public int StartYear;
        public long LastChronicleSequence;
        public readonly HashSet<int> Landed = new();
        public readonly HashSet<int> EverLanded = new();
        public readonly Dictionary<int, int> StateOwnerMapIndex = new();
        public readonly Dictionary<int, NationWindowSnapshot> NationSnapshots = new();
        public readonly List<ChronicleEntry> ChronicleEntries = new();
        public readonly HashSet<int> WarBelligerents = new();
    }

    public readonly record struct EconomyRow(
        int Year,
        int Day,
        int Countries,
        double PopulationBn,
        double WorldGdpBn,
        double GdpPerHead,
        double GrossOutputAnnBn,
        double CommodityVaAnnBn,
        double ServicesVaAnnBn,
        double IntermediateBurnAnnBn,
        double EmergentTargetBn,
        double BuildingUpkeepAnnBn,
        double OutputScaleGdpW,
        double OutputScalePopW,
        double ProductivityGdpW,
        double ProductivityPopW,
        double EmployedSharePopW,
        double ShortageIdxGdpW,
        double StabilityPopW,
        double InflationGdpW,
        double SecularDriftGdpW,
        double SecularFrontierPerHead,
        double EraProductivityScale,
        double WarOutputFactorPopW,
        double CondConst,
        double CondStability,
        double CondWar,
        double CondShortage,
        double CondMarket,
        double CondPolitics,
        double CondCycle,
        double CondTotalExBudget,
        int LowProdCountries,
        int TroublesCountries,
        long TotalBuildings,
        double AvgMarketPrice,
        double AvgMarketSatisfaction,
        int TechP10,
        int TechP50,
        int TechP90,
        string TopScaleTag,
        double TopScaleVal,
        double TopScaleGdpBn);

    public readonly record struct GateSignalsRow(
        int Year,
        int Day,
        string EraId,
        string NextEraId,
        int SignalsMetCount,
        ulong SignalsMetMask,
        int ForcedCount,
        ulong ForcedMask,
        double Transition,
        double GlobalFactor,
        double PartnerFactor,
        double DigitalEduGdpShare,
        double DigitalGovGdpShare,
        int ActiveTradePacts,
        int LandedCountries,
        double TradePactsPerCountry,
        double TradeParticipatingCountriesShare,
        double WeightedLiteracy,
        int Poles4PctCount,
        bool EraNormsActive,
        double EraNormsAnchorYear);

    public readonly record struct CountryEvent(
        int Year,
        int Day,
        string Direction,
        string Cause,
        int NationId,
        string Tag,
        string Name,
        string RelatedTag,
        long Population,
        double GdpBn,
        string ChronicleKinds);

    /// <summary>One interval of territorial statehood observed at the end of each day.
    /// An open end is censored at the last observation. Day-zero starts are left-censored.</summary>
    public sealed record CountryPeriod(int NationId, string Tag, int Number, int StartDay,
        string StartKind, int SourceId)
    {
        public int? EndDay { get; internal set; }
        public string EndKind { get; internal set; } = "";
        public int PartnerId { get; internal set; } = -1;
    }

    /// <summary>Separate from yearly comparisons so a short-lived country cannot vanish
    /// between two annual snapshots. The same tag can belong to different national IDs.</summary>
    public sealed class CountryPeriods
    {
        private readonly Dictionary<int, CountryPeriod> _last = new();
        private readonly HashSet<int> _today = new();
        private readonly List<CountryPeriod> _rows = new();
        public IReadOnlyList<CountryPeriod> Rows => _rows;
        public int ActiveCount => _today.Count;

        public CountryPeriods(Campaign campaign)
        {
            foreach (var n in campaign.Nations)
            {
                if (n.Movement is not null || !campaign.HasOwnedLand(n)) continue;
                _today.Add(n.Id);
                Add(new CountryPeriod(n.Id, n.Tag, 1, campaign.ElapsedDays, "initial", -1));
            }
        }

        private void Add(CountryPeriod row)
        {
            _last[row.NationId] = row;
            _rows.Add(row);
        }

        public void Observe(Campaign campaign, Window window, int firstEntry)
        {
            _today.Clear();
            foreach (var n in campaign.Nations)
            {
                if (n.Movement is not null || !campaign.HasOwnedLand(n)) continue;
                _today.Add(n.Id);
                if (_last.TryGetValue(n.Id, out var previous) && previous.EndDay is null) continue;
                var (kind, source) = Evidence(n.Id, true, window.ChronicleEntries, firstEntry);
                Add(new CountryPeriod(n.Id, n.Tag, (previous?.Number ?? 0) + 1, campaign.ElapsedDays, kind, source));
            }
            foreach (var (id, row) in _last)
            {
                if (row.EndDay.HasValue || _today.Contains(id)) continue;
                row.EndDay = campaign.ElapsedDays;
                (row.EndKind, row.PartnerId) = Evidence(id, false, window.ChronicleEntries, firstEntry);
            }
        }

        // Keep only a same-day chronicle marker. A historical parent, a past war or
        // a missing event is not evidence that a specific outcome happened today.
        private static (string Kind, int Peer) Evidence(int id, bool born, List<ChronicleEntry> entries, int first)
        {
            for (int i = entries.Count - 1; i >= first; i--)
            {
                var e = entries[i];
                if (born)
                {
                    if (e.ActorId == id && e.Kind is "restoration" or "country_released" or "republic_proclaimed"
                        or "peaceful_independence" or "movement_statehood" or "secession" or "secession_contested" or "civil_war")
                        return (e.Kind, e.TargetId);
                    if (e.TargetId == id && e.Kind == "coup_civil_war") return (e.Kind, e.ActorId);
                }
                else
                {
                    if (e.TargetId == id && e.Kind is "reintegration" or "regime_change") return (e.Kind, e.ActorId);
                    if (e.ActorId == id && e.Kind == "demographic_extinction") return (e.Kind, e.TargetId);
                    if ((e.TargetId == id || e.ActorId == id) && PeacefulUnionKinds.Contains(e.Kind))
                        return (e.Kind, e.TargetId == id ? e.ActorId : e.TargetId);
                }
            }
            return ("unknown", -1);
        }
    }

    public readonly record struct CountryWindowSummary(
        int Year,
        int Day,
        int LandedCountries,
        int IndependentCountries,
        int SubjectCountries,
        int LandlessMovements,
        int TotalNations,
        int FallenCount,
        int BornTotal,
        int BornMovementSecession,
        int BornPeacefulIndependence,
        int BornCivilWarRebel,
        int BornCountryReleased,
        int BornRestoration,
        int BornOther,
        int LostTotal,
        int LostWarAnnexation,
        int LostPeacefulUnion,
        int LostCivilWarReintegration,
        int LostSecessionReplacement,
        int LostDemographicExtinction,
        int LostOther);

    public readonly record struct SaveSectionSize(
        string PropertyName,
        int RawUtf8Bytes,
        int ElementCount);

    public readonly record struct SaveBreakdown(
        int CompressedBytes,
        int RawJsonBytes,
        IReadOnlyList<SaveSectionSize> Sections);

    private static readonly HashSet<string> PeacefulUnionKinds = new(StringComparer.Ordinal)
    {
        "culture_union",
        "shard_consolidated",
        "collapse_reunion",
        "subject_consolidated",
        "influence_join",
        "influence_plebiscite",
        "influence_plebiscite_unrecognised",
        "annexed_by_referendum",
        "state_formed",
        "peaceful_formation"
    };

    /// <summary>
    /// Opens a fresh audit window, optionally carrying <see cref="Window.EverLanded"/> from the prior window
    /// so countries that lose land and later return are classified as restorations.
    /// </summary>
    public static Window Begin(Campaign campaign, Window previous = null)
    {
        var window = new Window
        {
            StartDay = campaign?.ElapsedDays ?? 0,
            StartYear = campaign?.Date.Year ?? 0
        };
        if (previous is not null)
        {
            foreach (var id in previous.EverLanded)
                window.EverLanded.Add(id);
            window.LastChronicleSequence = previous.LastChronicleSequence;
        }
        if (campaign is null) return window;

        var entries = campaign.Chronicle?.Entries;
        if (entries is { Count: > 0 } && previous is null)
            window.LastChronicleSequence = entries[entries.Count - 1].Sequence;

        foreach (var nation in campaign.Nations)
        {
            var landed = campaign.HasOwnedLand(nation) && nation.Movement is null;
            window.NationSnapshots[nation.Id] = new NationWindowSnapshot(
                nation.Id,
                nation.Tag ?? "",
                nation.Name ?? "",
                nation.MapIndex,
                nation.Population,
                nation.Gdp,
                nation.IsSubject);
            if (landed)
            {
                window.Landed.Add(nation.Id);
                window.EverLanded.Add(nation.Id);
            }
        }

        foreach (var state in campaign.States)
        {
            if (state.NationMapIndex > 0)
                window.StateOwnerMapIndex[state.MapIndex] = state.NationMapIndex;
        }

        RecordActiveWars(campaign, window);
        return window;
    }

    /// <summary>
    /// Lightweight per-day read-only observer called right after <see cref="Campaign.TickDay"/> so
    /// <see cref="WorldChronicle"/> ring-buffer wraparound (2,048 entries) never drops cause records.
    /// </summary>
    public static void ObserveDay(Campaign campaign, Window window)
    {
        if (campaign is null || window is null) return;
        var entries = campaign.Chronicle?.Entries;
        if (entries is { Count: > 0 })
        {
            var last = window.LastChronicleSequence;
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry is null || entry.Sequence <= last) continue;
                window.ChronicleEntries.Add(entry);
                if (entry.Sequence > window.LastChronicleSequence)
                    window.LastChronicleSequence = entry.Sequence;
            }
        }
        RecordActiveWars(campaign, window);
    }

    private static void RecordActiveWars(Campaign campaign, Window window)
    {
        var wars = campaign.Wars;
        if (wars is null || wars.Count == 0) return;
        for (var i = 0; i < wars.Count; i++)
        {
            var war = wars[i];
            if (war is null) continue;
            if (war.Ended && war.StartedDay <= window.StartDay) continue;
            if (war.AttackerId >= 0) window.WarBelligerents.Add(war.AttackerId);
            if (war.DefenderId >= 0) window.WarBelligerents.Add(war.DefenderId);
            foreach (var n in campaign.Nations)
            {
                if (war.Involves(n.Id))
                    window.WarBelligerents.Add(n.Id);
            }
        }
    }

    public static EconomyRow MeasureEconomy(Campaign campaign)
    {
        if (campaign is null)
            return default;

        var activeWars = new List<StrategicWar>();
        foreach (var war in campaign.Wars)
            if (war is not null && !war.Ended) activeWars.Add(war);

        var frontierScratch = new List<double>();
        var techCounts = new List<int>();

        int countries = 0, lowProdCountries = 0, troublesCountries = 0;
        double totalPop = 0, totalGdp = 0;
        double grossAnn = 0, commVaAnn = 0, servVaAnn = 0, burnAnn = 0, emergentTarget = 0;
        double scaleGdpW = 0, scalePopW = 0;
        double prodGdpW = 0, prodPopW = 0;
        double empPopW = 0, shortageGdpW = 0, stabPopW = 0, inflGdpW = 0, driftGdpW = 0;
        double condConstW = 0, condStabW = 0, condWarW = 0, condShortW = 0, condMktW = 0, condPolW = 0, condCycW = 0;
        double priceSum = 0, satSum = 0;
        int marketQuoteCount = 0;
        string topScaleTag = "";
        double topScaleWeighted = -1.0, topScaleVal = 0.0, topScaleGdp = 0.0;

        var nationByMap = new Dictionary<int, Nation>();
        foreach (var nation in campaign.Nations)
        {
            if (nation.MapIndex > 0) nationByMap[nation.MapIndex] = nation;
            if (nation.Population >= 10_000_000 && nation.Gdp > 0f)
                frontierScratch.Add(nation.Gdp * 1e9 / nation.Population);

            if (!campaign.HasOwnedLand(nation) || nation.Movement is not null) continue;
            countries++;
            techCounts.Add(nation.Technologies?.Count ?? 0);

            var pop = Math.Max(0L, nation.Population);
            var gdp = Math.Max(0.0, nation.Gdp);
            totalPop += pop;
            totalGdp += gdp;

            var scale = nation.OutputScale > 0f && float.IsFinite(nation.OutputScale) ? (double)nation.OutputScale : 0.0;
            var commVa = Math.Max(0.0, nation.WeeklyCommodityValueAdded);
            var servVa = Math.Max(0.0, nation.WeeklyServicesValueAdded);
            var burn = Math.Max(0.0, nation.WeeklyIntermediateBurn);
            var gross = Math.Max(0.0, nation.GrossOutput);

            grossAnn += gross * 52.0 * scale;
            commVaAnn += commVa * 52.0 * scale;
            servVaAnn += servVa * 52.0 * scale;
            burnAnn += burn * 52.0 * scale;
            emergentTarget += (commVa + servVa) * 52.0 * scale;

            scaleGdpW += scale * gdp;
            if (scale * gdp > topScaleWeighted)
            {
                topScaleWeighted = scale * gdp;
                topScaleTag = nation.Tag ?? "";
                topScaleVal = scale;
                topScaleGdp = gdp;
            }
            scalePopW += scale * pop;
            prodGdpW += nation.Productivity * gdp;
            prodPopW += nation.Productivity * pop;
            empPopW += nation.EmployedShare * pop;
            shortageGdpW += nation.ShortageIndex * gdp;
            stabPopW += nation.Stability * pop;
            inflGdpW += nation.Inflation * gdp;
            driftGdpW += nation.SecularDrift * gdp;

            if (nation.Productivity <= 0.16f) lowProdCountries++;
            if (nation.TroublesDays > 0) troublesCountries++;

            var atWar = false;
            for (var w = 0; w < activeWars.Count; w++)
            {
                if (activeWars[w].Involves(nation.Id)) { atWar = true; break; }
            }

            var indSup = nation.Market.GetValueOrDefault(Commodity.IndustrialMaterials)?.Satisfaction ?? 1f;
            var engSup = nation.Market.GetValueOrDefault(Commodity.Energy)?.Satisfaction ?? 1f;
            var marketOutput = 0.65f + indSup * 0.18f + engSup * 0.17f;
            var macroWave = GeopoliticalCycle.MacroEconomicWave(campaign, nation);
            var sclerosis = GeopoliticalCycle.InstitutionalSclerosis(campaign, nation);
            var gov = PoliticsCore.GovernmentOf(nation);
            var ideo = PoliticsCore.IdeologyOf(nation);

            var cConst = 0.006;
            var cStab = (nation.Stability - 0.5) * 0.018;
            var cWar = atWar ? -0.018 : 0.0;
            var cShort = -(double)nation.ShortageIndex * campaign.Defines.ShortageAnnualGrowthPenalty;
            var cMkt = -(1.0 - marketOutput) * 0.020;
            var cPol = (double)GovernmentFocusRules.AnnualGrowth(nation.GovernmentFocus) + gov.Growth + ideo.Growth;
            var cCyc = macroWave * 0.024 - sclerosis * 0.010;

            condConstW += cConst * gdp;
            condStabW += cStab * gdp;
            condWarW += cWar * gdp;
            condShortW += cShort * gdp;
            condMktW += cMkt * gdp;
            condPolW += cPol * gdp;
            condCycW += cCyc * gdp;

            foreach (var quote in nation.Market.Values)
            {
                if (quote is null) continue;
                if (float.IsFinite(quote.Price) && quote.Price > 0f)
                {
                    priceSum += quote.Price;
                    satSum += Math.Clamp(quote.Satisfaction, 0f, 1f);
                    marketQuoteCount++;
                }
            }
        }

        long totalBuildings = 0;
        double upkeepAnnBn = 0;
        double warFactorPopSum = 0, statePopSum = 0;
        foreach (var state in campaign.States)
        {
            if (state.NationMapIndex <= 0 || state.Unclaimed) continue;
            if (!nationByMap.TryGetValue(state.NationMapIndex, out var owner) || owner.Movement is not null) continue;
            var scale = owner.OutputScale > 0f && float.IsFinite(owner.OutputScale) ? (double)owner.OutputScale : 0.0;
            if (state.Buildings is { Count: > 0 })
            {
                foreach (var count in state.Buildings.Values)
                    if (count > 0) totalBuildings += count;
                upkeepAnnBn += EconomyValueAdded.RegionWeeklyBuildingUpkeep(campaign, owner, state) * 52.0 * scale;
            }
            if (state.Population > 0)
            {
                var wf = WarDamage.OutputFactor(campaign, owner, state);
                warFactorPopSum += wf * state.Population;
                statePopSum += state.Population;
            }
        }

        double frontier = 0;
        if (frontierScratch.Count > 0)
        {
            frontierScratch.Sort();
            frontier = frontierScratch[Math.Min(frontierScratch.Count - 1, (int)(frontierScratch.Count * 0.9))];
        }

        int techP10 = 0, techP50 = 0, techP90 = 0;
        if (techCounts.Count > 0)
        {
            techCounts.Sort();
            techP10 = techCounts[Math.Min(techCounts.Count - 1, (int)(techCounts.Count * 0.1))];
            techP50 = techCounts[Math.Min(techCounts.Count - 1, (int)(techCounts.Count * 0.5))];
            techP90 = techCounts[Math.Min(techCounts.Count - 1, (int)(techCounts.Count * 0.9))];
        }

        var invGdp = totalGdp > 0 ? 1.0 / totalGdp : 0.0;
        var invPop = totalPop > 0 ? 1.0 / totalPop : 0.0;
        var cConstAvg = condConstW * invGdp;
        var cStabAvg = condStabW * invGdp;
        var cWarAvg = condWarW * invGdp;
        var cShortAvg = condShortW * invGdp;
        var cMktAvg = condMktW * invGdp;
        var cPolAvg = condPolW * invGdp;
        var cCycAvg = condCycW * invGdp;

        return new EconomyRow(
            Year: campaign.Date.Year,
            Day: campaign.ElapsedDays,
            Countries: countries,
            PopulationBn: totalPop / 1e9,
            WorldGdpBn: totalGdp,
            GdpPerHead: totalPop > 0 ? totalGdp * 1e9 / totalPop : 0.0,
            GrossOutputAnnBn: grossAnn,
            CommodityVaAnnBn: commVaAnn,
            ServicesVaAnnBn: servVaAnn,
            IntermediateBurnAnnBn: burnAnn,
            EmergentTargetBn: emergentTarget,
            BuildingUpkeepAnnBn: upkeepAnnBn,
            OutputScaleGdpW: scaleGdpW * invGdp,
            OutputScalePopW: scalePopW * invPop,
            ProductivityGdpW: prodGdpW * invGdp,
            ProductivityPopW: prodPopW * invPop,
            EmployedSharePopW: empPopW * invPop,
            ShortageIdxGdpW: shortageGdpW * invGdp,
            StabilityPopW: stabPopW * invPop,
            InflationGdpW: inflGdpW * invGdp,
            SecularDriftGdpW: driftGdpW * invGdp,
            SecularFrontierPerHead: frontier,
            EraProductivityScale: EconomyValueAdded.EraProductivityScale(campaign),
            WarOutputFactorPopW: statePopSum > 0 ? warFactorPopSum / statePopSum : 1.0,
            CondConst: cConstAvg,
            CondStability: cStabAvg,
            CondWar: cWarAvg,
            CondShortage: cShortAvg,
            CondMarket: cMktAvg,
            CondPolitics: cPolAvg,
            CondCycle: cCycAvg,
            CondTotalExBudget: cConstAvg + cStabAvg + cWarAvg + cShortAvg + cMktAvg + cPolAvg + cCycAvg,
            LowProdCountries: lowProdCountries,
            TroublesCountries: troublesCountries,
            TotalBuildings: totalBuildings,
            AvgMarketPrice: marketQuoteCount > 0 ? priceSum / marketQuoteCount : 0.0,
            AvgMarketSatisfaction: marketQuoteCount > 0 ? satSum / marketQuoteCount : 0.0,
            TechP10: techP10,
            TechP50: techP50,
            TechP90: techP90,
            TopScaleTag: topScaleTag,
            TopScaleVal: topScaleVal,
            TopScaleGdpBn: topScaleGdp);
    }

    /// <summary>
    /// Computes the exact continuous values behind every <see cref="LateModernEra"/> transition signal
    /// (plus true participating-country share vs raw pact count) without mutating era state.
    /// </summary>
    public static GateSignalsRow MeasureGateSignals(Campaign campaign)
    {
        if (campaign is null)
            return default;

        double totalGdp = 0, eduGdp = 0, govGdp = 0, totalPop = 0, literatePop = 0;
        int landedCountries = 0;
        var landedIds = new HashSet<int>();

        foreach (var n in campaign.Nations)
        {
            if (n.Landless || n.Population <= 0 || n.Movement is not null) continue;
            landedCountries++;
            landedIds.Add(n.Id);
            totalPop += n.Population;
            literatePop += n.Literacy * (double)n.Population;
            if (n.Gdp <= 0f) continue;
            totalGdp += n.Gdp;
            if (n.HasTechnology("digital_education")) eduGdp += n.Gdp;
            if (n.HasTechnology("digital_government")) govGdp += n.Gdp;
        }

        int poles4Pct = 0;
        if (totalGdp > 0)
        {
            foreach (var n in campaign.Nations)
            {
                if (!n.IsSubject && n.Movement is null && n.Population > 0 && !n.Landless && n.Gdp >= totalGdp * 0.04)
                    poles4Pct++;
            }
        }

        int activePacts = 0;
        var participants = new HashSet<int>();
        foreach (var pair in campaign.Relations.Values)
        {
            if (!pair.TradeAgreement || pair.Stance == DiplomaticStance.AtWar ||
                pair.EmbargoBy(pair.A) || pair.EmbargoBy(pair.B)) continue;
            activePacts++;
            if (landedIds.Contains(pair.A)) participants.Add(pair.A);
            if (landedIds.Contains(pair.B)) participants.Add(pair.B);
        }

        var era = campaign.HistoricalEra;
        var metMask = era is not null ? era.Clock.Met : 0UL;
        var forcedMask = era is not null ? era.Clock.Forced : 0UL;

        return new GateSignalsRow(
            Year: campaign.Date.Year,
            Day: campaign.ElapsedDays,
            EraId: era?.Id ?? "-",
            NextEraId: era is not null && era.NextId.Length > 0 ? era.NextId : "-",
            SignalsMetCount: era?.SignalsMet ?? 0,
            SignalsMetMask: metMask,
            ForcedCount: era?.ForcedCount ?? 0,
            ForcedMask: forcedMask,
            Transition: era?.Transition ?? 0.0,
            GlobalFactor: era?.GlobalFactor ?? 1.0,
            PartnerFactor: era?.PartnerFactor ?? 1.0,
            DigitalEduGdpShare: totalGdp > 0 ? eduGdp / totalGdp : 0.0,
            DigitalGovGdpShare: totalGdp > 0 ? govGdp / totalGdp : 0.0,
            ActiveTradePacts: activePacts,
            LandedCountries: landedCountries,
            TradePactsPerCountry: landedCountries > 0 ? activePacts / (double)landedCountries : 0.0,
            TradeParticipatingCountriesShare: landedCountries > 0 ? participants.Count / (double)landedCountries : 0.0,
            WeightedLiteracy: totalPop > 0 ? literatePop / totalPop : 0.0,
            Poles4PctCount: poles4Pct,
            EraNormsActive: campaign.EraNorms.Active,
            EraNormsAnchorYear: campaign.EraNorms.AnchorYear);
    }

    public static (CountryWindowSummary Summary, List<CountryEvent> Events) ClassifyCountryChanges(
        Campaign campaign,
        Window window)
    {
        var events = new List<CountryEvent>();
        if (campaign is null)
            return (default, events);

        int landedNow = 0, independentNow = 0, subjectNow = 0, landlessMovements = 0;
        var currentLandedIds = new HashSet<int>();
        var nationByMap = new Dictionary<int, Nation>();
        foreach (var n in campaign.Nations)
        {
            if (n.MapIndex > 0) nationByMap[n.MapIndex] = n;
            var hasLand = campaign.HasOwnedLand(n);
            if (n.Movement is not null)
            {
                if (!hasLand) landlessMovements++;
                continue;
            }
            if (!hasLand) continue;
            landedNow++;
            currentLandedIds.Add(n.Id);
            if (n.IsSubject) subjectNow++;
            else independentNow++;
        }

        int bornMov = 0, bornPeace = 0, bornRebel = 0, bornRel = 0, bornRest = 0, bornOther = 0;
        int lostWar = 0, lostUnion = 0, lostReint = 0, lostSec = 0, lostExt = 0, lostOther = 0;

        if (window is not null)
        {
            var entriesByNation = new Dictionary<int, List<ChronicleEntry>>();
            for (var i = 0; i < window.ChronicleEntries.Count; i++)
            {
                var e = window.ChronicleEntries[i];
                if (e.ActorId >= 0) AddChronicleIndex(entriesByNation, e.ActorId, e);
                if (e.TargetId >= 0 && e.TargetId != e.ActorId) AddChronicleIndex(entriesByNation, e.TargetId, e);
            }

            // Build current state ownership lookup for predecessor -> successor resolution
            var currentStateOwner = new Dictionary<int, int>();
            foreach (var state in campaign.States)
                if (state.NationMapIndex > 0) currentStateOwner[state.MapIndex] = state.NationMapIndex;

            // 1. Disappearances (had land at window start, lost all land by window end)
            foreach (var id in window.Landed)
            {
                if (currentLandedIds.Contains(id)) continue;
                var nation = campaign.NationById(id);
                window.NationSnapshots.TryGetValue(id, out var snap);
                entriesByNation.TryGetValue(id, out var logs);

                var dominantSuccessor = FindDominantSuccessor(id, snap.MapIndex, window.StateOwnerMapIndex, currentStateOwner, nationByMap);
                var (cause, relatedTag, kinds) = ClassifyDisappearance(campaign, window, id, nation, dominantSuccessor, logs);

                switch (cause)
                {
                    case "war_annexation": lostWar++; break;
                    case "peaceful_union": lostUnion++; break;
                    case "civil_war_reintegration": lostReint++; break;
                    case "secession_replacement": lostSec++; break;
                    case "demographic_extinction": lostExt++; break;
                    default: lostOther++; break;
                }

                events.Add(new CountryEvent(
                    campaign.Date.Year,
                    campaign.ElapsedDays,
                    "lost",
                    cause,
                    id,
                    nation?.Tag ?? snap.Tag ?? "",
                    nation?.Name ?? snap.Name ?? "",
                    relatedTag,
                    snap.Population,
                    snap.Gdp,
                    kinds));
            }

            // 2. Appearances (did not have land at window start, holds land at window end)
            foreach (var id in currentLandedIds)
            {
                if (window.Landed.Contains(id)) continue;
                var nation = campaign.NationById(id);
                if (nation is null) continue;
                entriesByNation.TryGetValue(id, out var logs);

                var dominantPrev = FindDominantPredecessor(nation.MapIndex, window.StateOwnerMapIndex, currentStateOwner, campaign);
                var (cause, relatedTag, kinds) = ClassifyAppearance(campaign, window, nation, dominantPrev, logs);

                switch (cause)
                {
                    case "movement_secession": bornMov++; break;
                    case "peaceful_independence": bornPeace++; break;
                    case "civil_war_rebel": bornRebel++; break;
                    case "country_released": bornRel++; break;
                    case "restoration": bornRest++; break;
                    default: bornOther++; break;
                }

                events.Add(new CountryEvent(
                    campaign.Date.Year,
                    campaign.ElapsedDays,
                    "born",
                    cause,
                    nation.Id,
                    nation.Tag ?? "",
                    nation.Name ?? "",
                    relatedTag,
                    nation.Population,
                    nation.Gdp,
                    kinds));
            }
        }

        var summary = new CountryWindowSummary(
            Year: campaign.Date.Year,
            Day: campaign.ElapsedDays,
            LandedCountries: landedNow,
            IndependentCountries: independentNow,
            SubjectCountries: subjectNow,
            LandlessMovements: landlessMovements,
            TotalNations: campaign.Nations.Count,
            FallenCount: campaign.Fallen.Count,
            BornTotal: bornMov + bornPeace + bornRebel + bornRel + bornRest + bornOther,
            BornMovementSecession: bornMov,
            BornPeacefulIndependence: bornPeace,
            BornCivilWarRebel: bornRebel,
            BornCountryReleased: bornRel,
            BornRestoration: bornRest,
            BornOther: bornOther,
            LostTotal: lostWar + lostUnion + lostReint + lostSec + lostExt + lostOther,
            LostWarAnnexation: lostWar,
            LostPeacefulUnion: lostUnion,
            LostCivilWarReintegration: lostReint,
            LostSecessionReplacement: lostSec,
            LostDemographicExtinction: lostExt,
            LostOther: lostOther);

        return (summary, events);
    }

    private static void AddChronicleIndex(Dictionary<int, List<ChronicleEntry>> map, int nationId, ChronicleEntry entry)
    {
        if (!map.TryGetValue(nationId, out var list))
            map[nationId] = list = new List<ChronicleEntry>();
        list.Add(entry);
    }

    private static Nation FindDominantSuccessor(
        int lostNationId,
        int lostMapIndex,
        Dictionary<int, int> beforeOwners,
        Dictionary<int, int> currentOwners,
        Dictionary<int, Nation> nationByMap)
    {
        if (lostMapIndex <= 0) return null;
        var counts = new Dictionary<int, int>();
        foreach (var (stateMapIdx, prevOwnerMap) in beforeOwners)
        {
            if (prevOwnerMap != lostMapIndex) continue;
            if (!currentOwners.TryGetValue(stateMapIdx, out var nowOwnerMap) || nowOwnerMap == lostMapIndex) continue;
            counts[nowOwnerMap] = counts.GetValueOrDefault(nowOwnerMap) + 1;
        }
        int bestMap = -1, bestCount = 0;
        foreach (var (mapIdx, count) in counts)
        {
            if (count > bestCount || (count == bestCount && mapIdx < bestMap))
            {
                bestCount = count;
                bestMap = mapIdx;
            }
        }
        if (bestMap > 0 && nationByMap.TryGetValue(bestMap, out var successor) && successor.Id != lostNationId)
            return successor;
        return null;
    }

    private static Nation FindDominantPredecessor(
        int newMapIndex,
        Dictionary<int, int> beforeOwners,
        Dictionary<int, int> currentOwners,
        Campaign campaign)
    {
        if (newMapIndex <= 0) return null;
        var counts = new Dictionary<int, int>();
        foreach (var (stateMapIdx, nowOwnerMap) in currentOwners)
        {
            if (nowOwnerMap != newMapIndex) continue;
            if (!beforeOwners.TryGetValue(stateMapIdx, out var prevOwnerMap) || prevOwnerMap == newMapIndex) continue;
            counts[prevOwnerMap] = counts.GetValueOrDefault(prevOwnerMap) + 1;
        }
        int bestMap = -1, bestCount = 0;
        foreach (var (mapIdx, count) in counts)
        {
            if (count > bestCount || (count == bestCount && mapIdx < bestMap))
            {
                bestCount = count;
                bestMap = mapIdx;
            }
        }
        return bestMap > 0 ? campaign.NationByMapIndex(bestMap) : null;
    }

    private static (string Cause, string RelatedTag, string Kinds) ClassifyDisappearance(
        Campaign campaign,
        Window window,
        int id,
        Nation nation,
        Nation successor,
        List<ChronicleEntry> logs)
    {
        var relatedTag = successor?.Tag ?? "";
        var kindSet = new List<string>();
        var sawPeacefulUnion = false;
        var sawReintegration = false;
        var sawExtinction = false;
        var sawRegimeChange = false;
        int unionPartnerId = -1, reintPartnerId = -1;

        if (logs is not null)
        {
            for (var i = 0; i < logs.Count; i++)
            {
                var e = logs[i];
                var k = e.Kind ?? "";
                if (k.Length > 0 && !kindSet.Contains(k)) kindSet.Add(k);

                if (PeacefulUnionKinds.Contains(k) && (e.TargetId == id || e.ActorId == id))
                {
                    sawPeacefulUnion = true;
                    unionPartnerId = e.ActorId == id ? e.TargetId : e.ActorId;
                }
                else if (k == "reintegration" && e.TargetId == id)
                {
                    sawReintegration = true;
                    reintPartnerId = e.ActorId;
                }
                else if (k == "demographic_extinction" && e.ActorId == id)
                {
                    sawExtinction = true;
                }
                else if (k == "regime_change" && e.TargetId == id)
                {
                    sawRegimeChange = true;
                    reintPartnerId = e.ActorId;
                }
            }
        }

        var kinds = kindSet.Count > 0 ? string.Join("|", kindSet) : "";
        if (sawExtinction) return ("demographic_extinction", relatedTag, kinds);
        if (sawPeacefulUnion)
        {
            var partner = unionPartnerId >= 0 ? campaign.NationById(unionPartnerId) : successor;
            return ("peaceful_union", partner?.Tag ?? relatedTag, kinds);
        }
        if (sawReintegration || sawRegimeChange || (nation is not null && nation.RevoltParentId >= 0))
        {
            var parent = reintPartnerId >= 0
                ? campaign.NationById(reintPartnerId)
                : (nation is not null && nation.RevoltParentId >= 0 ? campaign.NationById(nation.RevoltParentId) : successor);
            return ("civil_war_reintegration", parent?.Tag ?? relatedTag, kinds);
        }

        var inWar = window.WarBelligerents.Contains(id);
        if (successor is not null && (successor.SecededFromId == id || successor.RevoltParentId == id) && !inWar)
            return ("secession_replacement", successor.Tag ?? relatedTag, kinds);

        if (inWar)
            return ("war_annexation", relatedTag, kinds);

        if (successor is not null && !inWar)
            return ("peaceful_union", successor.Tag ?? relatedTag, kinds);

        return ("other_transfer", relatedTag, kinds);
    }

    private static (string Cause, string RelatedTag, string Kinds) ClassifyAppearance(
        Campaign campaign,
        Window window,
        Nation nation,
        Nation prevOwner,
        List<ChronicleEntry> logs)
    {
        var relatedTag = prevOwner?.Tag ?? "";
        var kindSet = new List<string>();
        bool sawRest = false, sawPeaceInd = false, sawRel = false, sawRebel = false, sawMov = false;
        int sourceId = -1;

        if (logs is not null)
        {
            for (var i = 0; i < logs.Count; i++)
            {
                var e = logs[i];
                var k = e.Kind ?? "";
                if (k.Length > 0 && !kindSet.Contains(k)) kindSet.Add(k);

                if (k == "restoration" && e.ActorId == nation.Id) { sawRest = true; sourceId = e.TargetId; }
                else if (k == "peaceful_independence" && e.ActorId == nation.Id) { sawPeaceInd = true; sourceId = e.TargetId; }
                else if ((k == "country_released" || k == "republic_proclaimed") && e.ActorId == nation.Id) { sawRel = true; sourceId = e.TargetId; }
                else if ((k == "coup_civil_war" && e.TargetId == nation.Id) || (k == "civil_war" && (e.ActorId == nation.Id || e.TargetId == nation.Id)))
                {
                    sawRebel = true;
                    sourceId = e.ActorId == nation.Id ? e.TargetId : e.ActorId;
                }
                else if ((k == "movement_statehood" || k == "secession" || k == "secession_contested") && (e.ActorId == nation.Id || e.TargetId == nation.Id))
                {
                    sawMov = true;
                    sourceId = e.ActorId == nation.Id ? e.TargetId : e.ActorId;
                }
            }
        }

        string ResolveParentTag()
        {
            if (sourceId >= 0 && campaign.NationById(sourceId) is { } src) return src.Tag ?? relatedTag;
            if (nation.RevoltParentId >= 0 && campaign.NationById(nation.RevoltParentId) is { } rp) return rp.Tag ?? relatedTag;
            if (nation.ReleasedFromId >= 0 && campaign.NationById(nation.ReleasedFromId) is { } rl) return rl.Tag ?? relatedTag;
            if (nation.SecededFromId >= 0 && campaign.NationById(nation.SecededFromId) is { } sc) return sc.Tag ?? relatedTag;
            return relatedTag;
        }

        var kinds = kindSet.Count > 0 ? string.Join("|", kindSet) : "";
        var parentTag = ResolveParentTag();

        if (sawRest || window.EverLanded.Contains(nation.Id))
            return ("restoration", parentTag, kinds);
        if (sawPeaceInd)
            return ("peaceful_independence", parentTag, kinds);
        if (sawRel)
            return ("country_released", parentTag, kinds);
        if (sawRebel)
            return ("civil_war_rebel", parentTag, kinds);
        if (sawMov)
            return ("movement_secession", parentTag, kinds);
        if (!string.IsNullOrEmpty(nation.GraduatedMovementId) || nation.SecededFromId >= 0)
            return ("movement_secession", parentTag, kinds);
        if (nation.RevoltParentId >= 0)
            return ("civil_war_rebel", parentTag, kinds);
        if (nation.ReleasedFromId >= 0)
            return ("country_released", parentTag, kinds);
        return ("emerged_other", parentTag, kinds);
    }

    /// <summary>
    /// Decompresses a GZip JSON snapshot produced by <see cref="SaveSystem.ExportNetworkSnapshot"/>
    /// and measures the exact raw UTF-8 byte share of every top-level JSON section.
    /// </summary>
    public static SaveBreakdown InspectSaveBreakdown(byte[] compressedSnapshot)
    {
        if (compressedSnapshot is null || compressedSnapshot.Length == 0)
            return new SaveBreakdown(0, 0, Array.Empty<SaveSectionSize>());

        byte[] rawBytes;
        if (compressedSnapshot.Length >= 2 && compressedSnapshot[0] == 0x1F && compressedSnapshot[1] == 0x8B)
        {
            using var input = new MemoryStream(compressedSnapshot);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            rawBytes = output.ToArray();
        }
        else
        {
            rawBytes = compressedSnapshot;
        }

        var sections = new List<SaveSectionSize>();
        using var doc = JsonDocument.Parse(rawBytes);
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var rawLen = Encoding.UTF8.GetByteCount(prop.Value.GetRawText());
                var count = prop.Value.ValueKind switch
                {
                    JsonValueKind.Array => prop.Value.GetArrayLength(),
                    JsonValueKind.Object => CountObjectProperties(prop.Value),
                    _ => 1
                };
                sections.Add(new SaveSectionSize(prop.Name, rawLen, count));
            }
        }
        sections.Sort(static (a, b) =>
        {
            var cmp = b.RawUtf8Bytes.CompareTo(a.RawUtf8Bytes);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.PropertyName, b.PropertyName);
        });
        return new SaveBreakdown(compressedSnapshot.Length, rawBytes.Length, sections);
    }

    private static int CountObjectProperties(JsonElement element)
    {
        var count = 0;
        foreach (var _ in element.EnumerateObject()) count++;
        return count;
    }

    public static string CsvEscape(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    public static string F(double value, int digits = 4) =>
        double.IsFinite(value)
            ? value.ToString("F" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
            : "";
}
