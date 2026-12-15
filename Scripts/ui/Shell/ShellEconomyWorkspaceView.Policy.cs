using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

internal sealed partial class ShellEconomyWorkspaceView
{
    private sealed class BudgetRowNodes
    {
        public BudgetLine Line;
        public Button NameBtn;
        public HSlider Slider;
        public Label RateLabel;
        public Label MoneyLabel;
        public HBoxContainer QuickBar;
        public bool Dragging;
        public Nation PreviewNation;
        public float PreviewRate;
    }

    private float _budgetNameWidth;

    /// <summary>One width for every row's name, so the sliders start on one line: the widest name, 116 to 172.</summary>
    private float BudgetNameColumnWidth() => _budgetNameWidth > 0f ? _budgetNameWidth : _budgetNameWidth = ShellEconomyCharts.WidestBudgetName(_ctx);

    private void BuildBudgetSliderRow(BudgetLine line)
    {
        var parent = line.Side == BudgetSide.Revenue ? _revRows : _expRows;
        var wrap = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        wrap.AddThemeConstantOverride("separation", 2);

        var rowPanel = new PanelContainer { CustomMinimumSize = new Vector2(0, 32), ClipContents = true };
        var rowStyle = new StyleBoxFlat
        {
            BgColor = Ui.Colour("shell.well", 0f), BorderColor = Ui.Colour("shell.paper", 0.08f),
            BorderWidthBottom = 1, ContentMarginLeft = 4, ContentMarginRight = 4
        };
        rowPanel.AddThemeStyleboxOverride("panel", rowStyle);
        wrap.AddChild(rowPanel);

        var h = new HBoxContainer { ClipContents = true };
        h.AddThemeConstantOverride("separation", 6);
        rowPanel.AddChild(h);

        var nameBtn = new Button { Text = "▸ " + Loc.Get(line.Name), CustomMinimumSize = new Vector2(BudgetNameColumnWidth(), 0), Alignment = HorizontalAlignment.Left, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, TooltipText = Ui.Tip(Loc.Get(line.Name)), MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None };
        nameBtn.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        nameBtn.AddThemeStyleboxOverride("hover", _ctx.BorderedBox("shell.plate_hover", "shell.engrave", 1, 2, 4, 1, 4, 1));
        nameBtn.AddThemeFontOverride("font", _ctx.Font("shell.sans")); nameBtn.AddThemeFontSizeOverride("font_size", Ui.Text(12)); nameBtn.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
        nameBtn.Pressed += () => ToggleQuickBar(line);
        h.AddChild(nameBtn);
        var sideScaleMax = SideSliderMax(line.Side);
        var slider = new HSlider { MinValue = 0f, MaxValue = MathF.Max(line.Maximum, sideScaleMax), Step = 0.005, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, CustomMinimumSize = new Vector2(76, 20), Scrollable = false };
        slider.Draw += () => DrawCapTick(slider, line.Maximum);
        slider.Name = "ShellEconomyBudgetRate_" + line.Id;
        h.AddChild(slider);
        var rateLbl = new Label { CustomMinimumSize = new Vector2(46, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        rateLbl.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true)); rateLbl.AddThemeFontSizeOverride("font_size", Ui.Text(12)); rateLbl.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        h.AddChild(rateLbl);
        var moneyLbl = new Label { CustomMinimumSize = new Vector2(60, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        moneyLbl.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true)); moneyLbl.AddThemeFontSizeOverride("font_size", Ui.Text(11)); moneyLbl.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        h.AddChild(moneyLbl);
        var quick = new HBoxContainer { Visible = false, ClipContents = true }; quick.AddThemeConstantOverride("separation", 4);
        wrap.AddChild(quick);
        parent.AddChild(wrap);
        var node = new BudgetRowNodes { Line = line, NameBtn = nameBtn, Slider = slider, RateLabel = rateLbl, MoneyLabel = moneyLbl, QuickBar = quick };
        _lineNodes[line.Id] = node;
        slider.DragStarted += () => node.Dragging = true;
        slider.DragEnded += _ => { node.Dragging = false; CommitPreview(node); };
        slider.ValueChanged += value => PreviewRate(node, (float)value);
    }

    private void ToggleQuickBar(BudgetLine line)
    {
        if (_lineNodes.TryGetValue(_focusedLineId, out var previous))
        {
            previous.QuickBar.Visible = false;
            previous.NameBtn.Text = "▸ " + Loc.Get(previous.Line.Name);
            previous.NameBtn.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
        }

        _focusedLineId = _focusedLineId == line.Id ? "" : line.Id;
        if (_focusedLineId.Length == 0) return;
        var node = _lineNodes[line.Id];
        var quick = node.QuickBar;
        // A closed row has no preset buttons to measure, skin or update.
        if (quick.GetChildCount() == 0)
        {
            AddQuickDeltaChip(quick, "−5%", () => StepRate(line, -0.05f));
            AddQuickDeltaChip(quick, "+5%", () => StepRate(line, +0.05f));
            AddQuickDeltaChip(quick, "25%", () => SetFractionRate(line, 0.25f));
            AddQuickDeltaChip(quick, "50%", () => SetFractionRate(line, 0.50f));
            AddQuickDeltaChip(quick, "75%", () => SetFractionRate(line, 0.75f));
        }
        foreach (var child in quick.GetChildren())
            if (child is Button button) button.Disabled = !node.Slider.Editable;
        quick.Visible = true;
        node.NameBtn.Text = "▾ " + Loc.Get(line.Name);
        node.NameBtn.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
    }

