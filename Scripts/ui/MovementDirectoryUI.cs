using System.Linq;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>
/// Every landless movement in the world, on a page of its own.
///
/// The list used to stand inside each movement's card, over the movement itself: whoever pressed one movement was
/// shown the other hundred and eleven first (the owner, 1 December 2026). Pressing a movement now shows that
/// movement; the list is where it is asked for - the world's alert, the navigator, Shift+O, and the card's own
/// way back to it.
/// </summary>
public partial class DealOrForceGame
{
    /// <summary>Whether the panel shows the list of all movements instead of one of them.</summary>
    private bool _movementDirectory;

    /// <summary>The list of all movements, for whoever asks for the list and not for one of them.</summary>
    internal void ShowMovementDirectory()
    {
        if (_movementPanel is null || _campaign is null) return;
        RememberMovementViewport();
        TakeMovementPanelsPlace();
        _movementDirectory = true;
        RefreshMovementPanel();
    }

    /// <summary>Asked for with no movement named: the list for whoever watches, and a second press puts it away.</summary>
    private void OpenMovementDirectory()
    {
        if (_movementPanel is { Visible: true } && !_movementDirectory && ObserverUiRules.IsObserving(_campaign, _observerMode)) ShowMovementDirectory();
        else ToggleMovementPanel();
    }

    /// <summary>It takes the place of whatever stood there, and is built afresh.</summary>
    private void TakeMovementPanelsPlace()
    {
        if (_sidePanel is { Visible: true }) CloseSidePanel(dropRegionSelection: false);
        if (_armyPanel is { Visible: true }) SetArmyPanelVisible(false);
        if (_countryCard is { Visible: true }) HideMapSelection(false);
        _shell?.WorkPanel.Close();
        _movementSideSeen = false;
        ShiftHudDock(_movementPanel);
        _movementPanel.Visible = true;
        _movementPanel.MoveToFront();
        if (IsNewShellActive) SyncNewShellLeftAndBottomDock();
        _movementBuiltFrom = "";
    }

    private void RefreshMovementDirectory()
    {
        // A hundred rows are not built twice a second because a hundredth of somebody's standing moved.
        if (_movementBuiltFrom.Length > 0 && Time.GetTicksMsec() - _movementDirectoryBuilt < 2000) return;
        RememberMovementViewport();
        var observed = ObserverUiRules.ObservedLandlessMovements(_campaign);
        var signature = "directory|" + _campaign.GetHashCode() + "|" + Loc.Revision + "|" +
            string.Join(",", observed.Select(m => $"{m.Id}:{m.Tag}:{m.DisplayName}:{m.Movement.Legitimacy:0.00}:{m.Movement.HeadquartersStateMapIndex}"));
        _movementDirectoryBuilt = Time.GetTicksMsec();
        if (signature == _movementBuiltFrom) return;
        _movementBuiltFrom = signature;
        ClearChildren(_movementRows);
        RestoreMovementViewport(MovementDirectoryView);
        BuildMovementListHeader();
        AddObservedMovementsSelector();
    }

    /// <summary>Where the list's scroll is remembered: no country has this number.</summary>
    private const int MovementDirectoryView = int.MaxValue;
    private ulong _movementDirectoryBuilt;

