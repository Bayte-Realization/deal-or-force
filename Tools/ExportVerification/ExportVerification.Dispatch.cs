// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Registration order decides precedence when the runner combines options.
    // The normal launch path does not instantiate the opt-in check lists.
    private enum VerificationFinish { Continue, Report, OwnExit, Benchmark }
    private enum CheckAccess { Public, Development, Isolated, IsolatedDevelopment }

    private readonly record struct Probe(string Option, Func<Task> Run, CheckAccess Access = CheckAccess.Public)
    {
        public VerificationFinish Finish { get; init; } = VerificationFinish.Report;
        public bool Drain { get; init; }
        public string ProfileError { get; init; }
        public string RenderingError { get; init; }

        public bool Enabled(bool development) => Access switch
        {
            CheckAccess.Development => development,
            CheckAccess.Isolated => HasIsolatedDocuments,
            CheckAccess.IsolatedDevelopment => development && HasIsolatedDocuments,
            _ => true
        };
    }

    private static string VerificationArgument(string[] args, string name)
    {
        int at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    private async Task<VerificationFinish> RunMatchingProbe(IEnumerable<Probe> group, string[] args, bool development)
    {
        foreach (var probe in group)
        {
            if (!args.Contains(probe.Option) || !probe.Enabled(development)) continue;
            if (probe.ProfileError != null && !HasIsolatedDocuments)
                throw new InvalidOperationException(probe.ProfileError);
            if (probe.RenderingError != null)
                Check(DisplayServer.GetName() != "headless", probe.RenderingError);
            await probe.Run();
            if (probe.Drain) await DrainVerificationResources();
            if (probe.Finish != VerificationFinish.Continue) return probe.Finish;
        }
        return VerificationFinish.Continue;
    }

    private async Task DrainVerificationResources(double delay = .3)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        await Wait(delay);
    }

    // Validate before touching a preference or loading a different world.
    private static void PrepareVerificationSettings(string[] args)
    {
        PrepareIslandInspection(args);
        PrepareCoastalUnion(args);
        string[] styles = {
            "--verify-map-styles", "--verify-player-feedback-only", "--verify-scenario-peer",
            "--verify-decision-documents-only", "--verify-nuclear-target-only", "--verify-construction-placement-only",
            "--verify-nuclear-alert-only", "--verify-character-modding-only", "--verify-workshop-materials-only",
            "--verify-river-continuity-only", "--verify-country-rankings-only",
        };
        string[] placement = {
            "--verify-recruitment-placement-only", "--verify-alliance-review-only", "--verify-placement-resources-only",
        };
        bool scenario = styles.Any(args.Contains);
        bool orders = placement.Any(args.Contains);
        if (!HasIsolatedDocuments)
        {
            if (scenario)
                throw new InvalidOperationException("Style verification requires an isolated documents profile.");
            if (orders)
                throw new InvalidOperationException("Recruitment, alliance and placement resource verification require an isolated documents profile.");
            foreach (var (option, message) in PrivateCampaignOptions())
                if (args.Contains(option)) throw new InvalidOperationException(message);
        }
        if (scenario || orders) SettingsCatalog.Store("fresh_world_each_game", false);
        PrepareSeparateLandVerification(args);
    }

    private static IEnumerable<(string Option, string Message)> PrivateCampaignOptions()
    {
        yield return ("--verify-map-film-only", "Map film verification writes films: it requires an isolated documents profile.");
        yield return ("--verify-three-matters-only", "Three-matters verification switches settings and watches the world: it requires an isolated documents profile.");
        yield return ("--verify-region-touch-only", "Region interaction checks require an isolated documents profile.");
        yield return ("--verify-economy-cause-only", "Budget checks require an isolated documents profile.");
        yield return ("--verify-era-choices-only", "Era choices require an isolated documents profile.");
        yield return ("--verify-mod-recovery-only", "Mod profile recovery requires an isolated documents profile.");
        yield return ("--verify-input-routing-only", "Keyboard dispatch requires an isolated documents profile.");
        yield return ("--verify-blocked-actions-only", "Blocked orders help requires an isolated documents profile.");
        yield return ("--verify-dispatch-style-only", "Dispatch styling requires an isolated documents profile.");
        yield return ("--verify-region-ink-only", "Regional lettering requires an isolated documents profile.");
        yield return ("--verify-households-only", "Household verification requires an isolated documents profile.");
        yield return ("--verify-army-strip-only", "Army bar verification requires an isolated documents profile.");
        yield return ("--verify-plan-removal-only", "Plan review requires an isolated documents profile.");
        yield return ("--verify-army-workspace-only", "Army workspace checks requires an isolated documents profile.");
        yield return ("--verify-dispatch-inbox-only", "Dispatch and diplomatic inbox requires an isolated documents profile.");
        yield return ("--verify-deferred-decisions-only", "Decision history requires an isolated documents profile.");
        yield return ("--verify-room-menu-only", "Network menu checks require an isolated documents profile.");
        yield return ("--verify-local-relief-only", "Local relief requires an isolated documents profile.");
        yield return ("--verify-battle-workspace-only", "Battle workspace requires an isolated documents profile.");
        yield return ("--verify-first-steps-only", "First steps requires an isolated documents profile.");
        yield return ("--verify-phone-agenda-only", "Phone decisions requires an isolated documents profile.");
        yield return ("--verify-formation-seat-only", "Nation formation permissions requires an isolated documents profile.");
        yield return ("--verify-diplomacy-phone-only", "Mobile diplomacy checks requires an isolated documents profile.");
        yield return ("--verify-phone-formations-only", "Mobile nation formation checks requires an isolated documents profile.");
        yield return ("--verify-phone-support-only", "Mobile long-range unit controls requires an isolated documents profile.");
        yield return ("--verify-map-legibility-only", "Map label and fog verification requires an isolated documents profile.");
        yield return ("--verify-atlas-view-only", "Atlas comparison requires an isolated documents profile.");
        yield return ("--verify-lease-exit-only", "Lease verification requires an isolated documents profile.");
        yield return ("--verify-entry-request-only", "Troop entry verification requires an isolated documents profile.");
        yield return ("--verify-port-court-only", "Port court verification requires an isolated documents profile.");
        yield return ("--verify-landless-debt-only", "Landless debt verification requires an isolated documents profile.");
        yield return ("--verify-mission-watch-only", "Diplomatic mission watch requires an isolated documents profile.");
        yield return ("--verify-country-brief-only", "Country and movement headings requires an isolated documents profile.");
        yield return ("--verify-sway-response-only", "Influence response check requires an isolated documents profile.");
        yield return ("--verify-small-economy-only", "Small economy checks requires an isolated documents profile.");
        yield return ("--verify-war-continuation-only", "War continuation verification requires an isolated documents profile.");
        yield return ("--verify-peace-review-only", "Peace review verification requires an isolated documents profile.");
        yield return ("--verify-succession-brief-only", "Succession history verification requires an isolated documents profile.");
        yield return ("--verify-touch-guide-only", "Touch orders require an isolated documents profile.");
        yield return ("--verify-clock-dispatch-only", "Clock and journal verification requires an isolated documents profile.");
        yield return ("--verify-loading-recovery-only", "Loading recovery verification requires an isolated documents profile.");
        yield return ("--verify-observer-saved-world-only", "Observer saved-world verification writes and loads a save: it requires an isolated documents profile.");
    }
}
