using System;
using System.Globalization;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>A fixed row under the clock. Only the list of matters expands on touch.
/// The inbox and news archive remain available at either height.</summary>
internal sealed partial class ShellAlertColumnView
{
    private HBoxContainer _briefingRow;
    private VBoxContainer _inboxHost;
    private Button _briefingToggle, _briefingMail, _briefingLog, _dispatchRestore;
    private Label _briefingHeading, _briefingLead, _briefingLogTitle, _briefingLogCount;
    private InboxButtonFace _briefingMailFace;
    private bool _briefingOpen, _briefingHasWork;
    private int _archiveCount = -1;
    private string _archiveLanguage = "";

    internal VBoxContainer EventDock { get; private set; }

    private float BriefingHeight(bool compact) =>
        _briefingRow.GetCombinedMinimumSize().Y + EventDock.GetCombinedMinimumSize().Y;

    // Keep the envelope in exactly the same place as the clipping folds. A wide
    // journal button can share its space. On smaller screens extend the row to
    // the left, into the space just vacated by the news card.
    private const int RestoreSpan = 94; // 92 + the 2 px separation
    private static bool ExtendBriefing(ShellLayoutProfile profile) =>
        profile.TouchMode || profile.AlertColumn.W < 370;

    private float AlertWidth(ShellLayoutProfile profile) =>
        profile.AlertColumn.W + (DispatchFolded && ExtendBriefing(profile) ? RestoreSpan : 0);

    private void BuildTouchBriefing(VBoxContainer parent)
    {
        _briefingRow = new HBoxContainer
        {
            Name = "ShellTouchBriefing", MouseFilter = Control.MouseFilterEnum.Pass
        };
        _briefingRow.AddThemeConstantOverride("separation", 2);
        parent.AddChild(_briefingRow);
        // A folded decision stays reachable even when all other matters are tucked away.
        EventDock = new VBoxContainer { Name = "EventDock", MouseFilter = Control.MouseFilterEnum.Ignore };
        EventDock.MinimumSizeChanged += () => _hasPreSnapHash = _hasSnapHash = false;
        parent.AddChild(EventDock);
        _briefingToggle = BriefingButton("ShellBriefingToggle", 0, ToggleBriefing);
        var lines = BriefingLines(_briefingToggle);
        lines.OffsetLeft = 8;
        lines.OffsetRight = -4;
        _briefingHeading = BriefingText(lines, "shell.brass_hi", 14);
        _briefingLead = BriefingText(lines, "shell.paper", 13);
        _briefingLead.Name = "ShellBriefingLead";

        _inboxHost = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Pass
        };
        _briefingRow.AddChild(_inboxHost);
        _inboxBar.Build(_inboxHost);
        _briefingMail = BriefingButton("ShellBriefingMail", 100, () => _ctx.OpenDealInbox?.Invoke());
        _briefingMailFace = new InboxButtonFace(_briefingMail, true, showAction: true);

        _briefingLog = BriefingButton("ShellBriefingNews", 82, _messages.Toggle);
        var journal = BriefingLines(_briefingLog);
        _briefingLogCount = BriefingText(journal, "shell.brass_hi", 14, true);
        _briefingLogCount.Name = "DispatchArchiveCount";
        _briefingLogTitle = BriefingText(journal, "shell.paper", 13, true);

