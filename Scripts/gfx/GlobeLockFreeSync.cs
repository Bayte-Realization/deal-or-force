using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Frame-0 lock-free world visual synchronizer for <see cref="GlobePresentation"/>.
/// Consumes triple-buffered <see cref="WorldVisualState"/> and <see cref="CampaignRenderSnapshot"/>
/// without ever acquiring <see cref="CampaignAccessGate"/>, eliminating visual lag behind time
/// for political borders, occupation stripes, leased regions, live war frontlines, GPU-instanced
/// battle badges, GPU compute / incremental plate repaints, and country label anchors.
/// </summary>
public sealed partial class GlobePresentation
{
    private long _lastLockFreeVisualVersion = -1;
    private long _lastLockFreeBattleHours = -1;
    private int _lastLockFreeBattleCount = -1;
    private bool _lastLockFreeBattleFog;
    private int _lastLockFreeBattleSelection;
    private int _lastLockFreeArrowView = int.MinValue;
    private int _lastLockFreeNationPaletteHash;
    private long _lastLockFreeArmyVersion = -1;
    private long _lastLockFreeArmyHours = -1;
    private int _lastLockFreeArmyMapRev = -1;
    private bool _lastLockFreeArmyFog;
    private int _lastLockFreeArmyShownNation = -1;
    private bool _lastLockFreeArmyFlat;
    private int _lastLockFreeArmySelectionHash;
    private int _lockFreeArmyStructureFingerprint = int.MinValue;
    private long _hydratedLockFreeArmyVersion = -1;
    private bool _lockFreeLabelBudgetPending;
    private int _frontGeometryRevision;
    private readonly Dictionary<int, string> _snapshotColorByMapIndex = new();
    private readonly Dictionary<int, Army> _lockFreeArmyLookup = new();
    private readonly HashSet<ushort> _lockFreeWarMapIndices = new();
    private readonly HashSet<int> _lockFreeVisibleNations = new();
    // One look-up a country and not one a counter: finding a flag makes three strings, and at speed 8
    // every counter at war was asked again ten times a second (about 3 MB/s of garbage on the S22).
    private readonly Dictionary<string, (Texture2D Texture, ulong Id, int State)> _flagsThisSync = new(StringComparer.Ordinal);

    /// <summary>What each part of the sync has allocated on the frame thread since it was last read (DiagnosticsUI).</summary>
    internal readonly long[] LockFreeAllocated = new long[6];
    internal static readonly string[] LockFreeParts = { "plate", "labels", "palette", "control", "fronts", "army" };

    /// <summary>The army part's own allocations by step (DiagnosticsUI prints them as army_by_part): the most of
    /// the frame thread's garbage at speed 8 was in the army part (0.9.4.3), and this names which step.</summary>
    internal readonly long[] ArmyAllocated = new long[4];
    internal static readonly string[] ArmyParts = { "pre", "loop", "structure", "paint" };
    private long _lockFreeAllocatedAt;

    private void CountLockFree(int part)
    {
        var now = GC.GetAllocatedBytesForCurrentThread();
        LockFreeAllocated[part] += now - _lockFreeAllocatedAt;
        _lockFreeAllocatedAt = now;
        var at = System.Diagnostics.Stopwatch.GetTimestamp();
        LockFreeSpent[part] = System.Diagnostics.Stopwatch.GetElapsedTime(_lockFreePartAt, at).TotalMilliseconds;
        _lockFreePartAt = at;
    }

    private readonly double[] LockFreeSpent = new double[LockFreeParts.Length];
    private long _lockFreePartAt;

    /// <summary>The parts of the last lock-free sync that took a millisecond or more.</summary>
    internal string LockFreeTimes()
    {
        var text = "";
        for (var i = 0; i < LockFreeSpent.Length; i++)
            if (LockFreeSpent[i] >= 1.0) text += (text.Length > 0 ? "/" : "") + LockFreeParts[i] + "=" + DiagnosticLogs.N(LockFreeSpent[i]);
        return text.Length > 0 ? text : "none";
    }

    /// <summary>
    /// How long a reading may spend asking again for flags it already knows. It was a count, eight a reading, and the
    /// flags were 3.1 of the 4.5 ms a pass over 1,899 counters took on a computer; a phone is several times slower, so
    /// the same count cost it several times more. A clock bounds both alike.
    /// </summary>
    private const double FlagAskBudgetMs = 1.0;
    private static readonly long FlagAskBudgetTicks = (long)(FlagAskBudgetMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);
    private int _flagsOfHash = int.MinValue;
    // Local settings and mod reloads can change the artwork without advancing
    // the world. Keep those out of the simulation's deterministic snapshot.
    private static int CounterFlagState(int worldState) =>
        HashCode.Combine(worldState, DealOrForceGame.FlagArtRevision, SettingsCatalog.Flag("movement_flags"));
    private long _slowestFlagTicks;
    private int _flagLookups;
    private int _flagDeferrals;
    private readonly Queue<string> _counterFlagQueue = new();
    private readonly HashSet<string> _queuedFlagTags = new(StringComparer.Ordinal);
    private readonly HashSet<string> _changedFlagTags = new(StringComparer.Ordinal);
    private ulong _servicedFlagFrame = ulong.MaxValue;

    // Consume cached art in the snapshot loop. New requests run in order during
    // a live campaign read, including requests for countries first seen this frame.
    private void RefreshFlagsOfThisSync(int flagState, bool atRest)
    {
        // Don't evict an active 1,025-country roster on every pass. Only names
        // unused through a complete visual revision are candidates for removal.
        if (_flagsOfHash != flagState && _flagsThisSync.Count > 1024)
            foreach (var (tag, flag) in _flagsThisSync)
                if (flag.State != _flagsOfHash && !_queuedFlagTags.Contains(tag)) _flagsThisSync.Remove(tag);
        _flagsOfHash = flagState;
        _firstCounters = _lastLockFreeArmyVersion <= 0;
        _countersLeftToDraw = _firstCounters ? int.MaxValue : atRest ? CountersDrawnAtRest : CountersDrawnPerSync;
        TakePaintedCounters(_countersLeftToDraw);
        // Finish queued work even if its original stack has moved out of sight.
        _countersPending = _countersBeingPainted.Count != 0;
    }

    /// <summary>A running world draws one a reading; one that stands still, with nothing else to do, more.</summary>
    private const int CountersDrawnPerSync = 2, CountersDrawnAtRest = 8;
    private bool _firstCounters;
    private int _countersLeftToDraw;
    /// <summary>Counters wear a stand-in whose own picture's turn has not come: they are asked again every frame till it has.</summary>
    private bool _countersPending;
    private bool _pruneChangedCounterCards;
    private readonly Dictionary<int, (string Tag, ulong Flag, Texture2D Texture)> _counterOfNation = new();
    private readonly Dictionary<(int Nation, string Template, ulong Flag), Texture2D> _countersBySnapshot = new();

    /// <summary>
    /// A counter's picture by what it shows. The long way to it asks for the country's flag twice over, so a reading
    /// asks for a few; the painting is another thread's (<see cref="PaintLater"/>). Till its picture is there a counter
    /// wears another of its country's, or a plain plate in its colour.
    /// </summary>
    private Texture2D CounterTextureThisSync(in VisualArmyStack st, string colorHex, ulong flagVisualId, out bool drawn) =>
        CounterTextureThisSync(st.NationMapIndex, st.NationTag, st.TemplateId, colorHex, flagVisualId, out drawn);

