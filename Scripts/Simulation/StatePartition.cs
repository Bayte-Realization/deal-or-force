using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// What happens to a region when a border is redrawn through the middle of it.
///
/// Until now nothing did. A peace treaty moved province *control* and left ownership
/// alone, so a country could hold half of an enemy region for a decade while the enemy's
/// economy went on counting every person in it. Annexation is the missing half: provinces
/// change owner permanently, and any region the new border cuts through stops being one
/// region and becomes as many as the border left behind.
///
/// A split region is not a label. Each piece is a full region with its own population,
/// its own buildings, its own social classes and its own deposits, divided by how much of
/// the old region it holds - so half of an industrial region is half its industry, and the
/// two halves develop apart from that day on. The largest piece keeps the original
/// identity, which is what lets saves, history and war goals written before the split
/// still mean something afterwards.
///
/// Pieces are also split by connectivity, not only by owner: a region cut into two
/// separate pockets under the same flag becomes two regions, because two pockets that
/// cannot reach each other are not one place.
/// </summary>
public static class StatePartition
{
    /// <summary>
    /// Map indices for regions the campaign creates. The authored table ends below this,
    /// so a dynamic region can never collide with one a mod or the scenario declared.
    /// </summary>
    public const int FirstDynamicMapIndex = 4000;

    /// <summary>
    /// Move permanent ownership of provinces to a nation, then repartition every region
    /// the new border touched. Returns the regions that now exist because of it.
    /// </summary>
    /// <param name="asConquest">
    /// Whether the world should read this as land taken. True for every peace and every
    /// annexation, and false for exactly one caller: a country seceding does not take the
    /// ground it is standing on, and charging it notoriety for the land it already lived on
    /// would have every new state born an international pariah.
    /// </param>
    /// <param name="byConsent">
    /// Whether the side giving the ground up agreed to it: a union, a deal, a breakaway rejoining its
    /// parent of its own accord. Only what this decides is whether ground taken back from a breakaway
    /// was a rising crushed (RisingAftermath) or a reunion - the same provinces, a different history.
    /// </param>
    public static IReadOnlyList<ScenarioState> Annex(Campaign campaign, IEnumerable<int> provinces,
        Nation newOwner, bool asConquest = true, bool byConsent = false)
    {
        var topology = campaign?.ProvinceMap;
        if (topology is null || newOwner is null || provinces is null) return Array.Empty<ScenarioState>();

        var touched = new HashSet<int>();
        var formerOwnerIndices = asConquest ? new HashSet<ushort>() : null;
        var moved = 0;
        var peopleTaken = 0L;
        var takenFrom = asConquest ? new Dictionary<ushort, long>() : null;
        // Every road a region comes back by - conquest or a treaty - ends its breakaway's rising.
        var previousHolder = new Dictionary<int, ushort>();
        foreach (var province in provinces)
        {
            if (province <= 0 || province > topology.ProvinceCount) continue;
            var prevOwner = topology.ProvinceToNation[province];
            if (prevOwner == (ushort)newOwner.MapIndex) continue;
            if (prevOwner > 0) formerOwnerIndices?.Add(prevOwner);
            var stateIndex = topology.ProvinceToState[province];
            if (touched.Add(stateIndex))
            {
                foreach (var state in campaign.States)
                {
                    if (state.MapIndex != stateIndex) continue;
                    peopleTaken += state.Population;
                    if (takenFrom is not null && prevOwner > 0)
                        takenFrom[prevOwner] = takenFrom.GetValueOrDefault(prevOwner) + Math.Max(0L, state.Population);
                    if (previousHolder is not null && prevOwner > 0) previousHolder[stateIndex] = prevOwner;
                    break;
                }
            }
            topology.ProvinceToNation[province] = (ushort)newOwner.MapIndex;
            campaign.SetProvinceController(province, (ushort)newOwner.MapIndex);
            moved++;
        }
        if (moved == 0) return Array.Empty<ScenarioState>();

        foreach (var (stateIndex, holder) in previousHolder)
        {
            var former = campaign.NationByMapIndex(holder);
            if (!asConquest && !Reintegration.IsBreakawayOf(former, newOwner)) continue;
            RevoltRecovery.Protect(campaign, newOwner, campaign.StateByMapIndex(stateIndex), campaign.ElapsedDays);
        }

        // What the neighbours make of it. Scaled by people rather than provinces, because a
        // hundred square kilometres of tundra is not what makes a neighbourhood nervous.
        if (asConquest) Statecraft.RecordAnnexation(campaign, newOwner, peopleTaken);
        // A breakaway crushed: the region taken back from a state that seceded from its conqueror
        // goes quiet for years rather than rising again the moment the cooling-off period ends.
        if (previousHolder is { Count: > 0 })
            foreach (var (stateIndex, holder) in previousHolder)
            {
                var breakaway = campaign.NationByMapIndex(holder);
                if (breakaway is null || breakaway.SecededFromId != newOwner.Id) continue;
                var region = campaign.StateByMapIndex(stateIndex);
                if (region is not null) region.SecessionPressure = MathF.Min(region.SecessionPressure, SecessionCore.Weights.CrushedPressure);
            }
        // Conquered ground keeps what its work was worth. Its output was priced at the
        // conqueror's own 2024 multiplier (Nation.OutputScale), so taking a poor neighbour made
        // its people as productive as the conqueror's overnight and conquest paid the rich in
        // GDP. The multiplier is blended by people, the way a peaceful transfer already blends it.
        if (takenFrom is { Count: > 0 } && newOwner.OutputScale > 0f && newOwner.Population > 0)
        {
            double weight = newOwner.Population, sum = newOwner.OutputScale * (double)newOwner.Population;
            foreach (var (index, people) in takenFrom)
            {
                var loser = campaign.NationByMapIndex(index);
                if (loser is null || loser.OutputScale <= 0f || people <= 0) continue;
                weight += people;
                sum += loser.OutputScale * (double)people;
            }
            if (weight > 0 && sum > 0) newOwner.OutputScale = (float)(sum / weight);
        }

        // One piece per owner, and nothing said about geography - the same rule the map is
        // built under, and for the same reason it gives there.
        //
        // This used to separate pockets as well, so that a region arriving in two disconnected
        // halves became two regions. It reads like tidiness and it was the last source of
        // border gore in the game: a region's provinces are connected through LAND, so every
        // region with an island in it, a lake through it or a strait across it is already in
        // pieces before any war touches it, and handing such a region over WHOLE - the thing
        // the peace code works hardest to do - shredded it on arrival. Twelve of them in a
        // decade, every one from a treaty that had taken the entire region exactly as it was
        // asked to.
        //
        // A region under one owner is one region, in two pockets or in twenty. Countries are
        // shaped like that; so are provinces.
        var created = new List<ScenarioState>();
        // Who held each piece before, so what its people carry across (acceptance, exhaustion,
        // autonomy) is decided once for every road into this method (ConquestAcceptance.ChangedHands).
        var arrived = new List<(ScenarioState Region, ushort Former)>();
        foreach (var stateMapIndex in touched)
        {
            var state = campaign.StateByMapIndex(stateMapIndex);
            if (state is null) continue;
            var former = (ushort)state.NationMapIndex;
            var pieces = Repartition(campaign, state, separatePockets: false);
            created.AddRange(pieces);
            if (former == newOwner.MapIndex) continue;
            if (state.NationMapIndex == newOwner.MapIndex) arrived.Add((state, former));
            foreach (var piece in pieces)
                if (piece.NationMapIndex == newOwner.MapIndex) arrived.Add((piece, former));
        }
        foreach (var (region, former) in arrived)
            ConquestAcceptance.ChangedHands(campaign, region, campaign.NationByMapIndex(former),
                newOwner, asConquest, byConsent);

        // A border can put a region back together as easily as it can cut one: taking the
        // last enemy province out of a region that was split years ago makes it one place
        // again, and the ledger should say so.
        Reunify(campaign);

        campaign.InvalidateStateIndex();
        if (formerOwnerIndices is { Count: > 0 })
        {
            foreach (var ownerMapIndex in formerOwnerIndices)
            {
                var formerOwner = campaign.NationByMapIndex(ownerMapIndex);
                if (formerOwner is null || formerOwner.Movement is not null || campaign.HasOwnedLand(formerOwner)) continue;
                formerOwner.Gdp = 0f;
                formerOwner.GrossOutput = 0f;
                formerOwner.WeeklyTaxIncome = 0f;
                formerOwner.WeeklyExpenses = 0f;
                formerOwner.WeeklyBalance = 0f;
            }
        }
        campaign.MarkMapChanged();
        return created;
    }

