using DealOrForce.Simulation;
using Godot;
using System;
using System.Collections.Generic;

namespace DealOrForce;

/// <summary>The touch agenda keeps filters, selection and scroll position while reading.
/// Only the explicit action on the detail page can submit an order.</summary>
public partial class DealOrForceGame
{
    private sealed class AgendaTouchRow
    {
        internal Button Hit;
        internal Label Name, Status;
        internal string Id = "", PressedId = "";
        internal int Index = -1;
    }

    private HBoxContainer _phoneAgenda;
    private ScrollContainer _phoneAgendaItems, _phoneAgendaArticle, _phoneAgendaTools;
    private VBoxContainer _phoneAgendaSidebar;
    private Control _phoneAgendaCanvas;
    private Button _phoneAgendaBack;
    private Label _phoneAgendaState, _phoneAgendaEmpty;
    private bool _phoneAgendaDetail, _phoneAgendaFitQueued;
    private readonly List<AgendaTouchRow> _phoneAgendaRows = new();
    private const float AgendaRowStep = 45f;

    private void BuildPhoneAgenda()
    {
        TouchScrollController.EnsureInstalled(this);
        _phoneAgendaRows.Clear();
        _phoneAgendaDetail = false;
        _phoneAgenda = new HBoxContainer { Name = "PhoneAgenda", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _phoneAgenda.AddThemeConstantOverride("separation", 12);
        _agendaHost.AddChild(_phoneAgenda);
        _phoneAgendaSidebar = new VBoxContainer { Name = "AgendaTools", CustomMinimumSize = new Vector2(192, 0) };
        _phoneAgendaSidebar.AddThemeConstantOverride("separation", 8);
        _phoneAgenda.AddChild(_phoneAgendaSidebar);
        _phoneAgendaBack = ActionButton("agenda.touch.back", ReturnToPhoneAgenda, 0, 48);
        _phoneAgendaBack.Name = "AgendaBackToList";
        _phoneAgendaSidebar.AddChild(_phoneAgendaBack);
        _phoneAgendaTools = PhoneAgendaScroll("AgendaFiltersScroll");
        _phoneAgendaSidebar.AddChild(_phoneAgendaTools);
        var filters = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        filters.AddThemeConstantOverride("separation", 7);
        _phoneAgendaTools.AddChild(filters);
        var oldSelectors = (Control)_agendaSectionPicker.GetParent();
        foreach (var field in new Control[] { _agendaSectionPicker, _agendaStatusPicker, _historyCasePicker, _agendaSearch })
        {
            field.Reparent(filters, false);
            field.CustomMinimumSize = new Vector2(0, 44);
        }
        oldSelectors.Visible = false;
        _agendaResults.Reparent(filters, false);
        _phoneAgendaState = CardLine("", "text.accent");
        _phoneAgendaState.Name = "AgendaCaseState";
        filters.AddChild(_phoneAgendaState);
        _agendaApply.Reparent(_phoneAgendaSidebar, false);
        _agendaApply.CustomMinimumSize = new Vector2(0, 50);
        _agendaApply.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _agendaApply.ClipText = false;
        _agendaApply.AddThemeFontSizeOverride("font_size", Ui.Text(15));

        _phoneAgendaItems = PhoneAgendaScroll("AgendaListScroll");
        _phoneAgenda.AddChild(_phoneAgendaItems);
        _phoneAgendaCanvas = new Control
        {
            Name = "AgendaVisibleRows", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass
        };
        _phoneAgendaItems.AddChild(_phoneAgendaCanvas);
        _phoneAgendaItems.GetVScrollBar().ValueChanged += _ => PaintPhoneAgendaRows();
        _phoneAgendaItems.Resized += PaintPhoneAgendaRows;
        _phoneAgendaEmpty = CardLine("", "text.body_soft");
        _phoneAgendaEmpty.Name = "AgendaListEmpty";
        _phoneAgendaEmpty.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _phoneAgenda.AddChild(_phoneAgendaEmpty);
        _phoneAgendaArticle = PhoneAgendaScroll("AgendaDetailScroll");
        _phoneAgenda.AddChild(_phoneAgendaArticle);
        var frame = (Control)_agendaDetail.GetParent();
        frame.Reparent(_phoneAgendaArticle, false);
        frame.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _agendaHost.ItemRectChanged += QueuePhoneAgendaFit;
        _agendaHost.VisibilityChanged += QueuePhoneAgendaFit;
        _agendaList.Visible = _agendaIntro.Visible = false;
    }

    private static ScrollContainer PhoneAgendaScroll(string name) => new()
    {
        Name = name, FollowFocus = true,
        HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill
    };

    private void QueuePhoneAgendaFit()
    {
        if (_phoneAgendaFitQueued || !IsInstanceValid(_phoneAgenda) || !_phoneAgenda.IsVisibleInTree()) return;
        _phoneAgendaFitQueued = true;
        Callable.From(FitPhoneAgenda).CallDeferred();
    }

    private void FitPhoneAgenda()
    {
        _phoneAgendaFitQueued = false;
        if (!IsInstanceValid(_phoneAgenda) || !_phoneAgenda.IsVisibleInTree() || _phoneAgenda.IsQueuedForDeletion()) return;
        // The parent owns rail, clock and safe-area clearance. Consume the room
        // left in its scroll viewport, including the actual treasury line height.
        float above = Math.Max(0, _agendaHost.GlobalPosition.Y - _dossierScroll.GlobalPosition.Y + _dossierScroll.ScrollVertical);
        float height = Math.Max(120f, MathF.Floor(_dossierScroll.Size.Y - above - 3f));
        float width = Math.Clamp(MathF.Floor(_dossierScroll.Size.X * .29f), 166f, 226f);
        if (Math.Abs(_phoneAgendaSidebar.CustomMinimumSize.X - width) > .5f)
            _phoneAgendaSidebar.CustomMinimumSize = new Vector2(width, 0);
        if (Math.Abs(_phoneAgenda.CustomMinimumSize.Y - height) > .5f)
            _phoneAgenda.CustomMinimumSize = new Vector2(0, height);
    }

    private void ResetPhoneAgendaList()
    {
        _phoneAgendaDetail = false;
        if (IsTouchPrimaryUi && IsInstanceValid(_phoneAgendaItems))
            _phoneAgendaItems.ScrollVertical = 0;
    }

    private void ReturnToPhoneAgenda()
    {
        _phoneAgendaDetail = false;
        _dossierScroll.ScrollVertical = 0;
        RefreshAgendaControls();
    }

    private void RefreshPhoneAgenda()
    {
        if (!IsInstanceValid(_phoneAgenda)) return;
        bool history = AgendaHistory;
        bool selected = !history && _phoneAgendaDetail;
        bool browsing = !selected && !history;
        bool empty = _agendaPageRows.Count == 0;
        _agendaList.Visible = _agendaIntro.Visible = false;
        _agendaSectionPicker.Visible = !selected;
        _agendaStatusPicker.Visible = _agendaSearch.Visible = browsing;
        _historyCasePicker.Visible = history && _agendaPageRows.Count > 1;
        _agendaResults.Visible = browsing && !empty;
        _phoneAgendaTools.Visible = true;
        _phoneAgendaState.Visible = selected;
        _phoneAgendaBack.Visible = selected;
        _phoneAgendaBack.Text = Tr("agenda.touch.back");
        _phoneAgendaItems.Visible = browsing && !empty;
        _phoneAgendaArticle.Visible = !browsing && !empty;
        _phoneAgendaEmpty.Visible = empty;
        _phoneAgendaEmpty.Text = empty ? _agendaResults.Text : "";
        _agendaApply.Visible = selected && !empty;
        _agendaSearch.PlaceholderText = Tr("agenda.touch.search");
        foreach (var line in new[] { _agendaDescription, _agendaCost, _agendaEffects, _agendaReason })
        {
            line.Visible = !string.IsNullOrEmpty(line.Text);
            line.AddThemeFontSizeOverride("font_size", Math.Max(15, Ui.Text(15)));
        }
        if (selected)
        {
            var row = _agendaPageRows.Find(entry => entry.Id == _agendaSelected);
            _phoneAgendaState.Text = Tr("Agenda status: " + row.State);
        }
        if (browsing)
        {
            _phoneAgendaCanvas.CustomMinimumSize = new Vector2(0, _agendaPageRows.Count * AgendaRowStep);
            PaintPhoneAgendaRows();
        }
        QueuePhoneAgendaFit();
    }

    // Only the visible rows and a short overscan are controls. A large mod
    // receives the same scroll range and stable IDs as the desktop catalogue.
    private void PaintPhoneAgendaRows()
    {
        if (!IsInstanceValid(_phoneAgendaItems) || !_phoneAgendaItems.IsVisibleInTree() || _phoneAgendaDetail || AgendaHistory) return;
        int first = Math.Max(0, (int)MathF.Floor(_phoneAgendaItems.ScrollVertical / AgendaRowStep) - 1);
        int needed = Math.Min(_agendaPageRows.Count, (int)MathF.Ceiling(_phoneAgendaItems.Size.Y / AgendaRowStep) + 3);
        while (_phoneAgendaRows.Count < needed) _phoneAgendaRows.Add(NewPhoneAgendaRow(_phoneAgendaRows.Count));
        for (int i = 0; i < _phoneAgendaRows.Count; i++)
        {
            int index = first + i;
            // Keep the physical button attached to its initiative while scrolling.
            // A held row must not become the next tap's target as it slides away.
            var slot = _phoneAgendaRows[index % _phoneAgendaRows.Count];
            slot.Hit.Visible = i < needed && index < _agendaPageRows.Count;
            if (!slot.Hit.Visible) continue;
            var row = _agendaPageRows[index];
            slot.Index = index;
            slot.Id = row.Id;
            slot.Hit.OffsetTop = index * AgendaRowStep;
            slot.Hit.OffsetBottom = slot.Hit.OffsetTop + AgendaRowStep - 1;
            var status = Tr("Agenda status: " + row.State);
            var text = Tr(row.Name);
            slot.Name.Text = text;
            slot.Status.Text = status;
            slot.Status.AddThemeColorOverride("font_color", Ui.Colour(row.State switch
            {
                AgendaWorkspace.Status.Ready => "state.positive",
                AgendaWorkspace.Status.Active => "text.accent",
                AgendaWorkspace.Status.Completed => "state.info",
                _ => "text.body_soft"
            }));
            slot.Hit.AccessibilityName = text + " · " + status;
            slot.Hit.TooltipText = Ui.Tip(slot.Hit.AccessibilityName);
        }
    }

    private AgendaTouchRow NewPhoneAgendaRow(int number)
    {
        var slot = new AgendaTouchRow();
        var hit = slot.Hit = ActionButton("", () => ReadPhoneAgendaRow(slot), 0, 44);
        hit.Name = "AgendaChoice_" + number;
        hit.ClipText = true;
        hit.ClipContents = true;
        hit.ActionMode = BaseButton.ActionModeEnum.Release;
        hit.ButtonDown += () => slot.PressedId = slot.Id;
        _phoneAgendaCanvas.AddChild(hit);
        hit.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        hit.AddChild(row);
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        row.OffsetLeft = 10;
        row.OffsetRight = -10;
        row.AddThemeConstantOverride("separation", 8);
        slot.Name = Title("", 15, Ui.Colour("text.body"));
        slot.Name.Name = "AgendaChoiceName";
        slot.Name.MouseFilter = MouseFilterEnum.Ignore;
        slot.Name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        // A wrapping, clipped Label reports zero minimum height. The label's
        // default ShrinkCenter would hide the entire name inside the HBox.
        slot.Name.SizeFlagsVertical = SizeFlags.Fill;
        slot.Name.VerticalAlignment = VerticalAlignment.Center;
        slot.Name.MaxLinesVisible = 2;
        slot.Name.ClipText = true;
        slot.Name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        row.AddChild(slot.Name);
        slot.Status = Title("", 13, Ui.Colour("text.caption"));
        slot.Status.Name = "AgendaChoiceStatus";
        slot.Status.AutowrapMode = TextServer.AutowrapMode.Off;
        slot.Status.VerticalAlignment = VerticalAlignment.Center;
        slot.Status.MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(slot.Status);
        return slot;
    }

    private void ReadPhoneAgendaRow(AgendaTouchRow slot)
    {
        if (slot.Id != slot.PressedId || _phoneAgendaDetail || AgendaHistory ||
            slot.Index < 0 || slot.Index >= _agendaPageRows.Count || _agendaPageRows[slot.Index].Id != slot.Id) return;
        _agendaSelected = slot.Id;
        _phoneAgendaDetail = true;
        _agendaSearch.ReleaseFocus();
        _phoneAgendaArticle.ScrollVertical = 0;
        _dossierScroll.ScrollVertical = 0;
        RefreshAgendaControls();
    }
}
