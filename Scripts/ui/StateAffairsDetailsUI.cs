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
        _politicsDetailButton = DetailButton("StateAffairsPolitics", "POLITICS",
            "FORM OF GOVERNMENT", false);
        var people = ActionButton("careers.title", OpenPoliticalCareers, 0, CareersButtonHeight);
        _stateCareersButton = people;
        people.Name = "StateAffairsCareers";
        people.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        people.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        choices.AddChild(people);
        _cabinetDetailRows = DetailRows();
        _politicsDetailRows = DetailRows();

        Button DetailButton(string name, string label, string tip, bool cabinet)
        {
            var button = ActionButton(label, () =>
            {
                if ((cabinet ? _cabinetDetailRows : _politicsDetailRows).Visible) CollapseStateDetails();
                else ShowStateDetails(cabinet);
            }, 0, 40);
            button.Name = name;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.TooltipText = Ui.Tip(Tr(tip));
            choices.AddChild(button);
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
        SetRegionalIndicator(_stateCareersButton, "careers.title", HasOwnRegionalRequest(nation));
        if (_cabinetDetailRows is { Visible: true }) RefreshRulersAndCabinetSection(nation);
        if (_politicsDetailRows is { Visible: true }) RefreshPolitics(nation);
    }
}
