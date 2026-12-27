using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private string _policyConfirmation = "";

    private void ShowPolicyOptions()
    {
        if (_policyTab == "Crises") { ShowDomesticCrisisWorkspace(); return; }
        ClearPolicyRows(_policyOptions);
        _policyChoices.Clear();
        _policyOptions.AddThemeConstantOverride("separation", 8);
        _policyConfirmation = "";
        if (InspectedPolicyNation() is not { } nation) { RefreshPolicyPreview(); return; }
        if (_policyTab == "Course")
        {
            ShowNationalCourse(nation, _policyOptions);
            RefreshPolicyPreview(); return;
        }
        var choices = WorkspacePolicies().Where(p => p.Category == _policyCategory && PolicyMatchesSearch(p)).ToArray();
        if (choices.Length == 0)
        {
            PolicyText(_policyOptions, "Choose another section or clear your search.");
            _policySelected = ""; RefreshPolicyPreview(); return;
        }
        var current = PolicyIsAgenda ? PoliticalPolicyCatalog.Find(nation.Agenda?.Id, true) :
            PoliticalPolicies.Effective(nation, choices[0], _lawTarget, _lawRegion);
        if (!choices.Any(p => p.Id == _policySelected)) _policySelected =
            choices.FirstOrDefault(p => p.Id == current?.Id)?.Id ?? choices[0].Id;
        SectionRule(_policyOptions, _policyCategory, choices.Length.ToString());
        _policyOptions.AddThemeConstantOverride("separation", 3);
        foreach (var policy in choices)
        {
            bool enacted = current?.Id == policy.Id;
            string title = Tr(policy.Name);
            string caption = enacted ? title + "  ·  " + Tr("Currently in force") : title;
            var button = ActionButton("", () => SelectWorkspacePolicy(policy.Id), 0, 44, policy.Id == _policySelected);
            button.Name = "SelectPolicy_" + policy.Id;
            button.Text = caption;
            button.AccessibilityName = caption;
            button.Alignment = HorizontalAlignment.Left;
            button.ClipText = false;
            button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            button.TooltipText = Ui.Tip(caption + "\n\n" + Tr(policy.Description));
            button.AddThemeFontSizeOverride("font_size", Ui.Text(13));
            _policyOptions.AddChild(button);
            _policyChoices[policy.Id] = button;
        }
        // ActionButton already styled each new choice with its selection state.
        PaintPolicyChoices(current, restyle: false);
        RefreshPolicyPreview();
    }

    private bool PolicyMatchesSearch(PoliticalPolicy policy)
    {
        var query = _policySearch.Text.Trim();
        return query.Length == 0 || Tr(policy.Category).Contains(query, StringComparison.OrdinalIgnoreCase) ||
            Tr(policy.Name).Contains(query, StringComparison.OrdinalIgnoreCase) || policy.Id.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void SelectWorkspacePolicy(string id)
    {
        if (_policySelected == id || InspectedPolicyNation() is not { } nation) return;
        _policySelected = id; _policyConfirmation = ""; _policyWorkspaceFeedback.Visible = false;
        var p = PoliticalPolicyCatalog.Find(id, PolicyIsAgenda);
        PaintPolicyChoices(PolicyIsAgenda ? PoliticalPolicyCatalog.Find(nation.Agenda?.Id, true) :
            PoliticalPolicies.Effective(nation, p, _lawTarget, _lawRegion));
        _policyPreviewScroll.ScrollVertical = 0; RefreshPolicyPreview();
    }

    private void PaintPolicyChoices(PoliticalPolicy current, bool restyle = true)
    {
        foreach (var (id, button) in _policyChoices)
        {
            var selected = id == _policySelected;
            if (restyle) StyleButton(button, selected);
            button.AddThemeColorOverride("font_color", Ui.Colour(selected ? "text.accent" :
                current?.Id == id ? "state.positive" : "text.bright"));
        }
    }

    private void RefreshPolicyPreview()
    {
        if (_policyPreview is null || InspectedPolicyNation() is not { } n) return;
        InvalidateNationalPolicyPage();
        if (_policyTab == "Crises") return;
        var scroll = _policyPreviewScroll.ScrollVertical;
        ClearPolicyRows(_policyPreview);
        if (_policyTab == "Doctrines")
        {
            ShowDoctrinePreview(n);
            FitPolicyTypography();
            return;
        }
        if (_policyTab == "Course")
        {
            PolicyHeading(_policyPreview, "WHY THIS COURSE?");
            var memory = n.NationalCourse;
            PolicyStat(_policyPreview, "Established course", Tr(NationalCourseCatalog.Find(memory.Dominant)?.Name ?? memory.Dominant), "agenda");
            PolicyStat(_policyPreview, "Time under this course", Simulation.Loc.Format("{0} days", memory.AgeDays), "history");
            PolicyStat(_policyPreview, "Institutional inertia", Fmt.Percent(memory.Entrenchment), "government");
            PolicyStat(_policyPreview, "Pressure for change", Fmt.Percent(memory.Shock), "stability");
            if (memory.ShockReason.Length > 0 && memory.Shock > .01f)
                PolicyStat(_policyPreview, "Last significant shock", Tr(memory.ShockReason), "agenda");
            if (memory.Challenger.Length > 0)
            {
                PolicyStat(_policyPreview, "Emerging course", Tr(NationalCourseCatalog.Find(memory.Challenger)?.Name ?? memory.Challenger), "agenda");
                PolicyText(_policyPreview, Simulation.Loc.Format("In the lead for {0} days.", memory.ChallengerDays));
            }
            PolicyText(_policyPreview, "Laws, living conditions and great events shape it over the years.");
            FitPolicyTypography();
            return;
        }
        if (PolicyIsAgenda) ShowPromiseProgress(n);
        var p = PoliticalPolicyCatalog.Find(_policySelected, PolicyIsAgenda);
        if (p is null) { PolicyText(_policyPreview, "No policy selected"); RefreshPolicyReformBar(true); FitPolicyTypography(); return; }
        SectionRule(_policyPreview, "SELECTED POLICY");
        _policyPreview.AddChild(Title(p.Name, 22, Ui.Colour("text.bright")));
        PolicyText(_policyPreview, p.Description);
        if (!PolicyIsAgenda) ShowProgrammeEffects(p);
        var currentLaw = PolicyIsAgenda ? null : PoliticalPolicies.Effective(n, p, _lawTarget, _lawRegion);
        BuildPolicyComparison(n, currentLaw, p);
        if (PolicyIsAgenda)
        {
            PolicyStat(_policyPreview, "Term progress", Simulation.Loc.Format("{0} days", p.DurationDays), "agenda");
            PolicyText(_policyPreview, Tr(p.Goal switch { "living" => "Living standard target", "debt_ratio" => "Debt / GDP ceiling",
                "peace" => "Remain at peace", _ => "Stability target" }) + (p.Goal == "peace" ? "" : ": " + Fmt.Percent(p.GoalValue)));
            PolicyText(_policyPreview, "The goal must be met at the end and for at least a third of the term.");
        }
        _policyPreviewScroll.ScrollVertical = scroll;
        RefreshPolicyReformBar(true);
        FitPolicyTypography();
        if (_policyTab == "National" && _policySearch.Text.Length == 0)
            _nationalPolicyPage = new NationalPolicyPage(VisibleNationalCategories(InspectedPolicyNation()),
                p, currentLaw, Loc.Revision, Loc.TextAdapter, CurrentPolicyEraIndex(), Availability.CountOf(Availability.Laws));
    }

    private void ShowPromiseProgress(Nation n)
    {
        PolicyHeading(_policyPreview, "GOVERNMENT PROMISE");
        if (n.Agenda is not { } promise) { PolicyText(_policyPreview, "No government promise in progress"); return; }
        PolicyStat(_policyPreview, "Political promise", Tr(PoliticalPolicyCatalog.Find(promise.Id, true)?.Name ?? promise.Id), "agenda");
        PolicyStat(_policyPreview, "Term progress", $"{promise.ElapsedDays} / {promise.DurationDays}", "history");
        PolicyStat(_policyPreview, "Days meeting the goal", promise.SatisfiedDays.ToString(), "agenda");
        PolicyText(_policyPreview, promise.Completed ? promise.Succeeded ? "Promise fulfilled" : "Promise broken" :
            PoliticalPolicies.GoalMet(_campaign, n, promise) ? "Goal currently met" : "Goal not yet met",
            promise.Completed && !promise.Succeeded ? "state.warning" : "state.positive");
    }

    private void EnactWorkspacePolicy()
    {
        if (ObserverUiRules.IsObserving(_campaign, _observerMode) || _campaign?.Player is not { } n) return;
        var p = PoliticalPolicyCatalog.Find(_policySelected, PolicyIsAgenda);
        if (!PoliticalPolicies.CanAdopt(_campaign, n, p, _lawTarget, _lawRegion, PolicyIsAgenda, out var refusal))
        {
            _policyWorkspaceFeedback.Text = Tr(refusal);
            _policyWorkspaceFeedback.Visible = true;
            PlayStrategicCue("action_denied");
            RefreshPolicyPreview();
            return;
        }
        if (_policyConfirmation != p.Id)
        {
            _policyConfirmation = p.Id;
            _policyWorkspaceFeedback.Text = Simulation.Loc.Format("Confirm {0}: {1} will be paid from the treasury.", Tr(p.Name), Fmt.Money(n.Gdp * p.CostShare));
            _policyWorkspaceFeedback.Visible = false; // The persistent footer carries the confirmation and exact price.
            RefreshPolicyPreview(); _policyEnact.GrabFocus(); return;
        }
        // Normal authority-checked command path: local UI, multiplayer and mods agree.
        var command = new AdoptPoliticalPolicyCommand { IssuerId = n.Id, PolicyId = p.Id,
            TargetTag = PolicyScope == "foreign" ? _lawTarget : "", Region = PolicyScope == "region" ? _lawRegion : 0, Agenda = PolicyIsAgenda };
        CommitImmediateCampaignCommand(command, refreshHud: false);
        if (command.Applied) PlayStrategicCue("policy_changed");
        _policyWorkspaceFeedback.Text = command.Applied ? Loc.Format("Adopted: {0}.", Tr(p.Name)) :
            IsNetworkClient ? Tr("Order sent to the host. Awaiting confirmation.") : Tr(command.Refusal);
        _policyWorkspaceFeedback.Visible = true;
        ShowPolicyOptions(); RefreshPolicyWorkspace(contentRebuilt: true); Refresh();
    }

    private void PolicyHeading(VBoxContainer rows, string caption)
    {
        // A section head, in one place for every policy screen: tracked micro-caps with a rule
        // under them. It used to be a 13-pixel upper-case caption floating over a list, which is
        // what made a page of decisions read as one long form rather than as sections.
        var block = new VBoxContainer { Name = "PolicyHeading_" + caption };
        block.AddThemeConstantOverride("separation", 4);
        rows.AddChild(block);
        block.AddChild(Title(caption, (int)Ui.Metric("ui.font.caption", 11), Ui.Colour("text.accent"), true));
        block.AddChild(new HSeparator { Name = "PolicyHeadingRule" });
    }
    private void ShowProgrammeEffects(PoliticalPolicy policy)
    {
        if (ForeignSway.LawUnavailable(_campaign, policy.Id))
            PolicyText(_policyPreview, "sway.law.off", "state.warning");
        else if (ForeignSway.ResponsesOn(_campaign))
        {
            var d = _campaign.Defines;
            string Factor() => Fmt.Number(ForeignSway.PolicyFactor(d, policy.Id), "0.###");
            string Exposure() => Fmt.Number(policy.SwayExposure, "0.###");
            string text = policy.Id switch
            {
                ForeignSway.RegistryLaw => Loc.Format("sway.law.registry_effect", Factor(), Fmt.Number(ForeignSway.RegistryExposure(d), "0.###")),
                ForeignSway.MediaLimits or "media_directed" or "media_plural" => Loc.Format("sway.law.media_effect", Factor()),
                "domestic_training" when policy.SwayReach == "military" => Loc.Format("sway.law.training_effect", Factor()),
                "foreign_investment_screening" when policy.SwayReach == "elites" => Loc.Format("sway.law.investments_effect", Factor()),
                "party_finance_disclosure" when policy.SwayReach == "party" => Loc.Format("sway.law.parties_effect", Factor(), Exposure()),
                _ when policy.SwayReach.Length > 0 => Loc.Format("sway.law.reach_effect", policy.SwayReach, Factor(), Exposure()),
                _ => ""
            };
            PolicyText(_policyPreview, text, "text.accent");
        }
    }

    private void PolicyText(VBoxContainer rows, string text, string color = "text.body_soft")
    {
        if (!string.IsNullOrWhiteSpace(text)) rows.AddChild(Title(text, 13, Ui.Colour(color)));
    }

    private void PolicyStat(VBoxContainer rows, string caption, string value, string icon)
    {
        if (icon == "history") icon = "ledger";
        var panel = new PanelContainer(); panel.AddThemeStyleboxOverride("panel", WarInsetStyle(10, 8)); rows.AddChild(panel);
        var line = new HBoxContainer(); line.AddThemeConstantOverride("separation", 8); panel.AddChild(line);
        line.AddChild(new TextureRect { Texture = Art("icon_" + icon, "res://game/gfx/interface/icons/icon_" + icon + ".png"),
            CustomMinimumSize = new Vector2(24, 24), SizeFlagsVertical = SizeFlags.ShrinkCenter,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Modulate = ArtColour("icon_" + icon, "text.accent") });
        var text = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill }; line.AddChild(text);
        text.AddChild(Title(caption, 12, Ui.Colour("text.caption")));
        var val = Title(value, 15, Ui.Colour("text.bright"));
        val.AddThemeFontOverride("font", PresentationFonts.Tabular());
        text.AddChild(val);
    }

}