    private Texture2D CounterTextureThisSync(int nationMapIndex, string tag, string template, string colorHex,
        ulong flagVisualId, out bool drawn)
    {
        if (flagVisualId == 0)
        {
            // Completing the queued request invalidates just this tag, even if its
            // army stood still. A missing optional sprite must not spin forever.
            drawn = true;
            return PlainCounter(colorHex);
        }
        var key = (nationMapIndex, template ?? "", flagVisualId);
        drawn = true;
        if (_countersBySnapshot.TryGetValue(key, out var known) && IsInstanceValid(known)) return known;
        Texture2D ready = null;
        if (_countersAsked.TryGetValue(key, out var asked))
        {
            if (!_armyCounterTextures.TryGetValue(asked, out ready) && !_countersBeingPainted.Contains(asked))
                _countersAsked.Remove(key);
        }
        else if (_countersLeftToDraw > 0)
        {
            _countersLeftToDraw--;
            if (CounterSketchForSnapshot(nationMapIndex, tag, colorHex, template, out ready) is { } sketch)
            {
                _countersAsked[key] = sketch.Key;
                PaintLater(sketch, _firstCounters);
            }
        }
        if (ready is not null && IsInstanceValid(ready))
        {
            _countersAsked.Remove(key);
            _counterOfNation[nationMapIndex] = (tag, flagVisualId, ready);
            return _countersBySnapshot[key] = ready;
        }
        drawn = false;
        _countersPending = true;
        return _counterOfNation.TryGetValue(nationMapIndex, out var another) && another.Tag == tag &&
            another.Flag == flagVisualId && IsInstanceValid(another.Texture) ? another.Texture : PlainCounter(colorHex);
    }

    /// <summary>A country's sudden armies put up so many counters a reading, forty microseconds to a millisecond each.</summary>
    private const int StacksMadePerSync = 24;
    private bool _stacksOwed;

    private readonly Dictionary<int, (int, int, int, int)> _movedStacks = new();

    /// <summary>The counters whose province their army has left, by the army that led them.</summary>
    private void NoteStacksThatMoved(WorldVisualState visual, int playerId, string mode, bool fogActive)
    {
        _movedStacks.Clear();
        for (var i = 0; i < visual.ArmyStackCount; i++)
        {
            ref readonly var st = ref visual.ArmyStacks[i];
            if (ShouldShowLockFreeStack(in st, playerId, mode, fogActive) &&
                _armyStacks.TryGetValue((st.NationId, st.LocationId, st.FallbackLatBucket, st.FallbackLonBucket), out var there))
                there.Seen = true;
        }
        foreach (var (bucket, marker) in _armyStacks)
            if (!marker.Seen && marker.LockFreeLeadArmyId > 0 && marker.Node is not null) _movedStacks[marker.LockFreeLeadArmyId] = bucket;
    }

    private (Texture2D Texture, ulong Id) FlagThisSync(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return (null, 0);
        var have = _flagsThisSync.TryGetValue(tag, out var known);
        if ((!have || known.State != _flagsOfHash) && _queuedFlagTags.Add(tag))
            _counterFlagQueue.Enqueue(tag);
        return (known.Texture, known.Id);
    }

    // The renderer must never wait for the simulation in order to look up a flag.
    // Poll at most once per frame, and never poll a pending resource twice in a pass.
    private void ServiceCounterFlags()
    {
        if (_counterFlagQueue.Count == 0 || DesktopMapHeld) return;
        var frame = Engine.GetProcessFrames();
        if (_servicedFlagFrame == frame) return;
        _servicedFlagFrame = frame;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var count = Math.Min(_counterFlagQueue.Count, 8);
        for (int i = 0; i < count; i++)
        {
            var tag = _counterFlagQueue.Dequeue();
            var requestStart = System.Diagnostics.Stopwatch.GetTimestamp();
            var texture = DealOrForceGame.FlagForCounter(tag, out var pending);
            var spent = System.Diagnostics.Stopwatch.GetTimestamp() - requestStart;
            if (spent > _slowestFlagTicks) _slowestFlagTicks = spent;
            _flagLookups++;
            if (pending)
            {
                _flagDeferrals++;
                _counterFlagQueue.Enqueue(tag);
            }
            else
            {
                _queuedFlagTags.Remove(tag);
                var id = texture?.GetInstanceId() ?? 0;
                if (!_flagsThisSync.TryGetValue(tag, out var known) || known.Id != id)
                {
                    if (known.Id != 0) _pruneChangedCounterCards = true;
                    _changedFlagTags.Add(tag);
                    _countersPending = true;
                }
                _flagsThisSync[tag] = (texture, id, _flagsOfHash);
            }
            if (System.Diagnostics.Stopwatch.GetTimestamp() - start >= FlagAskBudgetTicks) break;
        }
        var ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (ms >= 1) FrameSeams.NoteStep("counter flag read", ms);
    }

    private int CurrentSelectedArmyHash()
    {
        if (_selectedArmyIds.Count == 0) return 0;
        var hash = _selectedArmyIds.Count;
        foreach (var id in _selectedArmyIds)
            hash ^= HashCode.Combine(id);
        return hash;
    }

    /// <summary>
    /// Applies the newest published <see cref="WorldVisualState"/> on the render thread with zero locks.
    /// Returns the snapshot version presented (or 0 if no visual snapshot is published yet) so the caller
    /// can notify <see cref="BackgroundSimRunner.NotifyVisualFramePresented(long)"/>.
    /// </summary>
    internal long SyncLockFreeWorldVisuals(BackgroundSimRunner simRunner)
    {
        if (!_mapApplied || _provinceTopology is null || _globeMaterial is null) return 0;

        WorldVisualState visual = null;
        if (simRunner is not null && simRunner.IsActive)
        {
            simRunner.TryAcquireLatestVisualSnapshot(out visual);
            if (visual is null || visual.Version <= 0)
                visual = simRunner.CurrentVisualSnapshot;
        }
        var snap = CurrentRenderSnapshot();
        var ownersForPlate = visual is { Version: > 0, ProvinceOwner.Length: > 0 }
            ? visual.ProvinceOwner
            : (snap is { Version: > 0, ProvinceOwner.Length: > 0 } ? snap.ProvinceOwner : null);
        var fastSim = visual is { Version: > 0 }
            ? (!visual.IsPaused && visual.Speed >= 7)
            : (snap is { Version: > 0 } && !snap.IsPaused && snap.Speed >= 7);

        _lockFreeAllocatedAt = GC.GetAllocatedBytesForCurrentThread();
        System.Array.Clear(LockFreeSpent);
        _lockFreePartAt = System.Diagnostics.Stopwatch.GetTimestamp();
        // 1. Poll GPU Compute binding / finished CPU incremental plate repaints lock-free on frame 0.
        if (PollPlateRepaint(ownersForPlate, fastSim))
            RequestMapRedraw();

        CountLockFree(0);
        // 2. Poll or schedule country label placement lock-free from snapshot owners + nation names.
        if (snap is { Version: > 0 })
            RefreshCountryLabelPlacementLockFree(snap);

        if (visual is null || visual.Version <= 0)
            return snap is { Version: > 0 } ? snap.Version : 0;

        if (_campaign is not null)
            ResetRevisionTrackingIfCampaignChanged(_campaign);

        CountLockFree(1);
        // 3. Refresh nation colour palette lock-free if any country colour changed or a new country spawned.
        // The palette may already reflect a command published after acquisition
        // of the visual buffer. Never replay older colours over that edit.
        var newer = snap is { Version: > 0 } && snap.MapRevision > visual.MapRevision;
        SyncNationPaletteFromSnapshot(newer ? snap.Nations : visual.Nations);

        CountLockFree(2);
        // 4. Pack & upload province control/owner 256x256 shader tables lock-free on MapRevision change.
        var topology = _provinceTopology;
        var mapChanged = _controlRevision != visual.MapRevision;
        if (mapChanged &&
            _peacePreview.Count == 0 &&
            visual.ProvinceController.Length > topology.ProvinceCount &&
            visual.ProvinceOwner.Length > topology.ProvinceCount)
        {
            RefreshProvinceControllersLockFree(topology, visual, fastSim);
        }

        CountLockFree(3);
        // 5. Paint live red/blue war frontlines, player front lines, and destroyed provinces 100% lock-free.
        var frontChanged = _frontRevision != visual.MapRevision || _frontWarRevision != visual.WarRevision;
        if (frontChanged &&
            _planPreview.Count == 0 &&
            _defensivePreview.Count == 0 &&
            _objectivePreview.Count == 0 &&
            _departurePreview.Count == 0 &&
            visual.ProvinceController.Length > topology.ProvinceCount)
        {
            PaintLiveWarFrontsLockFree(topology, visual);
        }

        CountLockFree(4);
        // 6. Update GPU-instanced battle badges and the assault arrows lock-free (honoring Fog of War via
        // VisualBattleItem.VisibleToPlayer). Selection and the flat sheet only matter to the arrows.
        var selHash = CurrentSelectedArmyHash();
        var arrowView = _flatMap ? Mathf.FloorToInt(_flatX * 0.25f) : int.MinValue;
        if (MilitaryMarkersEnabled &&
            (_lastLockFreeBattleHours != visual.ElapsedHours ||
             _lastLockFreeBattleCount != visual.BattleCount ||
             _lastLockFreeBattleFog != FogOfWarActive || _lastLockFreeBattleViewer != visual.PlayerId ||
             _lastLockFreeBattleSelection != selHash || _lastLockFreeArrowView != arrowView ||
             mapChanged || frontChanged))
        {
            SyncBattleMarkersLockFree(topology, visual);
            _lastLockFreeBattleSelection = selHash;
            _lastLockFreeArrowView = arrowView;
        }

        // 7. Reconcile, interpolate, and style army stacks 100% lock-free on Frame 0.
        var fogNow = FogOfWarActive;
        if (MilitaryMarkersEnabled &&
            (_lastLockFreeArmyVersion != visual.Version ||
             _lastLockFreeArmyHours != visual.ElapsedHours ||
             _lastLockFreeArmyFog != fogNow ||
             _lastLockFreeArmyShownNation != ShownCountryId ||
             _lastLockFreeArmyFlat != _flatMap ||
             _lastLockFreeArmySelectionHash != selHash ||
             _lockFreeLabelBudgetPending || _countersPending || _stacksOwed || _flagsOfHash != CounterFlagState(visual.FlagVisualStateHash) ||
             mapChanged || frontChanged))
        {
            SyncArmyMarkersLockFree(topology, visual, fogNow, selHash);
        }

        CountLockFree(5);
        _lastLockFreeVisualVersion = visual.Version;
        return visual.Version;
    }

