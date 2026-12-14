using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Control _nuclearStrikeComposer, _nuclearStrikeReturnFocus;
    private OptionButton _nuclearCountry, _nuclearRegionSelect, _nuclearArmySelect;
    private Button _nuclearModeTactical, _nuclearModeStrategic, _nuclearPickMapButton, _nuclearStrikeSend;
    private CheckBox _nuclearIncludePeacetime;
    private PanelContainer _nuclearWarningCard, _nuclearMapPickBanner;
    private Label _nuclearWarningLabel, _nuclearStrikePreview, _nuclearStrikeFeedback, _nuclearRegionLabel, _nuclearArmyLabel, _nuclearMapPickNote;

    private NuclearStrikeMode _nuclearMode = NuclearStrikeMode.TacticalArmy;
    private bool _nuclearIncludePeacetimeFlag;
    private bool _nuclearStrikeReviewed;
    private bool _nuclearMapPickArmed;
    private int _nuclearStrikeReviewDay, _nuclearStrikeReviewProvince, _nuclearStrikeReviewTargetId, _nuclearStrikeReviewRegionIdx, _nuclearStrikeReviewArmyId;
    private NuclearStrikeMode _nuclearStrikeReviewMode;
    private int _nuclearStrikeIssuer;

    private readonly List<NuclearTargetingHelper.CountryOption> _nuclearCountryOptions = new();
    private readonly List<NuclearTargetingHelper.RegionOption> _nuclearRegionOptions = new();
    private readonly List<NuclearTargetingHelper.ArmyOption> _nuclearArmyOptions = new();
    private string _nuclearPendingNote = "";

    private void CloseNuclearStrikeReview()
    {
        DisarmNuclearMapPick(restoreModal: false);
        if (IsInstanceValid(_nuclearStrikeComposer))
        {
            _nuclearStrikeComposer.GetParent()?.RemoveChild(_nuclearStrikeComposer);
            _nuclearStrikeComposer.QueueFree();
            if (_globe is not null) _globe.LoadingInputBlocked = false;
        }
        _nuclearStrikeComposer = null;
        _nuclearPendingNote = "";
        RestoreDecisionFocus(ref _nuclearStrikeReturnFocus);
    }

    private void OpenNuclearStrikeReview(bool cities) =>
        OpenNuclearStrikeReview(cities, preselectedCountry: null, preselectedRegion: null, preselectedArmy: null);

    internal void OpenNuclearStrikeReview(
        bool cities,
        Nation preselectedCountry = null,
        ScenarioState preselectedRegion = null,
        Army preselectedArmy = null)
    {
        if (_campaign?.Player is not { } player) return;
        CloseNuclearStrikeReview();
        CloseWarDeclaration();
        CloseDealComposer();
        CloseUltimatumComposer();

        _nuclearStrikeReturnFocus = GetViewport().GuiGetFocusOwner();
        _nuclearStrikeIssuer = player.Id;
        _nuclearMode = preselectedArmy is not null
            ? NuclearStrikeMode.TacticalArmy
            : cities ? NuclearStrikeMode.StrategicRegion : NuclearStrikeMode.TacticalArmy;

        var preTarget = preselectedCountry ?? (preselectedRegion is not null
            ? NuclearTargetingHelper.ResolveRegionOwner(_campaign, preselectedRegion)
            : preselectedArmy is not null ? _campaign.NationById(preselectedArmy.NationId) : null);
        _nuclearIncludePeacetimeFlag = preTarget is not null && preTarget.Id != player.Id &&
                                       !NuclearTargetingHelper.IsAtWarWith(_campaign, player.Id, preTarget.Id);
        _nuclearPendingNote = "";

        _nuclearStrikeComposer = FullLayer("NuclearStrikeComposer");
        AddChild(_nuclearStrikeComposer);
        _nuclearStrikeComposer.MoveToFront();
        if (_globe is not null) _globe.LoadingInputBlocked = true;

        var veil = new ColorRect { Color = Ui.Colour("surface.overlay"), MouseFilter = MouseFilterEnum.Stop };
        veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _nuclearStrikeComposer.AddChild(veil);
        ChromePlateArt.AttachModalBackdrop(veil);

        var panel = TexturedPanel(_nuclearStrikeComposer, PanelSurface.Modal);
        panel.Name = "NuclearStrikePanel";
        MenuChromeTheme.StyleArchitecturalPlate(panel, brassCorners: true, padX: 22, padY: 18);
        Ui.Place(panel, "modal.ultimatum");

        var rows = PanelRows(panel, 18, 14, 10);
        ScreenHeader(rows,
            Tr("Nuclear strike planning"),
            Tr("ui.nuc.header_sub"),
            false,
            ActionButton("×", CloseNuclearStrikeReview, 38, 32));

        // 1. Mode Switch: Tactical Strike (Army / Province) vs Strategic Strike (Region / Cities)
        SectionRule(rows, Tr("ui.nuc.sec.mode"));
        var modeRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        modeRow.AddThemeConstantOverride("separation", 8);
        rows.AddChild(modeRow);

        _nuclearModeTactical = ActionButton(Tr("ui.nuc.mode.tactical"), () => SetNuclearMode(NuclearStrikeMode.TacticalArmy), 0, 38, _nuclearMode == NuclearStrikeMode.TacticalArmy);
        _nuclearModeTactical.Name = "NuclearModeTactical";
        _nuclearModeTactical.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _nuclearModeTactical.TooltipText = Ui.Tip(Tr(StrikeHelp));
        modeRow.AddChild(_nuclearModeTactical);

        _nuclearModeStrategic = ActionButton(Tr("ui.nuc.mode.strategic"), () => SetNuclearMode(NuclearStrikeMode.StrategicRegion), 0, 38, _nuclearMode == NuclearStrikeMode.StrategicRegion);
        _nuclearModeStrategic.Name = "NuclearModeStrategic";
        _nuclearModeStrategic.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _nuclearModeStrategic.TooltipText = Ui.Tip(Tr(CitiesHelp));
        modeRow.AddChild(_nuclearModeStrategic);

        // 2. Target Country + Interactive Map Pick + Peacetime Opt-in
        SectionRule(rows, Tr("Nuclear target country"));
        var countryRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        countryRow.AddThemeConstantOverride("separation", 8);
        rows.AddChild(countryRow);

        _nuclearCountry = new OptionButton
        {
            Name = "NuclearTargetCountry",
            FitToLongestItem = false,
            ExpandIcon = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 40)
        };
        _nuclearCountry.AddThemeConstantOverride("icon_max_width", 30);
        countryRow.AddChild(_nuclearCountry);

        _nuclearPickMapButton = ActionButton(Tr("ui.nuc.pick_map"), BeginNuclearMapPick, 178, 40, false);
        _nuclearPickMapButton.Name = "NuclearPickMapButton";
        _nuclearPickMapButton.TooltipText = Ui.Tip(Tr("ui.nuc.pick_map_tip"));
        countryRow.AddChild(_nuclearPickMapButton);

        _nuclearIncludePeacetime = new CheckBox
        {
            Name = "NuclearIncludePeacetime",
            Text = Tr("ui.nuc.peacetime_toggle"),
            ButtonPressed = _nuclearIncludePeacetimeFlag,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _nuclearIncludePeacetime.AddThemeFontOverride("font", PresentationFonts.For("ui.default"));
        _nuclearIncludePeacetime.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        _nuclearIncludePeacetime.AddThemeColorOverride("font_color", Ui.Colour("text.body_soft"));
        rows.AddChild(_nuclearIncludePeacetime);

        // Preemptive war / DEFCON escalation notice box
        _nuclearWarningCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Visible = false };
        _nuclearWarningCard.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = Ui.Colour("surface.inset"),
            BorderColor = Ui.Colour("state.negative"),
            BorderWidthLeft = 3,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 3,
            CornerRadiusTopRight = 3,
            CornerRadiusBottomLeft = 3,
            CornerRadiusBottomRight = 3,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 6,
            ContentMarginBottom = 6
        });
        rows.AddChild(_nuclearWarningCard);
        _nuclearWarningLabel = WrappedUltimatumText("", 13);
        _nuclearWarningLabel.Name = "NuclearWarningLabel";
        _nuclearWarningLabel.LabelSettings.FontColor = Ui.Colour("state.warning");
        _nuclearWarningCard.AddChild(_nuclearWarningLabel);

        // 3. Target Region & Target Army / Province selectors
        SectionRule(rows, Tr("ui.nuc.sec.target"));
        var targetGrid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        targetGrid.AddThemeConstantOverride("h_separation", 10);
        targetGrid.AddThemeConstantOverride("v_separation", 6);
        rows.AddChild(targetGrid);

        _nuclearRegionLabel = Title(Tr("ui.nuc.lbl.region"), 13, Ui.Colour("text.body_soft"));
        _nuclearRegionLabel.CustomMinimumSize = new Vector2(130, 0);
        targetGrid.AddChild(_nuclearRegionLabel);
        _nuclearRegionSelect = new OptionButton
        {
            Name = "NuclearTargetRegion",
            FitToLongestItem = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 36)
        };
        targetGrid.AddChild(_nuclearRegionSelect);

        _nuclearArmyLabel = Title(Tr("ui.nuc.lbl.army"), 13, Ui.Colour("text.body_soft"));
        _nuclearArmyLabel.CustomMinimumSize = new Vector2(130, 0);
        targetGrid.AddChild(_nuclearArmyLabel);
        _nuclearArmySelect = new OptionButton
        {
            Name = "NuclearTargetArmy",
            FitToLongestItem = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 36)
        };
        targetGrid.AddChild(_nuclearArmySelect);

        // 4. Scrollable Casualties / ABM / Consequence Preview Well
        var previewWell = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            ClipContents = true
        };
        previewWell.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(12, 10));
        rows.AddChild(previewWell);

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FollowFocus = true
        };
        previewWell.AddChild(scroll);

        _nuclearStrikePreview = WrappedUltimatumText("", 13);
        _nuclearStrikePreview.Name = "NuclearStrikePreview";
        _nuclearStrikePreview.AddThemeFontOverride("font", PresentationFonts.Tabular());
        scroll.AddChild(_nuclearStrikePreview);

        _nuclearStrikeFeedback = WrappedUltimatumText("", 13);
        _nuclearStrikeFeedback.Name = "NuclearStrikeFeedback";
        _nuclearStrikeFeedback.LabelSettings.FontColor = Ui.Colour("state.warning");
        rows.AddChild(_nuclearStrikeFeedback);

        // 5. Actions Footer
        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 12);
        rows.AddChild(actions);

        var cancel = ActionButton("Cancel", CloseNuclearStrikeReview, 0, 40);
        cancel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(cancel);

        _nuclearStrikeSend = ActionButton("Review nuclear strike", SubmitChosenNuclearStrike, 0, 40, true);
        _nuclearStrikeSend.Name = "SendChosenNuclearStrike";
        _nuclearStrikeSend.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(_nuclearStrikeSend);

        // Wire signals
        _nuclearCountry.ItemSelected += _ =>
        {
            _nuclearPendingNote = "";
            PopulateTargetRegionsAndArmies(preferredRegion: null, preferredArmy: null);
            RefreshChosenNuclearStrike();
        };
        _nuclearRegionSelect.ItemSelected += _ =>
        {
            _nuclearPendingNote = "";
            SyncArmiesForSelectedRegion(preferredArmy: null);
            RefreshChosenNuclearStrike();
        };
        _nuclearArmySelect.ItemSelected += _ =>
        {
            _nuclearPendingNote = "";
            RefreshChosenNuclearStrike();
        };
        _nuclearIncludePeacetime.Toggled += pressed =>
        {
            _nuclearIncludePeacetimeFlag = pressed;
            _nuclearPendingNote = "";
            var prevCountry = ChosenNuclearCountry();
            PopulateCountryDropdown(prevCountry?.Id ?? -1);
            PopulateTargetRegionsAndArmies(ChosenNuclearRegion(), ChosenNuclearArmy());
            RefreshChosenNuclearStrike();
        };

        PopulateCountryDropdown(preTarget?.Id ?? -1);
        PopulateTargetRegionsAndArmies(preselectedRegion, preselectedArmy);
        RefreshModeVisuals();
        RefreshChosenNuclearStrike();
        ReadableDecision(panel, "modal.ultimatum");
        _nuclearCountry.GrabFocus();
    }

    private void SetNuclearMode(NuclearStrikeMode mode)
    {
        if (_nuclearMode == mode) return;
        _nuclearMode = mode;
        _nuclearPendingNote = "";
        RefreshModeVisuals();
        PopulateTargetRegionsAndArmies(ChosenNuclearRegion(), ChosenNuclearArmy());
        RefreshChosenNuclearStrike();
    }

    private void RefreshModeVisuals()
    {
        var tactical = _nuclearMode == NuclearStrikeMode.TacticalArmy;
        if (IsInstanceValid(_nuclearModeTactical)) StyleButton(_nuclearModeTactical, tactical);
        if (IsInstanceValid(_nuclearModeStrategic)) StyleButton(_nuclearModeStrategic, !tactical);
        if (IsInstanceValid(_nuclearArmyLabel)) _nuclearArmyLabel.Visible = tactical;
        if (IsInstanceValid(_nuclearArmySelect)) _nuclearArmySelect.Visible = tactical;
    }

    private void PopulateCountryDropdown(int preferredNationId)
    {
        _nuclearCountryOptions.Clear();
        _nuclearCountry.Clear();
        _nuclearCountry.AddItem(Tr("Choose a target country…"));
        _nuclearCountry.SetItemMetadata(0, -1);

        if (_campaign?.Player is not { } player) return;
        _nuclearCountryOptions.AddRange(NuclearTargetingHelper.ListCandidateCountries(_campaign, player, _nuclearIncludePeacetimeFlag));
        var pickIdx = 0;
        foreach (var opt in _nuclearCountryOptions)
        {
            var index = _nuclearCountry.ItemCount;
            var badge = opt.AtWar ? Tr("ui.nuc.tag.war") : Tr("ui.nuc.tag.peace");
            _nuclearCountry.AddIconItem(FlagTextureFor(opt.Nation.Tag), $"{opt.Nation.DisplayName} [{badge}]");
            _nuclearCountry.GetPopup().SetItemIconMaxWidth(index, 28);
            _nuclearCountry.SetItemMetadata(index, opt.Nation.Id);
            if (opt.Nation.Id == preferredNationId) pickIdx = index;
        }
        if (pickIdx == 0 && preferredNationId < 0 && _nuclearCountryOptions.Count == 1)
            pickIdx = 1;
        _nuclearCountry.Select(pickIdx);
    }

    private void PopulateTargetRegionsAndArmies(ScenarioState preferredRegion, Army preferredArmy)
    {
        _nuclearRegionOptions.Clear();
        _nuclearRegionSelect.Clear();

        var target = ChosenNuclearCountry();
        if (target is null)
        {
            _nuclearRegionSelect.AddItem(Tr("Choose a target country…"));
            _nuclearRegionSelect.SetItemMetadata(0, -1);
            _nuclearRegionSelect.Disabled = true;
            SyncArmiesForSelectedRegion(null);
            return;
        }

        _nuclearRegionOptions.AddRange(NuclearTargetingHelper.ListTargetRegions(_campaign, target, _nuclearMode,
            _campaign?.Player, _nuclearIncludePeacetimeFlag));
        if (_nuclearRegionOptions.Count == 0)
        {
            _nuclearRegionSelect.AddItem(Tr("No eligible target"));
            _nuclearRegionSelect.SetItemMetadata(0, -1);
            _nuclearRegionSelect.Disabled = true;
            SyncArmiesForSelectedRegion(null);
            return;
        }

        _nuclearRegionSelect.Disabled = false;
        var wantedStateIdx = preferredArmy is not null
            ? NuclearTargetingHelper.ResolveProvinceRegion(_campaign, preferredArmy.ProvinceId)?.MapIndex ?? preferredRegion?.MapIndex ?? -1
            : preferredRegion?.MapIndex ?? -1;

        var pickIdx = 0;
        for (var i = 0; i < _nuclearRegionOptions.Count; i++)
        {
            var opt = _nuclearRegionOptions[i];
            _nuclearRegionSelect.AddItem(opt.DisplayLabel);
            _nuclearRegionSelect.SetItemMetadata(i, opt.Region.MapIndex);
            if (opt.Region.MapIndex == wantedStateIdx) pickIdx = i;
        }
        _nuclearRegionSelect.Select(pickIdx);
        SyncArmiesForSelectedRegion(preferredArmy);
    }

    private void SyncArmiesForSelectedRegion(Army preferredArmy)
    {
        _nuclearArmyOptions.Clear();
        _nuclearArmySelect.Clear();

        var target = ChosenNuclearCountry();
        if (target is null || _nuclearMode != NuclearStrikeMode.TacticalArmy)
        {
            _nuclearArmySelect.AddItem("—");
            _nuclearArmySelect.SetItemMetadata(0, -1);
            _nuclearArmySelect.Disabled = true;
            return;
        }

        var region = ChosenNuclearRegion();
        var filtered = NuclearTargetingHelper.ListTargetArmies(_campaign, target, region, _campaign?.Player, _nuclearIncludePeacetimeFlag);
        if (filtered.Count == 0)
            filtered = NuclearTargetingHelper.ListTargetArmies(_campaign, target, null, _campaign?.Player, _nuclearIncludePeacetimeFlag);

        _nuclearArmyOptions.AddRange(filtered);
        if (_nuclearArmyOptions.Count == 0)
        {
            _nuclearArmySelect.AddItem(Tr("No enemy force is within reach of a weapon."));
            _nuclearArmySelect.SetItemMetadata(0, -1);
            _nuclearArmySelect.Disabled = true;
            return;
        }

        _nuclearArmySelect.Disabled = false;
        var pickIdx = 0;
        for (var i = 0; i < _nuclearArmyOptions.Count; i++)
        {
            var opt = _nuclearArmyOptions[i];
            _nuclearArmySelect.AddItem(opt.DisplayLabel);
            _nuclearArmySelect.SetItemMetadata(i, opt.Army.Id);
            if (preferredArmy is not null && opt.Army.Id == preferredArmy.Id) pickIdx = i;
        }
        _nuclearArmySelect.Select(pickIdx);
    }

    private Nation ChosenNuclearCountry() =>
        IsInstanceValid(_nuclearCountry) && _nuclearCountry.Selected > 0
            ? _campaign?.NationById(_nuclearCountry.GetItemMetadata(_nuclearCountry.Selected).AsInt32())
            : null;

    private ScenarioState ChosenNuclearRegion()
    {
        if (!IsInstanceValid(_nuclearRegionSelect) || _nuclearRegionSelect.Selected < 0 || _nuclearRegionOptions.Count == 0)
            return null;
        var mapIdx = _nuclearRegionSelect.GetItemMetadata(_nuclearRegionSelect.Selected).AsInt32();
        foreach (var opt in _nuclearRegionOptions)
            if (opt.Region.MapIndex == mapIdx) return opt.Region;
        return null;
    }

    private Army ChosenNuclearArmy()
    {
        if (_nuclearMode != NuclearStrikeMode.TacticalArmy || !IsInstanceValid(_nuclearArmySelect) ||
            _nuclearArmySelect.Selected < 0 || _nuclearArmyOptions.Count == 0)
            return null;
        var armyId = _nuclearArmySelect.GetItemMetadata(_nuclearArmySelect.Selected).AsInt32();
        foreach (var opt in _nuclearArmyOptions)
            if (opt.Army.Id == armyId) return opt.Army;
        return null;
    }

    private int ChosenNuclearProvince(Nation target)
    {
        var army = ChosenNuclearArmy();
        if (army is not null && army.ProvinceId > 0) return army.ProvinceId;

        var region = ChosenNuclearRegion();
        if (region is not null)
        {
            foreach (var opt in _nuclearRegionOptions)
                if (opt.Region.MapIndex == region.MapIndex && opt.RepresentativeProvinceId > 0)
                    return opt.RepresentativeProvinceId;
        }

        if (target is null) return 0;
        return _nuclearMode == NuclearStrikeMode.StrategicRegion
            ? NuclearPosture.CityTarget(_campaign, _campaign.Player, out _, target)
            : NuclearPosture.StrikeTarget(_campaign, _campaign.Player, out _, target);
    }

    private void RefreshChosenNuclearStrike()
    {
        if (!IsInstanceValid(_nuclearStrikeSend)) return;
        _nuclearStrikeReviewed = false;
        _nuclearStrikeSend.Text = Tr("Review nuclear strike");

        var player = _campaign?.Player;
        var target = ChosenNuclearCountry();
        var region = ChosenNuclearRegion();
        var army = ChosenNuclearArmy();
        var province = target is null ? 0 : ChosenNuclearProvince(target);

        var preview = NuclearTargetingHelper.EvaluatePreview(
            _campaign, player, target, _nuclearMode, region, army, province, _nuclearIncludePeacetimeFlag);

        if (IsInstanceValid(_nuclearWarningCard) && IsInstanceValid(_nuclearWarningLabel))
        {
            if (preview.RequiresPreemptiveWar && preview.PreemptiveWarning.Length > 0)
            {
                _nuclearWarningCard.Visible = true;
                _nuclearWarningLabel.Text = preview.PreemptiveWarning;
            }
            else if (target is not null)
            {
                _nuclearWarningCard.Visible = true;
                _nuclearWarningLabel.Text = Loc.Format("ui.nuc.defcon_alert_fmt", preview.EstimatedDefconAfter);
            }
            else
            {
                _nuclearWarningCard.Visible = false;
            }
        }

        _nuclearStrikeSend.Disabled = !preview.CanExecute;
        _nuclearStrikeSend.TooltipText = Ui.Tip(preview.BlockedReason);
        _nuclearStrikeFeedback.Text = _nuclearPendingNote.Length > 0 ? _nuclearPendingNote : preview.BlockedReason;

        if (target is null)
        {
            _nuclearStrikePreview.Text = Tr(_nuclearMode == NuclearStrikeMode.StrategicRegion ? CitiesHelp : StrikeHelp)
                                         + "\n\n" + Tr("There is no taking it back.");
            return;
        }

        var targetEntity = _nuclearMode == NuclearStrikeMode.StrategicRegion
            ? region?.DisplayName ?? Tr("No eligible target")
            : army is not null
                ? Loc.Format("ui.nuc.army_opt_fmt", army.Name, army.Divisions, Fmt.People(army.Personnel), region?.DisplayName ?? "")
                : region?.DisplayName ?? Tr("No enemy force is within reach of a weapon.");

        var casualtiesBlock = _nuclearMode == NuclearStrikeMode.StrategicRegion
            ? Loc.Format("ui.nuc.preview.casualties_strat_fmt", Fmt.People(preview.EstimatedCivilianCasualties), preview.EstimatedMilitaryCasualties.ToString("N0", Loc.Culture))
            : Loc.Format("ui.nuc.preview.casualties_tact_fmt", preview.EstimatedMilitaryCasualties.ToString("N0", Loc.Culture));

        _nuclearStrikePreview.Text =
            Loc.Format("ui.nuc.preview.header_fmt",
                target.DisplayName,
                region?.DisplayName ?? Tr("No eligible target"),
                targetEntity,
                preview.CostCredit,
                player?.PoliticalPoints ?? 0f)
            + "\n\n" + casualtiesBlock
            + "\n" + preview.AbmDefenseNote
            + "\n\n" + preview.ConsequenceLine
            + "\n\n" + Tr(_nuclearMode == NuclearStrikeMode.StrategicRegion ? CitiesHelp : StrikeHelp)
            + "\n" + Tr("There is no taking it back.");
    }

    private void BeginNuclearMapPick()
    {
        if (!IsInstanceValid(_nuclearStrikeComposer) || _hudLayer is null) return;
        _nuclearMapPickArmed = true;
        _nuclearStrikeComposer.Visible = false;
        if (_globe is not null) _globe.LoadingInputBlocked = false;
        ShowNuclearMapPickBanner();
    }

    private void ShowNuclearMapPickBanner()
    {
        if (IsInstanceValid(_nuclearMapPickBanner)) _nuclearMapPickBanner.QueueFree();

        var banner = new PanelContainer { Name = "NuclearMapPickBanner" };
        banner.SetAnchorsPreset(LayoutPreset.CenterTop);
        banner.AnchorLeft = banner.AnchorRight = 0.5f;
        banner.OffsetLeft = -270;
        banner.OffsetRight = 270;
        banner.OffsetTop = 78;
        banner.OffsetBottom = 132;
        banner.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = Ui.Colour("surface.panel"),
            BorderColor = Ui.Colour("text.accent"),
            BorderWidthLeft = 2,
            BorderWidthTop = 2,
            BorderWidthRight = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            ContentMarginLeft = 14,
            ContentMarginRight = 14,
            ContentMarginTop = 8,
            ContentMarginBottom = 8
        });

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        banner.AddChild(row);

        _nuclearMapPickNote = Title(Tr("ui.nuc.map_pick.banner"), 13, Ui.Colour("text.bright"));
        _nuclearMapPickNote.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _nuclearMapPickNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        row.AddChild(_nuclearMapPickNote);

        var cancel = ActionButton("Cancel", () => DisarmNuclearMapPick(restoreModal: true), 92, 32);
        cancel.Name = "CancelNuclearMapPick";
        row.AddChild(cancel);

        _hudLayer.AddChild(banner);
        banner.MoveToFront();
        _nuclearMapPickBanner = banner;
    }

    private void DisarmNuclearMapPick(bool restoreModal)
    {
        _nuclearMapPickArmed = false;
        if (IsInstanceValid(_nuclearMapPickBanner))
        {
            _nuclearMapPickBanner.GetParent()?.RemoveChild(_nuclearMapPickBanner);
            _nuclearMapPickBanner.QueueFree();
        }
        _nuclearMapPickBanner = null;
        if (restoreModal && IsInstanceValid(_nuclearStrikeComposer))
        {
            _nuclearStrikeComposer.Visible = true;
            _nuclearStrikeComposer.MoveToFront();
            if (_globe is not null) _globe.LoadingInputBlocked = true;
        }
    }

    internal bool HandleNuclearMapPickInput(InputEvent input)
    {
        if (!_nuclearMapPickArmed) return false;
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        {
            DisarmNuclearMapPick(restoreModal: true);
            GetViewport().SetInputAsHandled();
            return true;
        }
        return false;
    }

    private bool TryNuclearArmyPick(Army army)
    {
        if (!_nuclearMapPickArmed || _campaign?.Player is not { } player || army is null) return false;
        var owner = _campaign.NationById(army.NationId);
        if (owner is null || owner.Id == player.Id)
        {
            if (IsInstanceValid(_nuclearMapPickNote)) _nuclearMapPickNote.Text = Tr("ui.nuc.map_pick.own_rejected");
            PlayStrategicCue("ui_error");
            return true;
        }
        var region = NuclearTargetingHelper.ResolveProvinceRegion(_campaign, army.ProvinceId);
        ApplyNuclearMapSelection(owner, region, army);
        return true;
    }

    private bool TryNuclearMapPick(GlobePick pick)
    {
        if (!_nuclearMapPickArmed || _campaign?.Player is not { } player) return false;
        var region = pick.State;
        var owner = pick.Nation ?? NuclearTargetingHelper.ResolveRegionOwner(_campaign, region);
        if (owner is null || owner.Id == player.Id)
        {
            if (IsInstanceValid(_nuclearMapPickNote)) _nuclearMapPickNote.Text = Tr("ui.nuc.map_pick.own_rejected");
            PlayStrategicCue("ui_error");
            return true;
        }
        ApplyNuclearMapSelection(owner, region, null);
        return true;
    }

    private void ApplyNuclearMapSelection(Nation owner, ScenarioState region, Army army)
    {
        var player = _campaign?.Player;
        if (player is null) { DisarmNuclearMapPick(restoreModal: true); return; }

        var atWar = NuclearTargetingHelper.IsAtWarWith(_campaign, player.Id, owner.Id);
        if (!atWar && !_nuclearIncludePeacetimeFlag)
        {
            // Never silently authorize preemptive war; restore composer and explain clearly.
            _nuclearPendingNote = Loc.Format("ui.nuc.map_pick.peacetime_note_fmt", owner.DisplayName);
            DisarmNuclearMapPick(restoreModal: true);
            RefreshChosenNuclearStrike();
            PlayStrategicCue("ui_select");
            return;
        }

        _nuclearPendingNote = "";
        if (army is not null) _nuclearMode = NuclearStrikeMode.TacticalArmy;
        DisarmNuclearMapPick(restoreModal: true);
        RefreshModeVisuals();
        PopulateCountryDropdown(owner.Id);
        PopulateTargetRegionsAndArmies(region, army);
        RefreshChosenNuclearStrike();
        PlayStrategicCue("ui_select");
    }

    private void SubmitChosenNuclearStrike()
    {
        if (_campaign?.Player?.Id != _nuclearStrikeIssuer) { CloseNuclearStrikeReview(); return; }
        var target = ChosenNuclearCountry();
        if (target is null) { RefreshChosenNuclearStrike(); return; }

        var region = ChosenNuclearRegion();
        var army = ChosenNuclearArmy();
        var province = ChosenNuclearProvince(target);
        var preview = NuclearTargetingHelper.EvaluatePreview(
            _campaign, _campaign.Player, target, _nuclearMode, region, army, province, _nuclearIncludePeacetimeFlag);
        if (!preview.CanExecute) { RefreshChosenNuclearStrike(); return; }

        var targetRegionIdx = region?.MapIndex ?? -1;
        var targetArmyId = army?.Id ?? -1;

        if (!_nuclearStrikeReviewed)
        {
            _nuclearStrikeReviewed = true;
            _nuclearStrikeReviewDay = _campaign.ElapsedDays;
            _nuclearStrikeReviewProvince = province;
            _nuclearStrikeReviewTargetId = target.Id;
            _nuclearStrikeReviewMode = _nuclearMode;
            _nuclearStrikeReviewRegionIdx = targetRegionIdx;
            _nuclearStrikeReviewArmyId = targetArmyId;
            _nuclearStrikeSend.Text = Loc.Format("Give the order against {0}", target.DisplayName);
            _nuclearStrikeFeedback.Text = Tr("Check the named country and strike type. Confirming gives the order; Escape cancels.");
            return;
        }

        if (_nuclearStrikeReviewDay != _campaign.ElapsedDays ||
            _nuclearStrikeReviewProvince != province ||
            _nuclearStrikeReviewTargetId != target.Id ||
            _nuclearStrikeReviewMode != _nuclearMode ||
            _nuclearStrikeReviewRegionIdx != targetRegionIdx ||
            _nuclearStrikeReviewArmyId != targetArmyId)
        {
            RefreshChosenNuclearStrike();
            _nuclearStrikeFeedback.Text = Tr("The world changed since your review. Review the current terms again before signing.");
            return;
        }

        var command = NuclearTargetingHelper.BuildStrikeCommand(
            _nuclearStrikeIssuer, target, _nuclearMode, region, army, province, _nuclearIncludePeacetimeFlag);
        _campaign.Commands.Enqueue(command);
        _campaign.Commands.ApplyAll(_campaign);
        if (_networkConnected && !_networkIsHost)
        {
            _nuclearStrikeSend.Disabled = true;
            _nuclearStrikeFeedback.Text = Tr("Order sent to the host. Awaiting confirmation.");
            return;
        }
        if (!command.Changed) { RefreshChosenNuclearStrike(); return; }
        CloseNuclearStrikeReview();
        RefreshDefconOverview();
        Refresh();
    }
}
