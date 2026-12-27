using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private BuildingKind? _placingBuilding;
    private PanelContainer _constructionPlacement;
    private Label _constructionPlacementFeedback;
    private Label _constructionPlacementTerms, _constructionPlacementPreview, _constructionQueueSummary;
    private Button _surveySite, _confirmSite;
    private ScrollContainer _constructionScroll;
    private GlobePick? _surveyPick;
    private bool Surveying => _surveySite?.ButtonPressed == true;
    private ScenarioState _constructionPreviewState;
    private long _constructionPreviewHour = -1;
    private bool _constructionSelectionWasCountryOnly;
    private Vector2? _constructionPointer;

    /// <summary>Placement queues a regional project, not a province-local 3D object.
    /// Keep this distinction explicit until individual building sites are simulated.</summary>
    private void BeginConstructionPlacement(BuildingKind kind)
    {
        if (_campaign?.Player is null) return;
        CancelRecruitmentPlacement();
        CancelConstructionPlacement(); CloseSidePanel(false); HideMapSelection(true);
        _placingBuilding = kind;
        _constructionPointer = null;
        _constructionSelectionWasCountryOnly = _globe.CountrySelectionOnly;
        // Province clicks must not be intercepted by an army counter while placing a site.
        _globe.CountrySelectionOnly = true;
        _selectedArmy = null; _selectedArmies.Clear(); _globe.SelectArmy(-1);
        _constructionPlacement = new PanelContainer { Name = "ConstructionPlacement", MouseFilter = MouseFilterEnum.Stop };
        _constructionPlacement.AddThemeStyleboxOverride("panel", AtlasSurfaceSkin.Section("surface.inset"));
        _hudLayer.AddChild(_constructionPlacement);
        var (_, panelSize, btnH) = ConfigureConstructionPlacementOverlay(_constructionPlacement);
        BuildPlacementCard(kind, btnH);
        _constructionPlacement.AddChild(new DecisionDialogLayout { Panel = _constructionPlacement, PreservePlacement = true,
            LeaveMapCentre = true, PlacementHeight = panelSize.Y, AvoidLeft = _hudNavigationPanel, AvoidTop = _hudTopPanel });
        _constructionPlacement.AddChild(new ConstructionPreviewPoll { Name = "ConstructionPreviewPoll", Game = this });
        SyncPlacementMarks(false, force: true);
        RefreshConstructionTerms();
        GetViewport().GuiReleaseFocus();
    }

    private void BuildPlacementCard(BuildingKind kind, int btnH)
    {
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var rows = new VBoxContainer();
        rows.AddThemeConstantOverride("separation", 4);
        _constructionPlacement.AddChild(rows);
        var name = Tr(BuildingEraPresentation.Definition(_campaign, kind).Name);
        rows.AddChild(Title(touch ? name : Loc.Format("Place construction: {0}", name), 17, Ui.Colour("text.accent")));
        _constructionPlacementTerms = WrappedUltimatumText("", 14);
        _constructionPlacementTerms.Name = "ConstructionPlacementTerms"; rows.AddChild(_constructionPlacementTerms);
        AttachPlacementLegend(rows);
        _constructionScroll = new ScrollContainer { Name = "ConstructionPreviewScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 66) };
        rows.AddChild(_constructionScroll);
        var details = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _constructionScroll.AddChild(details);
        _constructionPlacementFeedback = WrappedUltimatumText(ConstructionPlacementInitialFeedback(), 14);
        _constructionPlacementFeedback.Name = "ConstructionPlacementFeedback"; details.AddChild(_constructionPlacementFeedback);
        _constructionPlacementPreview = WrappedUltimatumText(ConstructionPlacementIdlePreview(), 14);
        _constructionPlacementPreview.Name = "ConstructionPlacementPreview";
        details.AddChild(_constructionPlacementPreview);
        _constructionQueueSummary = WrappedUltimatumText("", 14);
        details.AddChild(_constructionQueueSummary);
        if (touch) AddSurveyButtons(rows, btnH);
        var actions = new HBoxContainer(); rows.AddChild(actions);
        var back = ActionButton(touch ? Loc.Get("site.catalogue") : "Building catalogue", () => { CancelConstructionPlacement(); OpenConstructionWorkspaceOrLegacy(); }, 0, btnH);
        back.Name = "ConstructionPlacementCatalogue";
        back.SizeFlagsHorizontal = SizeFlags.ExpandFill; actions.AddChild(back);
        var cancel = ActionButton(touch ? Loc.Get("site.finish") : "Finish placement", CancelConstructionPlacement, 0, btnH);
        cancel.Name = "ConstructionPlacementFinish";
        cancel.SizeFlagsHorizontal = SizeFlags.ExpandFill; actions.AddChild(cancel);
    }

    private void AddSurveyButtons(VBoxContainer rows, int height)
    {
        var actions = new HBoxContainer();
        rows.AddChild(actions);
        _surveySite = ActionButton(Loc.Get("site.compare"), ToggleSiteSurvey, 0, height);
        _surveySite.Name = "ConstructionSurvey";
        _surveySite.ToggleMode = true;
        _surveySite.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(_surveySite);
        _confirmSite = ActionButton(Loc.Get("site.confirm"), ConfirmSite, 0, height);
        _confirmSite.Name = "ConstructionConfirm";
        _confirmSite.Disabled = true;
        _confirmSite.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(_confirmSite);
    }

    private void ToggleSiteSurvey()
    {
        _surveyPick = null;
        _confirmSite.Disabled = true;
        _constructionPreviewHour = -1;
        _surveySite.Text = Loc.Get(Surveying ? "site.comparing" : "site.compare");
        PlacementFeedback(Surveying ? Loc.Get("site.prompt") : ConstructionPlacementInitialFeedback());
        RefreshConstructionPreview(null);
    }

    private void ConfirmSite()
    {
        if (Surveying && _surveyPick is { } pick && _campaign?.MidStep == false)
            SubmitConstructionSite(pick);
    }

    private void PlacementFeedback(string message)
    {
        _constructionPlacementFeedback.Text = message;
        _constructionScroll.ScrollVertical = 0;
    }

    private void CancelConstructionPlacement()
    {
        if (_placingBuilding is not null) ClearPlacementMarks();
        if (_placingBuilding is not null && _globe is not null) _globe.CountrySelectionOnly = _constructionSelectionWasCountryOnly;
        _placingBuilding = null;
        if (IsInstanceValid(_constructionPlacement))
        { _constructionPlacement.Hide(); _constructionPlacement.QueueFree(); }
        _constructionPlacement = null; _constructionPlacementFeedback = null;
        _constructionPlacementTerms = null; _constructionPlacementPreview = null;
        _constructionQueueSummary = null; _constructionScroll = null;
        _surveySite = null; _confirmSite = null; _surveyPick = null;
        _constructionPreviewState = null; _constructionPreviewHour = -1;
    }

    private void RefreshConstructionTerms(ScenarioState state = null)
    {
        if (_placingBuilding is not { } kind || _campaign?.Player is not { } player) return;
        if (state != null && state.NationMapIndex != player.MapIndex &&
            !(state.HeldById == player.Id && HeldRegions.Administered(_campaign, state))) state = null;
        var running = _campaign.Construction.Count(p => p.NationId == player.Id);
        _constructionPlacementTerms.Text = Loc.Format("site.terms",
            Fmt.Money(ConstructionCost.Of(_campaign, player, state, kind)),
            ConstructionCost.ExpectedDays(_campaign, player, kind),
            Fmt.Money(ConstructionCost.WeeklyPayment(_campaign, player, state, kind)), running,
            ConstructionCost.Limit(_campaign, player, _campaign.Defines.MaxConstructionProjects));
        _constructionQueueSummary.Text = ConstructionQueue.Summary(_campaign, player);
        Tip(_constructionPlacementTerms, "The contract is paid over time. Working days exclude waiting for a free site or funding; materials and future conditions can change the result.");
    }

    internal void RefreshConstructionPreview(ScenarioState state)
    {
        if (_placingBuilding is not { } kind || _campaign?.Player is not { } player || _constructionPlacementPreview is null) return;
        if (ReferenceEquals(state, _constructionPreviewState) && _constructionPreviewHour == _campaign.ElapsedHours) return;
        _constructionPreviewState = state; _constructionPreviewHour = _campaign.ElapsedHours;
        RefreshConstructionTerms(state);
        if (state is null)
        {
            _constructionPlacementPreview.Text = Surveying ? "" : ConstructionPlacementIdlePreview();
            return;
        }
        var refusal = ConstructionAdmission.Refusal(_campaign, player, state, kind);
        var heading = state.DisplayName + PlacementAtRegion(state.MapIndex, false);
        if (refusal.Length > 0) heading += "\n" + refusal;
        else if (!Surveying) heading += "\n" + ConstructionPlacementBuildHereLabel();
        if (Surveying) _confirmSite.Disabled = _surveyPick?.State != state || refusal.Length != 0;
        // Do not expose speculative economic data for a foreign country using the player's prices.
        var administered = state.NationMapIndex == player.MapIndex || state.HeldById == player.Id && HeldRegions.Administered(_campaign, state);
        _constructionPlacementPreview.Text = heading + (administered && !LakeRegions.IsWaterState(state)
            ? ConstructionRoiHelper.LocalWorks(ConstructionCost.Quote(_campaign, player, state, kind)) +
                "\n\n" + BuildingEffects(state, kind).Text + "\n\n" + Tr("Estimate at current prices, staffing and supply, not guaranteed GDP or profit.") : "");
    }

    internal void PollConstructionPreview()
    {
        if (_placingBuilding is not null) SyncPlacementMarks(false);
        if (_placingBuilding is null || !IsInstanceValid(_constructionPlacement) || !_constructionPlacement.IsVisibleInTree()) return;
        if (_campaign?.MidStep == true) return; // Never read a half-completed market update.
        if (Surveying)
        {
            RefreshConstructionPreview(_surveyPick?.State);
            return;
        }
        var hovered = GetViewport().GuiGetHoveredControl();
        if (hovered is not null && hovered != _globe && !_globe.IsAncestorOf(hovered)) return;
        RefreshConstructionPreview(_globe.TryConstructionPreview(_constructionPointer ?? GetViewport().GetMousePosition(), out var pick) ? pick.State : null);
    }

    private bool HandleConstructionPlacementInput(InputEvent input)
    {
        if (HandleNuclearMapPickInput(input)) return true;
        if (_placingBuilding is null || !IsInstanceValid(_constructionPlacement)) return false;
        // _Input supplies viewport coordinates even when the window/UI is scaled.
        // Keep the event position instead of repeatedly querying desktop mouse state.
        if (input is InputEventMouseMotion motion) { _constructionPointer = motion.Position; return false; }
        if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } &&
            input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right }) return false;
        CancelConstructionPlacement(); GetViewport().SetInputAsHandled(); return true;
    }

    private bool TryConstructionMapPick(GlobePick pick)
    {
        if (!Surveying) return SubmitConstructionSite(pick);
        _surveyPick = pick;
        _confirmSite.Disabled = true;
        _constructionPreviewHour = -1;
        PlacementFeedback(pick.State is null ? Loc.Get("site.prompt") : "");
        RefreshConstructionPreview(pick.State);
        return true;
    }

    private bool SubmitConstructionSite(GlobePick pick)
    {
        if (_placingBuilding is not { } kind || _campaign?.Player is not { } player || !_hudLayer.Visible) return false;
        var refusal = ConstructionAdmission.Refusal(_campaign, player, pick.State, kind);
        if (refusal.Length > 0)
        { PlacementFeedback(refusal); PlayStrategicCue("ui_error"); return true; }
        var previous = _campaign.Construction.Count(p => p.NationId == player.Id);
        CommitImmediateCampaignCommand(new QueueConstructionCommand { IssuerId = player.Id, StateMapIndex = pick.State.MapIndex, Building = kind }, true, true);
        var accepted = _campaign.Construction.Count(p => p.NationId == player.Id) > previous;
        _selectedState = pick.State; _selectedProvinceId = pick.ProvinceId;
        _constructionPreviewHour = -1;
        SyncPlacementMarks(false, force: true);
        RefreshConstructionPreview(pick.State);
        // The estimate is the queue's, not the building's own time: behind the sites already open it
        // may not start for years (ConstructionQueue.Schedule).
        var queued = accepted ? ConstructionQueue.Schedule(_campaign, player).LastOrDefault() : default;
        PlacementFeedback(accepted
            ? ConstructionPlacementQueuedText(pick.State.DisplayName, Fmt.Money(queued.Project?.Cost ?? ConstructionCost.Of(_campaign, player, pick.State, kind)), ConstructionQueue.When(queued))
            : Tr("Order submitted. The host will validate the construction site."));
        PlayStrategicCue("ui_select");
        return true;
    }
}

/// <summary>Only an active placement tool polls; changing the hovered region triggers the expensive forecast.</summary>
public partial class ConstructionPreviewPoll : Node
{
    internal DealOrForceGame Game;
    private double _remaining;
    public override void _Process(double delta)
    {
        _remaining -= delta;
        if (_remaining > 0) return;
        _remaining = .15;
        Game.PollConstructionPreview();
    }
}
