using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    /// <summary>When false, a left click on the map selects the country but does not open the country/region panels or the floating diplomacy menu.</summary>
    private bool _mapLeftClickInteractionEnabled = false;
    /// <summary>Floating inter-country action menu shown at the cursor after a map click on a country.</summary>
    private Control _mapDiplomacyMenuLayer = null!;
    private PanelContainer _mapDiplomacyMenu = null!;
    private Label _mapDiplomacyFeedback = null!;

    /// <summary>Adds one diplomacy action button to the floating map menu.</summary>
    private Button AddMapDiplomacyAction(VBoxContainer rows, string caption, string iconRole, Action action,
        string tooltip, bool primary = false)
    {
        var button = ActionButton(caption, action, 0, 34, primary);
        button.TooltipText = Ui.Tip(Tr(tooltip));
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        rows.AddChild(button);
        return button;
    }

    /// <summary>
    /// One cooperation act asked for from the map. The answer is written where the menu already
    /// writes it - the paper, the refusal or the signature - and the map redraws.
    /// </summary>
    private void ProposeActFromMap(Nation target, DiplomaticAct act)
    {
        var player = _campaign?.Player;
        if (player is null || target is null) return;
        var command = new DiplomaticActCommand
        {
            IssuerId = player.Id, TargetId = target.Id, Act = act, Step = DiplomaticActStep.Propose
        };
        _campaign.Commands.Enqueue(command);
        _campaign.Commands.ApplyAll(_campaign);
        if (_mapDiplomacyFeedback is not null)
            _mapDiplomacyFeedback.Text = Tr(command.Result.Length > 0 ? command.Result : "Diplomatic act");
        Refresh();
    }

    /// <summary>Closes the floating map diplomacy menu if it is open.</summary>
    private void CloseMapDiplomacyMenu()
    {
        if (_mapDiplomacyMenuLayer is not null && IsInstanceValid(_mapDiplomacyMenuLayer))
            _mapDiplomacyMenuLayer.QueueFree();
        _mapDiplomacyMenuLayer = null;
        _mapDiplomacyMenu = null;
        _mapDiplomacyFeedback = null;
    }

    /// <summary>Floating inter-country action panel at screen position <c>at</c>, offering the
    /// diplomacy actions for <c>target</c> directly from the campaign map.</summary>
    private void ShowMapDiplomacyMenu(Nation target, Vector2 at)
    {
        CloseMapDiplomacyMenu();
        var player = _campaign?.Player;
        if (player is null) return;

        // The diplomacy screen's action methods key off _diplomacySelectedId; point it at the
        // country under the cursor so the same code paths serve map and screen.
        _diplomacySelectedId = target.Id;

        // A full-rect layer that swallows clicks outside the menu and dismisses it.
        _mapDiplomacyMenuLayer = new Control { Name = "MapDiplomacyMenuLayer", MouseFilter = MouseFilterEnum.Stop };
        _mapDiplomacyMenuLayer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _mapDiplomacyMenuLayer.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true }) CloseMapDiplomacyMenu();
            else if (e is InputEventKey { Pressed: true, Keycode: Key.Escape }) CloseMapDiplomacyMenu();
        };
        _hudLayer.AddChild(_mapDiplomacyMenuLayer);

        _mapDiplomacyMenu = TexturedPanel(_mapDiplomacyMenuLayer, PanelSurface.Command);
        _mapDiplomacyMenu.Name = "MapDiplomacyMenu";
        _mapDiplomacyMenu.SetAnchorsPreset(LayoutPreset.TopLeft);

        var rows = new VBoxContainer { CustomMinimumSize = new Vector2(220, 0) };
        rows.AddThemeConstantOverride("separation", 4);
        var margin = Margin(_mapDiplomacyMenu, 8, 6);
        margin.AddChild(rows);

        var title = Title(Tr("Actions for {0}", target.DisplayName), 13, Ui.Colour("text.bright"));
        title.CustomMinimumSize = new Vector2(200, 0);
        title.ClipText = true;
        rows.AddChild(title);

        // What the state is, before what can be done to it. A player opening this menu on a
        // country they do not know should not have to open the diplomacy screen to learn it.
        var identity = Title(Simulation.StateIdentity.Brief(_campaign, target), 10, Ui.Colour("text.muted"));
        identity.CustomMinimumSize = new Vector2(200, 0);
        identity.ClipText = true;
        identity.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        identity.TooltipText = Ui.Tip(Simulation.StateIdentity.Brief(_campaign, target));
        rows.AddChild(identity);

        // A country the weekly reviews have counted as dying says so here, before the point
        // of no return: the levers that could still turn it around are one screen away.
        if (Simulation.DemographicExtinction.IsCollapsing(target))
        {
            var dying = Title(Simulation.Loc.Format("Dying out: {0} weeks under the survival floor.",
                target.CollapseReviews), 10, Ui.Colour("state.negative"));
            dying.CustomMinimumSize = new Vector2(200, 0);
            dying.ClipText = true;
            rows.AddChild(dying);
        }

        // A deterrent holder says so here too: it is the first fact a neighbour weighing a
        // war needs, and the reason the war they were weighing is not on the table.
        if (Simulation.Deterrence.TierOf(_campaign, target) >= 1)
        {
            var deterrent = Title(Simulation.Loc.Get("Deterrent power: mutual assured destruction."),
                10, Ui.Colour("text.caption"));
            deterrent.CustomMinimumSize = new Vector2(200, 0);
            deterrent.ClipText = true;
            rows.AddChild(deterrent);
        }

        var relation = CampaignDiplomacy.Get(_campaign, player.Id, target.Id);
        var atWar = relation is { Stance: DiplomaticStance.AtWar };
        if (relation is not null)
        {
            var opinion = relation.Opinion;
            var relationLine = Title(Simulation.Loc.Format("{0} · {1} {2:+0;-0;0}",
                Tr(DiplomaticVocabulary.StanceName(relation.Stance)), Tr("Opinion"), opinion),
                10, Ui.Colour(opinion > 20 ? "state.positive" : opinion < -20 ? "state.negative" : "text.caption"));
            relationLine.CustomMinimumSize = new Vector2(200, 0);
            relationLine.ClipText = true;
            rows.AddChild(relationLine);
        }
        if (atWar)
        {
            var war = _campaign.Wars.FirstOrDefault(candidate => !candidate.Ended && candidate.Opposes(player.Id, target.Id));
            if (war is not null)
            {
                rows.AddChild(Title(Simulation.Loc.Format("{0} · {1} {2:0.0}",
                    WarNames.Of(_campaign, war), Tr("War score"), war.WarScore), 10, Ui.Colour("text.body_soft")));
                var attacker = _campaign.NationById(war.AttackerId);
                var defender = _campaign.NationById(war.DefenderId);
                var cause = war.Collapsed != 0
                    ? Simulation.Loc.Format("{0} has collapsed: the war is decided.",
                        (war.Collapsed > 0 ? defender : attacker)?.DisplayName ?? Tr("nobody"))
                    : WarScoring.LeadingCause(war);
                var causeLine = Title(cause, 10, Ui.Colour("text.body_soft"));
                causeLine.CustomMinimumSize = new Vector2(200, 0);
                causeLine.ClipText = true;
                causeLine.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                causeLine.MouseFilter = MouseFilterEnum.Stop;
                var parts = new List<string>();
                foreach (var (format, value) in WarScoring.Parts(war))
                    parts.Add(Simulation.Loc.Format(format, value.ToString("+0.0;-0.0;0.0")));
                causeLine.TooltipText = Ui.Tip(string.Join("\n", parts));
                rows.AddChild(causeLine);
            }
        }

        // --- Influence ---
        Button missionButton = null;
        missionButton = AddMapDiplomacyAction(rows, Tr("Improve relations"), "INFLUENCE", () =>
        {
            var feedback = SendOrRecallDiplomaticMission(target);
            if (_mapDiplomacyFeedback is not null) _mapDiplomacyFeedback.Text = feedback;
            RefreshOutreachButton(missionButton,target);
        }, "");
        missionButton.Name = "MapDiplomaticMission";
        RefreshOutreachButton(missionButton,target);
        AddMapDiplomacyAction(rows, Tr("Denounce"), "INFLUENCE", DenounceDiplomacyTarget,
            Tr("Publicly denounce them, lowering opinion and raising tension."));
        AddGestureAction(rows, target, "state_visit", "State visit", "INFLUENCE");
        AddGestureAction(rows, target, "show_of_force", "Show of force", "INFLUENCE");
        AddGestureAction(rows, target, "loan", "Development loan", "AGREEMENTS");
        AddGestureAction(rows, target, "joint_exercises", "Joint exercises", "INFLUENCE");
        AddGestureAction(rows, target, "expel_diplomats", "Expel their diplomats", "INFLUENCE");
        AddGestureAction(rows, target, "apology", "Apologise and make amends", "INFLUENCE");
        AddGestureAction(rows, target, "humanitarian_aid", "Send humanitarian aid", "AGREEMENTS");
        if (!atWar) AddGestureAction(rows, target, "mediate", "Mediate their war", "War and peace");

        // --- Cooperation, straight from the map ---
        // The diplomacy screen offers all of them with their prices; here are the four a
        // government reaches for in the middle of something else, each refused in the same
        // words the screen and the queue would use.
        foreach (var act in DiplomaticActs.Quick)
        {
            var captured = act;
            var refusal = DiplomaticActs.Refusal(_campaign, player, target, captured);
            var button = AddMapDiplomacyAction(rows, Tr(DiplomaticActs.Name(captured)), "COOPERATION",
                () => ProposeActFromMap(target, captured),
                refusal.Length > 0 ? refusal : Tr(DiplomaticActs.Name(captured)));
            button.Name = "MapAct_" + captured;
            button.Disabled = refusal.Length > 0;
        }

        // --- Agreements ---
        AddMapDiplomacyAction(rows, Tr("Propose alliance"), "AGREEMENTS", ToggleDiplomacyAlliance,
            Tr("Propose a mutual defence pact."));
        AddMapDiplomacyAction(rows, Tr("Guarantee"), "AGREEMENTS", ToggleDiplomacyGuarantee,
            Tr("Guarantee their independence; an attack on them is an attack on us."));
        AddMapDiplomacyAction(rows, Tr("Request guarantee"), "AGREEMENTS",
            () => RequestGuaranteeFrom(DiplomacyTarget(), _mapDiplomacyFeedback),
            Tr("Ask them to promise to fight for us. It costs them nothing until it costs everything."));
        AddMapDiplomacyAction(rows, Tr("Trade agreement"), "AGREEMENTS",
            () => ToggleAgreement(AgreementKind.TradeAgreement, DiplomacyTarget(), _mapDiplomacyFeedback),
            Tr("Open a trade agreement."));
        AddMapDiplomacyAction(rows, Tr("Non-aggression pact"), "AGREEMENTS",
            () => ToggleAgreement(AgreementKind.NonAggressionPact, DiplomacyTarget(), _mapDiplomacyFeedback),
            Tr("Sign a non-aggression pact."));
        AddMilitaryAccessControls(rows, DiplomacyTarget, "Map");
        AddMapDiplomacyAction(rows, Tr("Send aid"), "AGREEMENTS", () => SendAidTo(DiplomacyTarget(), _mapDiplomacyFeedback),
            Tr("Send economic aid."));
        AddMapDiplomacyAction(rows, Tr("Embargo"), "AGREEMENTS", () => ToggleEmbargoOn(DiplomacyTarget(), _mapDiplomacyFeedback),
            Tr("Impose a trade embargo."));

        // --- War and peace ---
        if (atWar)
        {
            AddMapDiplomacyAction(rows, Tr("Negotiate peace"), "War and peace", () => OpenDiplomaticPeace(DiplomacyTarget()),
                Tr("Open the peace conference."), primary: true);
        }
        else
        {
            AddMapDiplomacyAction(rows, Tr("Declare war"), "War and peace", ConfirmOrDeclareDiplomacyWar,
                Tr("Begin an immediate land war."));
            AddMapDiplomacyAction(rows, Tr("Issue ultimatum"), "War and peace", ConfirmOrIssueUltimatum,
                Tr("Issue an ultimatum with demands."));
            if (_campaign.Defines.AiMayCoordinatePartitions)
                AddMapDiplomacyAction(rows, Tr("Divide them with allies"), "War and peace",
                    () => ConfirmOrProposePartition(DiplomacyTarget(), _mapDiplomacyFeedback),
                    Tr("Agree with your allies to demand slices of them on the same day."));
        }

        _mapDiplomacyFeedback = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _mapDiplomacyFeedback.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _mapDiplomacyFeedback.SetMeta(LocAppliedMeta, "");
        rows.AddChild(_mapDiplomacyFeedback);

        // Size and clamp to screen.
        var content = rows.GetCombinedMinimumSize();
        var screen = GetViewport().GetVisibleRect().Size;
        var width = Math.Max(220f, content.X + 4f);
        var height = Math.Min(content.Y + 12f, screen.Y * 0.6f);
        _mapDiplomacyMenu.Size = new Vector2(width, height);
        var x = Math.Clamp(at.X + 14f, 8f, MathF.Max(8f, screen.X - width - 8f));
        var y = Math.Clamp(at.Y + 10f, 8f, MathF.Max(8f, screen.Y - height - 8f));
        _mapDiplomacyMenu.Position = new Vector2(x, y);
    }
    /// <summary>A diplomatic gesture on the map menu (DiplomaticGestures): disabled with the reason when it cannot be made.</summary>
    private void AddGestureAction(VBoxContainer rows, Nation target, string gesture, string caption, string iconRole)
    {
        Button button = null;
        button = AddMapDiplomacyAction(rows, Tr(caption), iconRole, () =>
        {
            var command = new DiplomaticGestureCommand { IssuerId = _campaign.Player.Id, TargetId = target.Id, Gesture = gesture };
            _campaign.Commands.Enqueue(command);
            _campaign.Commands.ApplyAll(_campaign);
            if (_mapDiplomacyFeedback is not null)
                _mapDiplomacyFeedback.Text = command.Done ? Tr(caption) + " ✓" : command.Refusal;
            RefreshGestureButton(button, target, gesture);
        }, "");
        RefreshGestureButton(button, target, gesture);
    }

    private void RefreshGestureButton(Button button, Nation target, string gesture)
    {
        if (button is null || target is null) return;
        var player = _campaign.Player;
        var d = _campaign.Defines;
        var refusal = DiplomaticGestures.Refusal(_campaign, player.Id, target.Id, gesture);
        var war = gesture == "mediate" ? DiplomaticGestures.MediableWar(_campaign, player, target) : null;
        var description = gesture switch
        {
            "state_visit" => Simulation.Loc.Format("A visit by our head of state: {0:0.##} political credit and {1}. Opinion +20 for four years; a friend of a neutral.",
                d.StateVisitPoliticalCost, Fmt.Money(DiplomaticGestures.Cash(_campaign, player, "state_visit"))),
            "show_of_force" => Simulation.Loc.Format("Manoeuvres on their border: {0}. Their opinion -15 and a grievance against us; our war support rises, and theirs a little.",
                Fmt.Money(DiplomaticGestures.Cash(_campaign, player, "show_of_force"))),
            "mediate" => Simulation.Loc.Format("Offer to mediate the {0}: {1:0.##} political credit. If both sides are ready, a ceasefire, and both remember who brought it.",
                war is null ? "" : WarNames.Of(_campaign, war), d.MediationPoliticalCost),
            "loan" => Simulation.Loc.Format("Lend them {0} for their development, repaid with {1:0}% interest over {2} weeks. Opinion +15; a default costs them our trust for ten years.",
                Fmt.Money(DiplomaticGestures.LoanSize(_campaign, player, target)), d.LoanInterest * 100f, d.LoanWeeks),
            "joint_exercises" => Simulation.Loc.Format("Exercises with them: {0:0.##} political credit and {1}. Opinion between us +15; every rival we share hears the message - tension with both of us rises.",
                d.ExercisesPoliticalCost, Fmt.Money(DiplomaticGestures.Cash(_campaign, player, "joint_exercises"))),
            "expel_diplomats" => Simulation.Loc.Get("Expel their diplomats: free, and loud. Their opinion -25 and a grievance, tension between us up; the hawks at home applaud."),
            "apology" => Simulation.Loc.Format("A formal apology with {0} in compensation and {1:0.##} political credit. Every fading grievance between us is halved, those over other countries' quarrels cut to a quarter; opinion +10 for three years. Standing conditions - an embargo, a border, fear of our strength - are untouched.",
                Fmt.Money(DiplomaticGestures.ApologyCost(_campaign, player)), d.ApologyPoliticalCost),
            "humanitarian_aid" => Simulation.Loc.Format("Send {0} of help to a country in need - unstable, at war, or much poorer than us. Opinion +12 for three years whatever they think of us now, and their grudges over other countries' quarrels ease.",
                Fmt.Money(DiplomaticGestures.HumanitarianAidSize(_campaign, player, target))),
            _ => ""
        };
        button.Disabled = refusal.Length > 0;
        button.TooltipText = Ui.Tip(description + (refusal.Length == 0 ? "" : "\n\n" + refusal));
    }
}
