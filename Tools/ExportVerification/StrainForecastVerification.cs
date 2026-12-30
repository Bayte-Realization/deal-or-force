// SPDX-License-Identifier: GPL-3.0-only
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Requires an isolated, paused save of a state above its administrative capacity.
    private async Task VerifyStrainForecast(DealOrForceGame game, Campaign world)
    {
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        var n = world.Player;
        var before = CampaignFingerprint.Of(world);
        var report = ImperialStrainReport.Read(world, n);
        Check(report is not null, "fixture has an inspectable administrative burden");
        if (report is null) return;
        game.VerificationInspectPick(new GlobePick(n, null, -1, n.CapitalLatitude, n.CapitalLongitude));
        LiveButton(game, "CountryPageOverview").EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.25);
        bool touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        await PressRosterTarget(LiveButton(game, "OutlookCrisisResponse"), "open responses", touch);
        await Wait(.35);
        var labels = game.FindChildren("*", "Label", true, false).OfType<Label>()
            .Where(item => item.IsVisibleInTree()).Select(item => item.Text).ToList();
        var estimate = report.Estimate();
        Check(labels.Contains(estimate.Description), "crises show the same capped pressure as the simulation");
        await Capture("imperial-load");
        await VerifyStrainAction(game, report, labels, touch);
        GD.Print($"LOAD_REVIEW total={report.Total} raw={estimate.BeforeModifiers} current={estimate.Current} " +
            $"after={estimate.Projected} ceiling={estimate.Threshold} available={report.Best is not null}");
        Check(world.IsPaused && world.Commands.Count == 0 && before == CampaignFingerprint.Of(world),
            "inspecting the action makes no commitment");
    }

    private async Task VerifyStrainAction(DealOrForceGame game, ImperialStrainReport report,
        System.Collections.Generic.List<string> labels, bool touch)
    {
        var estimate = report.Estimate();
        if (report.Best is { } best)
        {
            string impact = estimate.Impact();
            Check(impact.Length == 0 || labels.Any(line => line.Contains(impact)),
                "the recommendation explains the resulting percentage or the cap");
            await PressRosterTarget(LiveButton(game, "ImperialStrainReview"), "review measure", touch);
            await Wait(.35);
            var button = LiveButton(game, best.Autonomy ? "GrantRegionalAutonomy" : "ConciliateRegion");
            Check(!button.Disabled && game.VerificationCrisisRegion == best.Region.MapIndex,
                "review leads to the proposed region and an enabled action");
            Check(VisibleWithoutScrolling(button), "the proposal reveals the entire action");
            await Capture("imperial-review");
        }
        else
        {
            var note = report.WaitingNote();
            var cap = estimate.Impact();
            Check(note.Length == 0 || labels.Contains(note), "amount of missing credit is visible");
            Check(cap.Length == 0 || labels.Contains(cap), "the cap is explained even without a proposal");
        }
    }

    private static bool VisibleWithoutScrolling(Control item)
    {
        var rect = item.GetGlobalRect();
        for (var parent = item.GetParent(); parent is not null; parent = parent.GetParent())
            if (parent is ScrollContainer pane && !pane.GetGlobalRect().Grow(1).Encloses(rect)) return false;
        return item.GetViewportRect().Grow(1).Encloses(rect);
    }
}

public partial class DealOrForceGame
{
    internal int VerificationCrisisRegion => _crisisSelectedRegion;
}
