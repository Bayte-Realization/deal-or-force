using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // Keep the summary, staff and budget available while the player inspects a cabinet
    // or a regime. Neither set of portraits / alternative flags is needed to read a budget.
    private VBoxContainer _cabinetDetailRows, _politicsDetailRows;
    private Button _cabinetDetailButton, _politicsDetailButton, _stateCareersButton;

    private void BuildStateDetails(VBoxContainer rows)
    {
        var choices = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        choices.AddThemeConstantOverride("separation", 8);
        rows.AddChild(choices);
        _cabinetDetailButton = DetailButton("StateAffairsCabinet", "CABINET",
            "HEAD OF STATE, CABINET & NATIONAL COSMETICS", true);
        choices.AddChild(_cabinetDetailButton);
        var people = ActionButton(EstateCouncil.Title(_campaign), OpenPoliticalCareers, 0, CareersButtonHeight);
        _stateCareersButton = people;
        people.Name = "StateAffairsCareers";
        people.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        people.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        choices.AddChild(people);
        // The current form and course belong in the overview even before the
        // player opens the catalogue. Give translated names the full width.
        _politicsDetailButton = DetailButton("StateAffairsPolitics", "POLITICS",
            "FORM OF GOVERNMENT", false);
        _politicsDetailButton.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(_politicsDetailButton);
        _cabinetDetailRows = DetailRows();
        _politicsDetailRows = DetailRows();

        Button DetailButton(string name, string label, string tip, bool cabinet)
        {
            var button = ActionButton(label, () =>
            {
                if ((cabinet ? _cabinetDetailRows : _politicsDetailRows).Visible) CollapseStateDetails();
                else ShowStateDetails(cabinet);
            }, 0, CareersButtonHeight);
            button.Name = name;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.TooltipText = Ui.Tip(Tr(tip));
            return button;
        }

        VBoxContainer DetailRows()
        {
            var box = new VBoxContainer { Visible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            box.AddThemeConstantOverride("separation", 10);
            rows.AddChild(box);
            return box;
        }
    }

    private void CollapseStateDetails()
    {
        if (_cabinetDetailRows is null || !(_cabinetDetailRows.Visible || _politicsDetailRows.Visible)) return;
        _cabinetDetailRows.Visible = _politicsDetailRows.Visible = false;
        ApplyLedgerButtonState(_cabinetDetailButton, false);
        ApplyLedgerButtonState(_politicsDetailButton, false);
        if (_stateAffairsLayer is { Visible: true } &&
            ObserverUiRules.ResolveInspectedNation(_campaign, _selectedNation, preferLanded: true) is { } nation)
            RefreshPoliticsEntry(nation);
    }

    private void RefreshPoliticsEntry(Nation nation)
    {
        var government = Tr(PoliticsCore.GovernmentOf(nation).Name);
        var ideology = Tr(PoliticsCore.IdeologyOf(nation).Name);
        var arrow = _politicsDetailRows.Visible ? "▾" : "▸";
        _politicsDetailButton.Text = $"{arrow} {Tr("POLITICS")}    {Tr("Form of government")} — {government}    ·    {Tr("Ideology")} — {ideology}";
        _politicsDetailButton.TooltipText = Ui.Tip($"{Tr("Form of government")} — {government}\n{Tr("Ideology")} — {ideology}");
    }

    private void ShowStateDetails(bool cabinet)
    {
        if (_stateAffairsLayer is not { Visible: true } || _cabinetDetailRows is null) return;
        var nation = ObserverUiRules.ResolveInspectedNation(_campaign, _selectedNation, preferLanded: true);
        if (nation is null) return;
        if (cabinet && _cabinetDetailRows.GetChildCount() == 0) BuildRulersAndCabinetSection(_cabinetDetailRows);
        if (!cabinet && _politicsDetailRows.GetChildCount() == 0) BuildPoliticsControls(_politicsDetailRows);
        _cabinetDetailRows.Visible = cabinet;
        _politicsDetailRows.Visible = !cabinet;
        ApplyLedgerButtonState(_cabinetDetailButton, cabinet);
        ApplyLedgerButtonState(_politicsDetailButton, !cabinet);
        RefreshStateDetails(nation);
    }

    private void RefreshStateDetails(Nation nation)
    {
        RefreshPoliticsEntry(nation);
        SetRegionalIndicator(_stateCareersButton, EstateCouncil.Title(_campaign), HasOwnRegionalRequest(nation));
        if (_cabinetDetailRows is { Visible: true }) RefreshRulersAndCabinetSection(nation);
        if (_politicsDetailRows is { Visible: true }) RefreshPolitics(nation);
    }
}
