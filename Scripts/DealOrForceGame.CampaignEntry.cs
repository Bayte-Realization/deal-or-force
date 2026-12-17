using System;
using System.Diagnostics;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>
/// Synchronous Frame-0 campaign-entry coordination between <see cref="DealOrForceGame"/>,
/// <see cref="BackgroundSimRunner"/>, and <see cref="GlobePresentation"/>.
/// Guarantees fresh <see cref="ProvinceVision"/>, <see cref="CampaignRenderSnapshot"/>,
/// <see cref="CampaignHudSnapshot"/>, <see cref="WorldVisualState"/>, visibility flags, and
/// complete globe visual sync BEFORE the very first campaign frame renders.
/// </summary>
public partial class DealOrForceGame
{
    private bool _wasCampaignVisualsActive;
    private Campaign _lastCampaignEntryCampaign;
    private int _lastCampaignEntryPlayerId = int.MinValue;
    private bool _lastCampaignEntryObserver;
    private bool _lastCampaignEntryWatchingWorld;

    /// <summary>
    /// Where a world nobody looks into opens: the Old World seen whole from the camera's own
    /// starting height - the Sahara in the middle, Europe above it, Africa below, Arabia and
    /// India to the right. The camera is created over 17 S 160 E, which is open Pacific.
    /// </summary>
    internal const float WorldOverviewLatitude = 25f;
    internal const float WorldOverviewLongitude = 20f;
    internal const float WorldOverviewDistance = 12.5f;

    private bool IsCampaignViewportActive() =>
        _campaign is not null &&
        _menuLayer is { Visible: false } &&
        (_pickerLayer is null || !_pickerLayer.Visible);

    private void SyncGlobeVisibilityFlags(bool allowAutoFlush = true)
    {
        if (_globe is null) return;
        var inCampaign = IsCampaignViewportActive();
        _globe.FogOfWarActive = inCampaign && !WatchingWorld;
        _globe.MilitaryMarkersEnabled = inCampaign;
        _globe.RegionIconsSuppressed = _pickerLayer is { Visible: true } || IsNewShellSuppressingRegionIcons();

        if (!inCampaign)
        {
            _wasCampaignVisualsActive = false;
            return;
        }
        if (!allowAutoFlush || !_startupComplete || _isLoading || _campaign is null || !_globe.IsMapPresentationReady)
            return;

        var playerId = _campaign.Player?.Id ?? -1;
        var needsFlush = !_wasCampaignVisualsActive ||
                         !ReferenceEquals(_lastCampaignEntryCampaign, _campaign) ||
                         _lastCampaignEntryPlayerId != playerId ||
                         _lastCampaignEntryObserver != _observerMode ||
                         _lastCampaignEntryWatchingWorld != WatchingWorld;
        if (needsFlush)
            PrepareCampaignEntryVisuals(frameOpeningView: false, snapCamera: false);
    }

    /// <param name="frameOpeningView">
    /// The campaign is being entered, so the camera goes where it opens: a player's capital, or
    /// the land overview when nobody plays and no country is watched. False for a change inside
    /// a campaign already on screen (a seat handed over, a country watched), which keeps the view.
    /// </param>
    private void PrepareCampaignEntryVisuals(bool frameOpeningView = false, bool snapCamera = true)
    {
        if (_campaign is null) return;
        var entryStarted = FirstFrameTrace.Enabled ? Stopwatch.GetTimestamp() : 0L;
        _lastFastHudRefreshMsec = 0;
        _observerMode = _campaign.ObserverMode || (_campaign.HumanSeats.Count == 0 && !_campaign.Nations.Any(n => n.IsHuman));

        var snapshotStarted = FirstFrameTrace.Enabled ? Stopwatch.GetTimestamp() : 0L;
        if (WantsBackgroundSimulation)
        {
            var alreadyAttached = _simRunner.IsActive && ReferenceEquals(_simRunner.Campaign, _campaign);
            EnsureBackgroundSimSynced();
            if (alreadyAttached)
                _simRunner.RefreshSnapshotNow();
        }
        else
        {
            if (_simRunner.Campaign is not null || _simRunner.IsActive)
                _simRunner.Stop();
            RefreshCampaignSnapshotSynchronously();
        }
        var snapshotFinished = FirstFrameTrace.Enabled ? Stopwatch.GetTimestamp() : 0L;

        if (_globe is null) return;
        var inCampaign = IsCampaignViewportActive();
        _globe.FogOfWarActive = inCampaign && !WatchingWorld;
        _globe.MilitaryMarkersEnabled = inCampaign;
        _globe.RegionIconsSuppressed = _pickerLayer is { Visible: true } || IsNewShellSuppressingRegionIcons();

        if (frameOpeningView)
        {
            if (!_observerMode && _campaign.Player is { } player)
                FocusNationCapital(player);
            else if (WatchingWorld)
                _globe.FocusOn(WorldOverviewLatitude, WorldOverviewLongitude, WorldOverviewDistance);
        }

        var flushStarted = FirstFrameTrace.Enabled ? Stopwatch.GetTimestamp() : 0L;
        var flushRan = _globe.IsMapPresentationReady;
        if (flushRan)
            _globe.FlushCampaignEntryVisuals(_simRunner, snapCamera: snapCamera);
        if (FirstFrameTrace.Enabled && inCampaign)
        {
            var flushFinished = Stopwatch.GetTimestamp();
            FirstFrameTrace.ArmEntry(entryStarted, snapshotStarted, snapshotFinished, flushStarted,
                flushFinished, flushRan, frameOpeningView, snapCamera, _observerMode);
        }

        _wasCampaignVisualsActive = inCampaign;
        _lastCampaignEntryCampaign = _campaign;
        _lastCampaignEntryPlayerId = _campaign.Player?.Id ?? -1;
        _lastCampaignEntryObserver = _observerMode;
        _lastCampaignEntryWatchingWorld = WatchingWorld;
    }

