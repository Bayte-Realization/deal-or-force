using DealOrForce.Simulation;
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce;

// A list entry is a preview, never a proclamation or an invitation. Build the
// full territorial and diplomatic card only for the project actually opened.
public partial class DealOrForceGame
{
    private sealed class FormationTouchRow
    {
        internal Button Hit;
        internal TextureRect Flag;
        internal Label Name, Territory;
        internal string Id = "", PressedId = "";
        internal int Generation = -1;
    }

    private HBoxContainer _formationPhone;
    private VBoxContainer _formationSidebar, _formationFilters, _formationOverview, _formationMapActions,
        _formationSubmit, _formationPhoneCards;
    private ScrollContainer _formationTools, _formationList, _formationArticle;
    private Control _formationCanvas;
    private LineEdit _formationQuery;
    private CheckButton _formationAll, _formationTreaty;
    private Button _formationBack;
    private Label _formationEmpty, _formationHint;
    private string _phoneFormationId = "";
    private int _formationGeneration;
    private Nation _formationPhoneOwner;
    private bool _formationFitQueued;
    private const float FoundationStep = 48f;
    private (FormableNation Definition, FormationStatus Status)[] _formationEntries = Array.Empty<(FormableNation, FormationStatus)>();
    private readonly List<FormationTouchRow> _formationSlots = new();

    private void ShowPhoneFormations()
    {
        if (!IsInstanceValid(_formationPhone) || _formationPhone.GetParent() != _decisionControls)
            BuildPhoneFormations();
        RenderFormationCards(_formationPhoneCards);
    }

