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
    private Button AddMapDiplomacyAction(Container rows, string caption, string iconRole, Action action,
        string tooltip, bool primary = false)
    {
        var recipient = _diplomacySelectedId;
        var issuer = _campaign.Player?.Id;
        var button = ActionButton(caption, () =>
        {
            if (_diplomacySelectedId == recipient && _campaign.Player?.Id == issuer) action();
        }, 0, IsTouchPrimaryUi ? 44 : 34, primary);
        button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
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
        CommitImmediateCampaignCommand(command, refreshHud: false);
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

        var rows = CreateMapDiplomacyMenu();
        var relation = CampaignDiplomacy.ReadOrNeutral(_campaign, player.Id, target.Id);
        var atWar = relation.Stance == DiplomaticStance.AtWar;
        AddMapCountrySummary(rows, target);
        AddMapStance(rows, relation);
        if (atWar) AddMapWarSummary(rows, player, target);
        AddMapInfluence(rows, target, atWar);
        AddMapCooperation(rows, player, target);
        AddMapPacts(rows, player, target);
        AddMapDiplomaticOrders(rows, atWar);

        _mapDiplomacyFeedback = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _mapDiplomacyFeedback.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _mapDiplomacyFeedback.SetMeta(LocAppliedMeta, "");
        rows.AddChild(_mapDiplomacyFeedback);
        PlaceMapDiplomacyMenu(rows, at);
    }

    private VBoxContainer CreateMapDiplomacyMenu()
    {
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

        var scroll = new ScrollContainer
        {
            Name = "MapDiplomacyScroll",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FollowFocus = true
        };
        Margin(_mapDiplomacyMenu, 8, 6).AddChild(scroll);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 4);
        scroll.AddChild(rows);
        return rows;
    }

    private Label MapDiplomacyLine(VBoxContainer rows, string text, string colour, int size = 10)
    {
        var line = Title(text, size, Ui.Colour(colour));
        line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        line.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        rows.AddChild(line);
        return line;
    }

    private void AddMapCountrySummary(VBoxContainer rows, Nation target)
    {
        MapDiplomacyLine(rows, Tr("Actions for {0}", target.DisplayName), "text.bright", 13);
        var name = Simulation.StateIdentity.Brief(_campaign, target);
        MapDiplomacyLine(rows, name, "text.muted").TooltipText = Ui.Tip(name);
        if (Simulation.DemographicExtinction.IsCollapsing(target))
            MapDiplomacyLine(rows, Loc.Format("Dying out: {0} weeks under the survival floor.",
                target.CollapseReviews), "state.negative");
        if (Simulation.Deterrence.TierOf(_campaign, target) >= 1)
            MapDiplomacyLine(rows, Loc.Get("Deterrent power: mutual assured destruction."), "text.caption");
    }

    private void AddMapStance(VBoxContainer rows, DiplomaticRelation relation)
    {
        var opinion = relation.Opinion;
        MapDiplomacyLine(rows, Loc.Format("{0} · {1} {2:+0;-0;0}", Tr(DiplomaticVocabulary.StanceName(relation.Stance)),
            Tr("Opinion"), opinion), opinion > 20 ? "state.positive" : opinion < -20 ? "state.negative" : "text.caption");
    }

    private void AddMapWarSummary(VBoxContainer rows, Nation player, Nation target)
    {
        var war = _campaign.Wars.FirstOrDefault(candidate => !candidate.Ended && candidate.Opposes(player.Id, target.Id));
        if (war is null) return;
        MapDiplomacyLine(rows, Loc.Format("{0} · {1} {2:0.0}", WarNames.Of(_campaign, war),
            Tr("War score"), war.WarScore), "text.body_soft");
        var attacker = _campaign.NationById(war.AttackerId);
        var defender = _campaign.NationById(war.DefenderId);
        var cause = war.Collapsed != 0
            ? Simulation.Loc.Format("{0} has collapsed: the war is decided.",
                (war.Collapsed > 0 ? defender : attacker)?.DisplayName ?? Tr("nobody"))
            : WarScoring.LeadingCause(war);
        var causeLine = MapDiplomacyLine(rows, cause, "text.body_soft");
        causeLine.MouseFilter = MouseFilterEnum.Stop;
        var parts = new List<string>();
        foreach (var (format, value) in WarScoring.Parts(war))
            parts.Add(Simulation.Loc.Format(format, value.ToString("+0.0;-0.0;0.0")));
        causeLine.TooltipText = Ui.Tip(string.Join("\n", parts));
    }

    private void AddMapInfluence(VBoxContainer rows, Nation target, bool atWar)
    {
        AddMapMission(rows, target);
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
    }

    private void AddMapCooperation(VBoxContainer rows, Nation player, Nation target)
    {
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
    }

    private void AddMapPacts(VBoxContainer rows, Nation player, Nation target)
    {
        PactIntent ally = default, promise = default;
        Button alliance = null, guarantee = null;
        alliance = AddMapDiplomacyAction(rows, "Alliance", "AGREEMENTS", () => Act(ally), "");
        guarantee = AddMapDiplomacyAction(rows, "Guarantee", "AGREEMENTS", () => Act(promise), "");
        void Paint()
        {
            var rel = CampaignDiplomacy.ReadOrNeutral(_campaign, player.Id, target.Id);
            (ally, promise) = BindPacts(alliance, guarantee, target, rel);
        }
        void Act(PactIntent intent)
        {
            ApplyPact(intent, target, _mapDiplomacyFeedback);
            if (IsInstanceValid(alliance) && alliance.IsInsideTree()) Paint();
        }
        Paint();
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
    }

    private void AddMapDiplomaticOrders(VBoxContainer rows, bool atWar)
    {
        if (atWar)
        {
            AddMapDiplomacyAction(rows, Tr("Negotiate peace"), "War and peace", () => OpenDiplomaticPeace(DiplomacyTarget()),
                Tr("Open the peace conference."), primary: true);
        }
        else
        {
            Container orders = rows;
            if (IsTouchPrimaryUi)
            {
                var pair = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                pair.AddThemeConstantOverride("separation", 8);
                rows.AddChild(pair);
                orders = pair;
            }
            var war = AddMapDiplomacyAction(orders, Tr("Declare war"), "War and peace", ConfirmOrDeclareDiplomacyWar,
                Tr("Begin an immediate land war."));
            var ultimatum = AddMapDiplomacyAction(orders, Tr("Issue ultimatum"), "War and peace", ConfirmOrIssueUltimatum,
                Tr("Issue an ultimatum with demands."));
            if (IsTouchPrimaryUi)
            {
                war.Name = "MapDeclareWar";
                ultimatum.Name = "MapIssueUltimatum";
                FitWarAndUltimatum(war, ultimatum);
            }
            if (_campaign.Defines.AiMayCoordinatePartitions)
                AddMapDiplomacyAction(rows, Tr("Divide them with allies"), "War and peace",
                    () => ConfirmOrProposePartition(DiplomacyTarget(), _mapDiplomacyFeedback),
                    Tr("Agree with your allies to demand slices of them on the same day."));
        }
    }

    private void PlaceMapDiplomacyMenu(VBoxContainer rows, Vector2 at)
    {
        var screen = GetViewport().GetVisibleRect().Size;
        var width = Math.Min(screen.X - 16f, IsTouchPrimaryUi ? 356f : 320f);
        var height = Math.Min(rows.GetCombinedMinimumSize().Y + 24f, screen.Y * .74f);
        _mapDiplomacyMenu.Size = new Vector2(width, height);
        var x = Math.Clamp(at.X + 14f, 8f, MathF.Max(8f, screen.X - width - 8f));
        var y = Math.Clamp(at.Y + 10f, 8f, MathF.Max(8f, screen.Y - height - 8f));
        _mapDiplomacyMenu.Position = new Vector2(x, y);
    }

    private void AddMapMission(VBoxContainer rows, Nation target)
    {
        Button missionButton = null;
        Label reason = null;
        MissionChoice choice = default;
        missionButton = AddMapDiplomacyAction(rows, Tr("Improve relations"), "INFLUENCE", () =>
        {
            var feedback = SendOrRecallDiplomaticMission(choice);
            if (_mapDiplomacyFeedback is not null) _mapDiplomacyFeedback.Text = feedback;
            choice = RefreshOutreachButton(missionButton, target, reason);
        }, "");
        missionButton.Name = "MapDiplomaticMission";
        reason = OutreachReason(rows);
        choice = RefreshOutreachButton(missionButton, target, reason);
    }

    /// <summary>A diplomatic gesture on the map menu (DiplomaticGestures): disabled with the reason when it cannot be made.</summary>
    private void AddGestureAction(VBoxContainer rows, Nation target, string gesture, string caption, string iconRole)
    {
        Button button = null;
        button = AddMapDiplomacyAction(rows, Tr(caption), iconRole, () =>
        {
            var command = new DiplomaticGestureCommand { IssuerId = _campaign.Player.Id, TargetId = target.Id, Gesture = gesture };
            CommitImmediateCampaignCommand(command);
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