    /// <summary>One province as a region of its own, with this id and name (<see cref="ScenarioRegions"/>).</summary>
    internal static void NameProvince(Campaign campaign, int province, string id, string name)
    {
        var topology = campaign.ProvinceMap;
        var state = campaign.StateByMapIndex(topology.ProvinceToState[province]);
        if (state is null) return;
        var provinces = new List<int>();
        for (var other = 1; other <= topology.ProvinceCount; other++)
            if (topology.ProvinceToState[other] == (ushort)state.MapIndex) provinces.Add(other);
        if (provinces.Count > 1)
        {
            var piece = new List<int> { province };
            state = Carve(campaign, state, piece, PeopleShare(campaign, topology, state, piece, provinces),
                topology.ProvinceToNation[province], name);
            campaign.States.Add(state);
            RebindArmies(campaign, topology);
            RebindCapitalRegion(campaign, province, state);
        }
        state.Id = id;
        state.Name = name;
        state.ParentMapIndex = 0;
        campaign.InvalidateStateIndex();
        campaign.BumpRegionLayoutRevision();
    }

    // Scenario regions are carved after capitals have been located.
    // Keep the seat in its province, including a capital under occupation.
    private static void RebindCapitalRegion(Campaign campaign, int province, ScenarioState region)
    {
        foreach (var nation in campaign.Nations)
            if (nation.CapitalProvinceId == province) nation.CapitalStateMapIndex = region.MapIndex;
    }

    /// <summary>
    /// Split one region so that every connected group of its provinces under a single
    /// owner is its own region. Returns the regions this created; an empty list means the
    /// region was already whole and only its owner may have changed.
    /// </summary>
    public static IReadOnlyList<ScenarioState> Repartition(Campaign campaign, ScenarioState state,
        bool separatePockets = true)
    {
        var topology = campaign?.ProvinceMap;
        if (topology is null || state is null) return Array.Empty<ScenarioState>();

        var provinces = new List<int>();
        for (var province = 1; province <= topology.ProvinceCount; province++)
            if (topology.ProvinceToState[province] == (ushort)state.MapIndex)
                provinces.Add(province);
        return RepartitionKnown(campaign, topology, state, provinces, separatePockets, null);
    }

    private static IReadOnlyList<ScenarioState> RepartitionKnown(Campaign campaign, ProvinceTopology topology,
        ScenarioState state, List<int> provinces, bool separatePockets, OpeningPartition batch)
    {
        // A region with no ground left keeps its identity and its zero. Deleting it would
        // break every save, war goal and history entry that names it.
        if (provinces.Count == 0) return Array.Empty<ScenarioState>();

        var pieces = Components(topology, provinces, separatePockets);
        if (pieces.Count <= 1)
        {
            // Whole, but possibly under a new flag.
            SetWholeOwner(campaign, state, topology.ProvinceToNation[provinces[0]]);
            return Array.Empty<ScenarioState>();
        }

        LandArrangementSystem.CancelEntry(campaign, state.MapIndex);
        // Which piece keeps the region's name matters. The one that stayed with the country
        // that owned it keeps it - the way a seceding half gets the new name and the rump
        // keeps the old one. If the whole region changed hands in pieces, the largest one
        // inherits instead, so the identity is never simply lost.
        pieces.Sort((left, right) => right.Count.CompareTo(left.Count));
        var originalOwner = (ushort)state.NationMapIndex;
        var parentIndex = pieces.FindIndex(piece => topology.ProvinceToNation[piece[0]] == originalOwner);
        if (parentIndex < 0) parentIndex = 0;

        var parentCentre = Centre(topology, provinces);
        var created = new List<ScenarioState>();

        for (var index = 0; index < pieces.Count; index++)
        {
            if (index == parentIndex) continue;
            var piece = pieces[index];
            var share = PeopleShare(campaign, topology, state, piece, provinces);
            var owner = topology.ProvinceToNation[piece[0]];
            var name = Name(state.Name, Centre(topology, piece), parentCentre, index);
            var carved = Carve(campaign, state, piece, share, owner, Unique(campaign, name, batch), batch);
            campaign.States.Add(carved);
            created.Add(carved);
        }

        // The parent keeps its piece and whatever flag flies over it.
        var parentOwner = topology.ProvinceToNation[pieces[parentIndex][0]];
        state.Unclaimed = parentOwner == 0 && !LakeRegions.IsWaterState(state);
        if (state.NationMapIndex != parentOwner)
        {
            CivilianSites.ChangeOwner(campaign, state, state.NationMapIndex, parentOwner);
            state.NationMapIndex = parentOwner;
            state.NationId = campaign.NationByMapIndex(parentOwner)?.Tag ?? state.NationId;
        }

        if (batch is null) RebindArmies(campaign, topology);
        campaign.InvalidateStateIndex();
        return created;
    }