    private void SyncNationPaletteFromSnapshot(NationSnapshot[] nations)
    {
        if (nations is null || nations.Length == 0) return;
        var hash = nations.Length;
        for (var i = 0; i < nations.Length; i++)
            hash = HashCode.Combine(hash, nations[i].MapIndex, nations[i].Color);
        if (hash == _lastLockFreeNationPaletteHash) return;
        _lastLockFreeNationPaletteHash = hash;

        var colorsChanged = false;
        for (var i = 0; i < nations.Length; i++)
            colorsChanged |= SetPaletteEntry(nations[i].MapIndex, nations[i].Color);
        if (colorsChanged)
            BuildNationPalette();
    }

    private bool SetPaletteEntry(int index, string colour)
    {
        if (index <= 0 || index >= 256 * 256) return false;
        var hex = colour ?? "";
        _snapshotColorByMapIndex[index] = hex;
        if (_nationColourSources.TryGetValue(index, out var old) && old == hex) return false;
        _nationColourSources[index] = hex;
        _colorByMapIndex[index] = ParseHex(hex, 0x6E7B8BFFu);
        return true;
    }

    // A window can commit after the normal map pass but before the next draw.
    // Upload the small palette once. Province ownership keeps its own revision.
    internal void PresentCommittedColour(Campaign campaign, int index, string colour)
    {
        if (!_mapApplied || _globeMaterial is null || !ReferenceEquals(_campaign, campaign) ||
            !SetPaletteEntry(index, colour)) return;
        BuildNationPalette();
        WakeGlobeRendering();
    }

    private void RefreshProvinceControllersLockFree(
        ProvinceTopology topology, WorldVisualState visual, bool fastSim)
    {
        RequestMapRedraw();
        var pixels = _controlPixels ??= new byte[256 * 256 * 4];
        var ownerPixels = _ownerPixels ??= new byte[256 * 256 * 4];
        var ownerIds = _ownerIdPixels ??= new byte[256 * 256 * 4];

        var ownersMoved = RasterOverlayKernel.PackProvinceOverlays(
            topology.ProvinceCount,
            visual.ProvinceOwner,
            _paintedOwner,
            visual.ProvinceController,
            _colorByMapIndex,
            OccupiedStripeAlpha,
            UnownedPaletteIndex,
            0x6E7B8BFFu,
            pixels,
            ownerPixels,
            ownerIds);

        if (visual.LeaseCount > 0)
        {
            _leasedRegionHolder.Clear();
            for (var i = 0; i < visual.LeaseCount; i++)
            {
                var item = visual.Leases[i];
                _leasedRegionHolder[item.RegionMapIndex] = item.HolderMapIndex;
            }
            var states = topology.ProvinceToState;
            var ctrl = visual.ProvinceController;
            for (var province = 1; province <= topology.ProvinceCount; province++)
            {
                var write = province * 4;
                if (pixels[write + 3] != OccupiedStripeAlpha) continue;
                if (_leasedRegionHolder.TryGetValue(states[province], out var tenantIndex) &&
                    tenantIndex == ctrl[province])
                    pixels[write + 3] = LeasedAlpha;
            }
        }

        if (_controlImage is null) _controlImage = Image.CreateFromData(256, 256, false, Image.Format.Rgba8, pixels);
        else _controlImage.SetData(256, 256, false, Image.Format.Rgba8, pixels);
        UpdateMapImage("province_control_colors", _controlImage, ref _controllerTexture);

        UploadPlateCatchUp(visual.ProvinceOwner);

        UploadMovedOwners(ownerIds);

        var movedVal = ownersMoved ? 1.0f : 0.0f;
        if (!ReferenceEquals(_cachedOwnersMovedMaterial, _globeMaterial) || _cachedOwnersMoved != ownersMoved)
        {
            _cachedOwnersMovedMaterial = _globeMaterial;
            _cachedOwnersMoved = ownersMoved;
            _globeMaterial.SetShaderParameter("owners_moved", movedVal);
        }

        RequestPlateRepaint(topology, visual.ProvinceOwner, fastSim);
        _controlRevision = visual.MapRevision;
    }

    private void PaintLiveWarFrontsLockFree(ProvinceTopology topology, WorldVisualState visual)
    {
        var pixels = _frontPixels ??= new byte[256 * 256 * 4];
        var borderTargets = _borderTargetPixels ??= new byte[256 * 256 * 4];
        var controllers = _borderControllerPixels ??= new byte[256 * 256 * 4];
        Array.Clear(pixels);
        Array.Clear(borderTargets);
        Array.Clear(controllers);

        var liveControl = visual.ProvinceController;
        var limit = Math.Min(liveControl.Length, 256 * 256);
        for (var p = 1; p < limit; p++)
        {
            controllers[p * 4] = (byte)(liveControl[p] & 255);
            controllers[p * 4 + 1] = (byte)(liveControl[p] >> 8);
        }

        for (var i = 0; i < visual.WarBelligerentCount; i++)
        {
            var entry = visual.WarBelligerents[i];
            var sideCode = entry.Side == 1 ? (byte)85 : (byte)170;
            RegisterFrontBelligerent(entry.NationMapIndex, entry.WarOrder, entry.WarId, entry.WarCode, sideCode);
        }
        if (_frontTouchedMapIndices.Count > 0)
            SweepLiveWarFronts(pixels, liveControl, topology);

        for (var i = 0; i < visual.PlayerFrontProvinceCount; i++)
        {
            ref readonly var entry = ref visual.PlayerFrontProvinces[i];
            var p = entry.ProvinceId;
            if (p <= 0 || p >= 256 * 256) continue;
            var write = p * 4;
            pixels[write + 2] = entry.PlanCode;
            borderTargets[write] = (byte)(entry.OwnerMapIndex & 255);
            borderTargets[write + 1] = (byte)(entry.OwnerMapIndex >> 8);
            borderTargets[write + 2] = (byte)(entry.ForeignMapIndex & 255);
            borderTargets[write + 3] = (byte)(entry.ForeignMapIndex >> 8);
            // A corner post between two enemies: the second one rides in the controller table's blue and alpha.
            controllers[write + 2] = (byte)(entry.SecondForeignMapIndex & 255);
            controllers[write + 3] = (byte)(entry.SecondForeignMapIndex >> 8);
        }

        for (var i = 0; i < visual.DestroyedProvinceCount; i++)
        {
            var p = visual.DestroyedProvinces[i];
            if (p > 0 && p < 256 * 256) { pixels[p * 4 + 3] = 255; OpenGroundHoles(); }
        }

        if (_frontGeometryRevision != visual.PlayerFrontGeometryHash)
        {
            _frontGeometryRevision = visual.PlayerFrontGeometryHash;
            _frontGeometryDirty = true;
        }

        UpdateBorderTexture(ref _borderPlanTexture, ref _borderPlanImage, borderTargets, Image.Format.Rgba8, "border_plan_targets");
        UpdateBorderTexture(ref _borderControllerTexture, ref _borderControllerImage, controllers, Image.Format.Rgba8, "border_controller_ids");
        if (_frontImage is null) _frontImage = Image.CreateFromData(256, 256, false, Image.Format.Rgba8, pixels);
        else _frontImage.SetData(256, 256, false, Image.Format.Rgba8, pixels);
        UpdateMapImage("front_membership", _frontImage, ref _frontTexture);

        _frontRevision = visual.MapRevision;
        _frontWarRevision = visual.WarRevision;
        _frontPreviewDeferred = false;
        RequestMapRedraw();
    }

