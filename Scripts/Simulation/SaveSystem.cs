using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.HighPerformance.Buffers;
using ZLinq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// The least real time between two autosaves, in seconds, whatever the calendar says.
    /// </summary>
    public float AutosaveMinimumSeconds { get; set; } = 120f;

    /// <summary>
    /// Use the slowest Brotli setting for a manual save. Off by default.
    /// </summary>
    public bool SaveCompressionThorough { get; set; }
}

public sealed partial class SaveMetadata
{
    public int FormatVersion { get; set; } = SaveSystem.FormatVersion;
    public string Slot { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string NationTag { get; set; } = "";
    public string NationName { get; set; } = "";
    public string GameDate { get; set; } = "";
    public int ElapsedDays { get; set; }
    public int Seed { get; set; }
    public DateTime SavedUtc { get; set; }
    public string GameVersion { get; set; } = SaveSystem.GameVersion;
    public string MapDataVersion { get; set; } = SaveSystem.MapDataVersion;
    public string MapId { get; set; } = "";
    public int ProvinceCount { get; set; }
    public string ModFingerprint { get; set; } = "";
    public string Checksum { get; set; } = "";
    public long CompressedBytes { get; set; }
    public bool IsAutosave { get; set; }
    [JsonIgnore]
    public string FormatLabel { get; set; } = "";
    [JsonIgnore]
    public bool CanOverwrite { get; internal set; }

    /// <summary>The save's game date in the player's language; <see cref="GameDate"/> keeps the invariant one.</summary>
    [JsonIgnore]
    public string DisplayDate => global::DealOrForce.Simulation.GameDate.DisplayStored(GameDate);

    /// <summary>
    /// The line under "Continue campaign": the save's name, then the country and the date where the name
    /// does not carry them already. The name is written in the language the game had when it saved, the
    /// date in no language at all, so the date is looked for in both forms: a Russian autosave read
    /// "3 августа 2026 · 3 August 2026".
    /// </summary>
    public string ContinueLine()
    {
        if (ArchiveTitle is null && AutomaticTitle == true) return GeneratedCaption();
        var subject = ArchiveSubject ?? NationName;
        var name = ArchiveTitle ?? (!string.IsNullOrWhiteSpace(DisplayName)
            ? DisplayName : string.IsNullOrWhiteSpace(Slot) ? subject ?? "" : Slot);
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(name)) parts.Add(name);
        if (!string.IsNullOrWhiteSpace(subject) && !name.Contains(subject, StringComparison.OrdinalIgnoreCase))
            parts.Add(subject);
        var shown = DisplayDate;
        if (!string.IsNullOrWhiteSpace(GameDate) && !MentionsDate(name, shown))
            parts.Add(ArchiveDate);
        return string.Join(" · ", parts);
    }

    private bool MentionsDate(string name, string shown) =>
        name.Contains(GameDate, StringComparison.OrdinalIgnoreCase) || name.Contains(shown, StringComparison.OrdinalIgnoreCase) ||
        name.Contains(LegacyNameDate, StringComparison.OrdinalIgnoreCase);
}

public readonly record struct SaveLoadResult(Campaign Campaign, SaveMetadata Metadata, string Warning)
{
    public bool Success => Campaign is not null;
}

/// <summary>
/// Versioned and atomic campaign persistence. Saves contain simulation state only.
/// </summary>
public static partial class SaveSystem
{
    public const int FormatVersion = 2;
    public const string GameVersion = GameBuildInfo.Version;
    public const string MapDataVersion = "2024.11.09-a";
    public const string QuickSlot = "quicksave";
    public const string AutoSlot = "autosave";
    /// <summary>
    /// The autosave of a world nobody plays. Its own slot, or an evening of watching would write over the
    /// autosave of the country somebody does play.
    /// </summary>
    public const string ObserverAutoSlot = "autosave_observer";
    /// <summary>Written when a phone hides the game, so a game the system then ends is not a month lost.</summary>
    public const string SuspendSlot = "autosave_suspend";
    public const string Extension = ".dofsave";
    public const string PreviousExtension = ".dfsave";
    public const string LegacyExtension = ".bdfsave";
    public const string LegacyJsonExtension = ".bdfsave.json";

