using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Control _eventLayer = null!;
    private Label _eventGrip = null!;
    private Label _eventDeadline = null!;
    private BoxContainer _eventColumns = null!;
    private ScrollContainer _eventArticleScroll = null!;
    private HBoxContainer _eventPaging = null!;
    private Button _eventPrevious = null!;
    private Button _eventNext = null!;
    private Label _eventTitle = null!;
    private Label _eventDescription = null!;
    private TextureRect _eventPicture = null!;
    private AtlasTexture _eventPictureFrame;
    private float _eventPictureFocusY;
    private ScrollContainer _eventOptionsScroll = null!;
    private VBoxContainer _eventOptions = null!;
    private ColorRect _eventVeil = null!;
    private PanelContainer _eventPanel = null!;
    private PendingCampaignEvent _shownEvent;
    private readonly PendingEventHeading _eventHeading = new();
    private WorkspaceAppearance _eventAppearance;
    private (int Day, int Revision) _eventPreviewStamp;
    private readonly List<(Button Button, Label Summary, EventChoiceCaption Caption)> _eventChoiceViews = new();

    /// <summary>Where the player last put the window, and the grab a drag is in.</summary>
    private Vector2? _eventPlaced;
    private bool _eventDragging;
    private Vector2 _eventGrab;

    private void BuildEventInterface()
    {
        _eventLayer = FullLayer("CampaignEvent");
        _eventLayer.Visible = false;
        // Ignore, not Stop. The map underneath stays clickable, so an event is something
        // sitting on the screen rather than something barring the way to it.
        _eventLayer.MouseFilter = MouseFilterEnum.Ignore;
        AddChild(_eventLayer);

        _eventVeil = new ColorRect
        {
            Color = new Color(0.01f, 0.02f, 0.04f, 0.66f),
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false
        };
        _eventVeil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _eventLayer.AddChild(_eventVeil);

        // The shell sizes its top-level panels for fixed HUD slots. Let this movable
        // dialogue use the skin's centre and the actual space for two reading columns.
        var host = FullLayer("EventDialogHost");
        _eventLayer.AddChild(host);
        _eventPanel = TexturedPanel(host, PanelSurface.Modal);
        _eventPanel.Name = "EventDialog";
        Ui.Place(_eventPanel, "modal.event");
        _eventPanel.MouseFilter = MouseFilterEnum.Stop;
        _eventPrint = new DispatchPrintView(_eventPanel);
        var touch = IsTouchPrimaryUi;
        var rows = touch ? PanelRows(_eventPanel, 16, 10, 6) : PanelRows(_eventPanel, 26, 22, 12);
        BuildEventHeader(rows, touch);
        _eventColumns = new BoxContainer { Name = "EventColumns", SizeFlagsVertical = SizeFlags.ExpandFill };
        _eventColumns.AddThemeConstantOverride("separation", touch ? 12 : 20);
        rows.AddChild(_eventColumns);
        BuildEventStory(touch);
        BuildEventResponses(touch);
        GetViewport().SizeChanged += ReflowOpenEvent;
    }

    private void BuildEventHeader(VBoxContainer rows, bool touch)
    {
        // The title bar is the handle. Dragging anywhere else would fight the buttons.
        var header = new HBoxContainer { Name = "EventHeader" };
        header.AddThemeConstantOverride("separation", 14);
        rows.AddChild(header);
        _eventGrip = Title(touch ? "event.read.drag" : "EVENT  ·  drag to move", 14, Ui.Colour("text.caption"));
        _eventGrip.VerticalAlignment = VerticalAlignment.Center;
        _eventGrip.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _eventGrip.MouseFilter = MouseFilterEnum.Stop;
        Tip(_eventGrip, "Drag this bar to move the window. The map underneath stays live.");
        _eventGrip.GuiInput += input => DragEventWindow(_eventGrip, input);
        header.AddChild(_eventGrip);
        _eventDeadline = Title("", 16, Ui.Colour("text.body"));
        _eventDeadline.Name = "EventDeadline";
        _eventDeadline.AutowrapMode = TextServer.AutowrapMode.Off;
        _eventDeadline.VerticalAlignment = VerticalAlignment.Center;
        header.AddChild(_eventDeadline);
        _eventFold = ActionButton("event.fold.hide", FoldEvent, 0, 46);
        _eventFold.Name = "EventFold";
        _eventFold.FocusMode = FocusModeEnum.All;
        Tip(_eventFold, "event.fold.tip");
        header.AddChild(_eventFold);
    }

    private void BuildEventStory(bool touch)
    {
        _eventArticleScroll = new ScrollContainer
        {
            Name = "EventArticleScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Reserve,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill,
            // A third translated answer needs room for both the outcome and the price.
            SizeFlagsStretchRatio = touch ? .68f : .88f, FollowFocus = true
        };
        _eventColumns.AddChild(_eventArticleScroll);
        var article = new VBoxContainer { Name = "EventArticle", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        article.AddThemeConstantOverride("separation", touch ? 6 : 12);
        _eventArticleScroll.AddChild(article);
        _eventPicture = new TextureRect
        {
            Name = "EventPicture", ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            CustomMinimumSize = new Vector2(0, 170), MouseFilter = MouseFilterEnum.Ignore, Visible = false
        };
        _eventPicture.Resized += FrameEventPicture;
        article.AddChild(_eventPicture);
        _eventTitle = Title("", 28, Ui.Colour("text.accent"));
        _eventTitle.Name = "EventHeadline";
        article.AddChild(_eventTitle);
        _eventDescription = Title("", 16, Ui.Colour("text.body"));
        _eventDescription.Name = "EventStory";
        article.AddChild(_eventDescription);
        _eventPrint.Include(_eventDeadline, DispatchPrintView.Type.Accent);
        _eventPrint.Include(_eventTitle, DispatchPrintView.Type.Heading);
        _eventPrint.Include(_eventDescription, DispatchPrintView.Type.Body);
    }

    private void BuildEventResponses(bool touch)
    {
        var answers = new VBoxContainer
        {
            Name = "EventResponses", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsStretchRatio = touch ? 1.32f : 1.12f
        };
        _eventColumns.AddChild(answers);
        _eventPrint.IncludeArticle(_eventGrip, _eventArticleScroll, answers);
        _eventOptionsScroll = new ScrollContainer
        {
            Name = "EventChoicesScroll",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            // An appearing scrollbar must never change line breaks while
            // FitChoice measures the answer and paging controls.
            VerticalScrollMode = ScrollContainer.ScrollMode.Reserve,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill,
            FollowFocus = true
        };
        answers.AddChild(_eventOptionsScroll);
        _eventOptions = new VBoxContainer { Name = "EventChoices", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _eventOptions.AddThemeConstantOverride("separation", touch ? 5 : 8);
        _eventOptionsScroll.AddChild(_eventOptions);
        _eventPaging = new HBoxContainer { Name = "EventPaging", Visible = false };
        _eventPrevious = ActionButton("event.read.previous", () => PageEventChoices(-1), 0, 46);
        _eventNext = ActionButton("event.read.next", () => PageEventChoices(1), 0, 46);
        _eventPrevious.Name = "EventPageUp";
        _eventNext.Name = "EventPageDown";
        foreach (var button in new[] { _eventPrevious, _eventNext })
        {
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.FocusMode = FocusModeEnum.All;
            _eventPaging.AddChild(button);
        }
        answers.AddChild(_eventPaging);
        var bar = _eventOptionsScroll.GetVScrollBar();
        bar.Changed += UpdateEventPaging;
        bar.ValueChanged += _ => UpdateEventPaging();
        answers.Resized += UpdateEventPaging;
    }

    private void UpdateEventPaging()
    {
        // Compare with the whole answer column, including the pager itself. A
        // shorter translation must be able to give that space back to the reader.
        var room = _eventPaging.GetParent<Control>().Size.Y;
        var bar = _eventOptionsScroll.GetVScrollBar();
        _eventPaging.Visible = room > 0 && _eventOptions.GetCombinedMinimumSize().Y > room + 1;
        _eventPrevious.Disabled = bar.Value <= .5;
        _eventNext.Disabled = bar.Value + bar.Page >= bar.MaxValue - .5;
    }

    private void PageEventChoices(int direction)
    {
        var step = Math.Max(1, (int)(_eventOptionsScroll.Size.Y * .78f));
        _eventOptionsScroll.ScrollVertical += direction * step;
    }

    private void UpdateEventDeadline(Campaign world, PendingCampaignEvent pending)
    {
        _eventDeadline.Visible = HasEventDeadline(pending);
        if (_eventDeadline.Visible)
            _eventDeadline.Text = Loc.Format("event.read.deadline", Math.Max(0, pending.ExpiresDay - world.ElapsedDays));
    }

    // Keep an explicit tap through a busy simulation tick. The next HUD read
    // consumes it without making the render thread wait for the worker.
    private bool _eventOpenRequested;

    private void OpenWaitingEvent()
    {
        _eventOpenRequested = true;
        RefreshEventInterface();
    }

    private void RefreshEventInterface()
    {
        var campaign = _campaign;
        if (campaign is null || !_hudLayer.Visible || !campaign.TryEnterRead()) return;
        try
        {
            var open = _eventOpenRequested;
            _eventOpenRequested = false;
            var player = campaign.Player;
            var pending = campaign.NobodyPlays ? null : WaitingEvent(campaign, player);
            if (pending is null) ClearEventWindow();
            else PresentEvent(campaign, player, pending, open);
        }
        finally { campaign.ExitRead(); }
    }

    private static PendingCampaignEvent WaitingEvent(Campaign world, Nation player) =>
        player is null ? null : world.PendingEvents.Find(item => item.NationId == player.Id);

    private void PresentEvent(Campaign campaign, Nation player, PendingCampaignEvent pending, bool open)
    {
        if (_eventLayer is null) EnsureScreen("events", BuildEventInterface);
        var fresh = _shownEvent != pending;
        var view = ReadEventViewport();
        if (!fresh && !open && _reminderStamp.HasValue)
        {
            ShowEventReminder(campaign, pending, view);
            return;
        }
        HideEventReminder();
        SyncEventContents(campaign, player, pending, view);
        if (open || !_eventLayer.Visible) RevealEventPanel();
        if (fresh) AnnounceEvent(campaign);
    }

    private void SyncEventContents(Campaign campaign, Nation player, PendingCampaignEvent pending,
        EventViewport view)
    {
        var fresh = _shownEvent != pending;
        var appearance = CurrentWorkspaceAppearance;
        var stamp = (campaign.ElapsedDays, campaign.StrategicRevision);
        if (!fresh && CanReuseEventControls(appearance, view, pending))
        {
            if (_eventPreviewStamp == stamp) return;
            RefreshEventTerms(campaign, player, pending);
            _eventPreviewStamp = stamp;
            return;
        }

        var scroll = fresh ? 0 : _eventOptionsScroll.ScrollVertical;
        var articleScroll = fresh ? 0 : _eventArticleScroll.ScrollVertical;
        _eventLayout = view;
        _shownEvent = pending;
        LayoutEventPanel(appearance.Touch, pending.Options.Length);
        UpdateEventDeadline(campaign, pending);
        PresentEventArticle(campaign, pending);
        BuildEventChoices(campaign, player, pending, appearance.Touch);
        _eventArticleScroll.ScrollVertical = articleScroll;
        _eventOptionsScroll.ScrollVertical = scroll;
        _eventAppearance = appearance;
        _eventPreviewStamp = stamp;
        // Wait for line wrapping before trimming unused space. Never move a
        // live choice under a finger as the day or its prices change.
        GetTree().Connect(SceneTree.SignalName.ProcessFrame, Callable.From(() => FitEventPage(pending)),
            (uint)ConnectFlags.OneShot);
    }

    private bool CanReuseEventControls(WorkspaceAppearance appearance, EventViewport view, PendingCampaignEvent pending) =>
        _eventAppearance == appearance && _eventLayout == view && _eventChoiceViews.Count == pending.Options.Length;

    private void RevealEventPanel()
    {
        _eventLayer.Show();
        if (!IsGlobeObscuredByFullCoverModal()) _eventLayer.MoveToFront();
    }

    private void AnnounceEvent(Campaign campaign)
    {
        if (SettingsCatalog.Flag("pause_on_event") && !_networkConnected)
        {
            campaign.IsPaused = true;
            _pause.Text = "▶";
        }
        PlayStrategicCue("event_alert");
    }

    private static string EventArticle(Campaign campaign, PendingCampaignEvent pending) =>
        pending switch
        {
            { Bureau: not null } => ResearchBureaus.Article(campaign, pending),
            { Muster: not null } => LevyHarvest.Article(campaign, pending),
            _ => LostLandText.Read(campaign, pending)?.Description ?? PortCourt.Article(campaign, pending)
        };

    private void PresentEventArticle(Campaign campaign, PendingCampaignEvent pending)
    {
        _eventTitle.Text = _eventHeading.Read(campaign, pending);
        _eventDescription.Text = EventArticle(campaign, pending);
        var source = EventCatalog.Find(pending.EraEventId);
        SetEventPicture(source ?? EventCatalog.All.FirstOrDefault(d => d.Title == pending.Title));
        _eventPrint.Present(DispatchPrintStyle.OriginalEra(campaign, pending.CreatedDay, source?.Era),
            EventSystem.IsCabinetBusiness(pending) ? source : null);
    }

    // Refresh prices in place so a new day cannot interrupt a press or move focus.
    private void RefreshEventTerms(Campaign campaign, Nation player, PendingCampaignEvent pending)
    {
        UpdateEventDeadline(campaign, pending);
        if (pending.Bureau != null || pending.Muster != null) _eventDescription.Text = EventArticle(campaign, pending);
        for (var i = 0; i < pending.Options.Length; i++)
        {
            var option = pending.Options[i];
            var (button, summary, caption) = _eventChoiceViews[i];
            summary.Text = EventChoiceSummary(campaign, player, option, pending, i);
            summary.Visible = summary.Text.Length > 0;
            SetEventChoiceName(button, caption, summary.Text);
            SetEventTerms(button, campaign, pending, i);
        }
    }

    private void SetEventTerms(Button button, Campaign campaign, PendingCampaignEvent pending, int index)
    {
        if (pending.Bureau != null) button.Disabled = ResearchBureaus.Refusal(campaign, pending, index).Length > 0;
        else if (pending.Muster != null) button.Disabled = LevyHarvest.Blocked(campaign, pending, index);
        button.TooltipText = Ui.Tip(OptionTooltip(campaign, campaign.Player, pending.Options[index],
            _eventChoiceViews[index].Caption));
    }

    private void BuildEventChoices(Campaign campaign, Nation player, PendingCampaignEvent pending, bool isTouch)
    {
        _eventChoiceViews.Clear();
        foreach (var child in _eventOptions.GetChildren())
        {
            _eventOptions.RemoveChild(child);
            child.QueueFree();
        }
        int choiceHeight = isTouch ? 64 : 58;
        var territory = LostLandText.Read(campaign, pending);
        for (var index = 0; index < pending.Options.Length; index++)
        {
            var captured = index;
            var option = pending.Options[index];
            var summary = EventChoiceSummary(campaign, player, option, pending, index);
            var words = territory?.Choice(index) ?? new EventChoiceCaption(option);
            var button = ActionButton(words.Title, () => ResolveShownEvent(pending, captured), 0, choiceHeight, index == 0);
            button.Name = $"EventChoice{index}";
            button.ClipContents = true;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var label = AttachEventChoiceLabels(button, words, summary, index == 0, isTouch);
            _eventChoiceViews.Add((button, label, words));
            SetEventTerms(button, campaign, pending, index);
            _eventOptions.AddChild(button);
            if (index == 0) continue;
            var previous = _eventChoiceViews[index - 1].Button;
            previous.FocusNeighborBottom = previous.GetPathTo(button);
            button.FocusNeighborTop = button.GetPathTo(previous);
        }
    }

    private void SetEventPicture(CampaignEventDefinition definition)
    {
        var path = EventPictures.PathFor(definition);
        var source = path.Length > 0 && ResourceLoader.Exists(path) ? GD.Load<Texture2D>(path) : null;
        _eventPictureFocusY = definition?.PictureFocusY ?? .5f;
        // Keep ordinary pictures on the existing centred path. An atlas view lets a
        // story change the framing without resampling the image or displacing the choices.
        _eventPictureFrame = source is not null && _eventPictureFocusY != .5f
            ? new AtlasTexture { Atlas = source, FilterClip = true } : null;
        FrameEventPicture();
        _eventPicture.Texture = _eventPictureFrame ?? source;
        _eventPicture.Visible = source is not null;
    }

    private void FrameEventPicture()
    {
        if (_eventPictureFrame?.Atlas is not { } source) return;
        var size = _eventPicture.Size;
        if (size.X <= 0f || size.Y <= 0f) return;
        var width = source.GetWidth();
        var height = source.GetHeight();
        var visible = Math.Min(height, width * size.Y / size.X);
        var top = Math.Clamp(height * _eventPictureFocusY - visible / 2f, 0f, height - visible);
        var region = new Rect2(0, top, width, visible);
        if (_eventPictureFrame.Region != region) _eventPictureFrame.Region = region;
    }

    private static void SetEventChoiceName(Button button, EventChoiceCaption option, string summary)
    {
        var consequence = string.IsNullOrWhiteSpace(option.Consequence) ? "" : " · " + Loc.Get(option.Consequence);
        button.AccessibilityName = button.Text + consequence + (summary.Length == 0 ? "" : " · " + summary);
    }

    private Label AttachEventChoiceLabels(Button button, EventChoiceCaption option,
        string summary, bool primary, bool isTouch)
    {
        // One target per answer. A finger can start a swipe on any of its lines.
        button.FocusMode = FocusModeEnum.All;
        button.ClipText = true;
        SetEventChoiceName(button, option, summary);
        var hiddenText = Ui.Colour("text.body", 0f);
        button.AddThemeColorOverride("font_color", hiddenText);
        button.AddThemeColorOverride("font_hover_color", hiddenText);
        button.AddThemeColorOverride("font_pressed_color", hiddenText);
        button.AddThemeColorOverride("font_focus_color", hiddenText);
        button.AddThemeColorOverride("font_hover_pressed_color", hiddenText);
        button.AddThemeColorOverride("font_disabled_color", hiddenText);

        var hasIcon = button.Icon is not null;
        var pad = new MarginContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            ClipContents = true
        };
        pad.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        pad.AddThemeConstantOverride("margin_left", hasIcon ? 44 : isTouch ? 12 : 18);
        pad.AddThemeConstantOverride("margin_right", isTouch ? 12 : 18);
        pad.AddThemeConstantOverride("margin_top", isTouch ? 4 : 12);
        pad.AddThemeConstantOverride("margin_bottom", isTouch ? 4 : 12);
        button.AddChild(pad);

        var col = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            ClipContents = true
        };
        col.AddThemeConstantOverride("separation", isTouch ? 1 : 4);
        pad.AddChild(col);

        Label AddLine(string name, string text, string colour, int size, int floor)
        {
            var line = Title(text, size, Ui.Colour(colour));
            line.Name = name;
            line.AddThemeFontSizeOverride("font_size", EventTextSize(size, floor));
            if (isTouch) line.AddThemeConstantOverride("line_spacing", 0);
            line.MouseFilter = MouseFilterEnum.Ignore;
            col.AddChild(line);
            return line;
        }
        AddLine("EventAnswer", option.Title, primary ? "text.accent" : "text.body", isTouch ? 17 : 20, 17);
        if (!string.IsNullOrWhiteSpace(option.Consequence))
            AddLine("EventConsequence", option.Consequence, "text.body_soft", 16, isTouch ? 16 : 15);
        var summaryLbl = AddLine("EventCost", summary, "text.accent", 16, isTouch ? 16 : 15);
        summaryLbl.Text = summary;
        summaryLbl.Visible = summary.Length > 0;
        summaryLbl.RemoveMeta(LocSourceMeta);
        summaryLbl.RemoveMeta(LocAppliedMeta);
        void FitChoice()
        {
            if (pad.Size.X < 40f || !button.IsInsideTree()) return;
            var height = Math.Max(isTouch ? 64f : 58f, MathF.Ceiling(pad.GetCombinedMinimumSize().Y));
            if (button.CustomMinimumSize.Y != height)
                button.CustomMinimumSize = new Vector2(button.CustomMinimumSize.X, height);
        }
        pad.MinimumSizeChanged += FitChoice;
        pad.Resized += FitChoice;
        return summaryLbl;
    }

    private void ResolveShownEvent(PendingCampaignEvent shown, int option)
    {
        var campaign = _campaign;
        if (!_eventLayer.Visible || shown != _shownEvent || campaign?.Player?.Id != shown.NationId) return;
        var playerId = campaign.Player.Id;
        var eventId = shown.Id;
        RunConsoleWrite(world =>
        {
            world.Commands.Enqueue(new ResolveCampaignEventCommand
            {
                IssuerId = playerId, EventId = eventId, OptionIndex = option
            });
            world.Commands.ApplyAll(world);
        });
        ClearEventWindow();
        Refresh();
    }

    /// <summary>
    /// Move the window by its title bar, and remember where it was put. A window that goes
    /// back to the middle of the screen every time is a window nobody moves twice.
    /// </summary>
    private void DragEventWindow(Control grip, InputEvent input)
    {
        switch (input)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                if (button.Pressed)
                {
                    _eventGrab = button.GlobalPosition - _eventPanel.GlobalPosition;
                    // The panel is pinned to the middle of the screen by the skin, and a
                    // position set under those anchors is overwritten the next time the
                    // layout runs. Unpin it, keeping exactly where it already is, and from
                    // then on its position is its own.
                    Unpin(_eventPanel);
                }
                _eventDragging = button.Pressed;
                grip.AcceptEvent();
                return;

            case InputEventMouseMotion motion when _eventDragging:
                PlaceEventWindow(motion.GlobalPosition - _eventGrab);
                grip.AcceptEvent();
                return;
        }
    }

    /// <summary>Take a control off its anchors without moving it.</summary>
    private static void Unpin(Control control)
    {
        var where = control.GlobalPosition;
        var size = control.Size;
        control.SetAnchorsPreset(LayoutPreset.TopLeft, false);
        control.Position = where;
        control.Size = size;
    }

    /// <summary>
    /// What choosing an option says it will do, and then what it will actually do: the
    /// prose first, and under it every number the choice moves, in the one format every
    /// tooltip in the game now uses.
    /// </summary>
    private static string EventChoiceSummary(Campaign campaign, Nation player, CampaignEventOption option,
        PendingCampaignEvent pending, int index)
    {
        if (pending.Bureau != null) return ResearchBureaus.Summary(campaign, pending, index);
        var effects = ScriptedEffects.InlineSummary(campaign, player, option.Effect, option.Modifiers);
        if (pending.Muster is { Choice: < 0 })
            return LevyHarvest.Summary(campaign, pending, index) + (effects.Length > 0 ? " · " + effects : "");
        if (pending.Court is { } court && index == court.PaidOption)
            effects = court.Price() + (effects.Length > 0 ? " · " + effects : "");
        if (option.NextDays <= 0 || string.IsNullOrEmpty(option.Next)) return effects;
        var later = EventFollowUpText(campaign, option, compact: true);
        return string.IsNullOrEmpty(effects) ? later : effects + " · " + later;
    }

    private static string EventFollowUpText(Campaign campaign, CampaignEventOption option, bool compact)
    {
        // A mod may link across eras. The gate belongs to the destination, not the open card.
        var era = EventCatalog.Find(option.Next)?.Era;
        if (!string.IsNullOrEmpty(era))
        {
            var passed = campaign?.HistoricalEra?.HasPassed(era) == true;
            if (compact) return passed ? Loc.Get("Era over") : Loc.Format("After {0} d", option.NextDays);
            var name = Loc.GetOr("era." + era, "");
            if (name.Length > 0)
                return passed
                    ? Loc.Format("No follow-up. The era “{0}” has ended.", name)
                    : Loc.Format("A follow-up is possible after {0} days, only during “{1}”. An open event delays the check.", option.NextDays, name);
        }
        return compact
            ? Loc.Format("Review in {0} d", option.NextDays)
            : Loc.Format("In {0} days a follow-up may appear if its conditions still hold.", option.NextDays);
    }

    // Built only by SetEventTerms within RefreshEventInterface's campaign read lock.
    private static string OptionTooltip(Campaign campaign, Nation player, CampaignEventOption option, EventChoiceCaption caption)
    {
        var text = Loc.Get(caption.Consequence);
        if (option.NextDays > 0 && !string.IsNullOrEmpty(option.Next))
            text += "\n" + EventFollowUpText(campaign, option, compact: false);
        if (option.Effect is null && option.Modifiers.Length == 0) return text;

        var effectLines = ScriptedEffects.PreviewForNation(campaign, player, option.Effect);
        var lines = new List<string>(effectLines.Count + option.Modifiers.Length);
        lines.AddRange(effectLines);
        AppendOptionModifiers(option, lines);
        if (lines.Count == 0) return text;
        return text + "\n\n" + Loc.Get("Effects:") + "\n" + string.Join("\n", lines.Select(line => "  " + line));
    }

    private static void AppendOptionModifiers(CampaignEventOption option, List<string> lines)
    {
        if (option.Modifiers.Length == 0) return;
        var granted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (option.Effect is not null)
            foreach (var (id, _) in option.Effect.Grants) granted.Add(id);
        var extra = option.Modifiers.Where(m => !granted.Contains(m.Id)).Select(m => (m.Id, m.Days)).ToArray();
        if (extra.Length > 0) lines.AddRange(ScriptedEffects.SpiritLines(extra));
    }
}
