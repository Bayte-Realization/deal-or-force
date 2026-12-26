using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private void ShowNationDossier(Nation nation)
    {
        _sideBody.Text = Simulation.Loc.Format("{0} ({1}) · {2}, {3}", nation.DisplayName, nation.Tag,
            Tr(nation.Region), Tr(nation.Continent));
        DescribeDeFactoAuthority(nation);
        DescribeNationalIdentity(nation);
        DescribeNationalEconomy(nation);
        DescribeNationalThreats(nation);
        DescribeGovernment(nation);
        DescribePromises(nation);
        DescribePoliticalAffinity(nation);
        DescribeNationalMood(nation);
        DescribePopulation(nation);
        DescribeMigration(nation);
    }

    private void DescribeDeFactoAuthority(Nation nation)
    {
        if (Factions.Of(nation) is not { } faction) return;
        _sideBody.Text += "\n\n" + Simulation.Loc.Get(faction.Description);
        DetailHeading("DE FACTO POWER");
        DetailRow("Recognition", Tr("not recognised as a state"),
            Tr("A real organisation that held and governed ground of its own on 1 January 2024 without being a recognised state. It is at war, in a truce or at peace with the state it holds ground of, as it was that morning; that state can take the ground back whole if it wins."),
            "state.warning");
        if (_campaign.NationById(nation.SecededFromId) is { } holdsOf)
            DetailRow("Holds ground of", holdsOf.DisplayName);
        var patrons = faction.Patrons.Select(tag => _campaign.NationByTag(tag)?.DisplayName)
            .Where(name => !string.IsNullOrEmpty(name)).ToArray();
        if (patrons.Length > 0)
            DetailRow("Backed by", string.Join(", ", patrons),
                Tr("States that keep it going with money, weapons or soldiers on the ground. A country thinking of attacking it counts them."));
    }

    private void DescribeNationalIdentity(Nation nation)
    {
        DetailHeading("STATE");
        DetailRow(CountryNames.CapitalTitle(_campaign, nation), CountryNames.Capital(nation, _campaign));
        DetailRow("States held", _campaign.StatesOf(nation).Length.ToString("N0"));
        DetailRow("Population", Fmt.People(nation.Population), Fmt.PeopleExact(nation.Population));
        if (!_campaign.FeatureEnabled("state_identity")) return;
        // A declaration against half the country is the one state of these lines
        // that is a problem rather than a fact: colour it so, because the strain
        // is already being paid every week.
        var declaredFaithShare = StateIdentity.IsSecular(nation.DeclaredReligion)
            ? 1f
            : StateIdentity.ReligionShare(_campaign, nation, nation.DeclaredReligion);
        DetailRow("State religion", StateIdentityShareLine(nation, true),
            Tr("The faith the state declares. Declaring one needs the faithful to be a share of the country; a secular declaration needs nobody's permission."),
            declaredFaithShare < 0.5f ? "state.warning" : "text.bright");
        DetailRow("State culture", StateIdentityShareLine(nation, false),
            Tr("The people the state declares itself of, by the share of the country that lives it."));
        var faith = StateIdentity.Headline(_campaign, nation, true);
        var people = StateIdentity.Headline(_campaign, nation, false);
        if (faith.Id is not null && !faith.Id.Equals(nation.DeclaredReligion, StringComparison.OrdinalIgnoreCase))
            DetailRow("Largest faith", Simulation.Loc.Format("{0} · {1:0.0%} of the country",
                StateIdentity.Name(faith.Id, true), faith.Share),
                Tr("The faith most people of the country hold, whether or not the state declares it."));
        if (people.Id is not null && !people.Id.Equals(nation.DeclaredCulture, StringComparison.OrdinalIgnoreCase))
            DetailRow("Largest people", Simulation.Loc.Format("{0} · {1:0.0%} of the country",
                StateIdentity.Name(people.Id, false), people.Share),
                Tr("The people most of the country belongs to, whether or not the state declares it."));
    }

    private void DescribeNationalEconomy(Nation nation)
    {
        DetailHeading("ECONOMY");
        DetailRow("GDP", Fmt.Money(nation.Gdp), Fmt.MoneyExact(nation.Gdp));
        DetailRow("GDP per head", Fmt.Money(nation.Gdp / Mathf.Max(1f, nation.Population)),
            "Annual output divided by everyone living in the country.");
        DetailRow("Treasury", Fmt.Money(nation.Treasury), Fmt.MoneyExact(nation.Treasury),
            nation.Treasury < 0f ? "state.negative" : "text.bright");
        DetailRow("Tax rate", Fmt.Percent(nation.TaxRate));
    }

    private void DescribeNationalThreats(Nation nation)
    {
        DetailHeading("SITUATION");
        var wars = _campaign.Wars.Where(war => !war.Ended && war.Involves(nation.Id)).ToList();
        DetailRow("Wars", wars.Count == 0 ? Tr("at peace")
                : wars.Count == 1 ? WarNames.Of(_campaign, wars[0])
                : Simulation.Loc.Format("{0} and {1} more", WarNames.Of(_campaign, wars[0]), wars.Count - 1),
            string.Join("\n", wars.Select(war => WarNames.Of(_campaign, war))),
            wars.Count == 0 ? "text.bright" : "state.negative");
        var standoff = Escalation.Hottest(_campaign, 25f)
            .FirstOrDefault(relation => (relation.A == nation.Id || relation.B == nation.Id) &&
                                        !CampaignDiplomacy.AtWar(_campaign, relation.A, relation.B));
        if (standoff is not null && _campaign.NationById(standoff.A == nation.Id ? standoff.B : standoff.A) is { } rival)
        {
            var stage = (TensionStage)standoff.TensionStage;
            DetailRow("Hottest standoff", Simulation.Loc.Format("{0} · {1}", CountryNames.Compact(rival), Tr(StageName(stage))),
                Tr("The country this one is likeliest to fight next, and how far the tension between them has gone. The Conflicts screen has the rest."),
                stage >= TensionStage.Clashes ? "state.critical" : stage >= TensionStage.Crisis ? "state.warning" : "text.bright");
        }
    }

    private void DescribeGovernment(Nation nation)
    {
        DetailHeading("GOVERNMENT");
        DetailRow("Form of government", Tr(PoliticsCore.GovernmentOf(nation).Name),
            Tr(PoliticsCore.GovernmentOf(nation).Description));
        DetailRow("Ideology", Tr(PoliticsCore.IdeologyOf(nation).Name),
            Tr(PoliticsCore.IdeologyOf(nation).Description));
        var coup = Coups.Outlook(_campaign, nation);
        DetailRow("Coup risk",
            Tr(coup switch { "plot" => "a plot is under way", "high" => "high", "low" => "low", _ => "none" }),
            Simulation.Loc.Format("Below {0} stability officers may start plotting, the more the lower it falls - most of all against a junta or a provisional government, when a war is being lost, or after a coup next door. A plot ripens in {1} days unless stability is back above the line.",
                Fmt.Percent(_campaign.Defines.CoupStabilityThreshold), _campaign.Defines.CoupPlotDays),
            coup switch { "plot" => "state.critical", "high" => "state.warning", _ => "text.bright" });
    }

    private void DescribePoliticalAffinity(Nation nation)
    {
        if (nation == _campaign.Player) return;
        bool close = PoliticsCore.Affinity(_campaign, _campaign.Player.Id, nation.Id) >= 0f;
        DetailRow("Politics", close ? Tr("close to ours") : Tr("unlike ours"),
            Tr("How alike two governments are moves what they make of each other, every week, " +
               "whether or not anything has ever happened between them."),
            close ? "state.positive" : "state.negative");
    }

    private void DescribePromises(Nation nation)
    {
        if (nation.Promises.Count == 0) return;
        DetailHeading("PROMISES");
        foreach (var active in nation.Promises.OrderBy(promise => promise.DueDay))
        {
            if (PromiseCatalog.Find(active.Id) is not { } definition) continue;
            var daysLeft = Math.Max(0, active.DueDay - _campaign.ElapsedDays);
            DetailRow("Promise", Simulation.Loc.Format("{0} · {1}", Tr(definition.Name),
                    Simulation.Loc.Format("Days left: {0}", daysLeft)),
                Tr("A promise made in public. Keeping it earns trust; missing the deadline costs more than never promising. The result is measured the same way every other condition in the game is."),
                daysLeft <= 0 ? "state.warning" : "text.bright");
        }
    }

    private void DescribeNationalMood(Nation nation)
    {
        DetailHeading("SOCIETY");
        DetailRow("Standard of living", Fmt.Percent(nation.StandardOfLiving));
        DetailRow("Literacy", Fmt.Percent(nation.Literacy));
        DetailRow("Stability", Fmt.Percent(nation.Stability),
            "Below a third, radicalism starts to bite.",
            nation.Stability < 0.34f ? "state.negative" : nation.Stability < 0.55f ? "state.warning" : "state.positive");
        var seasonThere = Simulation.WaterConditions.SeasonCaption(_campaign, nation.CapitalLatitude);
        if (seasonThere.Length > 0)
            DetailRow("Season", seasonThere,
                "The season follows the calendar and this capital's latitude. Winter slows roads away from the equator.");
        var mood = Simulation.PoliticalCohorts.StrainCaption(_campaign, nation);
        if (mood.Length > 0)
            DetailRow("Public mood", mood,
                "Political opinion, read from the regions. A liked country is allowed to say so.",
                mood == "Liked enough to argue in the open." ? "state.positive" : "state.warning");
        DescribeRegionalTensions(nation);
    }

    private void DescribeRegionalTensions(Nation nation)
    {
        var loud = Simulation.PoliticalCohorts.Loudest(_campaign, nation);
        if (loud is not null && (loud.Cause.Length > 0 || loud.Heat >= 0.35f))
            DetailRow("Loudest region", loud.Name.Length > 0 ? loud.Name : "—",
                loud.Cause.Length > 0
                    ? loud.Cause
                    : "The region whose politics have left the government furthest. The unrest map uses the same heat.",
                loud.Heat >= 0.55f ? "state.critical" : loud.Heat >= 0.35f ? "state.warning" : "text.bright");
        var worn = Simulation.MovementRules.WornWelcome(_campaign, nation);
        if (worn is not null)
            DetailRow("Headquarters here", worn.DisplayName,
                Simulation.MovementRules.Patience(_campaign, worn),
                worn.Movement.Heat >= _campaign.Defines.MovementExpelHeat * 0.75f ? "state.negative" : "state.warning");
    }

    private void DescribePopulation(Nation nation)
    {
        var (birthRate, deathRate, _, vitalStatus) = Simulation.HouseholdEconomy.NationalVitalSummary(_campaign, nation);
        DetailRow("Demographic balance",
            Simulation.Loc.Format("{0} ({1:+0.00%;-0.00%;0.00%}/yr)", Tr(vitalStatus), birthRate - deathRate),
            Simulation.DemographicCycle.Explain(_campaign, nation),
            deathRate > birthRate ? "state.warning" : birthRate - deathRate >= 0.012f ? "state.positive" : "text.bright",
            () =>
            {
                var b = new Simulation.Breakdown();
                Simulation.HouseholdEconomy.NationalVitalSummary(_campaign, nation, b);
                return b;
            });
        DetailRow("Age structure",
            Simulation.Loc.Format("{0} young · {1} work · {2} old",
                Fmt.Percent(nation.YoungShare), Fmt.Percent(nation.WorkingShare), Fmt.Percent(nation.OldShare)),
            Simulation.DemographicCycle.Explain(_campaign, nation),
            nation.OldShare >= _campaign.Defines.DemographyReferenceOldShare + 0.04f ? "state.warning" : "text.bright",
            () => Simulation.HouseholdEconomy.ExplainNationPopulation(_campaign, nation));
    }

    private void DescribeMigration(Nation nation)
    {
        if (nation.WeeklyNetMigration == 0 && nation.CumulativeNetMigration == 0 &&
            MathF.Abs(nation.BrainDrainRate) < 0.01f) return;
        var destNation = _campaign.NationById(nation.BrainDrainDestinationId);
        var srcNation = _campaign.NationById(nation.BrainGainSourceId);
        var migrationTip = destNation is not null
            ? Simulation.Loc.Format("Weekly migration {0} (cumulative {1}). Skilled specialists are moving primarily to {2}.",
                Fmt.PeopleDelta(nation.WeeklyNetMigration), Fmt.PeopleDelta(nation.CumulativeNetMigration), destNation.DisplayName)
            : srcNation is not null
                ? Simulation.Loc.Format("Weekly migration {0} (cumulative {1}). Skilled specialists are arriving primarily from {2}.",
                    Fmt.PeopleDelta(nation.WeeklyNetMigration), Fmt.PeopleDelta(nation.CumulativeNetMigration), srcNation.DisplayName)
                : Simulation.Loc.Format("Weekly migration {0} (cumulative {1}).",
                    Fmt.PeopleDelta(nation.WeeklyNetMigration), Fmt.PeopleDelta(nation.CumulativeNetMigration));
        DetailRow("Net migration", Fmt.PeopleDelta(nation.WeeklyNetMigration), migrationTip,
            nation.WeeklyNetMigration < 0 ? "state.warning" : nation.WeeklyNetMigration > 0 ? "state.positive" : "text.bright");
        DescribeSkilledMigration(nation);
    }

    private void DescribeSkilledMigration(Nation nation)
    {
        DetailRow("Brain drain",
            nation.BrainDrainRate < -0.005f
                ? Simulation.Loc.Format("−{0}", Fmt.Percent(MathF.Abs(nation.BrainDrainRate)))
                : nation.BrainDrainRate > 0.005f
                    ? Simulation.Loc.Format("+{0}", Fmt.Percent(nation.BrainDrainRate))
                    : Tr("balanced"),
            Tr("Human-capital flow: war, low stability and weak living standards push educated specialists abroad; universities, research laboratories and high living standards retain and attract them."),
            nation.BrainDrainRate < -0.15f ? "state.negative" : nation.BrainDrainRate < -0.04f ? "state.warning" : nation.BrainDrainRate > 0.04f ? "state.positive" : "text.bright",
            () =>
            {
                var b = new Simulation.Breakdown();
                var rep = _campaign.StatesOf(nation).OrderByDescending(s => s.BrainDrainPressure).FirstOrDefault();
                if (rep is not null)
                    Simulation.BrainDrain.CalculatePressure(_campaign, nation, rep, Simulation.AiFiscalPolicy.AtWar(_campaign, nation), b);
                return b;
            });
    }
}
