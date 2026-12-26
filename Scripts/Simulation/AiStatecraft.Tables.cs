using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using RBush;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    /// <summary>
    /// One campaign's daily statecraft tables - military strength, a map-index lookup,
    /// regions held, the great powers and who has signed what.
    ///
    /// They used to be static scratch stamped with the last campaign that asked, which is
    /// correct for exactly one world at a time: a second campaign stepping beside the first
    /// flipped the stamp every time it ticked, so the first world's tables were rebuilt
    /// from its own mid-day state every hour where the solo run kept the morning's answer.
    /// Same inputs, different freshness, different wars - the march-pace divergence one
    /// table over. Per-campaign tables make "worked out once a day" mean the same thing in
    /// both runs.
    /// </summary>
    internal sealed class DailyTables
    {
        private const int MaxDenseCap = 65536;

        internal int Day = int.MinValue;
        internal int BuildingDay, Readers;
        internal IEnumerator<int> Building;

        internal void DiscardBuild()
        {
            Building?.Dispose();
            Building = null;
        }

        /// <summary>False until the first <see cref="EnsureDailyTables"/> has filled the maps.</summary>
        internal bool Built;
        internal float[] StrengthDense = Array.Empty<float>();
        internal bool[] HasStrengthDense = Array.Empty<bool>();
        internal Dictionary<int, float> StrengthOverflow;
        internal Nation[] NationByMapDense = Array.Empty<Nation>();
        internal Dictionary<int, Nation> NationByMapOverflow;
        internal int[] RegionCountDense = Array.Empty<int>();
        internal Dictionary<int, int> RegionCountOverflow;
        internal List<int>[] SignedWithDense = Array.Empty<List<int>>();
        internal Dictionary<int, List<int>> SignedWithOverflow;
        internal readonly Stack<List<int>> SignedListPool = new();
        internal readonly List<Nation> GreatPowers = new();
        internal int SignedWithTreatyVersion = int.MinValue;
        internal int SignedWithRelationCount = -1;
        internal readonly Dictionary<int, (int Hulls, List<int> Targets)> Overseas = new();
        internal int OverseasNationCount = -1;
        internal readonly Dictionary<int, List<int>> FriendsOf = new();
        internal int FriendsDay = int.MinValue;
        internal AllianceSystem.OfferScan AllianceScan;
        internal Dictionary<int, ScenarioState> StateByMapIndex;
        internal int GeographyWeek = int.MinValue;
        internal int GeographyStates = -1;
        internal readonly List<Nation> LiveNationsSorted = new();
        internal int LiveNationsDay = int.MinValue;
        internal int LiveNationsCount = -1;
        internal RBush<NationSpatialEntry> NationSpatialTree;
        internal int NationSpatialDay = int.MinValue;
        internal int NationSpatialCount = -1;
        // What the tree was built from, in order: a country, its capital's wrapped longitude
        // and its latitude. Capitals seldom move, so most days the same input would bulk-load
        // the very same tree again; the tree built from it is kept instead. Under SpatialGate.
        internal readonly List<(Nation Nation, float Longitude, float Latitude)> NationSpatialInputs = new();
        internal readonly List<(Nation Nation, float Longitude, float Latitude)> NationSpatialScratch = new();
        internal readonly object SpatialGate = new();
        internal readonly List<StrategicWar> WarmakingOpenScratch = new();
        internal bool InStatecraftTick;
        internal bool InStatecraftParallel;
        internal List<(Nation Nation, float Spare)>[] ExportersByGood;
        internal int ExportersDay = int.MinValue;
        internal int ExportersNationCount = -1;
        internal readonly DiplomaticOutreach.OfferScan MissionScan = new();
        internal AiDiplomacyScanTable DipScanTable;

        internal bool[] ActiveNationDense = Array.Empty<bool>();
        internal int ActiveNationCap;

        internal Campaign WarSummaryCampaign;
        internal int WarSummaryDay = int.MinValue;
        internal int WarSummaryRev = int.MinValue;
        internal int WarSummaryLen;
        internal bool[] AtWarDense = Array.Empty<bool>();
        internal bool[] InCivilWarDense = Array.Empty<bool>();
        internal bool[] TargetOnlyCivilDense = Array.Empty<bool>();
        internal float[] TargetStretchDense = Array.Empty<float>();
        internal bool[] PendingPeaceDense = Array.Empty<bool>();
        internal int[] WarFrontsScratch = Array.Empty<int>();
        internal float[] WarWorstScratch = Array.Empty<float>();

        internal bool[] PendingUltimatumDense = Array.Empty<bool>();
        internal int PendingUltimatumLen;

        internal int[] FleetHullsDense = Array.Empty<int>();
        internal float[] FleetLatDense = Array.Empty<float>();
        internal float[] FleetLonDense = Array.Empty<float>();
        internal int FleetHullsLen;

        internal bool[] HasLandLeaseDense = Array.Empty<bool>();
        internal int LandLeaseLen;
        internal int LandLeaseDay = int.MinValue;
        internal int LandLeaseCount = -1;
        internal int LandLeaseWarRev = int.MinValue;

        internal List<ConstructionProject>[] ConstructionByNationDense = Array.Empty<List<ConstructionProject>>();
        internal readonly Stack<List<ConstructionProject>> ConstructionListPool = new();
        internal int ConstructionIndexLen;
        internal int ConstructionIndexDay = int.MinValue;
        internal int ConstructionIndexCount = -1;

        internal readonly Dictionary<Commodity, float> WorldRatios = new();
        internal readonly Dictionary<Commodity, (float Prod, float Dem)> WorldRatioProdScratch = new();
        internal int WorldRatioDay = int.MinValue;
        internal int WorldRatioNations = -1;
        internal int WorldRatioOwnershipRev = int.MinValue;
        internal int WorldRatioWarRev = int.MinValue;

        internal void EnsureWarSummary(Campaign campaign)
        {
            if (ReferenceEquals(WarSummaryCampaign, campaign) &&
                WarSummaryDay == campaign.ElapsedDays &&
                WarSummaryRev == campaign.WarRevision)
                return;

            var nations = campaign.Nations;
            var maxId = nations.Count;
            for (var i = 0; i < nations.Count; i++)
                if (nations[i].Id >= maxId) maxId = nations[i].Id + 1;

            var live = Warfare.LiveWars(campaign);
            for (var wi = 0; wi < live.Count; wi++)
            {
                var w = live[wi];
                if (w.Ended) continue;
                if (w.AttackerId >= maxId) maxId = w.AttackerId + 1;
                if (w.DefenderId >= maxId) maxId = w.DefenderId + 1;
                foreach (var aid in w.AttackerAllies)
                    if (aid >= maxId) maxId = aid + 1;
                foreach (var did in w.DefenderAllies)
                    if (did >= maxId) maxId = did + 1;
            }

            var len = Math.Min(Math.Max(maxId, 256), MaxDenseCap);
            if (AtWarDense.Length < len)
            {
                AtWarDense = new bool[len];
                InCivilWarDense = new bool[len];
                TargetOnlyCivilDense = new bool[len];
                TargetStretchDense = new float[len];
                PendingPeaceDense = new bool[len];
                WarFrontsScratch = new int[len];
                WarWorstScratch = new float[len];
            }
            else
            {
                Array.Clear(AtWarDense, 0, len);
                Array.Clear(InCivilWarDense, 0, len);
                Array.Clear(TargetStretchDense, 0, len);
                Array.Clear(PendingPeaceDense, 0, len);
                Array.Clear(WarFrontsScratch, 0, len);
                Array.Clear(WarWorstScratch, 0, len);
            }
            Array.Fill(TargetOnlyCivilDense, true, 0, len);
            WarSummaryLen = len;

            for (var wi = 0; wi < live.Count; wi++)
            {
                var war = live[wi];
                if (war.Ended) continue;
                var civil = war.CivilConflict;
                var pending = war.PendingOfferFromId >= 0;
                var attAgainst = -war.WarScore;
                var defAgainst = war.WarScore;
                RecordWarSide(war.AttackerId, war.AttackerAllies, civil, pending, attAgainst);
                RecordWarSide(war.DefenderId, war.DefenderAllies, civil, pending, defAgainst);
            }

            for (var id = 0; id < len; id++)
            {
                var fronts = WarFrontsScratch[id];
                if (fronts > 0)
                    TargetStretchDense[id] = M.Clamp((fronts - 1) * 0.5f + M.Clamp01(WarWorstScratch[id] / 100f), 0f, 2f);
            }

            WarSummaryCampaign = campaign;
            WarSummaryDay = campaign.ElapsedDays;
            WarSummaryRev = campaign.WarRevision;

            void RecordWarSide(int leader, HashSet<int> allies, bool civil, bool pending, float against)
            {
                MarkParticipant(leader, civil, pending, against);
                foreach (var allyId in allies)
                    MarkParticipant(allyId, civil, pending, against);
            }

            void MarkParticipant(int id, bool civil, bool pending, float against)
            {
                if ((uint)id >= (uint)len) return;
                AtWarDense[id] = true;
                if (pending) PendingPeaceDense[id] = true;
                if (civil)
                {
                    InCivilWarDense[id] = true;
                    return;
                }
                TargetOnlyCivilDense[id] = false;
                WarFrontsScratch[id]++;
                if (against > WarWorstScratch[id]) WarWorstScratch[id] = against;
            }
        }

        internal bool IsAtWarFast(int nationId) =>
            (uint)nationId < (uint)WarSummaryLen && AtWarDense[nationId];

        internal bool HasPendingPeaceFast(int nationId) =>
            (uint)nationId < (uint)WarSummaryLen && PendingPeaceDense[nationId];

        internal void EnsurePendingUltimatums(Campaign campaign, int maxId)
        {
            var len = Math.Min(Math.Max(maxId, 256), MaxDenseCap);
            if (PendingUltimatumDense.Length < len) PendingUltimatumDense = new bool[len];
            else Array.Clear(PendingUltimatumDense, 0, len);
            PendingUltimatumLen = len;
            var papers = campaign.UltimatumPapers;
            for (var i = 0; i < papers.Count; i++)
            {
                var p = papers[i];
                if (!p.Pending) continue;
                if ((uint)p.FromId < (uint)len) PendingUltimatumDense[p.FromId] = true;
                if ((uint)p.ToId < (uint)len) PendingUltimatumDense[p.ToId] = true;
            }
        }

        internal bool HasPendingUltimatumFast(int nationId) =>
            (uint)nationId < (uint)PendingUltimatumLen && PendingUltimatumDense[nationId];

        internal void EnsureFleetHulls(Campaign campaign, int maxId)
        {
            var len = Math.Min(Math.Max(maxId, 256), MaxDenseCap);
            if (FleetHullsDense.Length < len)
            {
                FleetHullsDense = new int[len];
                FleetLatDense = new float[len];
                FleetLonDense = new float[len];
            }
            else
            {
                Array.Clear(FleetHullsDense, 0, len);
            }
            FleetHullsLen = len;
            var fleets = campaign.Fleets;
            for (var fi = 0; fi < fleets.Count; fi++)
            {
                var fleet = fleets[fi];
                if (fleet.Hulls <= 0 || (uint)fleet.NationId >= (uint)len) continue;
                var nid = fleet.NationId;
                if (FleetHullsDense[nid] == 0)
                {
                    FleetLatDense[nid] = fleet.HomeLatitude;
                    FleetLonDense[nid] = fleet.HomeLongitude;
                }
                FleetHullsDense[nid] += fleet.Hulls;
            }
        }

        internal int GetFleetHulls(int nationId, out float lat, out float lon)
        {
            if ((uint)nationId < (uint)FleetHullsLen)
            {
                lat = FleetLatDense[nationId];
                lon = FleetLonDense[nationId];
                return FleetHullsDense[nationId];
            }
            lat = 0f;
            lon = 0f;
            return 0;
        }

        internal void EnsureLandLeases(Campaign campaign, int maxId)
        {
            var count = campaign.LandArrangements.Count;
            if (LandLeaseDay == campaign.ElapsedDays && LandLeaseCount == count && LandLeaseWarRev == campaign.WarRevision)
                return;
            var len = Math.Min(Math.Max(maxId, 256), MaxDenseCap);
            if (HasLandLeaseDense.Length < len) HasLandLeaseDense = new bool[len];
            else Array.Clear(HasLandLeaseDense, 0, len);
            LandLeaseLen = len;
            var arrangements = campaign.LandArrangements;
            for (var i = 0; i < count; i++)
            {
                var a = arrangements[i];
                if (a.Kind != LandArrangementSystem.Lease) continue;
                if ((uint)a.HolderId < (uint)len) HasLandLeaseDense[a.HolderId] = true;
                if ((uint)a.OwnerId < (uint)len) HasLandLeaseDense[a.OwnerId] = true;
            }
            LandLeaseDay = campaign.ElapsedDays;
            LandLeaseCount = count;
            LandLeaseWarRev = campaign.WarRevision;
        }

        internal void EnsureConstructionIndex(Campaign campaign, int maxId)
        {
            var count = campaign.Construction.Count;
            if (ConstructionIndexDay == campaign.ElapsedDays && ConstructionIndexCount == count) return;
            var len = Math.Min(Math.Max(maxId, 256), MaxDenseCap);
            if (ConstructionByNationDense.Length < len) ConstructionByNationDense = new List<ConstructionProject>[len];
            for (var i = 0; i < ConstructionByNationDense.Length; i++)
            {
                var list = ConstructionByNationDense[i];
                if (list is null) continue;
                list.Clear();
                ConstructionListPool.Push(list);
                ConstructionByNationDense[i] = null;
            }
            ConstructionIndexLen = len;
            var projects = campaign.Construction;
            for (var i = 0; i < count; i++)
            {
                var p = projects[i];
                if ((uint)p.NationId >= (uint)len) continue;
                var list = ConstructionByNationDense[p.NationId];
                if (list is null)
                    ConstructionByNationDense[p.NationId] = list = ConstructionListPool.Count > 0
                        ? ConstructionListPool.Pop()
                        : new List<ConstructionProject>(4);
                list.Add(p);
            }
            ConstructionIndexDay = campaign.ElapsedDays;
            ConstructionIndexCount = count;
        }

        internal void ResetNationTables(int maxId, int maxMapIndex)
        {
            var idCap = Math.Min(Math.Max(maxId + 1, 256), MaxDenseCap);
            if (StrengthDense.Length < idCap)
            {
                StrengthDense = new float[idCap];
                HasStrengthDense = new bool[idCap];
                ActiveNationDense = new bool[idCap];
            }
            else
            {
                // Lookups use the backing length. A retired high ID can
                // sit above today's smaller cap in these retained arrays.
                Array.Clear(HasStrengthDense);
                Array.Clear(ActiveNationDense);
            }
            ActiveNationCap = idCap;
            StrengthOverflow?.Clear();

            var mapCap = Math.Min(Math.Max(maxMapIndex + 1, 256), MaxDenseCap);
            if (NationByMapDense.Length < mapCap)
            {
                NationByMapDense = new Nation[mapCap];
                RegionCountDense = new int[mapCap];
            }
            else
            {
                Array.Clear(NationByMapDense);
                Array.Clear(RegionCountDense);
            }
            NationByMapOverflow?.Clear();
            RegionCountOverflow?.Clear();
        }

        internal void SetNationAndStrength(int id, int mapIndex, Nation nation, float strength)
        {
            if ((uint)id < (uint)HasStrengthDense.Length)
            {
                HasStrengthDense[id] = true;
                ActiveNationDense[id] = true;
                StrengthDense[id] = strength;
            }
            else
            {
                (StrengthOverflow ??= new Dictionary<int, float>())[id] = strength;
            }
            if ((uint)mapIndex < (uint)NationByMapDense.Length)
                NationByMapDense[mapIndex] = nation;
            else
                (NationByMapOverflow ??= new Dictionary<int, Nation>())[mapIndex] = nation;
        }

        internal void AddStrength(int nationId, float delta)
        {
            if ((uint)nationId < (uint)HasStrengthDense.Length)
            {
                if (HasStrengthDense[nationId]) StrengthDense[nationId] += delta;
            }
            else if (StrengthOverflow is not null && StrengthOverflow.TryGetValue(nationId, out var cur))
            {
                StrengthOverflow[nationId] = cur + delta;
            }
        }

        internal bool TryGetStrength(int nationId, out float value)
        {
            if ((uint)nationId < (uint)HasStrengthDense.Length && HasStrengthDense[nationId])
            {
                value = StrengthDense[nationId];
                return true;
            }
            if (StrengthOverflow is not null && StrengthOverflow.TryGetValue(nationId, out value))
                return true;
            value = 0f;
            return false;
        }

        internal void AddRegionCount(int mapIndex)
        {
            if ((uint)mapIndex < (uint)RegionCountDense.Length)
                RegionCountDense[mapIndex]++;
            else
                (RegionCountOverflow ??= new Dictionary<int, int>())[mapIndex] =
                    (RegionCountOverflow?.GetValueOrDefault(mapIndex) ?? 0) + 1;
        }

        internal int GetRegionCount(int mapIndex)
        {
            if ((uint)mapIndex < (uint)RegionCountDense.Length)
                return RegionCountDense[mapIndex];
            return RegionCountOverflow is not null ? RegionCountOverflow.GetValueOrDefault(mapIndex) : 0;
        }

        internal void ResetSignedWith(int maxId)
        {
            // Cancellation can leave a partially repopulated index. Even
            // a roster returning to its former size must then rebuild it.
            SignedWithRelationCount = -1;
            var idCap = Math.Min(Math.Max(maxId + 1, 256), MaxDenseCap);
            if (SignedWithDense.Length < idCap)
            {
                var next = new List<int>[idCap];
                Array.Copy(SignedWithDense, next, SignedWithDense.Length);
                SignedWithDense = next;
            }
            for (var i = 0; i < SignedWithDense.Length; i++)
            {
                var list = SignedWithDense[i];
                if (list is null) continue;
                list.Clear();
                SignedListPool.Push(list);
                SignedWithDense[i] = null;
            }
            if (SignedWithOverflow is not null)
            {
                foreach (var list in SignedWithOverflow.Values) { list.Clear(); SignedListPool.Push(list); }
                SignedWithOverflow.Clear();
            }
        }

        internal void AddSignedWith(int a, int b)
        {
            AddDirected(a, b);
            AddDirected(b, a);

            void AddDirected(int owner, int other)
            {
                if ((uint)owner < (uint)SignedWithDense.Length)
                {
                    var list = SignedWithDense[owner];
                    if (list is null)
                        SignedWithDense[owner] = list = SignedListPool.Count > 0 ? SignedListPool.Pop() : new List<int>(4);
                    list.Add(other);
                }
                else
                {
                    SignedWithOverflow ??= new Dictionary<int, List<int>>();
                    if (!SignedWithOverflow.TryGetValue(owner, out var list))
                        SignedWithOverflow[owner] = list = SignedListPool.Count > 0 ? SignedListPool.Pop() : new List<int>(4);
                    list.Add(other);
                }
            }
        }

        internal IReadOnlyList<int> GetSignedWith(int nationId)
        {
            if ((uint)nationId < (uint)SignedWithDense.Length)
                return SignedWithDense[nationId];
            return SignedWithOverflow is not null && SignedWithOverflow.TryGetValue(nationId, out var list) ? list : null;
        }
    }

    private static DailyTables TablesOf(Campaign campaign) =>
        campaign.AiStatecraftTables ??= new DailyTables();

    internal static bool TryGetAtWarFast(Campaign campaign, int nationId, out bool atWar)
    {
        var tables = campaign?.AiStatecraftTables;
        if (tables is not null && ReferenceEquals(tables.WarSummaryCampaign, campaign) &&
            tables.WarSummaryDay == campaign.ElapsedDays && tables.WarSummaryRev == campaign.WarRevision &&
            (uint)nationId < (uint)tables.WarSummaryLen)
        {
            atWar = tables.AtWarDense[nationId];
            return true;
        }
        atWar = false;
        return false;
    }

    internal static bool TryGetTargetWarSummaryFast(Campaign campaign, int nationId,
        out bool atWar, out bool onlyCivil, out float stretch)
    {
        var tables = campaign?.AiStatecraftTables;
        if (tables is not null && ReferenceEquals(tables.WarSummaryCampaign, campaign) &&
            tables.WarSummaryDay == campaign.ElapsedDays && tables.WarSummaryRev == campaign.WarRevision &&
            (uint)nationId < (uint)tables.WarSummaryLen)
        {
            atWar = tables.AtWarDense[nationId];
            onlyCivil = tables.TargetOnlyCivilDense[nationId];
            stretch = tables.TargetStretchDense[nationId];
            return true;
        }
        atWar = false;
        onlyCivil = true;
        stretch = 0f;
        return false;
    }

    internal static bool TryGetInCivilWarFast(Campaign campaign, int nationId, out bool inCivilWar)
    {
        var tables = campaign?.AiStatecraftTables;
        if (tables is not null && ReferenceEquals(tables.WarSummaryCampaign, campaign) &&
            tables.WarSummaryDay == campaign.ElapsedDays && tables.WarSummaryRev == campaign.WarRevision &&
            (uint)nationId < (uint)tables.WarSummaryLen)
        {
            inCivilWar = tables.InCivilWarDense[nationId];
            return true;
        }
        inCivilWar = false;
        return false;
    }

    internal static bool MayHaveLandLeasePair(Campaign campaign, int aId, int bId)
    {
        var tables = campaign?.AiStatecraftTables;
        if (tables is null || !tables.InStatecraftTick ||
            tables.LandLeaseDay != campaign.ElapsedDays ||
            tables.LandLeaseCount != campaign.LandArrangements.Count ||
            tables.LandLeaseWarRev != campaign.WarRevision)
            return true;
        if ((uint)aId >= (uint)tables.LandLeaseLen || (uint)bId >= (uint)tables.LandLeaseLen)
            return true;
        return tables.HasLandLeaseDense[aId] && tables.HasLandLeaseDense[bId];
    }

    internal static bool TryGetConstructionForNation(Campaign campaign, int nationId, out List<ConstructionProject> projects)
    {
        var tables = campaign?.AiStatecraftTables;
        if (tables is not null && tables.InStatecraftTick)
        {
            if (!tables.InStatecraftParallel &&
                (tables.ConstructionIndexDay != campaign.ElapsedDays ||
                 tables.ConstructionIndexCount != campaign.Construction.Count))
            {
                tables.EnsureConstructionIndex(campaign, Math.Max(tables.WarSummaryLen, campaign.Nations.Count + 64));
            }
            if (tables.ConstructionIndexDay == campaign.ElapsedDays &&
                tables.ConstructionIndexCount == campaign.Construction.Count &&
                (uint)nationId < (uint)tables.ConstructionIndexLen)
            {
                projects = tables.ConstructionByNationDense[nationId];
                return true;
            }
        }
        projects = null;
        return false;
    }

    internal static bool TryGetWorldRatio(Campaign campaign, Commodity good, out float ratio)
    {
        var tables = campaign?.AiStatecraftTables;
        if (tables is null || !tables.InStatecraftTick || tables.InStatecraftParallel)
        {
            ratio = 0f;
            return false;
        }
        if (tables.WorldRatioDay != campaign.ElapsedDays ||
            tables.WorldRatioNations != campaign.Nations.Count ||
            tables.WorldRatioOwnershipRev != campaign.OwnershipRevision ||
            tables.WorldRatioWarRev != campaign.WarRevision)
        {
            var sums = tables.WorldRatioProdScratch;
            sums.Clear();
            var nations = campaign.Nations;
            for (var i = 0; i < nations.Count; i++)
            {
                foreach (var quote in nations[i].Market.Values)
                {
                    ref var entry = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(sums, quote.Commodity, out _);
                    entry.Prod += quote.Production;
                    entry.Dem += quote.Demand;
                }
            }
            tables.WorldRatios.Clear();
            foreach (var kvp in sums)
                tables.WorldRatios[kvp.Key] = kvp.Value.Dem <= 0.001f ? float.MaxValue : kvp.Value.Prod / kvp.Value.Dem;
            tables.WorldRatioDay = campaign.ElapsedDays;
            tables.WorldRatioNations = nations.Count;
            tables.WorldRatioOwnershipRev = campaign.OwnershipRevision;
            tables.WorldRatioWarRev = campaign.WarRevision;
        }
        ratio = tables.WorldRatios.GetValueOrDefault(good, float.MaxValue);
        return true;
    }

    internal static AllianceSystem.OfferScan AllianceScanFor(Campaign campaign) =>
        TablesOf(campaign).AllianceScan ??= new AllianceSystem.OfferScan(campaign);

    /// <summary>
    /// The countries everybody has an opinion about, and who has already signed what, are
    /// part of <see cref="DailyTables"/> - questions about the whole world that are free
    /// once a day and ruinous asked by each country for each of its neighbours.
    /// </summary>

    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>The day's statecraft in stages, a country at a time, for the smoothed step.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(AiStatecraft))) yield break;
        if (campaign.ProvinceMap is null || campaign.ProvinceController is null) yield break;

        using (SimProfiler.Measure("statecraft"))
        {
            // An offer nobody answered is withdrawn rather than left standing forever, so a
            // player who ignored one is asked again later instead of never.
            PeaceOffers.Expire(campaign);
        }
        // Foundations, a founding country at a time. The two reviews together were one
        // indivisible sixty-five milliseconds in a fifty-year world, and a frame budget cannot
        // shorten a stage that never ends: the smoother had to take the whole of it in one
        // frame, once a day, every day. Their order is unchanged - the proclamations, then the
        // peaceful projects, then the day's tables built from whatever world they left behind.
        using (var foundations = FoundationStages(campaign).GetEnumerator())
        {
            while (true)
            {
                bool more;
                using (SimProfiler.Measure("  ai:foundations")) more = foundations.MoveNext();
                if (!more) break;
                yield return 0;
            }
        }
        // The day's tables in slices. They are built once a day, but the day they are built is the
        // day the world moved: one piece of it was measured at 36 ms against a nine millisecond
        // frame, and a frame budget cannot shorten a stage that never ends.
        using (var tables = EnsureDailyTablesStages(campaign).GetEnumerator())
        {
            while (true)
            {
                bool more;
                using (SimProfiler.Measure("statecraft")) more = tables.MoveNext();
                if (!more) break;
                yield return 0;
            }
        }
        yield return 0;
        foreach (var _ in ThinkAboutTheNeighbours(campaign)) yield return 0;
    }

    /// <summary>
    /// The two founding reviews as one staged pass: a proclamation, then a peaceful project,
    /// each handing the frame back per founding country. Same countries, same order.
    /// </summary>
    private static IEnumerable<int> FoundationStages(Campaign campaign)
    {
        // Two reviews share one scope in the day's table; named separately here so a heavy day
        // says which of them was heavy instead of leaving "the foundations" as the answer.
        using (var proclamations = FormableProclamationAi.TickStages(campaign).GetEnumerator())
        {
            while (true)
            {
                if (Campaign.StageOverdue()) yield return 0;
                bool more;
                using (SimProfiler.Measure("    ai:foundations.proclaim")) more = proclamations.MoveNext();
                if (!more) break;
                yield return 0;
            }
        }
        using (var unions = PeacefulFormationAi.TickStages(campaign).GetEnumerator())
        {
            while (true)
            {
                if (Campaign.StageOverdue()) yield return 0;
                bool more;
                using (SimProfiler.Measure("    ai:foundations.union")) more = unions.MoveNext();
                if (!more) break;
                yield return 0;
            }
        }
    }

    /// <summary>
    /// What the AI needs to know about the world today, worked out once for everybody.
    ///
    /// Military strength is a sum over every division in the world, and it was being
    /// recomputed for each neighbour of each country every week - which made the AI the
    /// most expensive system in the simulation by a factor of three. It changes once a day
    /// at most, so it is worked out once a day.
    ///
    /// The same is true of how much ground a country holds, which is how anyone without
    /// intelligence on a stranger guesses at its strength. That was a walk of the world's
    /// three thousand regions, with a predicate closing over the stranger, for every
    /// neighbour of every country every week.
    ///
    /// Stamped with the campaign as well as the day: a client rebuilding from a host's
    /// snapshot holds two campaigns at once, and a table that only knew what day it was
    /// would answer one of them with the other's world.
    /// </summary>
    private static void EnsureDailyTables(Campaign campaign)
    {
        if (TablesOf(campaign).Day == campaign.ElapsedDays) return;
        foreach (var _ in EnsureDailyTablesStages(campaign)) { }
    }

    /// <summary>How many countries, regions or divisions one slice of the day's tables works through.</summary>
    private const int TableStageItems = 128;

    /// <summary>How many signed relations one slice of the day's tables walks.</summary>
    private const int TableStageRelations = 2048;

    /// <summary>
    /// The same tables, a slice at a time.
    ///
    /// They are built once a day and cost 2,4 ms on an ordinary day - but the day they are built
    /// is the day the world moved, and on a fifty-year save that was measured at **36 ms in one
    /// piece**: 44 000 relations and 1 900 regions against a nine millisecond frame. The order is
    /// untouched, because the slices run in the order the whole pass did and the tables are only
    /// read after the last of them.
    ///
    /// A decision that needs the tables mid-day calls the wrapper above, which runs every slice
    /// at once; the day's own tick calls this and hands the frame back between slices.
    /// </summary>
    private static IEnumerable<int> EnsureDailyTablesStages(Campaign campaign)
    {
        var tables = TablesOf(campaign);
        if (tables.Day == campaign.ElapsedDays) yield break;
        // A synchronous intelligence query can arrive between any two slices.
        // All readers advance the same cursor. A second reader starting again
        // from nation zero could erase the regions already counted by the first.
        tables.Readers++;
        try
        {
            while (tables.Day != campaign.ElapsedDays)
            {
                if (tables.Building is null || tables.BuildingDay != campaign.ElapsedDays)
                {
                    tables.DiscardBuild();
                    tables.BuildingDay = campaign.ElapsedDays;
                    tables.Building = BuildDailyTables(campaign, tables);
                }
                // End the scope only after the iterator has suspended. A
                // diagnostic observer at scope exit may itself need the tables.
                var cursor = tables.Building;
                bool more;
                try
                {
                    using (SimProfiler.Measure("  ai:tables")) more = cursor.MoveNext();
                }
                catch
                {
                    if (ReferenceEquals(cursor, tables.Building)) tables.DiscardBuild();
                    throw;
                }
                if (!ReferenceEquals(cursor, tables.Building)) continue;
                if (!more) { tables.DiscardBuild(); continue; }
                yield return 0;
            }
        }
        finally
        {
            if (--tables.Readers == 0) tables.DiscardBuild();
        }
    }

    private static IEnumerator<int> BuildDailyTables(Campaign campaign, DailyTables tables)
    {
        // Mark incomplete until every slice finishes: CachedStrength and synchronous mid-day
        // EnsureDailyTables calls must not observe a half-built StrengthCache or skip completion
        // if the frame budget yields between slices.
        tables.Day = int.MinValue;
        tables.Built = false;
        tables.Overseas.Clear();
        tables.OverseasNationCount = -1;

        var active = campaign.ActiveNations;
        var maxId = 0;
        var maxMapIndex = 0;
        for (var i = 0; i < active.Count; i++)
        {
            var n = active[i];
            if (n.Id > maxId) maxId = n.Id;
            if (n.MapIndex > maxMapIndex) maxMapIndex = n.MapIndex;
        }
        var states = campaign.States;
        for (var i = 0; i < states.Count; i++)
        {
            var map = states[i].NationMapIndex;
            if (map > maxMapIndex) maxMapIndex = map;
        }
        tables.ResetNationTables(maxId, maxMapIndex);

        // Who is where, and how strong, a few countries at a time.
        for (var first = 0; first < active.Count; first += TableStageItems)
        {
            var last = Math.Min(active.Count, first + TableStageItems);
            for (var index = first; index < last; index++)
            {
                var candidate = active[index];
                tables.SetNationAndStrength(candidate.Id, candidate.MapIndex, candidate,
                    candidate.Gdp * campaign.Defines.AiEconomicWeight);
            }
            yield return 0;
        }

        // How much ground each of them holds.
        for (var first = 0; first < campaign.States.Count; first += TableStageItems)
        {
            var last = Math.Min(campaign.States.Count, first + TableStageItems);
            for (var index = first; index < last; index++)
            {
                var state = campaign.States[index];
                tables.AddRegionCount(state.NationMapIndex);
            }
            yield return 0;
        }

        // And what stands in the field.
        for (var first = 0; first < campaign.Armies.Count; first += TableStageItems)
        {
            var last = Math.Min(campaign.Armies.Count, first + TableStageItems);
            for (var index = first; index < last; index++)
            {
                var army = campaign.Armies[index];
                tables.AddStrength(army.NationId, ArmyStrengthTerm(army));
            }
            yield return 0;
        }

        // The great powers: one list built and sorted, small enough to be a slice of its own.
        var powers = tables.GreatPowers;
        powers.Clear();
        for (var i = 0; i < active.Count; i++)
        {
            var candidate = active[i];
            if (candidate.Population <= 0) continue;
            powers.Add(candidate);
        }
        powers.Sort((left, right) =>
        {
            tables.TryGetStrength(right.Id, out var rStr);
            tables.TryGetStrength(left.Id, out var lStr);
            var difference = rStr.CompareTo(lStr);
            return difference != 0 ? difference : left.Id.CompareTo(right.Id);
        });
        if (powers.Count > campaign.Defines.AiGreatPowers)
            powers.RemoveRange(campaign.Defines.AiGreatPowers,
                powers.Count - campaign.Defines.AiGreatPowers);
        yield return 0;

        // Who has already signed what: only rebuild when a treaty flag (Allied/NAP/Trade/Guarantee)
        // or the relation table count actually changed since yesterday.
        while (tables.SignedWithTreatyVersion != DiplomaticRelation.TreatyMutationVersion ||
               tables.SignedWithRelationCount != campaign.Relations.Count)
        {
            int revision = campaign.RelationTableRevision;
            int treatyVer = DiplomaticRelation.TreatyMutationVersion;
            int relCount = campaign.Relations.Count;
            tables.ResetSignedWith(maxId);
            using (var relations = campaign.Relations.Values.GetEnumerator())
            {
                var exhausted = false;
                while (!exhausted)
                {
                    for (var step = 0; step < TableStageRelations; step++)
                    {
                        if (!relations.MoveNext()) { exhausted = true; break; }
                        var relation = relations.Current;
                        var isSigned = relation.Stance == DiplomaticStance.Allied ||
                                       relation.NonAggressionPact || relation.TradeAgreement ||
                                       relation.GuaranteeByA || relation.GuaranteeByB;
                        if (!isSigned) continue;
                        tables.AddSignedWith(relation.A, relation.B);
                    }
                    if (exhausted) break;
                    yield return 0;
                    // A nested query may wake or create a relation before
                    // asking for today's tables. Never resume its stale cursor.
                    if (revision != campaign.RelationTableRevision || relCount != campaign.Relations.Count ||
                        treatyVer != DiplomaticRelation.TreatyMutationVersion) break;
                }
                if (!exhausted) continue;
            }
            tables.SignedWithTreatyVersion = treatyVer;
            tables.SignedWithRelationCount = relCount;
            break;
        }
        EnsureNationSpatialTree(tables, active, campaign.ElapsedDays);
        tables.Day = campaign.ElapsedDays;
        tables.Built = true;
    }

}
