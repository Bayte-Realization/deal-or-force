using System;
using System.Globalization;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>On a touch screen keep the top matter, mail and the journal in one row.</summary>
internal sealed partial class ShellAlertColumnView
{
    private HBoxContainer _briefingRow;
    private VBoxContainer _inboxHost;
    private Button _briefingMail;
    private Label _briefingHeading, _briefingLead, _briefingBadge, _briefingMailTitle, _briefingLogTitle;
    private bool _briefingOpen;

    private float BriefingHeight(bool compact) => _briefingRow.Visible ? _briefingRow.GetCombinedMinimumSize().Y :
        _inboxBar.IsVisible ? ShellInboxBarView.HeightForLayout(compact) : 0f;

    private void BuildTouchBriefing(VBoxContainer parent)
    {
        _briefingRow = new HBoxContainer
        {
            Name = "ShellTouchBriefing", Visible = false, MouseFilter = Control.MouseFilterEnum.Pass
        };
        _briefingRow.AddThemeConstantOverride("separation", 0);
        parent.AddChild(_briefingRow);
        var toggle = BriefingButton("ShellBriefingToggle", 0, ToggleBriefing);
        var lines = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        lines.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        lines.OffsetLeft = 10;
        lines.OffsetRight = -4;
        lines.AddThemeConstantOverride("separation", 0);
        toggle.AddChild(lines);
        _briefingHeading = BriefingText(lines, "shell.brass_hi", 14);
        _briefingLead = BriefingText(lines, "shell.paper", 13);
        _briefingLead.Name = "ShellBriefingLead";

        _briefingMail = BriefingButton("ShellBriefingMail", 64f, () => _ctx.OpenDealInbox?.Invoke());
        var mail = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        mail.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        mail.AddThemeConstantOverride("separation", 0);
        _briefingMail.AddChild(mail);
        _briefingBadge = BriefingText(mail, "shell.brass_hi", 15, true);
        _briefingMailTitle = BriefingText(mail, "shell.paper", 12, true);
        var journal = BriefingButton("ShellBriefingNews", 72f, _messages.Toggle);
        _briefingLogTitle = BriefingText(journal, "shell.paper", 13, true);
        _briefingLogTitle.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
    }

    private Button BriefingButton(string name, float width, Action action)
    {
        var button = MakeRowButton(name, 48);
        button.ClipContents = true;
        button.CustomMinimumSize = new Vector2(width, 48f);
        if (width == 0f) button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        else button.AddThemeStyleboxOverride("normal",
            Ui.ChromeBox("shell.well_top", .7f, "shell.brass_dim", .7f, cornerRadius: 2, borderWidth: 1));
        button.Pressed += () =>
        {
            _ctx.PlayCue?.Invoke("ui_select");
            action();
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
        _localMutationRev++;
        _hasSnapHash = _hasPreSnapHash = false;
        Refresh();
    }

    private void ApplyBriefingLayout()
    {
        var touch = _profile?.TouchMode == true;
        _briefingRow.Visible = touch;
        _inboxHost.Visible = !touch;
        _sheetStack.Visible = !touch || _briefingOpen;
    }

    private void RefreshTouchBriefing(ShellAlertSnapshot snap, bool observing)
    {
        ApplyBriefingLayout();
        if (!_briefingRow.Visible) return;
        var total = snap.Alerts.Count + snap.Rest.Count;
        var top = snap.Alerts.Count == 0 ? null : snap.Alerts[0];
        _briefingHeading.Text = (_briefingOpen ? "▴ " : "▾ ") + Loc.Format("hud.briefing.count", total);
        _briefingLead.Text = top?.Title ?? Loc.Get("hud.briefing.quiet");
        _briefingLead.AddThemeColorOverride("font_color", Ui.Colour(top?.Severity switch
        {
            ShellAlertSeverity.Critical => "shell.state.negative_text",
            ShellAlertSeverity.Warning => "shell.state.warning_text",
            _ => "shell.paper"
        }));
        _briefingMail.Visible = !observing;
        var count = _inboxBar.LastCount;
        _briefingBadge.Text = count > 99 ? "99+" : count.ToString(CultureInfo.InvariantCulture);
        _briefingBadge.AddThemeColorOverride("font_color", Ui.Colour(count > 0 ? "shell.state.warning_text" : "shell.paper_muted"));
        _briefingMailTitle.Text = Loc.Get("hud.briefing.mail");
        _briefingLogTitle.Text = Loc.Get("hud.briefing.news");
    }
}