    private void BuildMovementListHeader()
    {
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 10);
        _movementRows.AddChild(header);
        var title = Fixed(Title(Loc.Get("obs.ui.movements.short_heading"), 20, Ui.Colour("text.accent")));
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        header.AddChild(title);
        header.AddChild(MovementCloseButton());
    }

    private Button MovementCloseButton()
    {
        var isTouch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var close = ActionButton("×", CloseMovementPanel, isTouch ? 42 : 32, isTouch ? 42 : 32);
        close.Name = "CloseMovementPanel";
        close.AddThemeFontSizeOverride("font_size", Ui.Text(isTouch ? 20 : 16));
        close.TooltipText = Ui.Tip(Tr("Close"));
        return close;
    }

    /// <summary>The way from one movement to the list of them.</summary>
    private void AddMovementDirectoryLink()
    {
        var count = ObserverUiRules.ObservedLandlessMovements(_campaign).Count;
        if (count < 2) return;
        var link = ActionButton(Loc.Format("obs.ui.movements.all_fmt", count), ShowMovementDirectory, 0, Platform.PlatformProfile.Current?.IsTouchPrimary == true ? 40 : 28);
        link.Name = "OpenMovementDirectory";
        link.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        _movementRows.AddChild(link);
    }

    private void AddObservedMovementsSelector()
    {
        var observed = ObserverUiRules.ObservedLandlessMovements(_campaign);
        _movementRows.AddChild(MovementHeading(Loc.Format("obs.ui.movements.world_list_fmt", observed.Count)));
        if (observed.Count == 0)
        {
            _movementRows.AddChild(MovementNotice("movement_headquarters", Loc.Get("obs.ui.movements.empty_world"), "text.muted"));
            return;
        }
        var list = new VBoxContainer { Name = "ObservedMovementsDirectory", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 2);
        _movementRows.AddChild(list);
        foreach (var entry in observed) list.AddChild(MovementDirectoryRow(entry));
    }

    /// <summary>A movement in the list: its flag and name, who keeps it, how it stands.</summary>
    private Button MovementDirectoryRow(Nation entry)
    {
        var host = Movements.HostOf(_campaign, entry);
        var row = new Button
        {
            Name = "ObservedMovement_" + entry.Tag,
            CustomMinimumSize = new Vector2(0, Platform.PlatformProfile.Current?.IsTouchPrimary == true ? 44 : 32),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            FocusMode = Control.FocusModeEnum.None,
            ClipContents = true
        };
        var lit = new StyleBoxFlat { BgColor = Ui.Colour("button.fill_hover", 0.7f) };
        lit.SetCornerRadiusAll(2);
        row.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        row.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        row.AddThemeStyleboxOverride("hover", lit);
        row.AddThemeStyleboxOverride("pressed", lit);
        row.Pressed += () => ShowMovement(entry);
        row.TooltipText = Ui.Tip(Loc.Format("obs.ui.movements.row_tip_fmt", entry.DisplayName, host?.DisplayName ?? Tr("nobody"),
            Fmt.People(entry.Movement.Cadres), Fmt.Percent(entry.Movement.Legitimacy)));
        var inner = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        inner.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        inner.OffsetLeft = 4;
        inner.OffsetRight = -4;
        inner.AddThemeConstantOverride("separation", 8);
        row.AddChild(inner);
        var flag = FlagBadge(entry.Tag, 18);
        flag.Name = "DirectoryFlag_" + entry.Id;
        DiplomaticBrief.Flag(flag, DiplomaticBrief.Movement(entry));
        flag.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        inner.AddChild(flag);
        inner.AddChild(Ellipsed(entry.DisplayName, 14, "text.body", true));
        if (host is not null)
        {
            var hosted = Ellipsed(host.DisplayName, 12, "text.muted");
            // The movement's own name comes first; whose guest it is gives way to it.
            hosted.CustomMinimumSize = new Vector2(96, 0);
            hosted.ClipText = true;
            hosted.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            hosted.SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd;
            hosted.HorizontalAlignment = HorizontalAlignment.Right;
            inner.AddChild(hosted);
        }
        inner.AddChild(new MovementMeter
        {
            Value = entry.Movement.Legitimacy, Mark = -1f,
            Fill = Ui.Colour("text.accent_dim"), Back = Ui.Colour("surface.inset"), MarkColour = Ui.Colour("text.body_soft"),
            CustomMinimumSize = new Vector2(40, 6), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, MouseFilter = Control.MouseFilterEnum.Ignore
        });
        var share = Ellipsed(Fmt.Percent(entry.Movement.Legitimacy), 13, "text.body_soft");
        share.CustomMinimumSize = new Vector2(48, 0);
        share.HorizontalAlignment = HorizontalAlignment.Right;
        inner.AddChild(share);
        return row;
    }
}