    private void AddQuickDeltaChip(HBoxContainer parent, string label, Action onClick)
    {
        var b = new Button { Text = Fmt.Pc(label), CustomMinimumSize = new Vector2(42, _profile?.TouchMode == true ? 40 : 25), MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None };
        b.AddThemeStyleboxOverride("normal", _ctx.NineSlice("button_umber_9s", 8, 5, 2, 5, 2));
        b.AddThemeStyleboxOverride("hover", _ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 5, 2, 5, 2));
        b.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
        b.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        b.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        b.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); onClick(); };
        parent.AddChild(b);
    }

    private void StepRate(BudgetLine line, float delta)
    {
        if (ObserverUiRules.IsObserving(_ctx.World, _ctx.IsObserverMode?.Invoke() ?? false)) return;
        if (_ctx.World?.Player is not { } n) return;
        OnRateChanged(line.Id, Math.Clamp(BudgetCore.RateOf(n, line) + delta, line.Minimum, line.Maximum));
    }

    private void SetFractionRate(BudgetLine line, float frac) =>
        OnRateChanged(line.Id, line.Minimum + (line.Maximum - line.Minimum) * frac);

    private void PreviewRate(BudgetRowNodes node, float value)
    {
        if (!IsVisible || _productionPage || !node.Slider.Editable || _ctx.World?.Player is not { } n) return;
        var rate = Math.Clamp(value, node.Line.Minimum, node.Line.Maximum);
        if (MathF.Abs(rate - value) > 0.0001f) node.Slider.SetValueNoSignal(rate);
        var firstChange = node.PreviewNation is null;
        node.PreviewNation = n;
        node.PreviewRate = rate;
        node.RateLabel.Text = Fmt.Percent(rate);
        node.MoneyLabel.Text = Fmt.Money(BudgetCore.AmountAtRate(n, node.Line, n.Gdp / 52f, _atWar, rate));
        node.MoneyLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));

        // The track press can emit ValueChanged before DragStarted. Let the input event
        // finish first. Keyboard changes commit here, pointer drags only at DragEnded.
        if (firstChange && !node.Dragging)
            Callable.From(() => CommitPreview(node)).CallDeferred();
    }

    private void CommitPreview(BudgetRowNodes node)
    {
        if (node.Dragging || node.PreviewNation is not { } nation) return;
        node.PreviewNation = null;
        node.MoneyLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        if (!IsVisible || _productionPage || !ReferenceEquals(nation, _ctx.World?.Player)) return;
        OnRateChanged(node.Line.Id, node.PreviewRate);
    }

    private void CancelPreviews()
    {
        foreach (var node in _lineNodes.Values)
        {
            node.Dragging = false;
            if (node.PreviewNation is null) continue;
            node.PreviewNation = null;
            node.MoneyLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
            _hasEcoSig = false;
        }
    }

    private void OnRateChanged(string lineId, float value)
    {
        if (ObserverUiRules.IsObserving(_ctx.World, _ctx.IsObserverMode?.Invoke() ?? false)) return;
        if (_ctx.World?.Player is not { } n || BudgetCore.Find(lineId) is not { } line) return;
        var clamped = Math.Clamp(value, line.Minimum, line.Maximum);
        if (MathF.Abs(BudgetCore.RateOf(n, line) - clamped) < 0.00001f) return;
        _ctx.World.Commands.Enqueue(new SetPolicyRateCommand { IssuerId = n.Id, LineId = lineId, Value = clamped });
        _ctx.World.Commands.ApplyAll(_ctx.World);
        _hasEcoSig = false;
        Refresh();
        _ctx.RefreshAll?.Invoke();
    }

    private void RefreshPolicyRows(Nation n, BudgetBreakdownAdapter.FiscalBreakdown data, bool observer)
    {
        _expSharesScratch.Clear();
        for (var i = 0; i < data.Revenues.Count; i++) UpdateLine(data.Revenues[i]);
        for (var i = 0; i < data.Expenses.Count; i++)
        {
            var row = data.Expenses[i];
            if (row.WeeklyAmount > 0.0001f)
                _expSharesScratch.Add((Loc.Get(row.LabelKey), row.WeeklyAmount));
            UpdateLine(row);
        }
        ShellEconomyCharts.PopulateSpendingStack(_ctx, _spendingStackBar, _expSharesScratch, data.PlannedExpenses);

        void UpdateLine(BudgetBreakdownAdapter.BreakdownLine row)
        {
            if (!_lineNodes.TryGetValue(row.Id, out var node)) return;
            if (node.Slider.Editable == observer)
            {
                node.Slider.Editable = !observer;
                if (node.QuickBar.Visible)
                    foreach (var child in node.QuickBar.GetChildren())
                        if (child is Button button) button.Disabled = observer;
            }

            if (node.PreviewNation is not null)
            {
                if (!observer && ReferenceEquals(node.PreviewNation, n)) return;
                node.PreviewNation = null;
                node.Dragging = false;
                node.MoneyLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
            }
            var rate = row.Rate;
            if (rate > node.Slider.MaxValue) node.Slider.MaxValue = rate;
            node.Slider.SetValueNoSignal(rate);
            node.RateLabel.Text = Fmt.Percent(rate);
            node.MoneyLabel.Text = Fmt.Money(row.WeeklyAmount);
        }
    }

    private static float SideSliderMax(BudgetSide side) { var m = 0f; foreach (var l in BudgetCore.FiscalLines) if (l.Side == side && l.Maximum > m) m = l.Maximum; return m > 0.01f ? m : 1f; }
    private static void DrawCapTick(HSlider s, float cap) { var max = (float)s.MaxValue; if (cap >= max - 0.001f || s.Size.X < 12f) return; var x = (cap - (float)s.MinValue) / MathF.Max(0.001f, max - (float)s.MinValue) * s.Size.X; s.DrawLine(new Vector2(x, 2f), new Vector2(x, s.Size.Y - 2f), Ui.Colour("shell.brass_hi", 0.7f), 1.5f); }

}
