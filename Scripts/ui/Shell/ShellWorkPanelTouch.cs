using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

internal sealed partial class ShellWorkPanelView
{
    private ShellRect _workRect;
    private ShellLayoutProfile _dockSource, _touchDock;
    private int _dockTextSize;
    private Control _headlineRule;
    private Button _regionUp, _regionDown;
    private bool TouchDossier => _profile?.TouchMode ?? ShellRegionVisualsView.TouchLayout(_ctx);
    private bool TouchRegion => _mode == DossierMode.Region && TouchDossier;

    // A real navigation ends a two-press confirmation. A passive refresh of
    // the same view (including the refresh that arms it) must preserve it.
    private void CancelRegionConfirmation()
    {
        if (string.IsNullOrEmpty(_ctx.PendingRegionActionKey)) return;
        _ctx.PendingRegionActionKey = "";
        _feedbackLabel.Visible = false;
    }

    private void SelectFolderTab(int index)
    {
        _ctx.PlayCue?.Invoke("ui_select");
        if (_activeTab != index)
        {
            CancelRegionConfirmation();
            if (TouchRegion) _bodyScroll.ScrollVertical = 0;
        }
        _activeTab = index;
        _lastBuildHash = null;
        Refresh(priority: true);
    }

    // Keep the tabs and primary commands within reach. The figures belong at
    // the start of Overview, instead of taking up a third of a short scroll.
    private void PlaceHeadlineFigures()
    {
        var scroll = TouchRegion;
        // Keep the tap areas and text; reclaim space between the pinned rows
        // and inside the scroll well on landscape phones.
        _headlineRule.GetParent<Control>().AddThemeConstantOverride("separation", scroll ? 3 : 6);
        _bodyRows.AddThemeConstantOverride("separation", scroll ? 3 : 5);
        var well = _bodyScroll.GetParent<PanelContainer>().GetThemeStylebox("panel");
        well.ContentMarginTop = well.ContentMarginBottom = scroll ? 4 : 8;
        var parent = scroll ? _bodyRows : _headlineRule.GetParent();
        if (_figuresRow.GetParent() != parent)
        {
            _figuresRow.Reparent(parent, false);
            parent.MoveChild(_figuresRow, scroll ? 0 : _headlineRule.GetIndex());
        }
        _figuresRow.Visible = !scroll || _activeTab == 0;
        _headlineRule.Visible = !scroll;
        _feedbackLabel.AddThemeFontSizeOverride("font_size", scroll ? Math.Max(14, Ui.Text(11)) : Ui.Text(11));
    }

    private Button CreateRegionPageButton(int direction)
    {
        var up = direction < 0;
        var button = CreateFooterButton(up ? "▲" : "▼", false, () =>
        {
            var page = _bodyScroll.GetVScrollBar().Page;
            // Retain a line or one action as a landmark between pages.
            _bodyScroll.ScrollVertical += direction * Math.Max(1, (int)Math.Max(page - 48, page * .75));
        });
        button.Name = up ? "RegionPageUp" : "RegionPageDown";
        var key = up ? "shell.region.page_up" : "shell.region.page_down";
        button.AccessibilityName = Loc.Get(Loc.IsTranslated(key) ? key : up ? "Previous page" : "Next page");
        button.TooltipText = Ui.Tip(button.AccessibilityName);
        button.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        button.AddThemeColorOverride("font_disabled_color", Ui.Colour("shell.paper_ghost"));
        button.AddThemeStyleboxOverride("disabled", _ctx.PressedWellStyle(padX: 6, padY: 3));
        return button;
    }

    private void UpdateRegionPageButtons()
    {
        if (_regionUp is null || _regionDown is null) return;
        var bar = _bodyScroll.GetVScrollBar();
        _regionUp.Disabled = bar.Value <= bar.MinValue;
        _regionDown.Disabled = bar.Value + bar.Page >= bar.MaxValue - .5;
    }

    // News can arrive while a dossier is open. Reserve its full width at layout
    // time and use the same geometry for the strip and any orders beside the panel.
    public ShellLayoutProfile TouchDockProfile(ShellLayoutProfile profile)
    {
        if (!profile.TouchMode) return profile;
        var textSize = Ui.Text(12);
        if (ReferenceEquals(_dockSource, profile) && _dockTextSize == textSize) return _touchDock;
        _dockSource = profile;
        _dockTextSize = textSize;

        var left = profile.LeftPanel;
        var news = profile.NewsCard;
        const float gap = 12;
        var right = Math.Min(profile.AlertColumn.X - news.W - gap * 2, profile.MapBar.X - 142);
        if (profile.TouchModeBar.W > 0 && profile.TouchModeBar.Bottom > left.Y)
            right = Math.Min(right, profile.TouchModeBar.X - gap);
        var wanted = Math.Clamp(MathF.Round(profile.ViewportWidth / 3) + (textSize - 12) * 12f, 480f, 560f);
        left = left with { W = Math.Max(left.W, Math.Min(wanted, right - left.X)) };
        news = news with { X = Math.Max(news.X, left.Right + gap) };
        return _touchDock = profile with { LeftPanel = left, NewsCard = news };
    }

    // Let long country names use the entire panel above the flag and actions.
    // Short names keep the compact one-row header on both mouse and touch.
    private void FitCountryHeading(float available, int size)
    {
        bool expand = _mode == DossierMode.Country && TextWidth(_titleLabel, _titleLabel.Text, size) > available - 2;
        _countryHeading.Visible = expand;
        _titleLabel.Visible = !expand;
        if (!expand) return;
        _countryHeading.Text = _titleLabel.Text;
        _countryHeading.AddThemeFontSizeOverride("font_size", Math.Clamp(size, 16, 22));
    }

