using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using CommunityToolkit.HighPerformance.Buffers;

namespace DealOrForce.Simulation;

/// <summary>
/// A direct, engine-neutral representation of one administrative unit in the shipped
/// 2024 scenario.  Geometry stays in the map layer; this record is the authoritative
/// moddable political/economic identity of the state.
/// </summary>
public sealed partial class ScenarioState
{
    public int MapIndex;
    public int NationMapIndex;
    public string Id = "";
    public string Name = "";
    public string NationId = "";
    public string Iso = "";
    public string Kind = "Region";

    /// <summary>
    /// How settled this region is, 0 to 1. Written every economic week by
    /// <see cref="StabilityCore"/> out of what the region lives on, thinks and is.
    /// </summary>
    public float Stability = 0.62f;

    /// <summary>
    /// The region's name as a player reads it, the same way a country has one. Asked for by
    /// id first - six regions are called "Southern" and four "Amazonas", and a flat table
    /// keyed by name gives all of them the same translation. See <see cref="RegionNames"/>.
    ///
    /// The table does not answer for every region yet: there are 1,730 of them and they are
    /// proper nouns, which is a translator's job rather than an afternoon's. The lookup is
    /// here so that the day somebody writes those rows they work, and so a mod that renames
    /// a region can ship its own translation the same day it ships the rename.
    /// </summary>
    public string DisplayName => RegionNames.Resolve(this);
    private string _nameKey;
    internal string NameLookupKey => RegionNames.NameKey(ref _nameKey, "region.", Id);

    /// <summary>
    /// The region this one was cut out of, or 0 for a region the scenario authored.
    ///
    /// A border that cuts a region in two makes two regions; a border that goes away again
    /// has to be able to make one region back out of them, and that needs the pieces to
    /// remember where they came from. Always the original rather than the immediate
    /// parent, so a region cut three times still collapses in one step.
    /// </summary>
    public int ParentMapIndex;

    public long Population;
    public float Literacy;
    public float StandardOfLiving;
    public float Radicalism;

    /// <summary>
    /// How far this region has gone towards leaving the country, 0 to 1. Written weekly by
    /// <see cref="SecessionCore"/>, and zero for the overwhelming majority of the world.
    ///
    /// It accumulates rather than being read fresh each week, which is the difference
    /// between a mechanic a player can see coming and one that happens to them: a region
    /// angry for three running years is nearly gone, and the map can say so before it is.
    /// </summary>
    public float SecessionPressure;

    public float Urbanization;

    [JsonIgnore, NonSerialized] private List<PopulationGroup> _populationGroups = new();
    [JsonIgnore, NonSerialized] internal PopulationSoA _populationSoa;
    [JsonIgnore, NonSerialized] internal int _populationSoaSlot = -1;
    [JsonIgnore, NonSerialized] internal int _populationMaterializedRev = -1;
    [ThreadStatic] internal static bool SuppressPopulationGroupsJson;
    private static readonly List<PopulationGroup> EmptyPopulationGroups = new(0);

    /// <summary>
    /// Population cohorts in this region. Lazily materialized from <see cref="Campaign.Population"/>
    /// when attached, so binary I/O, weekly demography, and folding stay allocation-free while
    /// legacy and UI callers see the authoritative list transparently.
    /// </summary>
    [JsonInclude]
    public List<PopulationGroup> PopulationGroups => GetPopulationGroups(expose: true);

    // Hash the same authoritative rows as the list getter, including pending list
    // edits and JSON suppression. Reading them here must not enroll a clean state for write-back.
    internal ReadOnlySpan<PopulationGroup> PopulationForFingerprint() =>
        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(GetPopulationGroups(expose: false));

    [JsonIgnore]
    public int PopulationGroupCount =>
        _populationSoa is not null && _populationSoaSlot >= 0 && Volatile.Read(ref _populationMaterializedRev) != _populationSoa.GetStateRevision(_populationSoaSlot)
            ? _populationSoa.GetStateGroupCount(_populationSoaSlot)
            : _populationGroups.Count;

