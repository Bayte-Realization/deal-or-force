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
    private Button _eventArtButton = null!;
    private TextureRect _eventFullPicture = null!;
    private BoxContainer _eventColumns = null!;
    private ScrollContainer _eventArticleScroll = null!;
    private HBoxContainer _eventPaging = null!;
    private Button _eventPrevious = null!;
    private Button _eventNext = null!;
    private (Vector2 Canvas, float Scale, int Floor) _eventLayout;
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
    private WorkspaceAppearance _eventAppearance;
    private (int Day, int Revision) _eventPreviewStamp;
    private readonly List<(Button Button, Label Summary)> _eventChoiceViews = new();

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
        var rows = PanelRows(_eventPanel, 26, 22, 12);

        // The title bar is the handle. Dragging anywhere else would fight the buttons.
        var header = new HBoxContainer { Name = "EventHeader" };
        header.AddThemeConstantOverride("separation", 14);
        rows.AddChild(header);
        _eventGrip = Title("EVENT  ·  drag to move", 14, Ui.Colour("text.caption"));
        _eventGrip.VerticalAlignment = VerticalAlignment.Center;
        _eventGrip.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _eventGrip.MouseFilter = MouseFilterEnum.Stop;
        _eventGrip.TooltipText = Ui.Tip(Tr("Drag this bar to move the window. The map underneath stays live."));
        _eventGrip.GuiInput += input => DragEventWindow(_eventGrip, input);
        header.AddChild(_eventGrip);
        _eventDeadline = Title("", 16, Ui.Colour("text.body"));
        _eventDeadline.Name = "EventDeadline";
        _eventDeadline.AutowrapMode = TextServer.AutowrapMode.Off;
        _eventDeadline.VerticalAlignment = VerticalAlignment.Center;
        header.AddChild(_eventDeadline);
        _eventArtButton = ActionButton("event.read.art", () => ShowEventArt(!_eventFullPicture.Visible), 0, 46);
        _eventArtButton.Name = "EventShowArt";
        _eventArtButton.FocusMode = FocusModeEnum.All;
        header.AddChild(_eventArtButton);
        _eventFullPicture = new TextureRect
        {
            Name = "EventFullArt", ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore, Visible = false
        };
        rows.AddChild(_eventFullPicture);
        _eventColumns = new BoxContainer { Name = "EventColumns", SizeFlagsVertical = SizeFlags.ExpandFill };
        _eventColumns.AddThemeConstantOverride("separation", 20);
        rows.AddChild(_eventColumns);
        _eventArticleScroll = new ScrollContainer
        {
            Name = "EventArticleScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Reserve,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = .88f, FollowFocus = true
        };
        _eventColumns.AddChild(_eventArticleScroll);
        var article = new VBoxContainer { Name = "EventArticle", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        article.AddThemeConstantOverride("separation", 12);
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
        var answers = new VBoxContainer
        {
            Name = "EventResponses", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.12f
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
        _eventOptions.AddThemeConstantOverride("separation", 8);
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
        GetViewport().SizeChanged += ReflowOpenEvent;
    }

    private void ReflowOpenEvent()
    {
        if (_eventLayer is { Visible: true }) Callable.From(RefreshEventInterface).CallDeferred();
    }

    private int EventTextSize(int step, int physicalFloor) =>
        Math.Max(Ui.Text(Ui.TypeStep(step)), (int)Math.Ceiling(physicalFloor / _eventLayout.Scale));

    private void LayoutEventPanel(bool touch, int optionCount)
    {
        var (canvas, scale, _) = _eventLayout;
        var skin = InterfaceSkin.Layout(Ui.ForDevice("modal.event"));
        var a = new Vector2(skin.AnchorLeft * canvas.X + skin.OffsetLeft, skin.AnchorTop * canvas.Y + skin.OffsetTop);
        var b = new Vector2(skin.AnchorRight * canvas.X + skin.OffsetRight, skin.AnchorBottom * canvas.Y + skin.OffsetBottom);
        // Respect a roomier skin. At desktop 1280 the canvas can still be 1920
        // wide, so both text and its column need the same physical size floor.
        var ratio = Math.Min(1f, scale);
        // A third choice often adds two wrapped rows of costs and consequences.
        // Use the available desktop space before turning on the answer pager.
        var target = touch ? new Vector2(1210, 676) :
            optionCount >= 3 ? new Vector2(1210, 732) : new Vector2(1060, 594);
        var width = Math.Min(canvas.X - 32, Math.Max(b.X - a.X, target.X / ratio));
        var height = Math.Min(canvas.Y - 28, Math.Max(b.Y - a.Y, target.Y / ratio));
        var size = new Vector2(Math.Max(1f, width), Math.Max(1f, height)).Round();
        Unpin(_eventPanel);
        _eventPanel.Size = size;
        var centre = (a + b - size) * .5f;
        var origin = _eventPlaced ?? centre;
        _eventPanel.Position = new Vector2(Math.Clamp(origin.X, 0, Math.Max(0, canvas.X - size.X)),
            Math.Clamp(origin.Y, 0, Math.Max(0, canvas.Y - size.Y))).Round();
        _eventColumns.Vertical = width * ratio < 820;
        _eventPicture.CustomMinimumSize = new Vector2(0, MathF.Round(170 / ratio));
        _eventGrip.AddThemeFontSizeOverride("font_size", EventTextSize(13, touch ? 16 : 13));
        _eventDeadline.AddThemeFontSizeOverride("font_size", EventTextSize(16, touch ? 17 : 15));
        _eventTitle.AddThemeFontSizeOverride("font_size", EventTextSize(28, 24));
        _eventDescription.AddThemeFontSizeOverride("font_size", EventTextSize(16, touch ? 18 : 16));
        foreach (var button in new[] { _eventArtButton, _eventPrevious, _eventNext })
        {
            button.AddThemeFontSizeOverride("font_size", EventTextSize(16, touch ? 17 : 14));
            button.CustomMinimumSize = new Vector2(0, MathF.Ceiling((touch ? 50 : 40) / ratio));
        }
    }

    private void ShowEventArt(bool show)
    {
        show &= _eventFullPicture.Texture is not null;
        _eventFullPicture.Visible = show;
        _eventColumns.Visible = !show;
        var key = show ? "event.read.back" : "event.read.art";
        _eventArtButton.Text = _eventArtButton.AccessibilityName = Loc.Get(key);
        _eventArtButton.SetMeta(LocSourceMeta, key);
        _eventArtButton.SetMeta(LocAppliedMeta, _eventArtButton.Text);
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
        _eventDeadline.Visible = pending.ExpiresDay is > 0 and < int.MaxValue;
        if (_eventDeadline.Visible)
            _eventDeadline.Text = Loc.Format("event.read.deadline", Math.Max(0, pending.ExpiresDay - world.ElapsedDays));
    }

    private void RefreshEventInterface()
    {
        var campaign = _campaign;
        if (campaign?.Player is null || !_hudLayer.Visible) return;
        if (!campaign.TryEnterRead(50, true)) return;
        try
        {
            var player = campaign.Player;
            if (player is null) return;
            // Nobody playing, nobody asked: the simulation answers what is on the table (EventSystem).
            var pending = campaign.NobodyPlays ? null : campaign.PendingEvents.FirstOrDefault(item => item.NationId == player.Id);
            if (pending is null)
            {
                if (_eventLayer is not null) _eventLayer.Visible = false;
                _shownEvent = null;
                return;
            }
            if (_eventLayer is null) EnsureScreen("events", BuildEventInterface);
            var newlyShown = _shownEvent != pending;
            var alreadyOpen = !newlyShown && _eventLayer.Visible;
            var appearance = CurrentWorkspaceAppearance;
            var stamp = (campaign.ElapsedDays, campaign.StrategicRevision);
            var layout = (GetViewportRect().Size, Math.Clamp(Ui.PixelScale(_eventLayer), .5f, 4f), Ui.PhoneTextFloor);
            if (alreadyOpen && _eventAppearance == appearance && _eventLayout == layout &&
                _eventChoiceViews.Count == pending.Options.Length)
            {
                if (_eventPreviewStamp == stamp) return;
                UpdateEventDeadline(campaign, pending);
                if (pending.Muster != null) _eventDescription.Text = LevyHarvest.Article(campaign, pending);
                // Time can run while the player reads an event. Reuse the controls so a
                // changed projection cannot interrupt a press or move keyboard focus.
                for (var i = 0; i < pending.Options.Length; i++)
                {
                    var option = pending.Options[i];
                    var (button, summary) = _eventChoiceViews[i];
                    if (pending.Muster != null) button.Disabled = LevyHarvest.Blocked(campaign, pending, i);
                    summary.Text = EventChoiceSummary(campaign, player, option, pending, i);
                    summary.Visible = summary.Text.Length > 0;
                    SetEventChoiceName(button, option, summary.Text);
                    button.TooltipText = Ui.Tip(OptionTooltip(campaign, player, option));
                }
                _eventPreviewStamp = stamp;
                return;
            }
            var scroll = alreadyOpen ? _eventOptionsScroll.ScrollVertical : 0;
            var articleScroll = alreadyOpen ? _eventArticleScroll.ScrollVertical : 0;
            _eventLayout = layout;
            var isTouch = appearance.Touch;
            LayoutEventPanel(isTouch, pending.Options.Length);
            UpdateEventDeadline(campaign, pending);
            _shownEvent = pending;
            // Stopping time is a preference. In multiplayer it is the wrong default outright:
            // one player's event should not stop everybody else's war.
            if (!alreadyOpen && SettingsCatalog.Flag("pause_on_event") && !_networkConnected)
            {
                campaign.IsPaused = true;
                _pause.Text = "▶";
            }
            // Through the table, every one of them. These strings come out of game/events as
            // values rather than as literals in the source, so nothing looked them up and the
            // window stayed English in a Russian game - while the tooltips beneath the buttons
            // were translated, because Ui.Tip does its own lookup.
            _eventTitle.Text = Loc.Get(pending.Title);
            _eventDescription.Text = pending.Muster != null
                ? LevyHarvest.Article(campaign, pending) : PortCourt.Article(campaign, pending);
            var source = EventCatalog.Find(pending.EraEventId);
            SetEventPicture(source ?? EventCatalog.All.FirstOrDefault(d => d.Title == pending.Title));
            _eventPrint.Present(DispatchPrintStyle.OriginalEra(campaign, pending.CreatedDay, source?.Era),
                EventSystem.IsCabinetBusiness(pending) ? source : null);
            ShowEventArt(alreadyOpen && _eventFullPicture.Visible);
            // Events and mods may offer one, two or many choices; never assume two.
            _eventChoiceViews.Clear();
            foreach (var child in _eventOptions.GetChildren())
            {
                _eventOptions.RemoveChild(child);
                child.QueueFree();
            }
            var choiceHeight = isTouch ? 64 : 58;
            for (var index = 0; index < pending.Options.Length; index++)
            {
                var captured = index;
                var option = pending.Options[index];
                var summary = EventChoiceSummary(campaign, player, option, pending, index);
                var button = ActionButton(option.Title, () => ResolveShownEvent(captured), 0, choiceHeight, index == 0);
                button.Name = $"EventChoice{index}";
                if (pending.Muster != null) button.Disabled = LevyHarvest.Blocked(campaign, pending, index);
                button.ClipContents = true;
                button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                var summaryLabel = AttachEventChoiceLabels(button, option, summary, index == 0, isTouch);
                _eventChoiceViews.Add((button, summaryLabel));
                button.TooltipText = Ui.Tip(OptionTooltip(campaign, player, option));
                _eventOptions.AddChild(button);
                if (index > 0)
                {
                    var previous = _eventChoiceViews[index - 1].Button;
                    previous.FocusNeighborBottom = previous.GetPathTo(button);
                    button.FocusNeighborTop = button.GetPathTo(previous);
                }
            }
            _eventArticleScroll.ScrollVertical = articleScroll;
            _eventOptionsScroll.ScrollVertical = scroll;
            _eventAppearance = appearance;
            _eventPreviewStamp = stamp;
            _eventLayer.Visible = true;
            if (!alreadyOpen && !IsGlobeObscuredByFullCoverModal()) _eventLayer.MoveToFront();
            if (newlyShown)
            {
                // Until the two columns have a width, a long first article can
                // grow the dialog beyond the bottom of the viewport.
                Callable.From(() =>
                {
                    if (_shownEvent == pending && _eventLayer.Visible && !_eventDragging)
                        LayoutEventPanel(isTouch, pending.Options.Length);
                }).CallDeferred();
                PlayStrategicCue("event_alert");
            }
        }
        finally
        {
            campaign.ExitRead();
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
        _eventFullPicture.Texture = source;
        _eventArtButton.Visible = source is not null;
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

    private static void SetEventChoiceName(Button button, CampaignEventOption option, string summary)
    {
        var consequence = string.IsNullOrWhiteSpace(option.Consequence) ? "" : " · " + Loc.Get(option.Consequence);
        button.AccessibilityName = button.Text + consequence + (summary.Length == 0 ? "" : " · " + summary);
    }

    private Label AttachEventChoiceLabels(Button button, CampaignEventOption option,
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
        pad.AddThemeConstantOverride("margin_left", hasIcon ? 44 : 18);
        pad.AddThemeConstantOverride("margin_right", 18);
        pad.AddThemeConstantOverride("margin_top", isTouch ? 8 : 12);
        pad.AddThemeConstantOverride("margin_bottom", isTouch ? 8 : 12);
        button.AddChild(pad);

        var col = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            ClipContents = true
        };
        col.AddThemeConstantOverride("separation", 4);
        pad.AddChild(col);

        Label AddLine(string name, string text, string colour, int size, int floor)
        {
            var line = Title(text, size, Ui.Colour(colour));
            line.Name = name;
            line.AddThemeFontSizeOverride("font_size", EventTextSize(size, floor));
            line.MouseFilter = MouseFilterEnum.Ignore;
            col.AddChild(line);
            return line;
        }
        AddLine("EventAnswer", option.Title, primary ? "text.accent" : "text.body", 20, isTouch ? 19 : 17);
        if (!string.IsNullOrWhiteSpace(option.Consequence))
            AddLine("EventConsequence", option.Consequence, "text.body_soft", 16, isTouch ? 17 : 15);
        var summaryLbl = AddLine("EventCost", summary, "text.accent", 16, isTouch ? 18 : 15);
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

    private void ResolveShownEvent(int option)
    {
        var shown = _shownEvent;
        var campaign = _campaign;
        if (shown is null || campaign?.Player is null) return;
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
        _eventLayer.Visible = false;
        _shownEvent = null;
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

    /// <summary>
    /// Put the window somewhere, never far enough off the edge to lose the bar that drags
    /// it back, and remember it.
    /// </summary>
    private void PlaceEventWindow(Vector2 wanted)
    {
        var room = GetViewportRect().Size - _eventPanel.Size;
        var placed = new Vector2(
            Mathf.Clamp(wanted.X, 0f, MathF.Max(0f, room.X)),
            Mathf.Clamp(wanted.Y, 0f, MathF.Max(0f, room.Y)));
        _eventPanel.Position = placed;
        _eventPlaced = placed;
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

    private static string OptionTooltip(Campaign campaign, Nation player, CampaignEventOption option)
    {
        var text = Loc.Get(option.Consequence);
        var locked = campaign is not null && campaign.TryEnterRead(50, true);
        if (campaign is not null && !locked) return text;
        try
        {
            if (option.NextDays > 0 && !string.IsNullOrEmpty(option.Next))
                text += "\n" + EventFollowUpText(campaign, option, compact: false);
            if (option.Effect is null && option.Modifiers.Length == 0) return text;
            var effectLines = campaign is not null && player is not null
                ? ScriptedEffects.PreviewForNation(campaign, player, option.Effect)
                : ScriptedEffects.Lines(option.Effect);
            var lines = new List<string>(effectLines.Count + option.Modifiers.Length);
            lines.AddRange(effectLines);

            // Include option modifiers that are not already granted inside option.Effect.Grants.
            if (option.Modifiers.Length > 0)
            {
                var granted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (option.Effect is not null)
                    foreach (var (id, _) in option.Effect.Grants) granted.Add(id);
                var extraMods = option.Modifiers.Where(m => !granted.Contains(m.Id))
                    .Select(m => (m.Id, m.Days)).ToArray();
                if (extraMods.Length > 0)
                    lines.AddRange(ScriptedEffects.SpiritLines(extraMods));
            }

            if (lines.Count == 0) return text;
            return text + "\n\n" + Loc.Get("Effects:") + "\n" + string.Join("\n", lines.Select(line => "  " + line));
        }
        finally
        {
            if (locked) campaign!.ExitRead();
        }
    }
}