    private static void SetWholeOwner(Campaign campaign, ScenarioState state, ushort owner)
    {
        state.Unclaimed = owner == 0 && !LakeRegions.IsWaterState(state);
        if (state.NationMapIndex == owner) return;
        LandArrangementSystem.CancelEntry(campaign, state.MapIndex);
        CivilianSites.ChangeOwner(campaign, state, state.NationMapIndex, owner);
        state.NationMapIndex = owner;
        state.NationId = campaign.NationByMapIndex(owner)?.Tag ?? "";
    }

    // Nothing is removed or renamed during one world partition. Reserve each
    // new name and the lowest available dynamic ID in the original carve order.
    private sealed class OpeningPartition
    {
        private readonly HashSet<int> _used = new();
        private int _next = FirstDynamicMapIndex;
        public readonly HashSet<string> Names = new(StringComparer.Ordinal);

        public OpeningPartition(Campaign c)
        {
            foreach (var state in c.States)
            {
                if (state.MapIndex >= FirstDynamicMapIndex) _used.Add(state.MapIndex);
                Names.Add(state.Name);
            }
        }

        public int NextMapIndex()
        {
            while (_next < ushort.MaxValue && _used.Contains(_next)) _next++;
            if (_next == ushort.MaxValue)
                throw new InvalidOperationException("Exceeded maximum 16-bit province state map index capacity.");
            return _next++;
        }
    }

    /// <summary>
    /// Cut every region the political map already divides, once, when the map is attached.
    ///
    /// The 2024 map ships nine of them - Kherson, Kharkiv, Donetsk, Zaporizhzhia and
    /// Luhansk across the Russian front, Santa Cruz around the Patagonian ice field, the
    /// Red Sea around Bir Tawil, and the two sides of the Cyprus buffer zone. Each one was
    /// a region whose record named one owner while the ground under it named another.
    ///
    /// Owner only, without splitting pockets: this is fixing who owns what, not re-deciding
    /// where places are.
    /// </summary>
    public static int RepartitionWorld(Campaign campaign) => RepartitionWorld(campaign, indexed: true);