    private List<PopulationGroup> GetPopulationGroups(bool expose)
    {
        if (SuppressPopulationGroupsJson) return EmptyPopulationGroups;
        var owner = _populationSoa;
        var slot = _populationSoaSlot;
        if (owner is null || slot < 0) return _populationGroups;

        var rev = owner.GetStateRevision(slot);
        if (Volatile.Read(ref _populationMaterializedRev) != rev)
        {
            lock (_populationGroups)
            {
                rev = owner.GetStateRevision(slot);
                if (_populationMaterializedRev != rev)
                {
                    owner.MaterializeIntoList(slot, _populationGroups);
                    Volatile.Write(ref _populationMaterializedRev, rev);
                }
            }
        }
        if (expose) owner.MarkStateExposed(slot);
        return _populationGroups;
    }

    internal bool IsBoundToPopulationSoa(PopulationSoA owner, int slot) =>
        ReferenceEquals(_populationSoa, owner) && _populationSoaSlot == slot;

    internal bool HasDetachedOrStaleGroups(int currentRevision) =>
        Volatile.Read(ref _populationMaterializedRev) != currentRevision;

    internal List<PopulationGroup> ReadRawListUnchecked() => _populationGroups;

    internal bool TryGetUnexposedSoASlice(out PopulationSoA soa, out int offset, out int count)
    {
        soa = _populationSoa;
        var slot = _populationSoaSlot;
        if (soa is not null && slot >= 0 && !soa.IsStateExposed(slot) &&
            soa.TryGetStateSlice(slot, out offset, out count))
        {
            return true;
        }
        offset = 0;
        count = 0;
        return false;
    }

    internal void AttachPopulationSoa(PopulationSoA owner, int slot, int materializedRev)
    {
        _populationSoa = owner;
        _populationSoaSlot = slot;
        Volatile.Write(ref _populationMaterializedRev, materializedRev);
        if (materializedRev < 0) _populationGroups.Clear();
    }

    internal void SetMaterializedRevision(int rev) => Volatile.Write(ref _populationMaterializedRev, rev);

    internal void DetachPopulationForBinaryWrite()
    {
        _populationSoa = null;
        _populationSoaSlot = -1;
        Volatile.Write(ref _populationMaterializedRev, -1);
        _populationGroups = new List<PopulationGroup>(0);
    }

    internal void DetachPopulationWithList(List<PopulationGroup> isolatedCopy)
    {
        _populationSoa = null;
        _populationSoaSlot = -1;
        Volatile.Write(ref _populationMaterializedRev, -1);
        _populationGroups = isolatedCopy ?? new List<PopulationGroup>(0);
    }
    public readonly Dictionary<BuildingKind, int> Buildings = new();
    /// <summary>Geological/agricultural potential consumed by the live market simulation.</summary>
    public readonly Dictionary<Commodity, float> ResourceDeposits = new();
}

/// <summary>
/// Imports the exact country and administrative-table rows currently used by the
/// s&box build.  Keeping the source rows in code rather than a hand-maintained copy
/// makes the transfer reviewable and gives mods a stable ID/ISO contract from day one.
/// </summary>
public static class ScenarioCatalog
{
    // The map's colour families used to be listed here, and were the last of the world's tables
    // to be spoken in code rather than in data. They are in game/map_data/source_tables.json now,
    // beside the country and region tables that always were, and WorldMapTables.MapPalette is
    // what reads them.

    // The countries whose colour is a fact about them rather than a shade off the map's palette
    // were listed here, as a table only this file could change. It turned out to be dead weight:
    // every one of these colours was already in common/countries/00_countries.json, which
    // CountryDefinitions.Apply reads a hundred lines further down and which therefore overwrote
    // each of them. Two copies of one fact, and the unreachable one was here. A world's appearance
    // belongs with the rest of what the world is, in the data, where a mod can repaint it.

