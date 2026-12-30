using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private void ShowMilitaryDossier(Nation player)
    {
        _sideBody.Text = Simulation.Loc.Format("{0} armed forces", player.DisplayName);

        var status = ForceReadiness.Of(_campaign, player.Id);
        BuildMilitaryActions();
        ShowFieldStrength(status);
        ShowFieldReadiness(status);
        ShowManpowerAndSpending(player);
    }

    private void BuildMilitaryActions()
    {
        DetailHeading("FORCES");
        _sideDetail.AddChild(ActionButton("Recruit & deploy", () => OpenRecruitment(), 180, 38, true));
        var doctrineTabBtn = ActionButton("Doctrines tab", OpenArmyDoctrinePage, 180, 38,
            iconPath: "res://game/gfx/interface/icons/icon_military.png");
        doctrineTabBtn.Name = "MilitaryOpenDoctrineTab";
        _sideDetail.AddChild(doctrineTabBtn);
        var warBookBtn = ActionButton(Loc.Get("Open the book of war"), OpenDoctrineScreen, 180, 38,
            iconPath: "res://game/gfx/interface/icons/icon_laws.png");
        warBookBtn.Name = "MilitaryOpenDoctrineScreen";
        _sideDetail.AddChild(warBookBtn);
        var generalsBtn = ActionButton(Loc.Get("Generals"), OpenGeneralsScreen, 180, 38,
            iconPath: "res://game/gfx/interface/icons/icon_military.png");
        generalsBtn.Name = "MilitaryOpenGenerals";
        generalsBtn.TooltipText = Ui.Tip(Tr("Every army group's commander, their record, and relieving one."));
        _sideDetail.AddChild(generalsBtn);
    }

    private void ShowFieldStrength(ForceReadiness forces)
    {
        DetailRow("Divisions", forces.Divisions.ToString("0.#"),
            "Independent formations under your flag. Each takes frontage in a battle, so more of " +
            "them is not the same as more strength in one province.");
        DetailRow("Field armies", forces.Armies.ToString("N0"),
            "Formations on the map, counted as units rather than as strength.");
        DetailRow("Fleets", Simulation.Loc.Format("{0:N0} · {1:N0} hulls",
                forces.Fleets, forces.Hulls),
            "Commissioned squadrons and the hulls in them.");
        DetailRow("Active personnel", Fmt.People(forces.Personnel), Fmt.PeopleExact(forces.Personnel));
    }

    private void ShowFieldReadiness(ForceReadiness forces)
    {
        DetailHeading("READINESS");
        var organisation = forces.Organisation;
        var strength = forces.Strength;
        var supply = forces.Supply;
        DetailRow("Organisation", Fmt.Percent(organisation),
            "The will to keep fighting, averaged. It empties in battle and recovers out of it; " +
            "a formation at zero is broken, not destroyed.",
            organisation < 0.35f ? "state.negative" : organisation < 0.6f ? "state.warning" : "state.positive");
        DetailRow("Fighting strength", Fmt.Percent(strength),
            "How many of the establishment are still standing. This one is men, and it comes back slowly.",
            strength < 0.6f ? "state.warning" : "state.positive");
        DetailRow("Supply", Fmt.Percent(supply),
            "How well the army is being fed. Infrastructure widens the throughput that decides it.",
            supply < 0.5f ? "state.negative" : supply < 0.8f ? "state.warning" : "state.positive");
        DetailRow("Cut off", forces.CutOff.ToString("N0"),
            "Formations with no supply route home. They bleed until the route is reopened.",
            forces.CutOff > 0 ? "state.negative" : "text.bright");
    }

    private void ShowManpowerAndSpending(Nation player)
    {
        DetailHeading("MANPOWER");
        DetailRow("Reserve", Fmt.People(ServicePoolText.Free(_campaign, player)),
            "Men available to replace losses. It refills from population and conscription.");
        DetailRow("Daily reinforcement", Fmt.People(player.ReinforcementCapacity),
            "How many can be moved into formations each day. Barracks and military spending raise it.");
        DetailRow("Military spending", Fmt.Percent(player.MilitarySpending),
            "Share of output going to the armed forces. The slider below sets it.");

        // Binding the current budget is read-only. ValueChanged is an
        // order: it applies the slider's rounded value and reopens this panel.
        _militarySpending.SetValueNoSignal(player.MilitarySpending);
        UpdateSpendingReadout(player);
    }

    // Use the same double accumulators as Sum/Average on floats. A single
    // pass avoids temporary filtered arrays during fast-forward redraws.
    private readonly record struct ForceReadiness(int Armies, float Divisions, int Fleets, int Hulls,
        float Organisation, float Strength, float Supply, int CutOff)
    {
        internal long Personnel { get; init; }

        internal static ForceReadiness Of(Campaign world, int nationId)
        {
            int armies = 0, fleets = 0, hulls = 0, cutOff = 0;
            long personnel = 0;
            double divisions = 0, organisation = 0, strength = 0, supply = 0;
            foreach (var army in world.Armies)
            {
                if (army.NationId != nationId) continue;
                armies++;
                personnel += army.Personnel;
                divisions += army.Divisions;
                organisation += army.Organisation;
                strength += army.Strength;
                supply += army.SupplyLevel;
                if (army.CutOff) cutOff++;
            }
            foreach (var fleet in world.Fleets)
            {
                if (fleet.NationId != nationId) continue;
                fleets++;
                hulls = checked(hulls + fleet.Hulls);
            }
            var count = System.Math.Max(1, armies);
            return new ForceReadiness(armies, (float)divisions, fleets, hulls,
                (float)(organisation / count), (float)(strength / count), (float)(supply / count), cutOff)
            {
                Personnel = personnel
            };
        }
    }
}