    internal static int RepartitionWorld(Campaign campaign, bool indexed)
    {
        var topology = campaign?.ProvinceMap;
        if (topology is null) return 0;

        var owners = new Dictionary<int, ushort>();
        var wrong = new HashSet<int>();
        for (var province = 1; province <= topology.ProvinceCount; province++)
        {
            var region = topology.ProvinceToState[province];
            if (region == 0) continue;
            var owner = topology.ProvinceToNation[province];
            if (!owners.TryGetValue(region, out var first)) owners[region] = owner;
            else if (first != owner) wrong.Add(region);
        }

        // Only a split needs a province list. A whole region changing flag needs
        // just its first owner. Snapshot the mixed IDs before adding whole ones.
        var historical = indexed && campaign.OwnWorld &&
            campaign.ScenarioFlags?.Contains(ScenarioWorld.AuthoritativeProvinces) == true;
        var divided = historical ? wrong.ToDictionary(id => id, _ => new List<int>()) : null;

        // A region can disagree with its ground without being divided at all: Crimea's
        // provinces are Russian in the political map while the region record still said
        // Ukraine, so nothing was there to split and nothing ever corrected it either.
        // Repartitioning a whole region does not cut it - it just puts the right flag on.
        foreach (var state in campaign.States)
            if (owners.TryGetValue(state.MapIndex, out var ground) && state.NationMapIndex != ground)
                wrong.Add(state.MapIndex);

        if (wrong.Count == 0) return 0;

        // A malformed map with an orphaned dynamic ID might have that ID
        // assigned by a preceding cut. Retain the sequential repair for it.
        int created = 0;
        if (historical && !owners.Keys.Any(id => id >= FirstDynamicMapIndex && campaign.StateByMapIndex(id) is null))
        {
            // Carving invalidates both campaign and topology indexes. Gather
            // each source once before the first cut, in ascending province order.
            if (divided.Count != 0)
                for (int p = 1; p <= topology.ProvinceCount; p++)
                    if (divided.TryGetValue(topology.ProvinceToState[p], out var list)) list.Add(p);
            var originals = wrong.Select(campaign.StateByMapIndex).ToArray();
            var batch = divided.Count == 0 ? null : new OpeningPartition(campaign);
            foreach (var state in originals)
            {
                if (state is null) continue;
                if (!divided.TryGetValue(state.MapIndex, out var provinces))
                    SetWholeOwner(campaign, state, owners[state.MapIndex]);
                else
                    created += RepartitionKnown(campaign, topology, state, provinces, false, batch).Count;
            }
            if (created > 0) RebindArmies(campaign, topology);
        }
        else
        {
            foreach (var region in wrong)
            {
                var state = campaign.StateByMapIndex(region);
                if (state is null) continue;
                created += Repartition(campaign, state, separatePockets: false).Count;
            }
        }
        // Invalidate whether or not a region was carved: a region that only changed flag
        // changed nothing about the index, but a region that did is now in the list twice
        // as far as anything holding the old index is concerned.
        campaign.InvalidateStateIndex();
        campaign.MarkMapChanged();
        return created;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ProvinceTopology, Tuple<int[], long[]>> Weights = new();

    // Cleared together with the partition weights when mods reset or overlay the table.
    internal static long[] CachedTownspeople(ProvinceTopology map) =>
        Weights.TryGetValue(map, out var data) ? data.Item2 : null;

    /// <summary>
    /// What share of a region's people live in this piece of it: the townspeople by the towns
    /// that stand in it, the rest by the ground it covers.
    ///
    /// It used to be the share of its provinces, and provinces are cut by ground, not people: a
    /// border province of Lebanon's three that the map gave to Israel took a third of Lebanon's
    /// people with it, and the half of a city's oblast a front line cut off was as populous as
    /// the half with the city in it.
    ///
    /// Where the townspeople are is the map's own table, province by province
    /// (<see cref="Townspeople"/>). It is not a property of the cities - they are a name and a
    /// place - and a map without the table counts each city standing in a province as one.
    /// </summary>
    internal static float PeopleShare(Campaign campaign, ProvinceTopology topology, ScenarioState state,
        IReadOnlyCollection<int> piece, IReadOnlyCollection<int> whole)
    {
        var weights = PopulationWeights(topology);
        long Sum(IEnumerable<int> provinces, long[] values) { long total = 0; foreach (var p in provinces) total += values[p]; return total; }
        long Count(IEnumerable<int> provinces) { long total = 0; foreach (var p in provinces) total += weights.Item1[p]; return total; }
        var ground = Count(whole);
        var groundShare = ground > 0 ? Count(piece) / (double)ground : piece.Count / (double)Math.Max(1, whole.Count);
        var town = Sum(whole, weights.Item2);
        if (town <= 0) return (float)groundShare;
        var townShare = Sum(piece, weights.Item2) / (double)town;
        return UrbanShare(state, groundShare, townShare);
    }

    internal static Tuple<int[], long[]> PopulationWeights(ProvinceTopology topology) =>
        Weights.GetValue(topology, map =>
        {
            var cells = new int[map.ProvinceCount + 1];
            foreach (var province in map.CellToProvince)
                if (province > 0 && province <= map.ProvinceCount) cells[province]++;
            return Tuple.Create(cells, Townspeople(map));
        });

    internal static float UrbanShare(ScenarioState state, double groundShare, double townShare)
    {
        var urban = Math.Clamp(state.Urbanization, 0f, 1f);
        return (float)Math.Clamp(urban * townShare + (1 - urban) * groundShare, 0, 1);
    }

    /// <summary>
    /// How a region's townspeople are spread over its provinces: a weight for each province,
    /// from game/map_data/townspeople. Only shares within one region are ever taken of it, so
    /// the unit does not matter; the shipped table is in people.
    ///
    /// The table is measured on one map, and says which by its number of provinces: a file
    /// measured on another map is passed over rather than read against the wrong provinces. A
    /// total conversion ships its own (its map_data/townspeople files are laid over these,
    /// <see cref="MergeTownspeople"/>) or none. With none, every city standing in a province
    /// counts as one - cruder (a metropolis weighs what a market town does), but it needs nothing
    /// the cities do not already say.
    /// </summary>
    internal static long[] Townspeople(ProvinceTopology map)
    {
        var weights = new long[map.ProvinceCount + 1];
        var measured = false;
        void Read(System.Text.Json.JsonElement root)
        {
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object ||
                !root.TryGetProperty("provinces", out var count) || !count.TryGetInt32(out var provinces) ||
                !root.TryGetProperty("townspeople", out var table) || table.ValueKind != System.Text.Json.JsonValueKind.Object)
                return;
            bool translate = CoastalGrid.TranslateTowns(provinces, map.ProvinceCount);
            if (provinces != map.ProvinceCount && !translate) return;
            measured = true;
            foreach (var entry in table.EnumerateObject())
            {
                if (!int.TryParse(entry.Name, out var id)) continue;
                if (id <= 0 || id > provinces) continue;
                var province = translate ? CoastalGrid.TownIndex(id) : id;
                if (province > 0 && entry.Value.TryGetInt64(out var people)) weights[province] = Math.Max(0, people);
            }
        }
        foreach (var document in GameDataLoader.DataDocuments("map_data", "townspeople"))
            using (document) Read(document.RootElement);
        string[] added;
        lock (AddedTownspeople) added = AddedTownspeople.ToArray();
        foreach (var json in added)
        {
            using var document = System.Text.Json.JsonDocument.Parse(json, TownspeopleJson);
            Read(document.RootElement);
        }
        if (measured) return weights;
        var under = CityCatalog.ProvincesOf(map);
        foreach (var province in under)
            if (province > 0 && province <= map.ProvinceCount) weights[province] += 1;
        return weights;
    }