        _dispatchRestore = BriefingButton("ShellShowDispatch", 92, () => SetDispatchFolded(false));
        _dispatchRestore.AddThemeFontOverride("font", PresentationFonts.For("shell.serif_semibold"));
        _dispatchRestore.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        _dispatchRestore.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        _dispatchRestore.Visible = DispatchFolded;
        RefreshArchiveCount();
    }

    private static VBoxContainer BriefingLines(Button button)
    {
        var lines = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        button.AddChild(lines);
        lines.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        lines.AddThemeConstantOverride("separation", 0);
        return lines;
    }

    private Button BriefingButton(string name, float width, Action action)
    {
        var button = MakeRowButton(name, 48);
        button.FocusMode = Control.FocusModeEnum.All;
        button.ClipContents = true;
        button.ClipText = true;
        button.CustomMinimumSize = new Vector2(width, 48f);
        if (width == 0f) button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        else button.AddThemeStyleboxOverride("normal",
            Ui.ChromeBox("shell.well_top", .7f, "shell.brass_dim", .7f, cornerRadius: 2, borderWidth: 1));
        bool handling = false;
        button.Pressed += () =>
        {
            if (handling || !button.IsVisibleInTree()) return;
            handling = true;
            try
            {
                _ctx.PlayCue?.Invoke("ui_select");
                action();
            }
            finally { handling = false; }
        };
        _briefingRow.AddChild(button);
        return button;
    }

    private Label BriefingText(Control parent, string token, int size, bool center = false)
    {
        var label = MakeLabel("", "shell.serif_semibold", size, token,
            align: center ? HorizontalAlignment.Center : HorizontalAlignment.Left, clip: true);
        label.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        parent.AddChild(label);
        return label;
    }

    private void ToggleBriefing()
    {
        _briefingOpen = !_briefingOpen;
        if (!_briefingOpen) _outlinerOpen = _moreOpen = false;
        else if (_briefingHasWork) _outlinerOpen = true;
        _localMutationRev++;
        _hasSnapHash = _hasPreSnapHash = false;
        Refresh();
    }

    private void ApplyBriefingLayout()
    {
        var touch = _profile?.TouchMode == true;
        var observer = _ctx.IsObserverMode?.Invoke() == true;
        _briefingToggle.Visible = touch;
        _briefingMail.Visible = touch && !observer;
        _inboxHost.Visible = !touch && !observer;
        _sheetStack.Visible = !touch || _briefingOpen;
        _dispatchRestore.Visible = DispatchFolded;
        var height = touch ? 48f : _profile?.Compact == true ? 36f : 40f;
        var extend = _profile is not null && ExtendBriefing(_profile);
        var restoreIndex = extend ? 0 : _briefingRow.GetChildCount() - 1;
        if (_dispatchRestore.GetIndex() != restoreIndex) _briefingRow.MoveChild(_dispatchRestore, restoreIndex);
        var journalWidth = touch ? 82 : 94;
        if (!extend && !DispatchFolded) journalWidth += RestoreSpan;
        _briefingLog.CustomMinimumSize = new Vector2(journalWidth, height);
        _briefingLog.SizeFlagsHorizontal = !touch && observer ? Control.SizeFlags.ExpandFill : Control.SizeFlags.Fill;
        _dispatchRestore.CustomMinimumSize = new Vector2(92, height);
    }

    private void RefreshArchiveCount()
    {
        var count = _messages.DispatchCount;
        if (count == _archiveCount && _archiveLanguage == Loc.Language) return;
        _archiveCount = count;
        _archiveLanguage = Loc.Language;
        RefreshFoldCaption();
        _briefingLogTitle.Text = Loc.Get("hud.briefing.news");
        _briefingLogCount.Text = count.ToString(CultureInfo.InvariantCulture);
        _briefingLog.TooltipText = _briefingLog.AccessibilityName = Loc.Format("dispatch.inbox.archive.name", count);
        _dispatchRestore.Text = Loc.Get("dispatch.inbox.show.short");
        _dispatchRestore.AccessibilityName = Loc.Get("dispatch.inbox.show");
        _dispatchRestore.TooltipText = Ui.Tip(Loc.Get("dispatch.inbox.show.tip"));
    }

    private void RefreshTouchBriefing(ShellAlertSnapshot snap, bool observing)
    {
        ApplyBriefingLayout();
        RefreshArchiveCount();
        if (!_briefingToggle.Visible) return;
        _briefingHasWork = snap.OutlinerGroups.Count > 0 &&
            snap.OutlinerGroups[0].TopicKey is "diplomatic_work" or "contract_credit";
        var total = snap.Alerts.Count + snap.Rest.Count;
        var top = BriefingLead(snap);
        _briefingHeading.Text = (_briefingOpen ? "▴ " : "▾ ") + Loc.Format("dispatch.inbox.matters", total);
        var lead = _briefingOpen ? Loc.Get("capital.briefing.map") : top?.Title ?? Loc.Get("hud.briefing.quiet");
        _briefingLead.Text = _briefingOpen ? lead : BriefingCaption(top, lead);
        _briefingToggle.TooltipText = Ui.Tip(lead);
        _briefingToggle.AccessibilityName = _briefingHeading.Text + " " + lead;
        _briefingLead.AddThemeColorOverride("font_color", Ui.Colour(_briefingOpen ? "shell.brass_hi" : top?.Severity switch
        {
            ShellAlertSeverity.Critical => "shell.state.negative_text",
            ShellAlertSeverity.Warning => "shell.state.warning_text",
            _ => "shell.paper"
        }));
        _briefingMail.Visible = !observing;
        _briefingMailFace.Show(observing ? default : _inboxBar.Notice);
    }

    private ShellAlertEntry BriefingLead(ShellAlertSnapshot snap)
    {
        // A minimized decision already has its own row below this caption.
        var showOtherMatters = EventDock.GetCombinedMinimumSize().Y > 0;
        foreach (var item in snap.Alerts)
            if (!showOtherMatters || item.Route != CampaignAlertRoute.Event) return item;
        return null;
    }

    private string BriefingCaption(ShellAlertEntry top, string lead)
    {
        if (top is null || !top.Id.StartsWith("standoff:", StringComparison.Ordinal)) return lead;
        var rival = _ctx.World?.NationById(top.TargetId);
        if (rival is null || lead != Loc.Format("Dangerous standoff: {0}", rival.DisplayName)) return lead;
        return Loc.Format("dispatch.inbox.standoff", rival.DisplayName);
    }
}