    private void SyncArmyMarkersLockFree(
        ProvinceTopology topology, WorldVisualState visual, bool fogActive, int selectionHash)
    {
        if (!IsInstanceValid(_armyRoot)) return;
        var allocAt = GC.GetAllocatedBytesForCurrentThread();

        var mode = SettingsCatalog.Chosen("map_divisions");
        var showFlags = SettingsCatalog.Flag("movement_flags");
        var structFp = HashCode.Combine(
            visual.ArmyStructureVersion,
            fogActive,
            ShownCountryId,
            showFlags,
            mode, visual.PlayerId, visual.ObserverMode);
        var structureChanged = _lockFreeArmyStructureFingerprint != structFp || _stacksOwed;
        _stacksOwed = false;

        if (_selectedArmyIds.Count > 0 && structureChanged)
        {
            _liveArmyIds.Clear();
            for (var i = 0; i < visual.ArmyStackCount; i++)
            {
                ref readonly var st = ref visual.ArmyStacks[i];
                if (!st.AnySelectable) continue;
                for (var k = 0; k < st.ArmyIdCount; k++)
                    _liveArmyIds.Add(visual.StackArmyIds[st.ArmyIdOffset + k]);
            }
            _selectedArmyIds.RemoveWhere(id => !_liveArmyIds.Contains(id));
        }

        var playerId = !visual.ObserverMode ? visual.PlayerId : -1;
        _lockFreeWarMapIndices.Clear();
        if (mode is not ("all" or "ours"))
        {
            for (var i = 0; i < visual.WarBelligerentCount; i++)
                _lockFreeWarMapIndices.Add(visual.WarBelligerents[i].NationMapIndex);
        }

        if (structureChanged)
        {
            _previousArmyPositions.Clear();
            foreach (var m in _armyStacks.Values)
            {
                if (!IsInstanceValid(m.Node)) continue;
                if (m.LockFreeArmyIds.Count > 0)
                {
                    for (var i = 0; i < m.LockFreeArmyIds.Count; i++)
                        _previousArmyPositions[m.LockFreeArmyIds[i]] = m.DisplayPosition;
                }
                else if (m.Stack.Count > 0)
                {
                    for (var i = 0; i < m.Stack.Count; i++)
                        _previousArmyPositions[m.Stack[i].Id] = m.DisplayPosition;
                }
            }
            foreach (var marker in _armyStacks.Values)
                marker.Seen = false;
        }

        _provinceLeader.Clear();
        _lockFreeVisibleNations.Clear();
        var effectiveFlags = CounterFlagState(visual.FlagVisualStateHash);
        var flagsChanged = _flagsOfHash != effectiveFlags;
        RefreshFlagsOfThisSync(effectiveFlags, visual.IsPaused || visual.Speed < 7);
        var routed = Ui.Colour("military.routed");
        var shaken = Ui.Colour("military.shaken");
        var planningTint = Ui.Colour("military.planning");
        var ready = Ui.Colour("military.ready");
        if (structureChanged) NoteStacksThatMoved(visual, playerId, mode, fogActive);
        var createdOrRemoved = false;
        var created = 0;
        var createdMs = 0.0;
        double flagMs = 0.0, textureMs = 0.0, sizeMs = 0.0;
        int texturesChanged = 0, sized = 0, oriented = 0;
        var stacksStep = new FrameSeams.Step(structureChanged ? "army stacks new" : "army stacks");
        var allocNow = GC.GetAllocatedBytesForCurrentThread();
        ArmyAllocated[0] += allocNow - allocAt;
        allocAt = allocNow;

        for (var i = 0; i < visual.ArmyStackCount; i++)
        {
            ref readonly var st = ref visual.ArmyStacks[i];
            if (!ShouldShowLockFreeStack(in st, playerId, mode, fogActive)) continue;

            var bucket = (st.NationId, st.LocationId, st.FallbackLatBucket, st.FallbackLonBucket);
            if (!_armyStacks.TryGetValue(bucket, out var marker))
            {
                if (!structureChanged) continue;
                // The same army one province on keeps its counter: handed to another, it was redrawn from nothing,
                // and at the top speeds that was hundreds of counters a reading.
                if (_movedStacks.Remove(st.LeadArmyId, out var left) && _armyStacks.Remove(left, out marker))
                    marker.MotionSettled = false;
                else if (created >= StacksMadePerSync && !_firstCounters && _armyMarkerPool.Count == 0)
                {
                    _stacksOwed = true;
                    continue;
                }
                else
                    marker = _armyMarkerPool.Count > 0 ? _armyMarkerPool.Pop() : new ArmyStackMarker();
                marker.Rebound = true;
                _armyStacks[bucket] = marker;
                createdOrRemoved = true;
            }
            marker.Seen = true;
            marker.IsLockFreeSynced = true;
            marker.LockFreeProvinceId = st.LocationId > 0 ? st.LocationId : st.LeadProvinceId;
            marker.LockFreeLeadArmyId = st.LeadArmyId;
            marker.LockFreeArmyGroupId = st.ArmyGroupId;
            marker.LockFreeNextProvinceId = st.NextProvinceId;
            marker.LockFreeMarchProgress = st.MarchProgress;
            if (marker.Rebound || marker.LockFreeDisplayArmyIds.Count <= marker.LockFreeArmyIds.Count)
                marker.DisplayDivisions = st.Divisions;
            marker.LockFreeDivisions = st.Divisions;
            marker.LockFreePersonnel = st.Personnel;
            marker.LockFreeAnyInBattle = ((fogActive ? st.ConditionFlags : st.OmniscientConditionFlags) & 1) != 0;
            marker.LockFreeAnyCutOff = ((fogActive ? st.ConditionFlags : st.OmniscientConditionFlags) & 2) != 0;
            marker.LockFreeAvgOrganisation = st.OrganisationAvg;
            marker.LockFreeAvgPlanning = st.PlanningAvg;
            marker.LockFreeAvgSupply = st.SupplyAvg;
            marker.LockFreeOrgBin = fogActive ? st.OrgBin : st.OmniscientOrgBin;
            marker.LockFreeStrBin = fogActive ? st.StrBin : st.OmniscientStrBin;
            marker.LockFreeConditionFlags = fogActive ? st.ConditionFlags : st.OmniscientConditionFlags;
            marker.LockFreeCounterStance = st.CounterStance;
            marker.LockFreeConditionKnown = !fogActive || st.ConditionKnown;

            if (marker.ActualFingerprint != st.ActualFingerprint || marker.LockFreeArmyIds.Count != st.ArmyIdCount)
            {
                marker.Stack.Clear();
                marker.DisplayStack.Clear();
                marker.LockFreeArmyIds.Clear();
                for (var k = 0; k < st.ArmyIdCount; k++)
                    marker.LockFreeArmyIds.Add(visual.StackArmyIds[st.ArmyIdOffset + k]);
                marker.ActualFingerprint = st.ActualFingerprint;
                if (IsInstanceValid(marker.Node))
                {
                    if (CounterNotes) NoteArmies(marker.Node, marker.LockFreeArmyIds, marker.LockFreeProvinceId);
                    InvalidateFlatCounterDensity();
                }
            }

            var location = ArmyPresentationLocationFromSnapshot(topology, in st);
            marker.CachedGeoLat = location.Latitude;
            marker.CachedGeoLon = location.Longitude;
            marker.CachedGeoValid = true;
            marker.CachedIsMoving = st.IsMoving;
            marker.Normal = SurfacePoint(location.Latitude, location.Longitude, 1f);

            var colorHex = _snapshotColorByMapIndex.GetValueOrDefault(st.NationMapIndex, "");
            if (marker.Node is null || !IsInstanceValid(marker.Node))
            {
                var createAt = System.Diagnostics.Stopwatch.GetTimestamp();
                CreateArmyStackMarkerFromSnapshot(marker, in st, colorHex);
                createdMs += System.Diagnostics.Stopwatch.GetElapsedTime(createAt).TotalMilliseconds;
                created++;
                createdOrRemoved = true;
                InvalidateFlatCounterDensity();
            }
            else if (structureChanged || flagsChanged || marker.FlagVisualId == ulong.MaxValue ||
                     (_changedFlagTags.Count > 0 && _changedFlagTags.Contains(st.NationTag)))
            {
                if (marker.Rebound && marker.Node.GetParent() != _armyRoot)
                {
                    marker.Node.GetParent()?.RemoveChild(marker.Node);
                    _armyRoot.AddChild(marker.Node);
                }
                if (CounterNotes && (marker.NamedArmyId != st.LeadArmyId || marker.NamedProvinceId != st.LeadProvinceId ||
                    !string.Equals(marker.NamedTag, st.NationTag, StringComparison.Ordinal)))
                {
                    (marker.NamedTag, marker.NamedProvinceId, marker.NamedArmyId) = (st.NationTag, st.LeadProvinceId, st.LeadArmyId);
                    var desiredName = $"DivisionStack_{st.NationTag}_{st.LeadProvinceId}_{st.LeadArmyId}";
                    if (!string.Equals(marker.CachedNodeName, desiredName, StringComparison.Ordinal))
                    {
                        marker.CachedNodeName = desiredName;
                        marker.Node.Name = desiredName;
                    }
                }
                var partAt = System.Diagnostics.Stopwatch.GetTimestamp();
                var flagVisualId = FlagThisSync(st.NationTag).Id;
                flagMs += System.Diagnostics.Stopwatch.GetElapsedTime(partAt).TotalMilliseconds;
                var textureChanged = marker.NationId != st.NationId ||
                    marker.FlagVisualId != flagVisualId ||
                    !string.Equals(marker.TemplateId, st.TemplateId, StringComparison.Ordinal);
                partAt = System.Diagnostics.Stopwatch.GetTimestamp();
                if (textureChanged)
                {
                    texturesChanged++;
                    marker.FullPlateTexture = CounterTextureThisSync(in st, colorHex, flagVisualId, out var drawn);
                    marker.NationId = st.NationId;
                    marker.TemplateId = st.TemplateId;
                    marker.FlagVisualId = drawn ? flagVisualId : ulong.MaxValue;
                }
                textureMs += System.Diagnostics.Stopwatch.GetElapsedTime(partAt).TotalMilliseconds;
                partAt = System.Diagnostics.Stopwatch.GetTimestamp();
                if (textureChanged || !marker.LayoutInitialized || marker.FlatLayout != _flatMap)
                {
                    sized++;
                    SizeArmyCounter(marker);
                }
                sizeMs += System.Diagnostics.Stopwatch.GetElapsedTime(partAt).TotalMilliseconds;
            }

            if (marker.Node is null || !IsInstanceValid(marker.Node)) continue;

            var targetPos = ArmyMarkerPositionFromCachedGeo(marker);
            marker.TargetPosition = targetPos;
            if (!marker.MotionSettled)
            {
                if (_previousArmyPositions.TryGetValue(st.LeadArmyId, out var previous) &&
                    previous != Vector3.Zero &&
                    previous.DistanceSquaredTo(targetPos) > 1e-8f)
                {
                    marker.DisplayPosition = previous;
                    marker.HasPendingArrivalGlide = true;
                }
                else
                {
                    marker.DisplayPosition = targetPos;
                    marker.HasPendingArrivalGlide = false;
                }
                marker.Node.Position = marker.DisplayPosition;
                marker.MotionSettled = true;
                InvalidateFlatCounterDensity();
            }
            // A position can settle without changing the stack membership.
            if (marker.Rebound || marker.OrientedAt != marker.DisplayPosition || marker.OrientedFlat != _flatMap)
            {
                oriented++;
                OrientSurfaceArmyCard(marker);
                marker.Rebound = false;
            }
            if (structureChanged)
            {
                if (CounterNotes && marker.LastMetaProvinceId != st.LeadProvinceId &&
                    st.LeadProvinceId > 0 && st.LeadProvinceId <= topology.ProvinceCount)
                {
                    marker.LastMetaProvinceId = st.LeadProvinceId;
                    var center = topology.CenterOf(st.LeadProvinceId);
                    marker.Node.SetMeta("province_center_latlon", new Vector2(center.Latitude, center.Longitude));
                }
            }

            // Update Glow, Plate tint, and Count tint matching MilitaryPresentation without locks.
            var anySelected = false;
            if (_selectedArmyIds.Count > 0)
            {
                var selList = marker.LockFreeDisplayArmyIds.Count > 0 ? marker.LockFreeDisplayArmyIds : marker.LockFreeArmyIds;
                for (var s = 0; s < selList.Count; s++)
                    if (_selectedArmyIds.Contains(selList[s])) { anySelected = true; break; }
            }
            // What is shown is remembered here: asked of the engine, four answers for each of a thousand and a half
            // counters were most of the reading.
            var known = marker.TintsKnown;
            if (marker.Glow is not null && (!known || marker.GlowShown != anySelected))
                marker.Glow.Visible = anySelected;
            marker.GlowShown = anySelected;
            if (marker.Plate is not null)
            {
                var plateTint = anySelected
                    ? new Color(1f, 0.96f, 0.86f, 1f)
                    : marker.LockFreeAnyInBattle
                        ? new Color(1f, 0.58f, 0.48f, 1f)
                        : st.IsMoving ? new Color(0.76f, 0.92f, 1f, 1f) : Colors.White;
                if (!known || marker.PlateTintShown != plateTint) marker.Plate.Modulate = plateTint;
                marker.PlateTintShown = plateTint;
            }
            if (marker.Count is not null)
            {
                var textTint = marker.LockFreeAvgSupply < 0.45f || marker.LockFreeAnyCutOff
                    ? routed
                    : marker.LockFreeAvgOrganisation < 0.35f ? shaken
                    : marker.LockFreeAvgPlanning > 0.70f ? planningTint : ready;
                if (!known || marker.CountTintShown != textTint) marker.Count.Modulate = textTint;
                marker.CountTintShown = textTint;
            }
            marker.TintsKnown = true;
        }

        stacksStep.Dispose();
        allocNow = GC.GetAllocatedBytesForCurrentThread();
        ArmyAllocated[1] += allocNow - allocAt;
        allocAt = allocNow;
        if (createdMs >= 1.0) FrameSeams.NoteStep("army created " + created, createdMs);
        if (flagMs + textureMs + sizeMs >= 4.0)
        {
            FrameSeams.NoteStep($"of {visual.ArmyStackCount} oriented {oriented} flags", flagMs);
            FrameSeams.NoteStep($"textures {texturesChanged}", textureMs);
            FrameSeams.NoteStep($"sized {sized}", sizeMs);
        }
        var vanishStep = new FrameSeams.Step("army structure");
        if (structureChanged)
        {
            _vanishedStacks.Clear();
            foreach (var (bucket, marker) in _armyStacks)
                if (!marker.Seen || marker.LockFreeArmyIds.Count == 0) _vanishedStacks.Add(bucket);
            foreach (var bucket in _vanishedStacks)
            {
                var marker = _armyStacks[bucket];
                if (marker.Node is not null && IsInstanceValid(marker.Node))
                {
                    if (_armyMarkerPool.Count < 512)
                    {
                        marker.Node.Visible = false;
                        if (marker.Glow is not null && IsInstanceValid(marker.Glow))
                            marker.Glow.Visible = false;
                        marker.TintsKnown = false;
                        marker.Stack.Clear();
                        marker.DisplayStack.Clear();
                        marker.LockFreeArmyIds.Clear();
                        marker.LockFreeDisplayArmyIds.Clear();
                        marker.IsLockFreeSynced = false;
                        marker.LockFreeProvinceId = 0;
                        marker.LockFreeLeadArmyId = 0;
                        marker.LockFreeArmyGroupId = -1;
                        marker.LockFreeNextProvinceId = 0;
                        marker.LockFreeMarchProgress = 0f;
                        marker.LockFreeDivisions = 0f;
                        marker.LockFreePersonnel = 0f;
                        marker.Seen = false;
                        marker.CountText = "";
                        marker.ShownDivisions = -1;
                        marker.ShownMenTenths = -1;
                        marker.ConditionKey = -1;
                        marker.LastMetaProvinceId = -1;
                        marker.ActualFingerprint = 0;
                        marker.DisplayFingerprint = 0;
                        marker.LayoutInitialized = false;
                        marker.LayoutOffset = Vector2.Zero;
                        marker.MotionSettled = false;
                        marker.CachedGeoLat = 0f;
                        marker.CachedGeoLon = 0f;
                        marker.CachedGeoValid = false;
                        marker.CachedIsMoving = false;
                        marker.HasPendingArrivalGlide = false;
                        marker.CachedNodeName = "";
                        (marker.NamedTag, marker.NamedProvinceId, marker.NamedArmyId) = ("", -1, -1);
                        _armyMarkerPool.Push(marker);
                    }
                    else
                    {
                        marker.Node.GetParent()?.RemoveChild(marker.Node);
                        marker.Node.QueueFree();
                    }
                }
                _armyStacks.Remove(bucket);
                createdOrRemoved = true;
            }
            if (_vanishedStacks.Count > 0) InvalidateFlatCounterDensity();

            _armyMarkers.Clear();
            _armyByMarker.Clear();
            foreach (var marker in _armyStacks.Values)
            {
                if (marker.Node is null || !IsInstanceValid(marker.Node)) continue;
                _armyMarkers.Add((marker.Node, marker.Normal));
                _armyByMarker[marker.Node] = marker.Stack;
            }
            PruneArmyCounterTextureCaches();
            CoverSharedProvincesLockFree(playerId);
            RefreshArmyMarkerVisibility(paint: false);
            _lockFreeArmyStructureFingerprint = structFp;
            _hydratedLockFreeArmyVersion = -1;
        }
        else if (createdOrRemoved)
        {
            CoverSharedProvincesLockFree(playerId);
            RefreshArmyMarkerVisibility(paint: false);
            _hydratedLockFreeArmyVersion = -1;
        }

        vanishStep.Dispose();
        allocNow = GC.GetAllocatedBytesForCurrentThread();
        ArmyAllocated[2] += allocNow - allocAt;
        allocAt = allocNow;
        using (new FrameSeams.Step("army paint")) PaintArmyCountersOnScreen();
        ArmyAllocated[3] += GC.GetAllocatedBytesForCurrentThread() - allocAt;
        _lastCombatSyncHours = visual.ElapsedHours;
        FinishCounterPass();
        _lastLockFreeArmyVersion = visual.Version;
        _lastLockFreeArmyHours = visual.ElapsedHours;
        _lastLockFreeArmyMapRev = visual.MapRevision;
        _lastLockFreeArmyFog = fogActive;
        _lastLockFreeArmyShownNation = ShownCountryId;
        _lastLockFreeArmyFlat = _flatMap;
        _lastLockFreeArmySelectionHash = selectionHash;
        _touchArmyDirty = true;
        RequestMapRedraw();
    }

