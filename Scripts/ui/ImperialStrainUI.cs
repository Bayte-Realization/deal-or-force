// SPDX-License-Identifier: GPL-3.0-only
using System.Linq;
using DealOrForce.Simulation;
using Godot;
using static DealOrForce.Simulation.ImperialStrainReport;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // Both country cards share this entry point, including when emergency relief is unavailable.
    private void AddCrisisReview(VBoxContainer rows, Nation nation)
    {
        var world = _campaign;
        bool Available() => ReferenceEquals(_campaign, world) && MayRespondToCrisis(world, nation) &&
            world.FeatureEnabled("domestic_crises") && MechanicFeatures.ScreenEnabled(world, "Laws") &&
            CampaignUiCatalog.For("Laws").Tabs.Any(tab => tab.Id == "Crises");
        if (!Available()) return;
        void Review()
        {
            if (!Available() || !rows.IsVisibleInTree()) return;
            EnsureScreen("policy", BuildPolicyWorkspace);
            _policyTab = "Crises";
            _policySearch.Text = _policySelected = _policyConfirmation = _crisisResponseConfirmation = "";
            _policyPreviewScroll.ScrollVertical = _policyOptionsScroll.ScrollVertical = 0;
            OpenScreen("Laws");
        }
        var open = ActionButton("Open crisis response", () => NavigateWorkspace(rows, Review), 0, 44);
        open.Name = "OutlookCrisisResponse";
        open.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        open.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        rows.AddChild(open);
    }

    private ImperialStrainReport AddImperialStrain(Nation nation, string query)
    {
        if (query.Length != 0 || !MayRespondToCrisis(_campaign, nation)) return null;
        var report = ImperialStrainReport.Read(_campaign, nation, _campaign.StateByMapIndex(_crisisSelectedRegion));
        if (report is null) return null;
        PolicyHeading(_policyOptions, "Imperial overstretch");
        PolicyText(_policyOptions, Summary(report.Total, _campaign.Defines.BaseImperialCapacity), "text.accent");
        var estimate = report.Estimate();
        PolicyText(_policyOptions, estimate.Description);
        GroupLine("strain.acceptance", report.Acceptance);
        GroupLine("strain.political", report.Politics);
        if (report.SubjectCount > 2)
        {
            var names = string.Join(", ", SubjectSystem.SubjectsOf(_campaign, nation).Take(3).Select(n => n.DisplayName));
            PolicyText(_policyOptions, Loc.Format("strain.subjects", report.SubjectCount,
                Figure(report.SubjectWeight), report.SubjectCount > 3 ? names + "…" : names));
        }
        if (report.Best is { } best) AddStrainReview(nation, best, estimate.Impact());
        else ExplainUnavailable(report, estimate, nation);
        return report;

        void GroupLine(string key, ImperialStrainReport.Group group)
        {
            if (group.Leader is null) return;
            PolicyText(_policyOptions, Loc.Format(key, Figure(group.Weight), group.Leader.DisplayName, Figure(group.Largest)));
        }
    }

    private void ExplainUnavailable(ImperialStrainReport report, Outlook estimate, Nation nation)
    {
        PolicyText(_policyOptions, estimate.Impact(), "text.bright");
        PolicyText(_policyOptions, report.WaitingNote(), "state.warning");
        var running = SituationReport.Conciliation(_campaign, nation);
        if (running is not null) PolicyText(_policyOptions, running.Summary);
        if (running is null && report.WaitingForCredit is null)
            PolicyText(_policyOptions, "strain.none");
    }

    private void AddStrainReview(Nation nation, Measure best, string impact)
    {
        var world = _campaign;
        var text = StrainProposal(world.Defines, best);
        if (impact.Length > 0) text += " " + impact;
        PolicyText(_policyOptions, text, "text.bright");
        void Review()
        {
            if (!CurrentRecommendation(world, nation, best.Region)) return;
            _crisisSelectedRegion = best.Region.MapIndex;
            _crisisResponseConfirmation = "";
            ShowDomesticCrisisWorkspace();
            FitPolicyTypography();
            var target = _policyPreview.GetNodeOrNull<Button>(best.Autonomy ? "GrantRegionalAutonomy" : "ConciliateRegion");
            if (target is not null) SwayResponseView.Reveal(target);
        }
        var open = ActionButton("strain.review", () => NavigateWorkspace(_policyLayer, Review), 0, 44);
        open.Name = "ImperialStrainReview";
        open.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        open.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _policyOptions.AddChild(open);
    }

    private static string StrainProposal(Defines d, Measure best) => best.Autonomy
            ? Loc.Format("strain.grant", best.Region.DisplayName, Figure(best.Reduction),
                Figure(d.AutonomyPoliticalCost), Fmt.Money(best.Price))
            : Loc.Format("strain.settle", best.Region.DisplayName, Figure(best.Reduction),
                DomesticCrises.ConciliationDuration(d), Fmt.Money(best.Price));

    private bool CurrentRecommendation(Campaign world, Nation nation, ScenarioState region) =>
        ReferenceEquals(world, _campaign) && _policyTab == "Crises" && MayRespondToCrisis(world, nation) &&
        region.NationMapIndex == nation.MapIndex && ReferenceEquals(world.StateByMapIndex(region.MapIndex), region);

    private void ShowRegionStrain(ImperialStrainReport report)
    {
        if (report is not { SelectedWeight: > 0f }) return;
        var label = report.SelectedPolitical ? "strain.local_politics" : "strain.local_acceptance";
        PolicyText(_policyPreview, Loc.Format(label, Figure(report.SelectedWeight)), "text.accent");
    }

    private void DescribeRegionalAutonomy(Nation nation, ScenarioState region)
    {
        var d = _campaign.Defines;
        if (!ConquestAcceptance.Unentitled(_campaign, nation, region))
        {
            PolicyText(_policyPreview, Loc.Format("strain.local_autonomy", Fmt.Percent(d.AutonomyRevenueShare)));
            return;
        }
        PolicyText(_policyPreview, Loc.Format(
            "Costs {0} political points now and {1} a week: the region keeps {2} of its taxes. It weighs {3} as much in imperial overstretch, takes in less grievance and comes to accept the state twice as fast.",
            d.AutonomyPoliticalCost.ToString("0"), Fmt.Money(RegionalAutonomy.WeeklyPrice(_campaign, nation, region)),
            Fmt.Percent(d.AutonomyRevenueShare), Fmt.Percent(d.AutonomyOverstretchWeight)));
    }
}