    private void BuildPhoneFormations()
    {
        TouchScrollController.EnsureInstalled(this);
        ClearRuntimeChildren(_decisionControls);
        _phoneFormationId = _formationConfirmation = "";
        var host = _formationPhone = new HBoxContainer { Name = "PhoneFormations", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        host.AddThemeConstantOverride("separation", 12);
        _decisionControls.AddChild(host);
        _formationSidebar = new VBoxContainer { CustomMinimumSize = new Vector2(192, 0) };
        _formationSidebar.AddThemeConstantOverride("separation", 7);
        host.AddChild(_formationSidebar);
        _formationBack = ActionButton("agenda.touch.back", () => BrowsePhoneFormations(false), 0, 46);
        _formationBack.Name = "FormationBackToList";
        _formationSidebar.AddChild(_formationBack);
        _formationTools = PhoneAgendaScroll("FormationToolsScroll");
        _formationSidebar.AddChild(_formationTools);
        var tools = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        tools.AddThemeConstantOverride("separation", 8);
        _formationTools.AddChild(tools);
        VBoxContainer Column(VBoxContainer parent)
        {
            var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            box.AddThemeConstantOverride("separation", 6);
            parent.AddChild(box);
            return box;
        }
        _formationFilters = Column(tools);
        _formationQuery = new LineEdit
        {
            Name = "FormationSearch", Text = _formationSearch, ClearButtonEnabled = true,
            CustomMinimumSize = new Vector2(0, 44), SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _formationFilters.AddChild(_formationQuery);
        _formationAll = new CheckButton { Name = "FormationShowAll", CustomMinimumSize = new Vector2(0, 44) };
        _formationTreaty = new CheckButton { Name = "PeacefulFoundationsOnly", CustomMinimumSize = new Vector2(0, 44) };
        _formationFilters.AddChild(_formationAll);
        _formationFilters.AddChild(_formationTreaty);
        _formationQuery.TextChanged += text => { _formationSearch = text; BrowsePhoneFormations(true); };
        _formationAll.Toggled += all => { _showAllFormables = all; BrowsePhoneFormations(true); };
        _formationTreaty.Toggled += treaty => { _peacefulFormablesOnly = treaty; BrowsePhoneFormations(true); };
        _formationMapActions = Column(tools);
        _formationHint = CardLine("", "text.body_soft");
        _formationHint.Name = "FormationHint";
        tools.AddChild(_formationHint);
        _formationOverview = Column(tools);
        _formationSubmit = Column(_formationSidebar);

        _formationList = PhoneAgendaScroll("FormationListScroll");
        host.AddChild(_formationList);
        _formationCanvas = new Control
        {
            Name = "FormationRows", MouseFilter = MouseFilterEnum.Pass,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _formationList.AddChild(_formationCanvas);
        _formationList.GetVScrollBar().ValueChanged += _ => PaintFormationRows();
        _formationList.Resized += PaintFormationRows;
        _formationEmpty = CardLine("", "text.body_soft");
        _formationEmpty.Name = "FormationListEmpty";
        _formationEmpty.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        host.AddChild(_formationEmpty);
        _formationArticle = PhoneAgendaScroll("FormationDetailScroll");
        host.AddChild(_formationArticle);
        _formationPhoneCards = new VBoxContainer { Name = "FormationCards", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _formationArticle.AddChild(_formationPhoneCards);
        host.ItemRectChanged += QueueFormationFit;
        host.VisibilityChanged += () =>
        {
            if (host.IsVisibleInTree()) QueueFormationFit();
            else ClearPhoneFormationMap();
        };
        WhileInTree(host, () => _dossierScroll.Resized += QueueFormationFit, () => _dossierScroll.Resized -= QueueFormationFit);
        host.TreeExiting += () =>
        {
            _formationSlots.Clear();
            _formationEntries = Array.Empty<(FormableNation, FormationStatus)>();
            _formationPhoneOwner = null;
            ClearPhoneFormationMap();
        };
    }

    private void QueueFormationFit()
    {
        if (_formationFitQueued || !IsInstanceValid(_formationPhone) || !_formationPhone.IsVisibleInTree()) return;
        _formationFitQueued = true;
        Callable.From(FitPhoneFormations).CallDeferred();
    }

    private void FitPhoneFormations()
    {
        _formationFitQueued = false;
        if (!IsInstanceValid(_formationPhone) || !_formationPhone.IsVisibleInTree()) return;
        float above = Math.Max(0, _formationPhone.GlobalPosition.Y - _dossierScroll.GlobalPosition.Y + _dossierScroll.ScrollVertical);
        var height = Math.Max(120f, MathF.Floor(_dossierScroll.Size.Y - above - 3f));
        var width = Math.Clamp(MathF.Floor(_dossierScroll.Size.X * .29f), 166f, 226f);
        _formationSidebar.CustomMinimumSize = new Vector2(width, 0);
        _formationPhone.CustomMinimumSize = new Vector2(0, height);
    }

    private void ClearPhoneFormationMap()
    {
        if (_formableOnMap.Length == 0) return;
        _formableOnMap = "";
        if (IsInstanceValid(_globe)) _globe.ClearPeacePreview();
    }

    private void BrowsePhoneFormations(bool reset)
    {
        ClearPhoneFormationMap();
        _phoneFormationId = _formationConfirmation = "";
        if (reset) _formationList.ScrollVertical = 0;
        _formationTools.ScrollVertical = _dossierScroll.ScrollVertical = 0;
        ShowPhoneFormations();
    }

    private void OpenPhoneFormation(string id, bool fromAtlas = false)
    {
        if (fromAtlas)
        {
            _formationSearch = "";
            _showAllFormables = _peacefulFormablesOnly = false;
            _formationList.ScrollVertical = 0;
        }
        if (_formableOnMap != id) ClearPhoneFormationMap();
        _formationConfirmation = "";
        _phoneFormationId = id;
        _formationQuery.ReleaseFocus();
        _formationArticle.ScrollVertical = _formationTools.ScrollVertical = _dossierScroll.ScrollVertical = 0;
        ShowPhoneFormations();
    }

    private void RefreshPhoneFormations(Nation nation, (FormableNation Definition, FormationStatus Status)[] entries)
    {
        if (_formationPhoneOwner != nation)
        {
            _phoneFormationId = _formationConfirmation = "";
            ClearPhoneFormationMap();
            _formationList.ScrollVertical = 0;
            _formationPhoneOwner = nation;
        }
        _formationGeneration++;
        _formationEntries = entries;
        var selected = entries.FirstOrDefault(e => e.Definition.Id == _phoneFormationId);
        bool reading = selected.Definition is not null;
        if (!reading) { _phoneFormationId = _formationConfirmation = ""; ClearPhoneFormationMap(); }
        ClearRuntimeChildren(_formationMapActions);
        ClearRuntimeChildren(_formationSubmit);
        _formationQuery.PlaceholderText = Tr("formation.touch.search");
        _formationQuery.AccessibilityName = Tr("Search foundations or country tags…");
        if (_formationQuery.Text != _formationSearch) _formationQuery.Text = _formationSearch;
        _formationAll.Text = Tr("formation.touch.all");
        _formationAll.AccessibilityName = Tr("Show all formable nations");
        _formationAll.SetPressedNoSignal(_showAllFormables);
        _formationTreaty.Text = Tr("formation.touch.treaty");
        _formationTreaty.AccessibilityName = Tr("Peaceful accession routes");
        _formationTreaty.SetPressedNoSignal(_peacefulFormablesOnly);
        _formationBack.Visible = _formationMapActions.Visible = _formationArticle.Visible = reading;
        _formationBack.Text = Tr("agenda.touch.back");
        _formationFilters.Visible = !reading;
        _formationOverview.Visible = !reading && _formationOverview.GetChildCount() != 0;
        _formationList.Visible = !reading && entries.Length != 0;
        _formationEmpty.Visible = entries.Length == 0;
        _formationEmpty.Text = Tr("formation.touch.none");
        _formationSubmit.Visible = reading && FormableNations.Eligible(_campaign, nation, selected.Definition);
        _sideBody.Text = reading
            ? Simulation.Loc.Format("Founding cost: {0} ({1:P1} of GDP)", Fmt.Money(selected.Status.Cost), selected.Definition.CostShare)
            : Simulation.Loc.Format("formation.touch.count", entries.Length);
        _formationHint.Text = !reading ? Tr("formation.touch.guide") :
            !MayIssueAgendaOrder(nation) ? AgendaReadOnlyText() :
            !_formationSubmit.Visible ? Tr("formation.touch.reference") :
            Tr(selected.Status.CanForm ? "Ready to proclaim" : selected.Definition.PeacefulAccession ? "Treaty or territorial route" : "Territorial route");
        if (!reading)
        {
            _formationCanvas.CustomMinimumSize = new Vector2(0, entries.Length * FoundationStep);
            PaintFormationRows();
        }
        QueueFormationFit();
    }

    private static void AddPhoneFormationButton(VBoxContainer parent, Button button)
    {
        button.CustomMinimumSize = new Vector2(0, 46);
        button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        button.ClipText = false;
        button.AddThemeFontSizeOverride("font_size", Ui.Text(15));
        parent.AddChild(button);
    }

    private void PaintFormationRows()
    {
        if (!IsInstanceValid(_formationList) || !_formationList.IsVisibleInTree() || _phoneFormationId.Length != 0) return;
        int first = Math.Max(0, (int)MathF.Floor(_formationList.ScrollVertical / FoundationStep) - 1);
        int needed = Math.Min(_formationEntries.Length, (int)MathF.Ceiling(_formationList.Size.Y / FoundationStep) + 3);
        while (_formationSlots.Count < needed) _formationSlots.Add(NewFormationRow());
        // Free old names before a filter or sort assigns the same project to a different slot.
        for (int i = 0; i < _formationSlots.Count; i++)
            if (_formationSlots[i].Generation != _formationGeneration) _formationSlots[i].Hit.Name = "FormationSlot_" + i;
        for (int i = 0; i < _formationSlots.Count; i++)
        {
            int index = first + i;
            var slot = _formationSlots[index % _formationSlots.Count];
            slot.Hit.Visible = i < needed && index < _formationEntries.Length;
            if (!slot.Hit.Visible) continue;
            var (d, status) = _formationEntries[index];
            if (slot.Id == d.Id && slot.Generation == _formationGeneration) continue;
            slot.Generation = _formationGeneration;
            slot.Id = d.Id;
            slot.Hit.Name = "FormationChoice_" + d.Id;
            slot.Hit.OffsetTop = index * FoundationStep;
            slot.Hit.OffsetBottom = slot.Hit.OffsetTop + FoundationStep - 1;
            slot.Flag.Texture = FlagSpriteTexture(FlagCatalog.ResolveFormationPreview(_campaign, _formationPhoneOwner, d.Id));
            slot.Name.Text = Tr(d.Name);
            slot.Territory.Text = status.CanForm ? Tr("Ready") : $"{status.Owned}/{status.Total}";
            slot.Territory.AddThemeColorOverride("font_color", Ui.Colour(status.CanForm ? "state.positive" : "text.accent"));
            slot.Hit.AccessibilityName = slot.Name.Text + " · " + (status.CanForm ? Tr("Ready to proclaim") :
                Simulation.Loc.Format("Foundation territory secured: {0}/{1}", status.Owned, status.Total));
        }
    }

    private FormationTouchRow NewFormationRow()
    {
        var slot = new FormationTouchRow();
        var hit = slot.Hit = ActionButton("", () =>
        {
            if (slot.Id == slot.PressedId && _phoneFormationId.Length == 0 && slot.Hit.IsVisibleInTree())
                OpenPhoneFormation(slot.Id);
        }, 0, FoundationStep - 1);
        hit.ButtonDown += () => slot.PressedId = slot.Id;
        hit.ActionMode = BaseButton.ActionModeEnum.Release;
        hit.ClipContents = true;
        _formationCanvas.AddChild(hit);
        hit.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        hit.AddChild(row);
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        row.OffsetLeft = 10;
        row.OffsetRight = -10;
        row.AddThemeConstantOverride("separation", 9);
        slot.Flag = new TextureRect
        {
            Name = "FormationRowFlag", MouseFilter = MouseFilterEnum.Ignore,
            CustomMinimumSize = new Vector2(44, 28), SizeFlagsVertical = SizeFlags.ShrinkCenter,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, TextureFilter = TextureFilterEnum.LinearWithMipmaps
        };
        row.AddChild(slot.Flag);
        slot.Name = Title("", 15, Ui.Colour("text.body"));
        slot.Name.Name = "FormationRowTitle";
        slot.Name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        slot.Name.SizeFlagsVertical = SizeFlags.Fill;
        slot.Name.VerticalAlignment = VerticalAlignment.Center;
        slot.Name.MouseFilter = MouseFilterEnum.Ignore;
        slot.Name.MaxLinesVisible = 2;
        slot.Name.ClipText = true;
        slot.Name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        row.AddChild(slot.Name);
        slot.Territory = Title("", 14, Ui.Colour("text.accent"));
        slot.Territory.Name = "FormationRowTerritory";
        slot.Territory.AutowrapMode = TextServer.AutowrapMode.Off;
        slot.Territory.VerticalAlignment = VerticalAlignment.Center;
        slot.Territory.MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(slot.Territory);
        return slot;
    }
}