    /// <summary>
    /// The seat a campaign opens on when its scenario does not name one.
    ///
    /// Kept as a named constant rather than a literal in the two places that used to spell
    /// "KOR": a headless run and a benchmark never open the country picker, so they measure
    /// whoever this is, and anyone reading a balance number deserves to find the answer by
    /// searching for a name rather than by spotting a tag in an if.
    /// </summary>
    private const string DefaultPlayerTag = "SRB";

    /// <summary>
    /// The seat a scenario's manifest says to open on, or empty if it does not say.
    ///
    /// A manifest that is missing or unreadable is not worth failing a campaign over: a scenario
    /// whose world is sound but whose manifest is malformed should still play, so the reason is
    /// logged and the run opens on the default seat.
    /// </summary>
    private static string ScenarioPlayerTag(string manifestPath)
    {
        if (string.IsNullOrEmpty(manifestPath) || !File.Exists(manifestPath)) return "";
        try
        {
            // Read with the same forgiving reader the scenario index uses, because a manifest is
            // a hand-written file and this one carries comments explaining what it is.
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath), GameDataLoader.ForgivingJson);
            return document.RootElement.TryGetProperty("player_country", out var tag) &&
                   tag.ValueKind == JsonValueKind.String
                ? tag.GetString() ?? ""
                : "";
        }
        catch (Exception e)
        {
            DiagnosticLogs.Write("errors", $"SCENARIO_MANIFEST {manifestPath}: {e.Message}");
            return "";
        }
    }

    /// <summary>
    /// Where the time went when the last base campaign was built, or null when nobody asked.
    ///
    /// The world takes seconds to assemble and the loading screen shows every one of them, so
    /// "which phase is the slow one" is a question that should be answerable without a profiler and
    /// without guessing. A bench sets this to an empty list before building, reads it afterwards
    /// and prints it; the game leaves it null, and one comparison per phase is the whole cost of
    /// leaving it null.
    /// </summary>
    public static List<(string Phase, double Milliseconds)> BuildTimings;

    /// <summary>
    /// Build the base world, taking the seat the player opens on from the scenario's manifest.
    /// </summary>
    /// <param name="startSwitches">Mechanics a player chose before the world exists (<see cref="MechanicPlan"/>):
    /// set before history is laid, so a switch such as organizations decides how the starting blocs are made.</param>
    /// <param name="scenarioSwitches">The scenario's own start switches (<see cref="MechanicDefaults.ScenarioStartSwitches"/>),
    /// laid before the player's.</param>
    public static Campaign CreateBaseCampaign(int seed, string manifestPath = "", IReadOnlyDictionary<string, bool> startSwitches = null,
        IReadOnlyDictionary<string, bool> scenarioSwitches = null)
    {
        var campaign = CreateGeneratedWorld(seed, manifestPath, startSwitches, scenarioSwitches, out var pendingPolitics);
        if (pendingPolitics) HistoricalPolitics.NormalizeOpening(campaign);
        return campaign;
    }

    /// <summary>Read the day-zero rules without building territory, nations or their armies.</summary>
    internal static (Campaign Campaign, ScenarioWorld World, bool Neutral) PrepareRules(int seed, string manifestPath,
        IReadOnlyDictionary<string, bool> scenarioSwitches, List<string> errors)
    {
        // Which world: 2024's, or a scenario's own (ScenarioWorld). The history it reads is set
        // before anything is built, so every reader of history/<category>/<folder> reads that world.
        var described = ScenarioWorld.Read(manifestPath);
        var world = described is { OwnWorld: true } ? described : null;
        if (world is null) ScenarioHistory.UseBase();
        else ScenarioHistory.UseWorld(world);
        // Its content folders (the era add-on, its own) lie over the base game's data from here; none for 2024.
        var missingContent = new List<string>();
        if (world is not null) ScenarioContent.Use(world.ContentFolders(missingContent)); else ScenarioContent.Clear();
        foreach (var missing in missingContent) errors.Add($"content folder '{missing}' was not found");
        // And the scenario's own replace_paths and exclude_paths, while it is the world; none for 2024.
        errors.AddRange(ModOverlayPolicy.SetScenarioLayer(ScenarioLibrary.LayerOf(described?.Manifest)));

        // The map is part of the campaign identity, including in the workshop
        // and in headless worlds before a globe or save file exists.
        var campaign = new Campaign(seed) { MapId = MapCatalog.ActiveMapId };
        if (world is not null) PrepareOwnWorld(campaign, world, errors);
        if (scenarioSwitches is { Count: > 0 }) MechanicPlan.ApplyAtCreation(campaign, scenarioSwitches, players: false);
        return (campaign, world, described?.Manifest?.NeutralStart == true);
    }

    // ScenarioLibrary can still add or clear starting wars after this method returns.
    internal static Campaign CreateGeneratedWorld(int seed, string manifestPath,
        IReadOnlyDictionary<string, bool> startSwitches, IReadOnlyDictionary<string, bool> scenarioSwitches,
        out bool pendingPolitics)
    {
        if (WorldMapTables.CountryRows.Length == 0 || WorldMapTables.StateRows.Length == 0)
            WorldMapTables.ResetCatalog();

        LastWorldErrors = new List<string>();
        var (campaign, world, neutral) = PrepareRules(seed, manifestPath, scenarioSwitches, LastWorldErrors);
        campaign.IdentifyOpeningCoast(manifestPath);
        if (startSwitches is { Count: > 0 }) MechanicPlan.ApplyAtCreation(campaign, startSwitches);
        var playerTag = ScenarioPlayerTag(manifestPath);
        if (playerTag.Length == 0) playerTag = DefaultPlayerTag;

        var timings = BuildTimings;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Phase(string name)
        {
            if (timings is null) return;
            timings.Add((name, clock.Elapsed.TotalMilliseconds));
            clock.Restart();
        }

        var mergedGround = CountryMerges.GroundByMapIndex();
        // An own world takes its seat once its own countries exist: the base pass seats nobody.
        var countryIdByMapIndex = SeedScenarioCountries(campaign, world is null ? playerTag : "", mergedGround, out var readPast);
        Phase("nations");

        SeedScenarioRegions(campaign, mergedGround, countryIdByMapIndex);
        Phase("regions");

        ApplyScenarioTopology(campaign, readPast, Phase);
        campaign.InvalidateStateIndex();

        if (world is not null)
        {
            ScenarioWorldBuilder.Apply(campaign, world, LastWorldErrors);
            foreach (var error in LastWorldErrors) DiagnosticLogs.Write("errors", $"SCENARIO_WORLD {world.Id}: {error}");
            Phase("scenario world");
        }

        pendingPolitics = Availability.HasTriggers(Availability.Governments) || Availability.HasTriggers(Availability.Ideologies);
        SeedHistoryAndMilitary(campaign, playerTag, Phase, pendingPolitics, neutral);
        CalibrateAndCaptureEconomy(campaign, Phase);
        campaign.Population.BindAndImportFromStates(campaign.States);
        EconomySystem.DiscardProvisionalIncome(campaign);
        return campaign;
    }

    /// <summary>What the last own world built reported: names it could not find, rows it could not read. Empty for 2024.</summary>
    public static List<string> LastWorldErrors { get; private set; } = new();

    /// <summary>
    /// An own world is its scenario from the first line: its id, its history folder and its rules
    /// (the manifest's defines and start date) are the campaign's before the generator reads a number,
    /// because the generator reads defines (a microstate's economy, the opening treasury) as it builds.
    /// </summary>
    private static void PrepareOwnWorld(Campaign campaign, ScenarioWorld world, List<string> errors)
    {
        campaign.ScenarioId = world.Id;
        campaign.HistoryFolder = world.HistoryFolder;
        campaign.InheritedIdentity = world.Inherits.GetValueOrDefault("identities");
        campaign.OwnWorld = true;
        campaign.ScenarioFlags = new HashSet<string>(world.Flags, StringComparer.OrdinalIgnoreCase);
        if (world.Manifest is null) return;
        if (world.Manifest.EraSet.Length > 0 || world.Manifest.Era.Length > 0)
        {
            campaign.ScenarioMeta ??= new ScenarioMetadata();
            campaign.ScenarioMeta.EraSet = world.Manifest.EraSet;
            campaign.ScenarioMeta.Era = world.Manifest.Era;
            LateModernEra.Start(campaign);
            HistoricalServiceFees.Open(campaign);
        }
        DefinesLayers.SetScenarioPatches(campaign, world.DefinesPatches(errors), errors);
        if (world.Manifest.TryResolveStartDate(out var start, out _))
        {
            campaign.Defines.StartYear = start.Year;
            campaign.Defines.StartMonth = start.Month;
            campaign.Defines.StartDay = start.Day;
            campaign.Date = new GameDate(start.Year, start.Month, start.Day);
        }
    }

    internal static void PopulateBaseTerritoryShell(Campaign campaign)
    {
        var mergedGround = CountryMerges.GroundByMapIndex();
        var countryIdByMapIndex = SeedScenarioCountries(campaign, playerTag: "", mergedGround, out _);
        SeedScenarioRegions(campaign, mergedGround, countryIdByMapIndex);
    }

    private static Dictionary<int, string> SeedScenarioCountries(
        Campaign campaign,
        string playerTag,
        IReadOnlyDictionary<int, int> mergedGround,
        out int readPast)
    {
        var countryIdByMapIndex = new Dictionary<int, string>();
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        readPast = 0;

        foreach (var row in WorldMapTables.CountryRows)
        {
            var parts = row.Split('|');
            if (parts.Length < 10) continue;

            var mapIndex = ParseIntSpan(parts[0]);
            if (mergedGround.ContainsKey(mapIndex))
            {
                readPast++;
                continue;
            }
            var iso = CountryTag(parts);
            var id = iso.ToLowerInvariant();
            if (!usedIds.Add(id)) id = $"{id}_{mapIndex}";

            var palette = WorldMapTables.MapPalette[
                M.Clamp(ParseIntSpan(parts[7]), 0, WorldMapTables.MapPalette.Length - 1)];
            var variant = palette.Length <= 1 ? 0 : (int)(StableHash(id) % (uint)palette.Length);
            CapitalCatalog.TryGet(iso, out var capital);

            var reportedGdp = ParseFloatSpan(parts[6]);
            var population = ParseLongSpan(parts[5]);
            var gdp = reportedGdp > 0f
                ? reportedGdp / 1000f
                // Keep divisor inside parenthesised constant expression to preserve exact single float rounding.
                : MathF.Max(0.01f, population * (campaign.Defines.MicrostateGdpPerHead / 1_000_000_000f));
            var treasury = gdp * campaign.Defines.BaseTreasuryGdpShare;

            var nation = campaign.AddNation(new Nation
            {
                Tag = iso,
                Iso = iso,
                Name = parts[2],
                Continent = StringPool.Shared.GetOrAdd(parts[3]),
                Region = StringPool.Shared.GetOrAdd(parts[4]),
                Population = population,
                Gdp = gdp,
                Treasury = treasury,
                Color = palette[variant],
                CapitalName = capital.Name ?? "",
                CapitalLatitude = capital.Latitude,
                CapitalLongitude = capital.Longitude,
                MapIndex = mapIndex
            }, string.Equals(iso, playerTag, StringComparison.OrdinalIgnoreCase));

            countryIdByMapIndex[mapIndex] = nation.Tag;
        }
        return countryIdByMapIndex;
    }

    private static void SeedScenarioRegions(
        Campaign campaign,
        IReadOnlyDictionary<int, int> mergedGround,
        Dictionary<int, string> countryIdByMapIndex)
    {
        var usedStateIds = new HashSet<string>(WorldMapTables.StateRows.Length, StringComparer.Ordinal);
        foreach (var row in WorldMapTables.StateRows)
        {
            var span = row.AsSpan();
            var p0 = span.IndexOf('|');
            if (p0 < 0) continue;
            var s0 = span[..p0];
            span = span[(p0 + 1)..];
            var p1 = span.IndexOf('|');
            if (p1 < 0) continue;
            var s1 = span[..p1];
            span = span[(p1 + 1)..];
            var p2 = span.IndexOf('|');
            if (p2 < 0) continue;
            var s2 = span[..p2];
            span = span[(p2 + 1)..];
            var p3 = span.IndexOf('|');
            if (p3 < 0) continue;
            var s3 = span[..p3];
            span = span[(p3 + 1)..];
            var p4 = span.IndexOf('|');
            var s4 = p4 >= 0 ? span[..p4] : span;

            var mapIndex = ParseIntSpan(s0);
            var nationMapIndex = ParseIntSpan(s2);
            var nobodys = false;
            if (mergedGround.TryGetValue(nationMapIndex, out var holder))
            {
                nationMapIndex = holder;
                nobodys = holder == 0;
            }
            countryIdByMapIndex.TryGetValue(nationMapIndex, out var nationId);
            var name = s1.ToString();
            var iso = s3.ToString();
            var id = string.IsNullOrWhiteSpace(iso) || iso.Length < 4
                ? $"{nationId ?? "x"}_{Slug(name)}"
                : Slug(iso);

            if (!usedStateIds.Add(id))
            {
                id = $"{id}_{mapIndex}";
                usedStateIds.Add(id);
            }

            campaign.States.Add(new ScenarioState
            {
                MapIndex = mapIndex,
                NationMapIndex = nationMapIndex,
                NationId = nationId ?? "",
                Id = id,
                Name = name,
                Iso = iso,
                Kind = StringPool.Shared.GetOrAdd(s4),
                Unclaimed = nobodys
            });
        }
    }

    private static void ApplyScenarioTopology(Campaign campaign, int readPast, Action<string> phase)
    {
        var importedStates = campaign.States.Count;
        if (TerritorialTopology.TryApplyPrebakedBoot(campaign, WorldMapSource.Width, WorldMapSource.Height))
        {
            phase("rasters read");
            phase("topology applied");
        }
        else
        {
            var controlRaster = WorldMapSource.Control;
            var stateRaster = WorldMapSource.States;
            phase("rasters read");
            TerritorialTopology.Apply(campaign, controlRaster, stateRaster, WorldMapSource.Width, WorldMapSource.Height);
            phase("topology applied");
        }

        var correctedStates = campaign.States.Count - importedStates;
        if (campaign.Nations.Count != WorldMapTables.CountryRows.Length - readPast ||
            importedStates != WorldMapTables.StateRows.Length ||
            correctedStates != TerritorialTopology.RegionRuleCount)
        {
            throw new InvalidOperationException(
                $"Base scenario import drifted: {campaign.Nations.Count} nations " +
                $"(expected {WorldMapTables.CountryRows.Length - readPast}), " +
                $"{importedStates} imported states (expected {WorldMapTables.StateRows.Length}), " +
                $"{correctedStates} region corrections (expected {TerritorialTopology.RegionRuleCount}).");
        }
    }

    private static void SeedHistoryAndMilitary(Campaign campaign, string playerTag, Action<string> phase,
        bool pendingPolitics, bool neutralStart)
    {
        CountryDefinitions.Apply(campaign);
        CapitalCore.ApplyScenarioCapitals(campaign);
        // An own world's countries as its roster writes them, over the game's common/countries.
        if (campaign.OwnWorld) ScenarioWorldBuilder.ApplyRosterLooks(campaign, LastWorldErrors);
        StateDefinitions.Apply(campaign);
        phase("definitions");

        foreach (var nation in campaign.Nations)
        {
            if (string.IsNullOrEmpty(nation.Government)) nation.Government = GovernmentCatalog.Default;
            if (string.IsNullOrEmpty(nation.Ideology)) nation.Ideology = IdeologyCatalog.Default;
        }
        phase("governments");

        HistoryDataLoader.ApplyBaseCountries(campaign);
        LateModernEra.SeedKnowledge(campaign);
        // A scripted condition such as at_war needs the final starting situation.
        // Applying it now would discard the authored choice before the wars exist.
        if (!pendingPolitics) HistoricalPolitics.NormalizeOpening(campaign);
        phase("history figures");
        SovereignFinance.NormalizeAccounts(campaign);
        phase("finance");
        EconomySystem.Seed(campaign);
        phase("economy seed");
        HistoryDataLoader.ApplyBaseStates(campaign);
        phase("region facts");
        if (!neutralStart)
        {
            campaign.OpeningActors = new OpeningPartners(campaign);
            HistoryDataLoader.ApplyBaseDiplomacy(campaign);
        }
        phase("diplomacy");
        campaign.SetPlayer((campaign.NationByTag(playerTag) ?? campaign.NationByTag(DefaultPlayerTag) ??
            campaign.Nations[0]).Id);
        phase("seat");
        OpeningUnitHistory.Seed(campaign);
        if (!neutralStart) WarBootstrap.Seed(campaign);
        phase("military");
        if (!neutralStart) ConflictHistory.Apply(campaign);
        phase("conflicts");
    }

    private static void CalibrateAndCaptureEconomy(Campaign campaign, Action<string> phase)
    {
        MarketSystem.Seed(campaign);
        phase("market");
        EconomySystem.CalibrateOutput(campaign);
        phase("calibrate output");
        EconomySystem.Explain(campaign);
        phase("explain");
        PrestigeSystem.SeedInitial(campaign);
        campaign.History.Capture(campaign, true);
        phase("history capture");
    }

    /// <summary>The canonical tag for a row of the country table.</summary>
    internal static string CountryTag(string[] parts) =>
        IsCode(parts[1]) ? parts[1] : IsCode(parts[9]) ? parts[9] : Slug(parts[2]).ToUpperInvariant();

    private static bool IsCode(string value) =>
        value is { Length: 3 } && !value.StartsWith("-", StringComparison.Ordinal) && char.IsLetter(value[0]);

    private static int ParseIntSpan(ReadOnlySpan<char> value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : 0;

    private static long ParseLongSpan(ReadOnlySpan<char> value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : 0;

    private static float ParseFloatSpan(ReadOnlySpan<char> value) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) ? result : 0f;

    private static uint StableHash(string value)
    {
        var hash = 2166136261u;
        foreach (var character in value) hash = (hash ^ character) * 16777619u;
        return hash;
    }

    internal static string Slug(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        char[] rented = null;
        var buf = value.Length <= 256
            ? stackalloc char[256]
            : (rented = ArrayPool<char>.Shared.Rent(value.Length));
        try
        {
            var len = 0;
            for (var i = 0; i < value.Length; i++)
            {
                var ch = value[i];
                if (char.IsLetterOrDigit(ch)) buf[len++] = char.ToLowerInvariant(ch);
                else if (len > 0 && buf[len - 1] != '_') buf[len++] = '_';
            }
            var start = 0;
            while (start < len && buf[start] == '_') start++;
            while (len > start && buf[len - 1] == '_') len--;
            return len <= start ? "" : StringPool.Shared.GetOrAdd(buf.Slice(start, len - start));
        }
        finally
        {
            if (rented is not null) ArrayPool<char>.Shared.Return(rented);
        }
    }
}