    private static readonly List<string> AddedTownspeople = new();
    private static readonly System.Text.Json.JsonDocumentOptions TownspeopleJson = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = System.Text.Json.JsonCommentHandling.Skip
    };

    /// <summary>
    /// A mod's map_data/townspeople file, laid over the base game's table province by province
    /// (ModLoader). Only the base folder used to be read, so the table a total conversion was
    /// told to ship was never opened.
    /// </summary>
    public static void MergeTownspeople(string json, List<string> errors)
    {
        using (var document = System.Text.Json.JsonDocument.Parse(json, TownspeopleJson))
        {
            var root = document.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object ||
                !root.TryGetProperty("provinces", out var count) || !count.TryGetInt32(out _) ||
                !root.TryGetProperty("townspeople", out var table) || table.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                errors?.Add("A townspeople file needs \"provinces\" - how many provinces the map had when it was measured - and a \"townspeople\" table of province id to weight.");
                return;
            }
        }
        lock (AddedTownspeople) AddedTownspeople.Add(json);
        Weights.Clear();
    }

    /// <summary>Forget the mods' tables and what was worked out from them, before a campaign's mods are read.</summary>
    public static void ResetTownspeople()
    {
        lock (AddedTownspeople) AddedTownspeople.Clear();
        Weights.Clear();
    }

    /// <summary>
    /// Put back together pieces of the same original region under the same flag.
    ///
    /// A border that goes away should leave the map as it found it. Without this a region
    /// cut in half by a war stayed two regions for the rest of the campaign even after one
    /// country held every province of it again - two entries in the ledger, two sets of
    /// buildings, two populations, for one place.
    ///
    /// Everything countable is added back up; everything that is a rate is averaged by how
    /// many people each piece brought, because a region that is nine tenths literate and a
    /// region that is half literate do not make a region that is either.
    /// </summary>
    public static int Reunify(Campaign campaign)
    {
        var topology = campaign?.ProvinceMap;
        if (topology is null) return 0;

        if (campaign.LastReunifyMapRevision == campaign.MapRevision &&
            campaign.LastReunifyStateCount == campaign.States.Count)
        {
            // Closing a territorial offer or a competing office is not a border change.
            // Do not keep its former shard frozen until the next unrelated conquest/load.
            // Unchanged worlds still avoid the full region/province walk and allocations.
            var released = false;
            foreach (var (survivor, piece) in campaign.ReunifyBlockedPairs)
                if (MayAbsorb(campaign, survivor, piece)) { released = true; break; }
            if (!released) return 0;
        }
        return ReunifyChanged(campaign, topology);
    }

    [ThreadStatic] private static Dictionary<int, List<ScenarioState>> _reunifyFamilies;
    [ThreadStatic] private static Stack<List<ScenarioState>> _reunifyChildrenPool;
    [ThreadStatic] private static HashSet<int> _reunifyNeededRegions;
    [ThreadStatic] private static Dictionary<int, List<int>> _reunifyProvincesOf;
    [ThreadStatic] private static Stack<List<int>> _reunifyIntPool;
    [ThreadStatic] private static List<(ScenarioState State, ushort Owner)> _reunifySurvivors;
    private static readonly Comparison<ScenarioState> CompareStateByMapIndex =
        static (a, b) => a.MapIndex.CompareTo(b.MapIndex);

    // Keep the slow pass separate: its captured predicates would otherwise allocate
    // a display class even when the public cache guard returned without scanning.
    private static int ReunifyChanged(Campaign campaign, ProvinceTopology topology)
    {
        var anyChild = false;
        for (var si = 0; si < campaign.States.Count; si++)
        {
            if (campaign.States[si].ParentMapIndex != 0) { anyChild = true; break; }
        }
        if (!anyChild)
        {
            campaign.ReunifyBlockedPairs.Clear();
            campaign.LastReunifyMapRevision = campaign.MapRevision;
            campaign.LastReunifyStateCount = campaign.States.Count;
            return 0;
        }

        campaign.ReunifyBlockedPairs.Clear();

        var families = _reunifyFamilies ??= new Dictionary<int, List<ScenarioState>>();
        var childrenPool = _reunifyChildrenPool ??= new Stack<List<ScenarioState>>();
        var neededRegions = _reunifyNeededRegions ??= new HashSet<int>();
        var provincesOf = _reunifyProvincesOf ??= new Dictionary<int, List<int>>();
        var intPool = _reunifyIntPool ??= new Stack<List<int>>();
        var survivors = _reunifySurvivors ??= new List<(ScenarioState State, ushort Owner)>();
        families.Clear();
        neededRegions.Clear();
        provincesOf.Clear();
        survivors.Clear();

        var merged = 0;
        try
        {
            for (var si = 0; si < campaign.States.Count; si++)
            {
                var state = campaign.States[si];
                if (state.ParentMapIndex == 0) continue;
                if (!families.TryGetValue(state.ParentMapIndex, out var children))
                {
                    children = childrenPool.Count > 0 ? childrenPool.Pop() : new List<ScenarioState>();
                    families[state.ParentMapIndex] = children;
                }
                children.Add(state);
            }
            if (families.Count == 0)
            {
                campaign.LastReunifyMapRevision = campaign.MapRevision;
                campaign.LastReunifyStateCount = campaign.States.Count;
                return 0;
            }

            foreach (var (parentIndex, children) in families)
            {
                neededRegions.Add(parentIndex);
                for (var ci = 0; ci < children.Count; ci++)
                    neededRegions.Add(children[ci].MapIndex);
            }

            for (var province = 1; province <= topology.ProvinceCount; province++)
            {
                var region = topology.ProvinceToState[province];
                if (region == 0 || !neededRegions.Contains(region)) continue;
                if (!provincesOf.TryGetValue(region, out var list))
                {
                    list = intPool.Count > 0 ? intPool.Pop() : new List<int>();
                    provincesOf[region] = list;
                }
                list.Add(province);
            }

            foreach (var (parentIndex, children) in families)
            {
                var parent = campaign.StateByMapIndex(parentIndex);
                if (parent is null) continue;

                // Reunion is not all-or-nothing. Orientale may have one recovered piece and
                // two still abroad: the recovered piece joins home NOW, without taking the
                // foreign ones with it. Keep the original identity where possible, otherwise
                // the lowest map id, so peers and repeated loads choose the same survivor.
                survivors.Clear();
                if (children.Count > 1) children.Sort(CompareStateByMapIndex);
                for (var pi = -1; pi < children.Count; pi++)
                {
                    var piece = pi < 0 ? parent : children[pi];
                    provincesOf.TryGetValue(piece.MapIndex, out var owned);
                    var owner = owned is { Count: > 0 } ? topology.ProvinceToNation[owned[0]] : (ushort)piece.NationMapIndex;
                    // RepartitionWorld/Annex normally settle this first. Never let an
                    // inconsistent legacy piece silently transfer another country's land.
                    var mixedOwner = false;
                    if (owned is not null)
                    {
                        for (var oi = 0; oi < owned.Count; oi++)
                        {
                            if (topology.ProvinceToNation[owned[oi]] != owner) { mixedOwner = true; break; }
                        }
                    }
                    if (mixedOwner) continue;
                    var match = -1;
                    for (var sIdx = 0; sIdx < survivors.Count; sIdx++)
                    {
                        var candidate = survivors[sIdx];
                        if (candidate.Owner == owner && MayAbsorb(campaign, candidate.State, piece)) { match = sIdx; break; }
                    }
                    if (match < 0)
                    {
                        for (var bIdx = 0; bIdx < survivors.Count; bIdx++)
                            if (survivors[bIdx].Owner == owner) campaign.ReunifyBlockedPairs.Add((survivors[bIdx].State, piece));
                        survivors.Add((piece, owner));
                        continue;
                    }
                    var survivor = survivors[match].State;
                    CivilianSites.ChangeOwner(campaign, survivor, survivor.NationMapIndex, owner);
                    CivilianSites.ChangeOwner(campaign, piece, piece.NationMapIndex, owner);
                    Absorb(campaign, topology, survivor, piece, provincesOf);
                    survivor.NationMapIndex = owner;
                    survivor.NationId = campaign.NationByMapIndex(owner)?.Tag ?? survivor.NationId;
                    merged++;
                }
            }
        }
        finally
        {
            survivors.Clear();
            neededRegions.Clear();
            foreach (var list in families.Values)
            {
                list.Clear();
                childrenPool.Push(list);
            }
            families.Clear();
            foreach (var list in provincesOf.Values)
            {
                list.Clear();
                intPool.Push(list);
            }
            provincesOf.Clear();
        }

        if (merged > 0)
        {
            RebindArmies(campaign, topology);
            campaign.BumpRegionLayoutRevision();
            campaign.InvalidateStateIndex();
            campaign.MarkMapChanged();
        }
        campaign.LastReunifyMapRevision = campaign.MapRevision;
        campaign.LastReunifyStateCount = campaign.States.Count;
        return merged;
    }

    private static bool MayAbsorb(Campaign c, ScenarioState a, ScenarioState b)
    {
        // A merge must not enlarge a foreign occupation, office, colony or lease.
        // Those distinctions are real, unlike a leftover name from an old partition.
        if (a.HeldById != b.HeldById || (a.AdministeredById >= 0 && b.AdministeredById >= 0 && a.AdministeredById != b.AdministeredById) ||
            a.ColonistMapIndex != b.ColonistMapIndex || a.Unclaimed != b.Unclaimed ||
            (a.Displaced.Count > 0 && b.Displaced.Count > 0 && a.DisplacedOwner != b.DisplacedOwner)) return false;
        foreach (var agreement in c.LandArrangements)
            if (agreement.Regions.Contains(a.MapIndex) != agreement.Regions.Contains(b.MapIndex)) return false;
        // A pending territorial paper must keep the exact footprint its recipient saw.
        foreach (var paper in c.UltimatumPapers)
            if (paper.Pending && (paper.Regions.Contains(a.MapIndex) != paper.Regions.Contains(b.MapIndex) ||
                paper.Liberate && (paper.LiberateRegion == a.MapIndex || paper.LiberateRegion == b.MapIndex))) return false;
        foreach (var offer in c.DealOffers)
            if (offer.Pending && (offer.From.Regions.Contains(a.MapIndex) != offer.From.Regions.Contains(b.MapIndex) ||
                offer.To.Regions.Contains(a.MapIndex) != offer.To.Regions.Contains(b.MapIndex))) return false;
        return true;
    }

    /// <summary>One piece back into the region it was cut from.</summary>
    private static void Absorb(Campaign campaign, ProvinceTopology topology, ScenarioState parent,
        ScenarioState child, Dictionary<int, List<int>> provincesOf)
    {
        LandArrangementSystem.CancelEntry(campaign, parent.MapIndex);
        LandArrangementSystem.CancelEntry(campaign, child.MapIndex);
        provincesOf.TryGetValue(parent.MapIndex, out var parentGround);
        provincesOf.TryGetValue(child.MapIndex, out var childGround);
        ParallelAdministrationFootprint.Merge(campaign, parent, child, parentGround, childGround, parent.Population, child.Population);
        if (provincesOf.TryGetValue(child.MapIndex, out var owned))
        {
            for (var oi = 0; oi < owned.Count; oi++) topology.ProvinceToState[owned[oi]] = (ushort)parent.MapIndex;
            if (!provincesOf.TryGetValue(parent.MapIndex, out var combined))
            {
                var intPool = _reunifyIntPool ??= new Stack<List<int>>();
                combined = intPool.Count > 0 ? intPool.Pop() : new List<int>();
                provincesOf[parent.MapIndex] = combined;
            }
            combined.AddRange(owned);
            provincesOf.Remove(child.MapIndex);
            owned.Clear();
            (_reunifyIntPool ??= new Stack<List<int>>()).Push(owned);
            campaign.BumpRegionLayoutRevision();
            campaign.InvalidateStateIndex();
        }

        var here = parent.Population;
        var there = child.Population;
        var total = here + there;
        float Blend(float left, float right) =>
            total <= 0 ? MathF.Max(left, right) : (left * here + right * there) / total;

        if (parent.ResidentAwareness >= 0f || child.ResidentAwareness >= 0f)
            parent.ResidentAwareness = Blend(ResidentAwareness.Of(campaign, parent), ResidentAwareness.Of(campaign, child));
        parent.Literacy = Blend(parent.Literacy, child.Literacy);
        parent.StandardOfLiving = Blend(parent.StandardOfLiving, child.StandardOfLiving);
        parent.Radicalism = Blend(parent.Radicalism, child.Radicalism);
        // Acceptance is of one state: what the piece earned of somebody else is not added to what
        // the whole has of its holder, it counts as none.
        var owner = campaign.NationByMapIndex(parent.NationMapIndex);
        AcceptanceMemory.Merge(campaign, parent, child, owner);
        parent.Acceptance = Blend(ConquestAcceptance.Of(parent, owner), ConquestAcceptance.Of(child, owner));
        if (owner is not null && (parent.AcceptanceOf >= 0 || child.AcceptanceOf >= 0)) parent.AcceptanceOf = owner.Id;
        parent.ExhaustedUntilDay = Math.Max(parent.ExhaustedUntilDay, child.ExhaustedUntilDay);
        parent.AutonomyRevokedDay = Math.Max(parent.AutonomyRevokedDay, child.AutonomyRevokedDay);
        parent.Urbanization = Blend(parent.Urbanization, child.Urbanization);
        parent.Stability = Blend(parent.Stability, child.Stability);
        parent.SecessionPressure = Blend(parent.SecessionPressure, child.SecessionPressure);
        parent.WarDamage = Blend(parent.WarDamage, child.WarDamage);
        parent.YoungShare = Blend(parent.YoungShare, child.YoungShare);
        parent.OldShare = Blend(parent.OldShare, child.OldShare);
        parent.BasicNeedsCoverage = Blend(parent.BasicNeedsCoverage, child.BasicNeedsCoverage);
        parent.EmploymentTarget = Blend(parent.EmploymentTarget, child.EmploymentTarget);
        parent.LivelihoodStress = Blend(parent.LivelihoodStress, child.LivelihoodStress);
        parent.BrainDrainPressure = Blend(parent.BrainDrainPressure, child.BrainDrainPressure);
        parent.ReviewBirths += child.ReviewBirths; parent.ReviewDeaths += child.ReviewDeaths;
        parent.ReviewNetMigration += child.ReviewNetMigration;
        InternalMigration.MergeReview(campaign, parent, child);
        parent.LastDemographyDay = Math.Max(parent.LastDemographyDay, child.LastDemographyDay);
        parent.LastHouseholdReviewDay = Math.Max(parent.LastHouseholdReviewDay, child.LastHouseholdReviewDay);
        parent.LastFoughtDay = Math.Max(parent.LastFoughtDay, child.LastFoughtDay);
        parent.RebuildingUntilDay = Math.Max(parent.RebuildingUntilDay, child.RebuildingUntilDay);
        parent.AdministrationTaken += child.AdministrationTaken;
        if (parent.Displaced.Count == 0) parent.DisplacedOwner = child.DisplacedOwner;
        foreach (var (culture, count) in child.Displaced)
            parent.Displaced[culture] = parent.Displaced.GetValueOrDefault(culture) + count;
        parent.NonBuildingJobs = parent.NonBuildingJobs < 0 || child.NonBuildingJobs < 0 ? -1 : parent.NonBuildingJobs + child.NonBuildingJobs;
        parent.Population = total;
        var tagged = false;
        foreach (var tag in child.CoreTags)
            if (!parent.CoreTags.Contains(tag, StringComparer.OrdinalIgnoreCase)) { parent.CoreTags.Add(tag); tagged = true; }
        if (tagged) Movements.NoteRegionRenamed(campaign);
        foreach (var tag in child.Claims)
            if (!parent.Claims.Contains(tag, StringComparer.OrdinalIgnoreCase)) parent.Claims.Add(tag);

        foreach (var group in child.PopulationGroups)
        {
            var match = parent.PopulationGroups.Find(candidate =>
                candidate.Class == group.Class && candidate.Sector == group.Sector &&
                candidate.Culture == group.Culture &&
                candidate.Religion == group.Religion && candidate.Profession == group.Profession);
            if (match is null) { parent.PopulationGroups.Add(group); continue; }
            var mine = match.Size;
            var theirs = group.Size;
            var both = mine + theirs;
            float Mix(float left, float right) =>
                both <= 0 ? MathF.Max(left, right) : (left * mine + right * theirs) / both;
            match.Employment = Mix(match.Employment, group.Employment);
            match.Wealth = Mix(match.Wealth, group.Wealth);
            match.StandardOfLiving = Mix(match.StandardOfLiving, group.StandardOfLiving);
            match.Radicalism = Mix(match.Radicalism, group.Radicalism);
            match.Size = both;
        }

        CivilianSites.Absorb(parent, child);
        foreach (var (building, count) in child.Buildings)
            parent.Buildings[building] = parent.Buildings.TryGetValue(building, out var have) ? have + count : count;
        foreach (var (deposit, amount) in child.ResourceDeposits)
            parent.ResourceDeposits[deposit] = parent.ResourceDeposits.TryGetValue(deposit, out var had)
                ? had + amount : amount;

        RegionReunionReferences.Move(campaign, parent, child, here, there);
        campaign.States.Remove(child);
    }

    /// <summary>
    /// Connected groups of provinces that share an owner. Two pockets of the same country
    /// that cannot walk to each other are two places, not one.
    /// </summary>
    private static List<List<int>> Components(ProvinceTopology topology, List<int> provinces,
        bool separatePockets)
    {
        // One piece per owner, and nothing said about geography. This is what the 2024 map
        // wants: the question there is "who owns this region", not "is this region one
        // place" - and answering the second at load would cut every archipelago in the
        // world into one region per island, because islands are not neighbours in a graph
        // built out of land borders.
        if (!separatePockets)
        {
            var byOwner = new Dictionary<ushort, List<int>>();
            foreach (var province in provinces)
            {
                var owner = topology.ProvinceToNation[province];
                if (!byOwner.TryGetValue(owner, out var list)) byOwner[owner] = list = new List<int>();
                list.Add(province);
            }
            return byOwner.Values.ToList();
        }

        var members = new HashSet<int>(provinces);
        var seen = new HashSet<int>();
        var components = new List<List<int>>();
        var queue = new Queue<int>();

        foreach (var start in provinces)
        {
            if (!seen.Add(start)) continue;
            var owner = topology.ProvinceToNation[start];
            var component = new List<int> { start };
            queue.Clear();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var province = queue.Dequeue();
                // Drawn borders: a region splits into the pieces that touch, and two shores a bridge
                // joins do not touch (ProvinceTopology.LandNeighbors).
                foreach (var neighbour in topology.LandNeighbors[province])
                {
                    if (!members.Contains(neighbour) || topology.ProvinceToNation[neighbour] != owner) continue;
                    if (!seen.Add(neighbour)) continue;
                    component.Add(neighbour);
                    queue.Enqueue(neighbour);
                }
            }
            components.Add(component);
        }
        return components;
    }

    /// <summary>
    /// Cut one piece out of a region. Everything countable moves across in proportion to
    /// how much of the region the piece is; everything that is a rate rather than a count -
    /// literacy, living standards, radicalism - is carried over unchanged, because a border
    /// does not make the people on one side of it suddenly better read.
    /// </summary>
    private static ScenarioState Carve(Campaign campaign, ScenarioState parent, List<int> piece,
        float share, ushort owner, string name, OpeningPartition batch = null)
    {
        var mapIndex = batch?.NextMapIndex() ?? NextMapIndex(campaign);
        var nation = campaign.NationByMapIndex(owner);
        var carved = new ScenarioState
        {
            MapIndex = mapIndex,
            NationMapIndex = owner,
            NationId = nation?.Tag ?? "",
            Unclaimed = owner == 0 && !LakeRegions.IsWaterState(parent),
            Id = $"{parent.Id}_{mapIndex}",
            Name = name,
            Iso = $"{parent.Iso}-{mapIndex}",
            Kind = parent.Kind,
            // The original, not the immediate parent: a region cut, cut again and then
            // reunited should become one region rather than a chain of them.
            ParentMapIndex = parent.ParentMapIndex != 0 ? parent.ParentMapIndex : parent.MapIndex,
            Literacy = parent.Literacy,
            StandardOfLiving = parent.StandardOfLiving,
            Radicalism = parent.Radicalism,
            ResidentAwareness = parent.ResidentAwareness,
            Urbanization = parent.Urbanization,
            // The people of the piece remember what the people of the whole did; a grant of
            // autonomy was made to the region as it was and does not follow a piece of it.
            Acceptance = parent.Acceptance,
            AcceptanceOf = parent.AcceptanceOf,
            FormerAcceptance = AcceptanceMemory.Copy(parent),
            ExhaustedUntilDay = parent.ExhaustedUntilDay
        };

        carved.CoreTags.AddRange(parent.CoreTags);
        if (parent.NonBuildingJobs >= 0)
        {
            carved.NonBuildingJobs = parent.NonBuildingJobs * share;
            parent.NonBuildingJobs -= carved.NonBuildingJobs;
        }
        carved.Claims.AddRange(parent.Claims);
        var population = (long)MathF.Round(parent.Population * share);
        carved.Population = Math.Min(population, parent.Population);
        parent.Population -= carved.Population;

        foreach (var group in parent.PopulationGroups)
        {
            var size = (long)MathF.Round(group.Size * share);
            if (size <= 0) continue;
            size = Math.Min(size, group.Size);
            group.Size -= size;
            carved.PopulationGroups.Add(new PopulationGroup
            {
                Class = group.Class,
                Sector = group.Sector,
                Culture = group.Culture,
                Religion = group.Religion,
                Profession = group.Profession,
                Size = size,
                Employment = group.Employment,
                Wealth = group.Wealth,
                StandardOfLiving = group.StandardOfLiving,
                Radicalism = group.Radicalism
            });
        }

        foreach (var building in parent.Buildings.Keys.ToArray())
        {
            var count = parent.Buildings[building];
            if (count <= 0) continue;
            var moved = (int)MathF.Round(count * share);
            if (moved <= 0) continue;
            moved = Math.Min(moved, count);
            parent.Buildings[building] = count - moved;
            carved.Buildings[building] = moved;
            if (building == BuildingKind.CivilianIndustry) CivilianSites.Carve(campaign, parent, carved);
        }

        foreach (var deposit in parent.ResourceDeposits.Keys.ToArray())
        {
            var amount = parent.ResourceDeposits[deposit];
            if (amount <= 0f) continue;
            var moved = amount * share;
            parent.ResourceDeposits[deposit] = amount - moved;
            carved.ResourceDeposits[deposit] = moved;
        }

        ParallelAdministrationFootprint.Carve(campaign, parent, carved, piece);
        var topology = campaign.ProvinceMap;
        foreach (var province in piece) topology.ProvinceToState[province] = (ushort)mapIndex;
        campaign.BumpRegionLayoutRevision();
        campaign.InvalidateStateIndex();
        return carved;
    }

    /// <summary>
    /// A name a player can find on a map. The piece is named for where it lies against the
    /// region it came from, which is how these places tend to get named for real -
    /// Northern Ireland, West Bengal, South Ossetia.
    /// </summary>
    private static string Name(string parentName, (float Latitude, float Longitude) centre,
        (float Latitude, float Longitude) parentCentre, int ordinal)
    {
        var north = centre.Latitude - parentCentre.Latitude;
        var east = centre.Longitude - parentCentre.Longitude;
        var stem = StripDirection(parentName);

        if (MathF.Abs(north) < 0.05f && MathF.Abs(east) < 0.05f)
            return $"{stem} ({ordinal + 1})";

        var direction = MathF.Abs(north) >= MathF.Abs(east)
            ? north > 0f ? "Northern" : "Southern"
            : east > 0f ? "Eastern" : "Western";
        return $"{direction} {stem}";
    }

    /// <summary>
    /// Two pockets on the same side of a region get the same compass direction, and a
    /// player cannot act on two regions with one name. The first keeps the plain name and
    /// the rest are numbered, the way a map legend would do it.
    /// </summary>
    private static string Unique(Campaign campaign, string name, OpeningPartition batch)
    {
        bool Available(string value) => batch is not null ? batch.Names.Add(value) :
            campaign.States.All(state => !string.Equals(state.Name, value, StringComparison.Ordinal));
        if (Available(name)) return name;
        for (var suffix = 2; suffix < 100; suffix++)
        {
            var candidate = $"{name} {suffix}";
            if (Available(candidate)) return candidate;
        }
        return name;
    }

    /// <summary>Keep a region split twice from becoming "Northern Northern Kyiv".</summary>
    private static string StripDirection(string name)
    {
        foreach (var prefix in new[] { "Northern ", "Southern ", "Eastern ", "Western " })
            if (name.StartsWith(prefix, StringComparison.Ordinal))
                return name[prefix.Length..];
        return name;
    }

    private static (float Latitude, float Longitude) Centre(ProvinceTopology topology, List<int> provinces)
    {
        if (provinces.Count == 0) return (0f, 0f);
        var latitude = 0f;
        var longitude = 0f;
        foreach (var province in provinces)
        {
            var centre = topology.CenterOf(province);
            latitude += centre.Latitude;
            longitude += centre.Longitude;
        }
        return (latitude / provinces.Count, longitude / provinces.Count);
    }

    [ThreadStatic] private static HashSet<int> _usedMapIndicesScratch;

    private static int NextMapIndex(Campaign campaign)
    {
        var used = _usedMapIndicesScratch ??= new HashSet<int>();
        used.Clear();
        var states = campaign.States;
        for (var i = 0; i < states.Count; i++)
        {
            var idx = states[i].MapIndex;
            if (idx >= FirstDynamicMapIndex) used.Add(idx);
        }
        for (var candidate = FirstDynamicMapIndex; candidate < ushort.MaxValue; candidate++)
        {
            if (!used.Contains(candidate))
            {
                used.Clear();
                return candidate;
            }
        }
        used.Clear();
        throw new InvalidOperationException("Exceeded maximum 16-bit province state map index capacity.");
    }

    /// <summary>
    /// Divisions remember which region they are standing in. After a split, half of them
    /// are standing somewhere that has a different name than it did this morning.
    /// </summary>
    private static void RebindArmies(Campaign campaign, ProvinceTopology topology)
    {
        foreach (var army in campaign.Armies)
            if (army.ProvinceId > 0 && army.ProvinceId <= topology.ProvinceCount)
                army.StateMapIndex = topology.ProvinceToState[army.ProvinceId];
    }
}