    internal void HydrateLockFreeMarkerStacks(Simulation.Campaign campaign)
    {
        if (campaign is null || _lastLockFreeArmyVersion <= 0 ||
            _hydratedLockFreeArmyVersion == _lastLockFreeArmyVersion)
            return;

        _lockFreeArmyLookup.Clear();
        var armies = campaign.Armies;
        for (var i = 0; i < armies.Count; i++)
            _lockFreeArmyLookup[armies[i].Id] = armies[i];

        foreach (var marker in _armyStacks.Values)
        {
            if (!marker.IsLockFreeSynced || marker.Node is null || !IsInstanceValid(marker.Node)) continue;
            if (marker.Stack.Count != marker.LockFreeArmyIds.Count)
            {
                marker.Stack.Clear();
                for (var k = 0; k < marker.LockFreeArmyIds.Count; k++)
                    if (_lockFreeArmyLookup.TryGetValue(marker.LockFreeArmyIds[k], out var army))
                        marker.Stack.Add(army);
                _armyByMarker[marker.Node] = marker.Stack;
            }
            if (marker.DisplayStack.Count != marker.LockFreeDisplayArmyIds.Count)
            {
                marker.DisplayStack.Clear();
                for (var k = 0; k < marker.LockFreeDisplayArmyIds.Count; k++)
                    if (_lockFreeArmyLookup.TryGetValue(marker.LockFreeDisplayArmyIds[k], out var army))
                        marker.DisplayStack.Add(army);
            }
        }
        _hydratedLockFreeArmyVersion = _lastLockFreeArmyVersion;
    }