    // Opt-in diagnostic only. This does not change loading, rendering, simulation,
    // settings, or budgets. FramePostDraw means engine draw completed, not desktop presentation.
    private static class FirstFrameTrace
    {
        internal static readonly bool Enabled =
            string.Equals(Environment.GetEnvironmentVariable("DOF_TRACE_FIRST_FRAMES"), "1", StringComparison.Ordinal);
        private const int DrawCount = 6;
        private static Probe _entry, _cover;
        private static bool _subscribed;
        private static int _nextSequence;

        private sealed class Probe
        {
            internal readonly string Context;
            internal readonly long Began, Armed;
            internal readonly long[] Draws = new long[DrawCount];
            internal int Filled;
            internal Probe(string context, long began, long armed)
            {
                Context = context;
                Began = began;
                Armed = armed;
            }
        }

        internal static void ArmEntry(long began, long snapshotStarted, long snapshotFinished,
            long flushStarted, long flushFinished, bool flushRan, bool opening, bool snap, bool observer)
        {
            var label = FormattableString.Invariant(
                $"phase=campaign_entry opening={opening} snap={snap} observer={observer} snapshot_ms={Stopwatch.GetElapsedTime(snapshotStarted, snapshotFinished).TotalMilliseconds:F3} flush_ms={Stopwatch.GetElapsedTime(flushStarted, flushFinished).TotalMilliseconds:F3} flush_ran={flushRan}");
            Arm(ref _entry, label, began);
        }

        internal static void ArmCover()
        {
            if (Enabled) Arm(ref _cover, "phase=loading_cover_closed", Stopwatch.GetTimestamp());
        }

        private static void Arm(ref Probe slot, string label, long began)
        {
            var now = Stopwatch.GetTimestamp();
            var seq = ++_nextSequence;
            slot = new Probe($"seq={seq} {label}", began, now);
            // Log one anchor so a genuine hang is identifiable even if no further draw completes.
            DiagnosticLogs.Write("performance", FormattableString.Invariant(
                $"FIRST_FRAME_ARM {slot.Context} cpu_before_arm_ms={Stopwatch.GetElapsedTime(began, now).TotalMilliseconds:F3}"));
            if (_subscribed) return;
            Godot.RenderingServer.FramePostDraw += SampleDraw;
            _subscribed = true;
        }

        private static void SampleDraw()
        {
            var now = Stopwatch.GetTimestamp();
            Sample(ref _cover, now);
            Sample(ref _entry, now);
            if (_entry is not null || _cover is not null) return;
            Godot.RenderingServer.FramePostDraw -= SampleDraw;
            _subscribed = false;
        }

        private static void Sample(ref Probe slot, long now)
        {
            if (slot is not { } probe) return;
            probe.Draws[probe.Filled++] = now;
            if (probe.Filled < DrawCount) return;
            slot = null;
            var deltas = new System.Text.StringBuilder(64);
            for (var i = 1; i < DrawCount; i++)
            {
                if (i > 1) deltas.Append(',');
                deltas.Append(Stopwatch.GetElapsedTime(probe.Draws[i - 1], probe.Draws[i]).TotalMilliseconds
                    .ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
            }
            DiagnosticLogs.Write("performance", FormattableString.Invariant(
                $"FIRST_FRAME_DRAWS {probe.Context} from_start_ms={Stopwatch.GetElapsedTime(probe.Began, probe.Draws[0]).TotalMilliseconds:F3} from_arm_ms={Stopwatch.GetElapsedTime(probe.Armed, probe.Draws[0]).TotalMilliseconds:F3} draw_interval_ms={deltas}"));
        }
    }

    private void RefreshCampaignSnapshotSynchronously()
    {
        var campaign = _campaign;
        if (campaign is null) return;
        if (campaign.ProvinceMap is not null)
        {
            CampaignIntel.InvalidateActors(campaign);
            if (campaign.Player is { IsHuman: true } p)
                CampaignIntel.Vision(campaign, p.Id);
        }
        var nextVersion = Math.Max(1L, campaign.RenderSnapshot.Version + 1L);
        var snap = CampaignRenderSnapshot.Capture(campaign, campaign.RenderSnapshot, CountryRankings.Weights.Default, nextVersion);
        campaign.PublishRenderSnapshot(snap);
    }
}