    private const int DefaultIoBufferBytes = 64 * 1024;
    private const int ScanIoBufferBytes = 16 * 1024;
    private const int CompactRowInitialBytes = 512;
    private const int MaxHeaderScanBytes = 4 * 1024 * 1024;
    private const int MaxEmbeddedMetadataBytes = 512 * 1024;
    private const byte GzipMagic0 = 0x1f;
    private const byte GzipMagic1 = 0x8b;
    private const int DefconFallback = 5;
    private const int InvalidDaySentinel = -100000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new SaveRowStrings.Converter() },
        IncludeFields = true,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        DefaultBufferSize = DefaultIoBufferBytes,
        PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver
        {
            Modifiers = { SaveDefaults.Modify }
        }
    };

    private static readonly JsonSerializerOptions MetadataOptions = new(JsonOptions) { WriteIndented = true };

    private static readonly JsonSerializerOptions ScenarioOptions = new(JsonOptions)
    {
        WriteIndented = true,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
    };

    private static readonly JsonSerializerOptions TextOptions = CreateTextOptions();

    private static JsonSerializerOptions CreateTextOptions()
    {
        var options = new JsonSerializerOptions(JsonOptions) { WriteIndented = true };
        options.Converters.Add(new CompactArrayConverter<ushort>());
        options.Converters.Add(new CompactArrayConverter<float>());
        options.Converters.Add(new CompactArrayConverter<int>());
        options.Converters.Add(new CompactRowConverter<PopulationGroup>());
        options.Converters.Add(new CompactRowConverter<PublicImage>());
        options.Converters.Add(new CompactRowConverter<MarketQuote>());
        options.Converters.Add(new CompactRowConverter<OpinionReason>());
        options.Converters.Add(new CompactRowConverter<ChronicleEntry>());
        options.Converters.Add(new CompactRowConverter<DiplomaticRelation>());
        options.Converters.Add(new CompactRowConverter<TradeRoute>());
        return options;
    }

    private sealed class CompactRowConverter<T> : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            JsonSerializer.Deserialize<T>(ref reader, JsonOptions);

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            using var rowBuffer = new ArrayPoolBufferWriter<byte>(CompactRowInitialBytes);
            using (var rowWriter = new Utf8JsonWriter(rowBuffer))
                JsonSerializer.Serialize(rowWriter, value, JsonOptions);
            writer.WriteRawValue(rowBuffer.WrittenSpan, skipInputValidation: true);
        }
    }

    private sealed class CompactArrayConverter<T> : JsonConverter<T[]>
    {
        public override T[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            JsonSerializer.Deserialize<T[]>(ref reader, JsonOptions);

        public override void Write(Utf8JsonWriter writer, T[] value, JsonSerializerOptions options)
        {
            var hint = value is null ? 64 : Math.Max(CompactRowInitialBytes, value.Length * 4);
            using var rowBuffer = new ArrayPoolBufferWriter<byte>(hint);
            using (var rowWriter = new Utf8JsonWriter(rowBuffer))
                JsonSerializer.Serialize(rowWriter, value, JsonOptions);
            writer.WriteRawValue(rowBuffer.WrittenSpan, skipInputValidation: true);
        }
    }


    public static SaveMetadata Save(string root, string slot, Campaign campaign, string modFingerprint,
        string displayName = "", bool autosave = false) =>
        Prepare(root, slot, campaign, modFingerprint, displayName, autosave).Commit();

    public static PreparedSave Prepare(string root, string slot, Campaign campaign, string modFingerprint,
        string displayName = "", bool autosave = false) =>
        Prepare(root, slot, campaign, modFingerprint, displayName, autosave, watchingWorld: false);

    internal static PreparedSave Prepare(string root, string slot, Campaign campaign, string modFingerprint,
        string displayName, bool autosave, bool watchingWorld)
    {
        // An observer world may have no player, but it still has a campaign.
        if (campaign is null) throw new InvalidOperationException("No active campaign to save.");
        var target = new SaveTarget(root, SafeSlot(slot), displayName, autosave, watchingWorld);
        bool write = campaign.DeferMainThreadNotifications && !campaign.AccessGate.IsWriterHeldByCurrentThread;
        if (write) campaign.AccessGate.EnterWrite();
        try { return PrepareCore(target, campaign, modFingerprint); }
        finally { if (write) campaign.AccessGate.ExitWrite(); }
    }

    private readonly record struct SaveTarget(string Root, string Slot, string Title, bool Autosave, bool WatchingWorld);

    private static PreparedSave PrepareCore(SaveTarget target, Campaign campaign, string modFingerprint)
    {
        campaign.FinishStep();
        using var timing = SimProfiler.Measure("save.prepare");
        DiagnosticLogs.Write("system", $"SAVE_BEGIN slot={target.Slot} autosave={target.Autosave} day={campaign.ElapsedDays}");
        if (campaign is not { ProvinceMap: not null, ProvinceController: not null, ProvinceOccupation: not null })
            throw new InvalidOperationException("The tactical map is still being prepared; try saving again in a moment.");
        var text = campaign.Defines.SaveTextFormat;
        foreach (var n in campaign.Nations) TacticalDoctrines.EnsureShelves(n);

        CampaignSave payload;
        using (SimProfiler.Measure("  save:capture"))
            payload = CampaignSave.Capture(campaign, modFingerprint, includeRelations: campaign.Defines.SaveDeepIntegrity);

        ValidatePreparedIntegrity(target.Root, campaign, payload);
        payload.EmbeddedMetadata = BuildSaveMetadata(target, campaign, payload.ProvinceCount, modFingerprint);
        var history = ExtractAndValidateHistory(target.Root, campaign, payload);

        using (SimProfiler.Measure("  save:snapshot"))
        {
            payload.OmitStatePopulationGroupsInGraph = !text;
            payload.Isolate(campaign);
        }
        return new PreparedSave(target.Root, payload, history, text, campaign.Defines.SaveCompressionThorough);
    }

    private static void ValidatePreparedIntegrity(string root, Campaign campaign, CampaignSave payload)
    {
        var issues = new List<string>();
        string live;
        using (SimProfiler.Measure("  save:live"))
            live = NumericIntegrity.FirstLiveIssue(campaign);
        if (!string.IsNullOrEmpty(live)) issues.Add(live);
        if (campaign.Defines.SaveDeepIntegrity)
            using (SimProfiler.Measure("  save:integrity"))
                foreach (var issue in NumericIntegrity.Inspect(payload))
                    if (!issues.Contains(issue)) issues.Add(issue);
        if (campaign.SimulationFault.Length > 0) issues.Insert(0, campaign.SimulationFault);
        if (issues.Count == 0) return;

        campaign.IsPaused = true;
        payload.EnsureRelationsCaptured(campaign);
        var diagnostic = TryWriteDiagnostic(root, payload, issues);
        throw new CampaignIntegrityException(string.Join("; ", issues), diagnostic);
    }

    private static SaveMetadata BuildSaveMetadata(
        SaveTarget target,
        Campaign campaign,
        int provinceCount,
        string modFingerprint)
    {
        var player = target.WatchingWorld ? null : campaign.Player;
        var automatic = string.IsNullOrWhiteSpace(target.Title) &&
            (target.Slot is AutoSlot or ObserverAutoSlot or QuickSlot or SuspendSlot ||
                target.Slot.StartsWith("campaign_", StringComparison.Ordinal));
        return new SaveMetadata
        {
            Slot = target.Slot,
            DisplayName = automatic ? SaveMetadata.Suggest(campaign, target.WatchingWorld, forHeader: true)
                : string.IsNullOrWhiteSpace(target.Title) ? SlotTitle(target.Slot) : target.Title.Trim(),
            AutomaticTitle = automatic,
            NationTag = player?.Tag ?? "",
            NationName = player?.DisplayName ?? Loc.Get("obs.ui.save.world_name"),
            Observer = campaign.ObserverMode || target.WatchingWorld,
            GameDate = campaign.Date.ToString(),
            GameHour = campaign.Date.Hour,
            ElapsedDays = campaign.ElapsedDays,
            Seed = campaign.Seed,
            SavedUtc = DateTime.UtcNow,
            MapDataVersion = MapDataVersion,
            MapId = MapCatalog.MapIdForProvinceCount(
                string.IsNullOrWhiteSpace(campaign.MapId) ? MapCatalog.StandardId : campaign.MapId, campaign.ProvinceMap?.ProvinceCount ?? 0),
            ProvinceCount = provinceCount,
            ModFingerprint = modFingerprint ?? "",
            IsAutosave = target.Autosave
        };
    }

    private static Dictionary<int, List<NationHistorySample>> ExtractAndValidateHistory(
        string root, Campaign campaign, CampaignSave payload)
    {
        var history = payload.History;
        if (history is not null && history.Values.Any(InvalidSeries))
        {
            campaign.IsPaused = true;
            payload.EnsureRelationsCaptured(campaign);
            throw IntegrityFailure(root, payload, "History contains a non-finite number.");
        }
        // The detached table is written separately. Keep it attached on error so
        // a diagnostic can point to the exact country, sample and damaged field.
        payload.History = new();
        return history;

        static bool InvalidSeries(List<NationHistorySample> rows) =>
            rows is not null && !rows.TrueForAll(NationHistorySampleConverter.AllFinite);
    }

    private static CampaignIntegrityException IntegrityFailure(string root, CampaignSave payload, string fallback)
    {
        var issues = NumericIntegrity.Inspect(payload).Distinct(StringComparer.Ordinal).ToList();
        var diagnostic = TryWriteDiagnostic(root, payload, issues);
        return new CampaignIntegrityException(issues.Count == 0 ? fallback : string.Join("; ", issues), diagnostic);
    }

    /// <summary>A diagnostic snapshot back as a campaign - for a bench, never for play.</summary>
    public static Campaign ReadDiagnosticSnapshot(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var body = document.RootElement.GetProperty("Campaign");
        if (body.TryGetProperty("StringTable", out var table) && table.ValueKind == JsonValueKind.Array)
            SaveStringTable.Use(table.EnumerateArray().Select(entry => StringPool.Shared.GetOrAdd(entry.GetString() ?? "")).ToArray());
        var options = new JsonSerializerOptions(JsonOptions)
        { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
        var payload = body.Deserialize<CampaignSave>(options);
        return payload?.Restore();
    }

    public static string WriteDiagnosticSnapshot(string root, Campaign campaign, string issue, Exception failure = null)
    {
        if (campaign?.ProvinceMap is null) return "";
        try
        {
            return TryWriteDiagnostic(root, CampaignSave.Capture(campaign, ""), new List<string> { issue }, failure);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            DiagnosticLogs.Write("errors", "CAMPAIGN_DIAGNOSTIC_CAPTURE_FAILED " + exception);
            return "";
        }
    }

    private static string TryWriteDiagnostic(string root, CampaignSave payload, List<string> issues, Exception failure = null)
    {
        try
        {
            if (payload?.StringTable is { Length: > 0 }) SaveStringTable.Use(payload.StringTable);
            var folder = Path.Combine(Path.GetFullPath(root), "diagnostics");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"campaign_{payload.ElapsedDays}_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.diagnostic.json");
            var options = new JsonSerializerOptions(JsonOptions)
            { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(stream, new
            {
                Kind = "diagnostic-only; not a playable save",
                SavedUtc = DateTime.UtcNow,
                Issues = issues,
                ExceptionType = failure?.GetType().FullName,
                StackTrace = failure?.StackTrace,
                ExceptionDetails = failure?.ToString(),
                Campaign = payload
            }, options);
            DiagnosticLogs.Write("errors", $"CAMPAIGN_DIAGNOSTIC path={path} issues={string.Join(';', issues)}");
            return path;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            DiagnosticLogs.Write("errors", "CAMPAIGN_DIAGNOSTIC_FAILED " + exception.Message);
            return "";
        }
    }

    private static ReadOnlySpan<byte> TextHistoryTailLf => "\"History\": {}\n}"u8;
    private static ReadOnlySpan<byte> TextHistoryTailCrLf => "\"History\": {}\r\n}"u8;

    /// <summary>A save that has been taken but not yet written. See <see cref="Prepare"/>.</summary>
    public sealed class PreparedSave
    {
        private readonly string _root;
        private readonly string _slot;
        private readonly CampaignSave _payload;
        private readonly Dictionary<int, List<NationHistorySample>> _history;
        private readonly bool _text;
        private readonly bool _thorough;

        internal PreparedSave(string root, CampaignSave payload,
            Dictionary<int, List<NationHistorySample>> history, bool text, bool thorough)
        {
            _root = root;
            Metadata = payload.EmbeddedMetadata;
            _slot = Metadata.Slot;
            _payload = payload;
            _history = history;
            _text = text;
            _thorough = thorough;
        }

        public SaveMetadata Metadata { get; }

        public SaveMetadata Commit()
        {
            Directory.CreateDirectory(_root);
            return _text ? CommitText() : CommitBinary();
        }

        private SaveMetadata CommitText()
        {
            var options = TextOptions;
            var interned = SaveStringTable.InternIds;
            SaveStringTable.Use(_payload.StringTable);
            SaveStringTable.InternIds = false;
            try
            {
                long jsonBytes = 0;
                AtomicWrite(DataPath(_root, _slot), file =>
                {
                    JsonSerializer.Serialize(file, _payload, options);
                    if (_history is not null && !TryWriteTextHistory(file))
                    {
                        // The history field is normally last. A different JSON contract can
                        // still write the same data with the regular serializer.
                        _payload.History = _history;
                        file.SetLength(0);
                        file.Position = 0;
                        JsonSerializer.Serialize(file, _payload, options);
                    }
                    jsonBytes = file.Position;
                });

                Metadata.Checksum = "";
                Metadata.CompressedBytes = jsonBytes;
                Metadata.FormatLabel = "JSON";
                RemoveLegacyVariants(_root, _slot);
                DiagnosticLogs.Write("system", $"SAVE_END slot={_slot} text=true bytes={jsonBytes} format={FormatVersion} map={MapDataVersion}");
                return Metadata;
            }
            catch (Exception exception) when (exception is ArgumentException or JsonException)
            {
                throw ThrowIntegrityFailure(exception);
            }
            finally
            {
                SaveStringTable.InternIds = interned;
            }
        }

        private bool TryWriteTextHistory(FileStream file)
        {
            var end = file.Position;
            if (end < TextHistoryTailLf.Length) return false;
            Span<byte> tail = stackalloc byte[TextHistoryTailCrLf.Length];
            tail = tail[..(int)Math.Min(tail.Length, end)];
            file.Position = end - tail.Length;
            file.ReadExactly(tail);
            var crlf = tail.EndsWith(TextHistoryTailCrLf);
            if (!crlf && !tail.EndsWith(TextHistoryTailLf)) return false;

            // Replace the empty object in-place, keeping the large ledger compact and the
            // surrounding save indented. The file is still the unpublished atomic-write temp.
            file.Position = end - (crlf ? "{}\r\n}"u8.Length : "{}\n}"u8.Length);
            JsonSerializer.Serialize(file, _history, JsonOptions);
            file.Write(crlf ? "\r\n}"u8 : "\n}"u8);
            return true;
        }

        private SaveMetadata CommitBinary()
        {
            try
            {
                long bytes = 0;
                var checksum = "";
                AtomicWrite(DataPath(_root, _slot), file =>
                    (bytes, checksum) = WriteBinary(file, _payload, _history, StorageCodec, StorageLevel(_thorough)));
                Metadata.Checksum = checksum;
                Metadata.CompressedBytes = bytes;
                Metadata.FormatLabel = "DOF3";
                RemoveLegacyVariants(_root, _slot);
                DiagnosticLogs.Write("system", $"SAVE_END slot={_slot} bytes={bytes} container=BDF3 codec={StorageCodec} " +
                                               $"level={StorageLevel(_thorough)} checksum={checksum[..Math.Min(16, checksum.Length)]} " +
                                               $"format={FormatVersion} map={MapDataVersion}");
                return Metadata;
            }
            catch (Exception exception) when (exception is ArgumentException or JsonException)
            {
                throw ThrowIntegrityFailure(exception);
            }
        }

        private static void RemoveLegacyVariants(string root, string slot)
        {
            Stale(PreviousDfPath(root, slot));
            Stale(PreviousDfPath(root, slot) + ".bak");
            Stale(LegacyBdfPath(root, slot));
            Stale(LegacyBdfPath(root, slot) + ".bak");
            Stale(LegacyTextPath(root, slot));
            Stale(MetaPath(root, slot));
        }

        private CampaignIntegrityException ThrowIntegrityFailure(Exception exception)
        {
            if (_history is not null) _payload.History = _history;
            return IntegrityFailure(_root, _payload, exception.Message);
        }

        private static void Stale(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception exception) { DiagnosticLogs.Write("errors", $"SAVE_STALE_REMOVE {path}: {exception.Message}"); }
        }
    }

    private static ReadOnlySpan<byte> StripUtf8Bom(ReadOnlySpan<byte> utf8) =>
        utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF ? utf8[3..] : utf8;

    internal static CompressionLevel StorageCompression(bool thorough) =>
        thorough ? CompressionLevel.SmallestSize : CompressionLevel.Fastest;

    internal const byte StorageCodec = SaveContainer.BrotliCodec;
    internal static int StorageLevel(bool thorough) => thorough ? 11 : 1;

    internal static (long Bytes, string Checksum) WriteBinary(Stream file, CampaignSave payload,
        Dictionary<int, List<NationHistorySample>> history, byte codec, int level)
    {
        var interned = SaveStringTable.InternIds;
        var own = payload.History;
        history ??= own;
        payload.History = new Dictionary<int, List<NationHistorySample>>();
        SaveStringTable.Use(payload.StringTable);
        var prevSuppress = ScenarioState.SuppressPopulationGroupsJson;
        if (payload.PopulationSoaSnapshot is not null) ScenarioState.SuppressPopulationGroupsJson = true;
        try
        {
            return SaveContainer.Write(file, graph => JsonSerializer.Serialize(graph, payload, JsonOptions),
                history, payload.PopulationSoaSnapshot, codec, level, FormatVersion);
        }
        finally
        {
            ScenarioState.SuppressPopulationGroupsJson = prevSuppress;
            payload.History = own;
            SaveStringTable.InternIds = interned;
        }
    }

    internal static CampaignSave ReadBinary(Stream file, bool reserveHistory = false)
    {
        var start = file.Position;
        var header = SaveContainer.ReadHeader(file);
        using (var scan = SaveContainer.OpenGraph(file, header, leaveOpen: true))
            SaveStringTable.Use(SaveStringTableScanner.Read(scan));
        file.Position = start;
        var (payload, history, population) = SaveContainer.ReadWithPopulation(file, header,
            graph => JsonSerializer.Deserialize<CampaignSave>(graph, JsonOptions), reserveHistory);
        payload.History = history;
        payload.PopulationSoaSnapshot = population;
        return payload;
    }

    private static SaveMetadata ReadMetadata(string root, string slot)
    {
        var path = MetaPath(root, slot);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<SaveMetadata>(File.ReadAllText(path), MetadataOptions); }
        catch { return null; }
    }

    private static void AtomicWrite(string target, Action<FileStream> writeTo)
    {
        var temporary = target + ".tmp";
        try
        {
            using var file = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None, DefaultIoBufferBytes);
            writeTo(file);
            file.Flush(true);
        }
        catch
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        if (File.Exists(target)) File.Replace(temporary, target, target + ".bak");
        else File.Move(temporary, target);
    }

    private static string SafeSlot(string slot)
    {
        var safe = new string((slot ?? "").AsValueEnumerable()
            .Where(static character => char.IsLetterOrDigit(character) || character is '_' or '-')
            .ToArray());
        if (string.IsNullOrWhiteSpace(safe)) throw new ArgumentException("Save slot has no valid characters.", nameof(slot));
        return safe.ToLowerInvariant();
    }

    private static string DataPath(string root, string slot) => Path.Combine(root, slot + Extension);
    private static string PreviousDfPath(string root, string slot) => Path.Combine(root, slot + PreviousExtension);
    private static string LegacyBdfPath(string root, string slot) => Path.Combine(root, slot + LegacyExtension);
    private static string LegacyTextPath(string root, string slot) => Path.Combine(root, slot + LegacyJsonExtension);

    private static string MetaPath(string root, string slot) => Path.Combine(root, slot + ".meta.json");
    private static string SlotTitle(string slot) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(slot.Replace('_', ' '));

    // Base-world saves inherit the installed defines, not the package's
    // scenario patch. Keep only the service inputs that affect the fingerprint.
    internal readonly record struct ServiceRules(
        float ReferenceWorkingShare, float FitShare, float LocalLevyWorkingLimit,
        float MajorCeiling, float TotalCeiling, float MajorIntake,
        float GrowthPerYear, float TotalWarMobilisation, float MobilisationMultiplier)
    {
        private static readonly ServiceRules Defaults = From(new Defines());

        internal static ServiceRules? Overrides(Campaign campaign)
        {
            // Console pins and the current era are transient, as in non-base saves.
            var rules = From(DefinesLayers.ForSave(campaign));
            return rules == Defaults ? null : rules;
        }

        private static ServiceRules From(Defines d) => new(
            d.ServiceReferenceWorkingShare, d.ServiceFitShare, d.ServiceLocalLevyWorkingLimit,
            d.ServiceMajorCeiling, d.ServiceTotalCeiling, d.ServiceMajorIntake,
            d.ManpowerGrowthPerYear, d.TotalWarMobilisation, d.MobilisationMultiplier);

        internal void Restore(Defines d)
        {
            d.ServiceReferenceWorkingShare = ReferenceWorkingShare;
            d.ServiceFitShare = FitShare;
            d.ServiceLocalLevyWorkingLimit = LocalLevyWorkingLimit;
            d.ServiceMajorCeiling = MajorCeiling;
            d.ServiceTotalCeiling = TotalCeiling;
            d.ServiceMajorIntake = MajorIntake;
            d.ManpowerGrowthPerYear = GrowthPerYear;
            d.TotalWarMobilisation = TotalWarMobilisation;
            d.MobilisationMultiplier = MobilisationMultiplier;
        }
    }

    internal sealed partial class CampaignSave
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        [JsonPropertyOrder(-30)]
        public SaveMetadata EmbeddedMetadata;
        public int FormatVersion = SaveSystem.FormatVersion;
        public string GameVersion = SaveSystem.GameVersion;
        public string MapDataVersion = SaveSystem.MapDataVersion;
        public string ModFingerprint = "";
        public int ProvinceCount;
        public int Seed;
        public bool ProductionUnitsSaved;
        // An absent marker preserves the production units in which an existing economy was priced.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool HouseholdStaffingEnabled;
        public bool RegionalJobsSaved;
        public bool PrestigeSaved;
        // A missing entry in a current ledger means no protection. This marker
        // also distinguishes a legitimately empty ledger from pre-feature saves.
        public bool ReintegrationRecoverySaved;
        public string ScenarioId = "2024";
        /// <summary>The history folder of a world that is not 2024's (Campaign.HistoryFolder); absent for 2024.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string HistoryFolder;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string InheritedIdentity;
        /// <summary>A scenario that brought its own world (Campaign.OwnWorld) and the base rules it takes.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool OwnWorld;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> ScenarioFlags;
        public string MapId = "";
        public string SkinOverlay = "";
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CalendarProfile Calendar;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ScenarioMetadata ScenarioMeta;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> RestrictedFeatures;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<GrandProjectInstance> GrandProjects;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int NextGrandProjectId;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<WorldSituationInstance> WorldSituations;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int NextSituationId;
        [JsonPropertyOrder(-20)]
        public string[] StringTable = Array.Empty<string>();
        public Defines ScenarioRules;
        public Dictionary<string, bool> FeatureDefaults;
        public Dictionary<string, string> FeatureUnlocks;
        public Dictionary<string, string> FeatureCommands;
        public Dictionary<string, string> FeatureScreens;
        public Dictionary<string, string> FeatureSystems;
        public Dictionary<string, string> FeatureDefines;
        public Dictionary<string, bool> FeatureOverrides = new();
        public Dictionary<string, int[]> ScenarioTerritories = new();
        public GameDate Date;
        public int ElapsedDays;
        public bool ObserverMode;
        public string Curse;
        public int CurseDay = -1;
        public int CurseDrowned;
        /// <summary>What code mods keep in the world (ModCampaignState); absent when empty, so a world without them saves as before.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, Dictionary<string, string>> ModState;
        /// <summary>Chapters of event chains still to come (EventChains); absent when there are none.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ScheduledCampaignEvent> ScheduledEvents;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public EraNormsSaveData EraNorms;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Eras.EraClock? HistoricalEra;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public EraPassage[] EraJournal;
        // Absent from all earlier saves, which retain their historical deadline.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool FreeEraProgression;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CharacterPoolSaveData CharacterPool;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<int, PoliticalRoster> PoliticalRosters;
        // The base 2024 scenario reloads current defines instead of storing
        // ScenarioRules. Missing on pre-exchange careers and when disabled.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? JobsExampleLifetimeDays;
        // Keep the purchasing rule from the campaign's start. An old base
        // world has no marker, even if the installed game now opts in.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? ExportMinesActive;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? SecondaryIndustryActive;
        // Base-world saves do not carry ScenarioRules. Missing means legacy, even
        // when the installed 2024 manifest now enables the new service rules.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? ServicePoolActive;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ServiceRules? ServicePoolRules;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? AcceptanceMemoryYears;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<SchemaOverrideRecord> SchemaOverrides;
        public bool NoHumanAuthority;
        public Dictionary<string, string> Settings = new();
        public bool IsPaused;
        public uint RandomState;
        public int PlayerId;
        public int ActiveSeat;
        public int NextBattleId;
        public int MapRevision;
        public bool InitialDeploymentCompleted;
        public List<int> HumanSeats = new();
        public List<Nation> Nations = new();
        public List<ScenarioState> States = new();
        [JsonIgnore, NonSerialized] internal PopulationSoA PopulationSoaSnapshot;
        [JsonIgnore, NonSerialized] internal bool OmitStatePopulationGroupsInGraph;
        public List<Army> Armies = new();
        public List<RecruitmentOrder> Recruitment = new();
        public int NextRecruitmentId = 1;
        public List<SupportFormation> SupportFormations = new();
        public List<SupportOrder> SupportOrders = new();
        public int NextSupportId = 1;
        public List<ArmyGroup> ArmyGroups = new();
        public int NextArmyGroupId;
        public List<Fleet> Fleets = new();
        public List<StrategicWar> Wars = new();
        public CivilWarBudgetState CivilWarBudget;
        public List<Sponsorship> Sponsorships = new();
        public List<InternationalOrganization> Organizations = new();
        public List<DealOffer> DealOffers = new();
        public int NextDealOfferId = 1;
        public List<UltimatumPaper> UltimatumPapers = new();
        public int NextUltimatumId = 1;
        public List<LandArrangement> LandArrangements = new();
        public int NextLandArrangementId = 1;
        public List<SeaLiftOrder> SeaLifts = new();
        public List<LeaseOffer> LeaseOffers = new();
        public int NextLeaseOfferId = 1;
        public float WorldLeverage = -1f;
        public int LastFinancialCrisisDay = InvalidDaySentinel;
        public int LastTacticalDoctrineDay = -1;
        public int LastTacticalCourseDay = -1;
        public int LastStrategicDoctrineDay = -1;
        public int DefconLevel = DefconFallback;
        public int DefconDaysInStage;
        public int DefconPeakLevel = DefconFallback;
        public List<ForeignAssistanceRequest> AssistanceRequests = new();
        public List<ForeignAssistanceCooldown> AssistanceCooldowns = new();
        public int NextAssistanceRequestId = 1;
        public int AssistanceLastTickDay = -1;
        public List<ArmsShipmentRequest> ArmsShipmentRequests = new();
        public List<ArmsShipmentCooldown> ArmsShipmentCooldowns = new();
        public int NextArmsShipmentRequestId = 1;
        // Absent from saves written before 0.10: the lists come back empty, as they did then.
        public List<WarInterventionRequest> InterventionRequests = new();
        public List<WarInterventionCooldown> InterventionCooldowns = new();
        public int NextInterventionRequestId = 1;
        public Dictionary<int, List<int>> Homelands = new();
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int HomelandChanges;
        public List<int> Fallen = new();
        public int NextOrganizationId = 1;
        public int NextSponsorshipId = 1;
        public List<Coalition> Coalitions = new();
        public List<DrawnFrontLine> FrontLines = new();
        public Dictionary<string, int> GoodIds = new();
        public Dictionary<string, int> BuildingIds = new();
        public int NextFrontLineId;
        public List<LandBattle> Battles = new();
        public List<ConstructionProject> Construction = new();
        public List<PendingCampaignEvent> PendingEvents = new();
        public List<ChronicleEntry> Chronicle = new();
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<long, SuccessionBrief> ChronicleHandovers;
        // Local presentation only, like the era journal. No simulation input or
        // fingerprint dependency. A v2 reader may omit this table entirely.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DecisionNote[] DeferredDecisions;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Controls.BatchJournal NetworkBatches;
        /// <summary>The chronicle's chapters (ChronicleChapters). Absent in a save from before them.</summary>
        public ChapterBookSave Chapters;
        /// <summary>The political map through the years (MapTimeline.Export). Absent in a save from before it.</summary>
        public byte[] MapTimeline;
        public Dictionary<long, DiplomaticRelation> Relations = new(PairKeyComparer.Instance);
        public int[] ActiveVacancies;
        public int[] DormantVacancies;
        public int TradeRoutesDay = -1;
        public List<TradeRoute> TradeRoutes = new();
        [JsonPropertyOrder(1)]
        public Dictionary<int, List<NationHistorySample>> History = new();
        public HashSet<int> DestroyedProvinces = new();
        public HashSet<long> CrossoverScars = new();
        public List<CrossoverWork> CrossoverWorks = new();
        public List<CrossoverImpact> CrossoverImpacts = new();
        public ushort[] ProvinceController = Array.Empty<ushort>();
        public float[] ProvinceOccupation = Array.Empty<float>();
        public ushort[] ProvinceOwner = Array.Empty<ushort>();
        public ushort[] ProvinceState = Array.Empty<ushort>();
        /// <summary>The ideology ids every country's popularity is written in (PartyPolitics). Absent in a save from before the parties.</summary>
        public string[] PartyIdeologyOrder;
        /// <summary>The version of the sway data (ForeignSway); 0 in a save from before step 9 of the influence design, which the load fills.</summary>
        public int SwayVersion;
        /// <summary>The ids of the kinds of sway programme in the order of their bits (ForeignSway, step 10); absent in a save from before.</summary>
        public string[] SwayProgrammeOrder;

        private static Dictionary<long, DiplomaticRelation> AllRelations(Campaign campaign)
        {
            var all = new Dictionary<long, DiplomaticRelation>(
                campaign.Relations.Count + campaign.DormantRelations.Count, PairKeyComparer.Instance);
            foreach (var entry in campaign.Relations) all[entry.Key] = entry.Value;
            foreach (var entry in campaign.DormantRelations) all[entry.Key] = entry.Value;
            return all;
        }

        private static bool HasNoHumanNation(List<Nation> nations)
        {
            for (var i = 0; i < nations.Count; i++)
                if (nations[i].IsHuman) return false;
            return true;
        }

        private static List<T> CopyList<T>(List<T> source, Func<T, T> copy)
        {
            var result = new List<T>(source.Count);
            for (var i = 0; i < source.Count; i++) result.Add(copy(source[i]));
            return result;
        }

        private static Dictionary<int, List<int>> CopyHomelands(Dictionary<int, List<int>> source)
        {
            var result = new Dictionary<int, List<int>>(source.Count);
            foreach (var pair in source) result.Add(pair.Key, new List<int>(pair.Value));
            return result;
        }

        private static List<int> SortedFallen(HashSet<int> source)
        {
            var result = new List<int>(source);
            result.Sort();
            return result;
        }

        private static List<TradeRoute> CopyTradeRoutes(List<TradeRoute> source)
        {
            var result = new List<TradeRoute>(source.Count);
            for (var i = 0; i < source.Count; i++)
            {
                var route = source[i];
                result.Add(new TradeRoute
                {
                    SellerId = route.SellerId, BuyerId = route.BuyerId,
                    Commodity = route.Commodity, Volume = route.Volume, Value = route.Value
                });
            }
            return result;
        }

        private static List<CrossoverWork> CopyCrossoverWorks(List<CrossoverWork> source)
        {
            var result = new List<CrossoverWork>(source.Count);
            for (var i = 0; i < source.Count; i++) result.Add(source[i].Copy());
            return result;
        }

        private bool NeedsRelations(Campaign campaign) => Relations.Count == 0 && campaign is not null &&
            campaign.Relations.Count + campaign.DormantRelations.Count > 0;

        internal void EnsureRelationsCaptured(Campaign campaign)
        {
            if (NeedsRelations(campaign)) Relations = AllRelations(campaign);
        }

        internal void Isolate() => Isolate(null);

        internal void Isolate(Campaign sourceCampaign)
        {
            var visited = SaveSnapshotCloner.RentVisited();
            void IsolateRows<T>(List<T> rows) => SaveSnapshotCloner.IsolateListElements(rows, visited);
            try
            {
                if (ScenarioRules is not null)
                    ScenarioRules = (Defines)SaveSnapshotCloner.CloneObject(ScenarioRules, visited);
                SaveSnapshotCloner.IsolateDictionaryValues(ScenarioTerritories, visited);
                IsolateRows(Nations);
                IsolateRows(States);
                DetachStatePopulations();
                IsolateRows(Armies);
                IsolateRows(Recruitment);
                IsolateRows(SupportFormations);
                IsolateRows(SupportOrders);
                IsolateRows(ArmyGroups);
                IsolateRows(Fleets);
                IsolateRows(Wars);
                if (CivilWarBudget is not null)
                    CivilWarBudget = (CivilWarBudgetState)SaveSnapshotCloner.CloneObject(CivilWarBudget, visited);
                IsolateRows(Sponsorships);
                IsolateRows(Organizations);
                IsolateRows(DealOffers);
                IsolateRows(UltimatumPapers);
                IsolateRows(LandArrangements);
                IsolateRows(SeaLifts);
                IsolateRows(LeaseOffers);
                IsolateRows(AssistanceRequests);
                IsolateRows(AssistanceCooldowns);
                IsolateRows(ArmsShipmentRequests);
                IsolateRows(ArmsShipmentCooldowns);
                IsolateRows(InterventionRequests);
                IsolateRows(InterventionCooldowns);
                IsolateRows(Coalitions);
                IsolateRows(FrontLines);
                IsolateRows(Battles);
                IsolateRows(Construction);
                IsolateRows(PendingEvents);
                IsolateRows(Chronicle);
                IsolateRelations(sourceCampaign, visited);
                IsolateRows(CrossoverWorks);
                IsolateRows(CrossoverImpacts);
                IsolateRows(GrandProjects);
                IsolateRows(WorldSituations);
            }
            finally
            {
                SaveSnapshotCloner.ReturnVisited(visited);
            }
        }

        private void DetachStatePopulations()
        {
            if (!OmitStatePopulationGroupsInGraph && PopulationSoaSnapshot is null) return;
            foreach (var state in States)
            {
                if (OmitStatePopulationGroupsInGraph) state.DetachPopulationForBinaryWrite();
                else state.DetachPopulationWithList(PopulationSoaSnapshot.MaterializeStateList(state.MapIndex));
            }
        }

        private void IsolateRelations(Campaign sourceCampaign, Dictionary<object, object> visited)
        {
            if (NeedsRelations(sourceCampaign))
            {
                var cloned = new Dictionary<long, DiplomaticRelation>(
                    sourceCampaign.Relations.Count + sourceCampaign.DormantRelations.Count, PairKeyComparer.Instance);
                SaveSnapshotCloner.CopyClonedDictionaryValues(sourceCampaign.Relations, cloned, visited);
                SaveSnapshotCloner.CopyClonedDictionaryValues(sourceCampaign.DormantRelations, cloned, visited);
                Relations = cloned;
                return;
            }
            Relations = SaveSnapshotCloner.CloneDictionaryValues(Relations, visited);
        }

        public Campaign Restore() => Restore(declarePeoples: true);

        // Only a private disk read can give its tables away. Benchmarks and snapshots
        // may restore the same payload again, so their normal Restore keeps copying.
        internal Campaign RestoreDiskPayload() =>
            Restore(declarePeoples: true, restoreScenarioLayer: true, explainOpinions: false, takeTables: true);

        internal Campaign Restore(bool declarePeoples, bool restoreScenarioLayer = false, bool explainOpinions = true) =>
            Restore(declarePeoples, restoreScenarioLayer, explainOpinions, takeTables: false);

        private Campaign Restore(bool declarePeoples, bool restoreScenarioLayer, bool explainOpinions, bool takeTables)
        {
            MigrateGazaEmpire();
            var campaign = CreateRestoredShell(restoreScenarioLayer, takeTables ? PopulationSoaSnapshot : null);
            RestoreFeatureSettings(campaign);
            RestoreEntityCollections(campaign);
            RestoreDiplomacyAndHistory(campaign, takeTables);
            NormalizeAfterRestore(campaign, declarePeoples, explainOpinions);
            // The era layer of the defines is not in the save: it is worked out again from the restored era state.
            DefinesLayers.AfterLoad(campaign);
            // RestoreSave also rebuilds host and partner bonuses. It needs the
            // saved territory, diplomacy and campaign settings before day one.
            if (GrandProjects is not null || NextGrandProjectId > 0)
                global::DealOrForce.Simulation.GrandProjects.RestoreSave(campaign, GrandProjects ?? new List<GrandProjectInstance>(), Math.Max(1, NextGrandProjectId));
            return campaign;
        }

        // The first 1854 preview reused the contemporary GZA tag. Re-key the
        // original polity and the province lookup together, before building indexes.
        // Foreign scenarios and saves where a mod already owns GZE keep their tags.
        private void MigrateGazaEmpire()
        {
            if (ScenarioId != "1854" || HistoryFolder != "1854") return;
            if (Nations is null || ScenarioTerritories is null) return;
            if (GazaEmpireTagInUse()) return;
            var empire = Nations.Find(n => n.Tag == "GZA" && n.Name == "Gaza Empire");
            if (empire is null) return;
            empire.Tag = "GZE";
            if (string.Equals(empire.Iso, "GZA", StringComparison.OrdinalIgnoreCase)) empire.Iso = "GZE";
            if (ScenarioTerritories.Remove("GZA", out var provinces)) ScenarioTerritories.Add("GZE", provinces);
        }

        private bool GazaEmpireTagInUse()
        {
            static bool Matches(string tag) => string.Equals(tag, "GZE", StringComparison.OrdinalIgnoreCase);
            return ScenarioTerritories.Keys.Any(Matches) || Nations.Any(n => Matches(n.Tag) || Matches(n.Iso));
        }

        private Campaign CreateRestoredShell(bool restoreScenarioLayer, PopulationSoA loadedPopulation)
        {
            var campaign = new Campaign(Seed, ScenarioRules, loadedPopulation)
            {
                HouseholdStaffingEnabled = HouseholdStaffingEnabled,
                ScenarioId = ScenarioId,
                HistoryFolder = string.IsNullOrWhiteSpace(HistoryFolder) ? ScenarioHistory.BaseFolder : HistoryFolder,
                InheritedIdentity = InheritedIdentity,
                OwnWorld = OwnWorld,
                ScenarioFlags = ScenarioFlags is null ? null : new HashSet<string>(ScenarioFlags, StringComparer.OrdinalIgnoreCase),
                MapId = MapCatalog.ResolveSaveMapId(MapId, ProvinceCount, MapCatalog.ActiveMapId),
                SkinOverlay = SkinOverlay ?? "",
                Calendar = Calendar is { IsDefault: false } ? Calendar.Clone() : null,
                ScenarioMeta = ScenarioMeta is { IsEmpty: false } ? ScenarioMeta.Clone() : null,
                RestrictedFeatures = RestrictedFeatures is { Count: > 0 }
                    ? new HashSet<string>(RestrictedFeatures, StringComparer.OrdinalIgnoreCase)
                    : null,
                ScenarioTerritories = new Dictionary<string, int[]>(ScenarioTerritories, StringComparer.OrdinalIgnoreCase)
            };
            // The history this world reads from now on (its rulers, factions, armies): its own, not
            // whichever world this process built last.
            ScenarioHistory.Use(campaign, restoreScenarioLayer);
            if (WorldSituations is not null || NextSituationId > 0)
                global::DealOrForce.Simulation.WorldSituations.RestoreSave(campaign, WorldSituations ?? new List<WorldSituationInstance>(), Math.Max(1, NextSituationId));
            return campaign;
        }

        private void RestoreFeatureSettings(Campaign campaign)
        {
            static Dictionary<string, T> Saved<T>(Dictionary<string, T> data, Dictionary<string, T> fallback) =>
                data is null ? fallback : new(data, StringComparer.OrdinalIgnoreCase);

            var rules = campaign.Defines;
            rules.Features = Saved(FeatureDefaults, rules.Features);
            rules.FeatureUnlocks = Saved(FeatureUnlocks, rules.FeatureUnlocks);
            rules.FeatureCommands = Saved(FeatureCommands, rules.FeatureCommands);
            rules.FeatureScreens = Saved(FeatureScreens, rules.FeatureScreens);
            rules.FeatureSystems = Saved(FeatureSystems, rules.FeatureSystems);
            rules.FeatureDefines = Saved(FeatureDefines, rules.FeatureDefines);
            if (FeatureOverrides is not null)
                foreach (var (id, enabled) in FeatureOverrides)
                    if (MechanicFeatures.ValidId(id)) campaign.FeatureOverrides[id] = enabled;
            MechanicFeatures.SyncDefines(campaign);
        }

        private void RestoreEntityCollections(Campaign campaign)
        {
            Replace(campaign.Nations, Nations);
            Replace(campaign.States, States);
            RestorePopulation(campaign);

            RestoreFormations(campaign);
            RestoreTreatyCollections(campaign);
            Replace(campaign.Coalitions, Coalitions);
            Replace(campaign.FrontLines, FrontLines);
            campaign.NextFrontLineId = NextId(NextFrontLineId, campaign.FrontLines, static f => f.Id, first: 0);
            Replace(campaign.Battles, Battles);
            Replace(campaign.Construction, Construction);
            campaign.Construction.Touch();
            Replace(campaign.PendingEvents, PendingEvents);
        }

        private void RestorePopulation(Campaign campaign)
        {
            if (PopulationSoaSnapshot is null)
                campaign.Population.BindAndImportFromStates(campaign.States);
            else if (ReferenceEquals(campaign.Population, PopulationSoaSnapshot))
            {
                PopulationSoaSnapshot = null;
                campaign.Population.RebuildStateIndexFromContiguousOrUnsortedRows(campaign.States);
            }
            else
                campaign.Population.AdoptFrom(PopulationSoaSnapshot, campaign.States);
        }

        private void RestoreFormations(Campaign campaign)
        {
            Replace(campaign.Armies, Armies);
            Replace(campaign.Recruitment, Recruitment);
            campaign.NextRecruitmentId = NextId(NextRecruitmentId, campaign.Recruitment, static r => r.Id);
            Replace(campaign.SupportFormations, SupportFormations);
            Replace(campaign.SupportOrders, SupportOrders);
            // Support units and their orders share a numbering sequence.
            var afterUnits = NextId(NextSupportId, campaign.SupportFormations, static f => f.Id);
            campaign.NextSupportId = NextId(afterUnits, campaign.SupportOrders, static o => o.Id);
            Replace(campaign.ArmyGroups, ArmyGroups);
            campaign.NextArmyGroupId = Math.Max(0, NextArmyGroupId);
            Replace(campaign.Fleets, Fleets);
        }

        private void RestoreTreatyCollections(Campaign campaign)
        {
            Replace(campaign.Wars, Wars);
            Replace(campaign.Sponsorships, Sponsorships);
            Replace(campaign.Organizations, Organizations);
            DealNegotiations.Restore(campaign, DealOffers, NextDealOfferId, ElapsedDays);
            Ultimatum.Restore(campaign, UltimatumPapers, NextUltimatumId);
            Replace(campaign.LandArrangements, LandArrangements);
            Replace(campaign.SeaLifts, SeaLifts);
            Replace(campaign.LeaseOffers, LeaseOffers);
            campaign.NextLandArrangementId = NextId(NextLandArrangementId, campaign.LandArrangements, static a => a.Id);
            campaign.NextLeaseOfferId = NextId(NextLeaseOfferId, campaign.LeaseOffers, static o => o.Id);
            campaign.NextOrganizationId = NextId(NextOrganizationId, campaign.Organizations, static o => o.Id);
            campaign.NextSponsorshipId = NextId(NextSponsorshipId, campaign.Sponsorships, static s => s.Id);
            campaign.SwayVersion = SwayVersion;
        }

        private static int NextId<T>(int saved, List<T> rows, Func<T, int> id, int first = 1) =>
            Math.Max(saved, rows.Count == 0 ? first : rows.AsValueEnumerable().Max(id) + 1);

        private void NormalizeAfterRestore(Campaign campaign, bool declarePeoples, bool explainOpinions)
        {
            campaign.InvalidateStateIndex();
            RevoltRecovery.RestoreLegacy(campaign, ReintegrationRecoverySaved);
            foreach (var loadedNation in campaign.Nations)
                // A stale exile flag alone is insufficient to forgive a restored
                // country's debt. Reconcile these accounts with the attached map.
                if (!loadedNation.DebtInitialized && !loadedNation.Landless)
                    SovereignFinance.NormalizeAccounts(campaign, loadedNation);

            if (declarePeoples) campaign.DeclareFoundedPeoples();
            if (explainOpinions)
                foreach (var relation in campaign.Relations.Values)
                    OpinionSystem.Explain(campaign, relation, updateOpinion: false);

            RestoreEconomy(campaign);
            BattleMovementOrders.Normalise(campaign);
            TacticalDoctrines.BindHomes(campaign);
            TradeNetwork.FileLoadedRoutes(campaign);
            global::DealOrForce.Simulation.DiseasesAndDisasters.NormalizeAfterLoad(campaign);
            global::DealOrForce.Simulation.PrestigeSystem.NormalizeAfterLoad(campaign, seedLegacy: !PrestigeSaved);
            // The popularity arrays put in the catalogue's order by id; a save from before has none.
            PartyPolitics.AfterLoad(campaign, PartyIdeologyOrder);
            // The index of ties built again from the loaded relations. A save from before step 9 of the
            // influence design loads as it was written; its first day fills the passive stakes (II.8).
            ForeignSway.AfterLoad(campaign, SwayProgrammeOrder);
        }

        private static void Replace<T>(List<T> target, List<T> source)
        {
            target.Clear();
            if (source is not null) target.AddRange(source);
        }
    }
}