    private bool ShouldShowLockFreeStack(in VisualArmyStack stack, int playerId, string mode, bool fogActive)
    {
        if (fogActive && !stack.VisibleToPlayer) return false;
        if (string.Equals(mode, "all", StringComparison.Ordinal)) return true;
        if (string.Equals(mode, "ours", StringComparison.Ordinal))
            return playerId >= 0 && stack.NationId == playerId;
        return (playerId >= 0 && (stack.CounterStance == StancePlayer || stack.CounterStance == StanceAlly)) ||
               stack.NationId == ShownCountryId ||
               _lockFreeWarMapIndices.Contains(stack.NationMapIndex);
    }

    private static (float Latitude, float Longitude) ArmyPresentationLocationFromSnapshot(
        ProvinceTopology topology, in VisualArmyStack stack)
    {
        if (topology is not null && stack.LocationId > 0 && stack.LocationId <= topology.ProvinceCount)
        {
            var start = topology.CenterOf(stack.LocationId);
            if (stack.NextProvinceId > 0 && stack.NextProvinceId <= topology.ProvinceCount)
            {
                var next = topology.CenterOf(stack.NextProvinceId);
                var t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp(stack.MarchProgress, 0f, 1f));
                var dLon = next.Longitude - start.Longitude;
                if (dLon > 180f) dLon -= 360f;
                else if (dLon < -180f) dLon += 360f;
                var lon = start.Longitude + dLon * t;
                if (lon > 180f) lon -= 360f;
                else if (lon <= -180f) lon += 360f;
                return (Mathf.Lerp(start.Latitude, next.Latitude, t), lon);
            }
            return start;
        }
        return (stack.FallbackLatitude, stack.FallbackLongitude);
    }

    private void CreateArmyStackMarkerFromSnapshot(
        ArmyStackMarker marker, in VisualArmyStack st, string colorHex)
    {
        var initialPos = ArmyMarkerPositionFromCachedGeo(marker);
        var stackName = CounterNotes ? $"DivisionStack_{st.NationTag}_{st.LeadProvinceId}_{st.LeadArmyId}" : "";
        var node = new Node3D { Position = initialPos };
        if (CounterNotes) node.Name = stackName;
        _armyRoot.AddChild(node);
        marker.Node = node;
        marker.CachedNodeName = stackName;
        marker.TargetPosition = initialPos;
        marker.DisplayPosition = initialPos;
        marker.NationId = st.NationId;
        marker.TemplateId = st.TemplateId;
        (marker.NamedTag, marker.NamedProvinceId, marker.NamedArmyId) = (st.NationTag, st.LeadProvinceId, st.LeadArmyId);
        marker.FlagVisualId = FlagThisSync(st.NationTag).Id;

        var plate = new Sprite3D
        {
            Texture = CounterTextureThisSync(in st, colorHex, marker.FlagVisualId, out var drawn),
            PixelSize = CounterPlatePixelSize * _counterScale,
            FixedSize = false,
            Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
            AlphaCut = SpriteBase3D.AlphaCutMode.Discard,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Modulate = Colors.White
        };
        node.AddChild(plate);
        marker.Plate = plate;
        if (!drawn) marker.FlagVisualId = ulong.MaxValue;
        marker.FullPlateTexture = plate.Texture;
        marker.Glow = AttachSelectionGlow(plate, 176, 104, 0);
        // Pooled counters keep theirs; a new one gets its bars when it is first on screen (EnsureConditionBars).
        marker.ConditionBars = null;

        var divisions = new Label3D
        {
            Name = "DivisionCount",
            Text = "",
            Font = PresentationFonts.For("map.counters"), FontSize = CounterFontSize(44),
            PixelSize = CounterTextPixelSize * _counterScale,
            LineSpacing = -10f,
            Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
            FixedSize = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            OutlineSize = Mathf.RoundToInt(8 * _counterScale),
            Modulate = Ui.Colour("military.ready"),
            OutlineModulate = Ui.Colour("globe.label_outline"),
            Position = Vector3.Zero,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
            RenderPriority = 20,
            NoDepthTest = true
        };
        node.AddChild(divisions);
        marker.Count = divisions;
        SizeArmyCounter(marker);

        if (CounterNotes) NoteArmies(node, marker.LockFreeArmyIds, marker.LockFreeProvinceId);
    }

    /// <summary>
    /// Names and notes on the counters' nodes, read by the visual regressions (Tools/VisualTests) and by nothing else.
    /// Every note makes an array or a name for the engine that the collector must finalise, and an army writes them each
    /// time it changes province: in a world at war that was most of what the map's sync threw away. A player's build
    /// has none.
    /// </summary>
    private static readonly bool CounterNotes = OS.IsDebugBuild();

    private static void NoteArmies(Node3D node, List<int> armies, int province)
    {
        var ids = new Godot.Collections.Array<int>();
        for (var k = 0; k < armies.Count; k++) ids.Add(armies[k]);
        node.SetMeta("actual_army_ids", ids);
        node.SetMeta("province_id", province);
    }

    private void CoverSharedProvincesLockFree(int playerId)
    {
        _coveredCounters.Clear();
        _provinceLeader.Clear();
        foreach (var (bucket, marker) in _armyStacks)
        {
            if (bucket.Item2 <= 0 || marker.Node is null || marker.LockFreeDivisions <= 0f) continue;
            if (!_provinceLeader.TryGetValue(bucket.Item2, out var leader))
            {
                _provinceLeader[bucket.Item2] = marker;
                continue;
            }
            var mine = marker.LockFreeDivisions;
            var theirs = leader.LockFreeDivisions;
            var wins = mine > theirs + 0.01f ||
                       (MathF.Abs(mine - theirs) <= 0.01f &&
                        (marker.NationId == playerId ||
                         (leader.NationId != playerId && marker.NationId < leader.NationId)));
            if (wins)
            {
                _coveredCounters.Add(leader.Node);
                _provinceLeader[bucket.Item2] = marker;
            }
            else
            {
                _coveredCounters.Add(marker.Node);
            }
        }
        if (_flatMap) _coveredCounters.Clear();
        foreach (var node in _coveredCounters)
            if (IsInstanceValid(node) && node.Visible) node.Visible = false;
    }

    /// <summary>
    /// The number and the condition bars of every counter that can be seen now. Each set of bars is a picture of
    /// its own for every mix of organisation, strength and status, and a world at war has more mixes than the cache
    /// holds: painted for all the counters there are, they came to 160 pictures a second on the S22 - 5.5 MB/s of
    /// garbage - with the camera too far out to show one of them. A counter that comes into view is painted by the
    /// visibility pass, and whatever the frame's budget cuts off is left for the next one.
    /// </summary>
    private void PaintArmyCountersOnScreen()
    {
        _lockFreeLabelBudgetPending = false;
        if (!IsInstanceValid(_armyRoot) || !_armyRoot.Visible) return;
        var clock = System.Diagnostics.Stopwatch.GetTimestamp();
        var painted = 0;
        foreach (var marker in _armyStacks.Values)
        {
            if (!marker.IsLockFreeSynced || marker.DisplayStack.Count != 0) continue;
            if (marker.Node is null || !IsInstanceValid(marker.Node) || !marker.Node.Visible) continue;
            if (painted > 0 &&
                System.Diagnostics.Stopwatch.GetElapsedTime(clock).TotalMilliseconds >= ActiveLabel3dFrameBudgetMs())
            {
                _lockFreeLabelBudgetPending = true;
                return;
            }
            if (PaintArmyCount(marker)) painted++;
            var built = _conditionTexturesBuilt;
            ApplyLockFreeArmyConditionBars(marker);
            if (_conditionTexturesBuilt != built) painted++;
        }
    }

    /// <summary>The counter's number; true when its text had to be laid out again.</summary>
    private bool PaintArmyCount(ArmyStackMarker marker)
    {
        var divCount = Mathf.CeilToInt(marker.LockFreeDivisions);
        var menTenths = (int)MathF.Round(marker.LockFreePersonnel / 100f);
        if (marker.ShownDivisions == divCount && marker.ShownMenTenths == menTenths) return false;
        var divChanged = marker.ShownDivisions != divCount;
        marker.ShownDivisions = divCount;
        marker.ShownMenTenths = menTenths;
        var text = MarkerTextCache.ArmyCount(divCount, menTenths, marker.ShownCompact);
        if (string.Equals(marker.CountText, text, StringComparison.Ordinal)) return false;
        marker.CountText = text;
        if (divChanged) InvalidateFlatCounterDensity();
        if (marker.Count is null || !marker.Count.Visible ||
            !(!_flatMap || marker.DisplayProvinces <= 1 || marker.Plate?.Visible == true) ||
            string.Equals(marker.Count.Text, text, StringComparison.Ordinal)) return false;
        marker.Count.Text = text;
        return true;
    }

    /// <summary>
    /// The sprite the bars are drawn in, made when it is first needed: a sprite holds a mesh of its own - three buffers
    /// and their book-keeping in a phone's driver - and most of the world's counters are never looked at.
    /// </summary>
    private static void EnsureConditionBars(ArmyStackMarker marker)
    {
        if (marker.ConditionBars is not null) return;
        marker.ConditionBars = new Sprite3D
        {
            Name = "OrganisationEquipmentBars",
            Layers = marker.Plate.Layers,
            Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
            RenderPriority = 10,
            NoDepthTest = true,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.Linear,
            FixedSize = marker.Plate.FixedSize,
            PixelSize = marker.Plate.PixelSize
        };
        marker.Node.AddChild(marker.ConditionBars);
    }

    private void ApplyLockFreeArmyConditionBars(ArmyStackMarker marker)
    {
        var visible = marker.Plate.Visible && !(_flatMap && _flatStrategicCounters) && marker.LockFreeConditionKnown;
        if (visible) EnsureConditionBars(marker);
        if (marker.ConditionBars is not null && marker.ConditionBars.Visible != visible)
            marker.ConditionBars.Visible = visible;
        if (!visible) { marker.ConditionKey = -1; return; }

        RefreshConditionPalette();
        var key = ((int)marker.LockFreeOrgBin, (int)marker.LockFreeStrBin, marker.LockFreeConditionFlags, marker.LockFreeCounterStance);
        var hashKey = HashCode.Combine(key.Item1, key.Item2, key.Item3, key.Item4);
        if (marker.ConditionKey == hashKey && marker.ConditionBars.Texture is not null) return;
        marker.ConditionKey = hashKey;

        Texture2D texture;
        if (_conditionTextures.TryGetValue(key, out var cached))
        {
            texture = cached.Texture;
            if (cached.Node != _conditionLru.First)
            {
                _conditionLru.Remove(cached.Node);
                _conditionLru.AddFirst(cached.Node);
            }
        }
        else
        {
            texture = BuildArmyOverlayTexture(key.Item1, key.Item2, key.Item3, key.Item4);
            var lruNode = _conditionLru.AddFirst(key);
            _conditionTextures[key] = (texture, lruNode);
            while (_conditionLru.Count > ConditionTextureCap && _conditionLru.Last is { } oldest)
            {
                _conditionLru.RemoveLast();
                if (_conditionTextures.Remove(oldest.Value, out var evicted))
                    evicted.Texture?.Dispose();
            }
        }
        if (marker.ConditionBars.Texture != texture) marker.ConditionBars.Texture = texture;
        var targetScale = new Vector3(176f / ConditionCanvasWidth, 104f / ConditionCanvasHeight, 1f);
        if (marker.ConditionBars.Scale != targetScale) marker.ConditionBars.Scale = targetScale;
    }

    private void SyncBattleMarkersLockFree(ProvinceTopology topology, WorldVisualState visual)
    {
        if (!IsInstanceValid(_battleRoot)) return;
        EnsureBattleBadgeMultiMesh();
        if (!ReferenceEquals(_battleAnchorMap, topology))
        {
            _battleAnchorMap = topology;
            _battleAnchors = new ProvinceBoundaryAnchor(topology);
        }

        var fogActive = FogOfWarActive;
        _activeBattleIds.Clear();
        for (var i = 0; i < visual.BattleCount; i++)
        {
            ref readonly var item = ref visual.Battles[i];
            if (!fogActive || item.VisibleToPlayer)
                _activeBattleIds.Add(item.BattleId);
        }

        _finishedBattleIds.Clear();
        foreach (var id in _battleMarkers.Keys)
            if (!_activeBattleIds.Contains(id)) _finishedBattleIds.Add(id);
        foreach (var old in _finishedBattleIds)
        {
            _battleMarkers.Remove(old);
            _battleReadouts.Remove(old);
        }

        _battleBadgeMaterial?.SetShaderParameter(FrameUniform.QualityTier, CurrentShaderQualityTier());

        BeginBattleVfxFrame();
        var playerId = !visual.ObserverMode ? visual.PlayerId : -1;
        for (var i = 0; i < visual.BattleCount; i++)
        {
            ref readonly var item = ref visual.Battles[i];
            if (!_activeBattleIds.Contains(item.BattleId)) continue;
            if (!GlobeLineSanity.TryValidateProvinceId(item.ProvinceId, topology.ProvinceCount, topology.ProvinceCenterCell))
                continue;
            if (!_battleMarkers.TryGetValue(item.BattleId, out var marker))
            {
                marker = new BattleMarkerEntry { BattleId = item.BattleId };
                _battleMarkers[item.BattleId] = marker;
            }
            UpdateLockFreeBattleMarker(marker, in item, topology, playerId, fogActive);
            RecordBattleArrows(topology, item.ProvinceId,
                visual.BattleAttackers.AsSpan(item.AttackerStart, item.AttackerCount), playerId, item.AttackerProgress);
        }
        CommitBattleVfxMeshes();

        _lastLockFreeBattleHours = visual.ElapsedHours;
        _lastLockFreeBattleCount = visual.BattleCount;
        _lastLockFreeBattleFog = fogActive; _lastLockFreeBattleViewer = visual.PlayerId;
        FinishBattleMarkers();
        RequestMapRedraw();
    }

    private void UpdateLockFreeBattleMarker(
        BattleMarkerEntry marker,
        in Simulation.VisualBattleItem item,
        Simulation.ProvinceTopology topology,
        int playerId,
        bool fogActive)
    {
        var location = topology.CenterOf(item.ProvinceId);
        if (!GlobeLineSanity.IsValidGeo(location.Latitude, location.Longitude)) return;
        var origin = 0;
        if (item.BestOriginProvinceId > 0 &&
            GlobeLineSanity.TryValidateProvinceId(item.BestOriginProvinceId, topology.ProvinceCount, topology.ProvinceCenterCell) &&
            _battleAnchors.TryFind(item.ProvinceId, item.BestOriginProvinceId, out var border) &&
            GlobeLineSanity.IsValidGeo(border.Latitude, border.Longitude))
        {
            location = BadgeOnArrow(location, topology.CenterOf(item.BestOriginProvinceId), border);
            origin = item.BestOriginProvinceId;
        }

        marker.ProvinceId = item.ProvinceId;
        marker.AttackingProvinceId = origin;
        marker.Latitude = location.Latitude;
        marker.Longitude = location.Longitude;
        marker.Normal = GlobeLineSanity.TrySafeNormalize(ToNum(SurfacePoint(location.Latitude, location.Longitude, 1f)), out var unitNorm)
            ? ToGd(unitNorm)
            : Vector3.Up;

        var own = playerId >= 0 && (item.AttackerId == playerId || item.DefenderId == playerId);
        var detailed = !fogActive || own;
        var attacks = !own || item.AttackerId == playerId;
        var share = detailed
            ? (attacks ? item.AttackerProgress : 1f - item.AttackerProgress)
            : (attacks ? item.AssessmentAttackerShare : item.AssessmentDefenderShare);
        var momentum = detailed ? (attacks ? item.Momentum : -item.Momentum) : 0f;
        var pocketAlert = detailed && (item.HasPocketCollapse || item.HasEncircledDefenders);
        var known = detailed && (item.AssessmentKnown || item.HasRounds);
        var tone = !detailed || !item.AssessmentKnown ? "text.muted" : !own ? "state.info" :
            share > .55f ? "state.positive" : share < .45f ? "state.negative" : "state.warning";
        _battleReadouts[item.BattleId] = (known ? MarkerTextCache.Percent(share) : "?", share, tone);

        var attColor = MarkerTextCache.Colour(item.AttackerColorHex, Ui.Colour("state.negative"));
        var defColor = MarkerTextCache.Colour(item.DefenderColorHex, Ui.Colour("state.info"));

        marker.Share = known ? Math.Clamp(share, 0f, 1f) : -1f;
        marker.DisplayPercent = known ? MathF.Round(Math.Clamp(share, 0f, 1f) * 100f) : -1f;
        marker.Flags = BattleBadgeGpu.PackFlags(known, pocketAlert, thirdPartyInfo: known && !own, momentum);
        marker.AttackerColor = attColor;
        marker.PackedDefenderColor = BattleBadgeGpu.PackDefenderColor(defColor);
    }

    private void RefreshCountryLabelPlacementLockFree(CampaignRenderSnapshot snap)
    {
        if (_deferredLabelAnchors is { } deferredAnchors && _labelTask is null)
        {
            BuildCountryLabels(deferredAnchors, _deferredLabelNations, _deferredLabelNamesStamp);
            return;
        }
        if (_labelTask is not null)
        {
            if (!_labelTask.IsCompleted) return;
            if (_labelTask.IsCompletedSuccessfully)
                BuildCountryLabels(_labelTask.Result.Anchors, _labelTask.Result.Nations, _labelTaskNamesStamp);
            else if (_labelTask.IsFaulted)
                GD.PushWarning("[dof] country names could not be re-placed: " +
                               _labelTask.Exception?.GetBaseException().Message);
            _labelTask = null;
            return;
        }

        if (_provinceTopology is null || _labelOwner is null) return;
        if (snap.ProvinceOwner is not { Length: > 0 } owners || snap.Nations.Length == 0) return;
        if (_labelRevision == snap.MapRevision) return;
        var nowMsec = Time.GetTicksMsec();
        if (nowMsec < _nextCountryLabelPlaceMsec) return;
        _labelRevision = snap.MapRevision;

        var moved = false;
        var len = Math.Min(owners.Length, _labelOwner.Length);
        for (var province = 1; province < len; province++)
            if (owners[province] != _labelOwner[province]) { moved = true; break; }
        if (!moved) return;

        var nationSnap = new NationLabelSnapshot[snap.Nations.Length];
        for (var i = 0; i < snap.Nations.Length; i++)
        {
            var n = snap.Nations[i];
            nationSnap[i] = new NationLabelSnapshot(n.MapIndex, n.Tag, n.MapName, n.AtlasLabel);
        }
        _labelOwner = owners;
        var fastForward = !snap.IsPaused && snap.Speed >= 7;
        _nextCountryLabelPlaceMsec = nowMsec + (Platform.PlatformProfile.Current?.IsTouchPrimary == true
            ? 850UL
            : (fastForward ? 650UL : 400UL));
        var cells = _provinceTopology.CellToProvince;
        var width = _provinceTopology.Width;
        var height = _provinceTopology.Height;
        _labelTaskNamesStamp = snap.NamesStamp;
        _labelTask = Task.Run(() => (BuildCountryLabelAnchorsWorker(owners, cells, width, height), nationSnap));
    }
}