    private void FitDossier()
    {
        if (!IsVisible || _workRect.W <= 0 || _dockStyle is not { } style) return;
        var width = _workRect.W - _panel.GetThemeStylebox("panel").GetMinimumSize().X;
        var titleSpace = width - _emblemHost.CustomMinimumSize.X - 16;
        if (_profile?.TouchMode != true)
        {
            FitCountryHeading(titleSpace - _headerActions.GetCombinedMinimumSize().X, style.Title);
            return;
        }
        var target = TouchRegion && _workRect.H < 600 ? 44 : _workRect.H >= 460 ? 48 : 44;
        foreach (var action in _headerActions.GetChildren())
            if (action is Button button) button.CustomMinimumSize = new Vector2(target, target);

        // Each title has the flag, two 8 px gaps and three icon buttons beside it.
        var titleWidth = Math.Max(64f, titleSpace - 3 * target - 12);
        FitCountryHeading(titleWidth, style.Title);
        var wrapTitle = TouchRegion && TextWidth(_titleLabel, _titleLabel.Text, style.Title) > titleWidth - 2;
        _titleLabel.AutowrapMode = wrapTitle ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off;
        _titleLabel.MaxLinesVisible = wrapTitle ? 3 : 1;
        if (!wrapTitle) _titleLabel.CustomMinimumSize = Vector2.Zero;
        FitHeading(_titleLabel, titleWidth, style.Title, wrapTitle ? 3 : 1);
        FitHeading(_subtitleLabel, titleWidth, Math.Clamp(Ui.Text(11), 14, 17), 2);
        // The scroll well also has its own insets, rail and right clearance.
        var figuresWidth = TouchRegion ? width - 14 - 16 - _bodyScroll.GetVScrollBar().GetCombinedMinimumSize().X : width;
        FitTouchRow(_figuresRow, figuresWidth, Math.Max(TouchRegion ? 18 : 16, style.Detail), target);
        var captionSize = Math.Max(TouchRegion ? 17 : 15, Ui.Text(12));
        FitTouchRow(_tabsRow, width, captionSize, target);
        foreach (var child in _footerHost.GetChildren())
            if (child is HBoxContainer row) FitTouchRow(row, width, captionSize, target);
    }

    private static void FitHeading(Label label, float width, int size, int lines)
    {
        var font = label.GetThemeFont("font");
        while (size > 14 && font.GetMultilineStringSize(label.Text, HorizontalAlignment.Left,
                   width - 2, size).Y > lines * font.GetHeight(size) + 1)
            size--;
        label.AddThemeFontSizeOverride("font_size", size);
        if (lines == 1) return;
        // ClipText and wrapping can leave a VBox subtitle with a one-pixel minimum.
        var height = font.GetMultilineStringSize(label.Text, HorizontalAlignment.Left, width - 2, size).Y;
        var count = Math.Clamp((int)MathF.Round(height / font.GetHeight(size)), 1, lines);
        var gap = label.GetThemeConstant("line_spacing");
        label.CustomMinimumSize = new Vector2(0, MathF.Ceiling(font.GetHeight(size) * count) + gap * (count - 1));
    }

    private static float TextWidth(Control control, string text, int size) =>
        MathF.Ceiling(control.GetThemeFont("font").GetStringSize(text, fontSize: size).X);

    // Give every caption its measured width before sharing leftover space. Scale
    // all siblings together only when the safe area cannot fit that whole row.
    private void FitTouchRow(HBoxContainer row, float width, int size, int target)
    {
        var count = row.GetChildCount();
        if (count == 0) return;
        var available = width - row.GetThemeConstant("separation") * (count - 1);
        Span<float> widths = stackalloc float[count];
        var figures = row == _figuresRow;
        int caption;
        float used;
        do
        {
            caption = Math.Clamp(size - 4, 10, 16);
            used = 0;
            for (var i = 0; i < count; i++)
            {
                if (figures)
                {
                    var value = _figMainLabels[i];
                    var hint = _figSubLabels[i];
                    widths[i] = Math.Max(TextWidth(value, value.Text, size), TextWidth(hint, hint.Text, caption)) + 18;
                }
                else
                {
                    var button = row.GetChild<Button>(i);
                    var margin = button.GetThemeStylebox("normal").GetMinimumSize().X;
                    widths[i] = Math.Max(target, TextWidth(button, button.Text, size) + margin + 5);
                }
                used += widths[i];
            }
            if (used <= available || size <= 12) break;
            size--;
        } while (true);

        var fixedPager = _regionUp is not null && count > 2 && row == _regionUp.GetParent();
        var extra = Math.Max(0, available - used) / (fixedPager ? count - 2 : count);
        for (var i = 0; i < count; i++)
        {
            var child = row.GetChild<Control>(i);
            if (fixedPager && (child == _regionUp || child == _regionDown))
            {
                child.SizeFlagsHorizontal = Control.SizeFlags.Fill;
                child.CustomMinimumSize = new Vector2(target, target);
                child.AddThemeFontSizeOverride("font_size", 18);
                continue;
            }
            child.SizeFlagsStretchRatio = widths[i] + extra;
            if (figures)
            {
                _figMainLabels[i].AddThemeFontSizeOverride("font_size", size);
                _figSubLabels[i].AddThemeFontSizeOverride("font_size", caption);
            }
            else
            {
                child.AddThemeFontSizeOverride("font_size", size);
                child.CustomMinimumSize = new Vector2(0, target);
            }
        }
    }
}
