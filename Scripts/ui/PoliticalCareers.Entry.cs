using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // At local session creation only, after the picker has applied its switches.
    // Boot previews, workshop drafts, saves, remote peers and the simulation harness
    // must not acquire a new register merely because somebody opens a dossier.
    internal void StartLocalPoliticalCareers(bool observing)
    {
        var c = _campaign;
        if (c is null || _networkConnected || _networkGameStarted || c.IsHotseat ||
            c.ScenarioId is not ("1986" or "2024") || c.Date.Year < 1986 ||
            !c.FeatureEnabled("politics") || PoliticalCareers.Enabled(c)) return;
        if (!observing)
        {
            if (_pickerHotseatMode || c.ObserverMode || c.Player is not { IsHuman: true } owner) return;
            new StartPoliticalCareersCommand { IssuerId = owner.Id }.Apply(c);
            return;
        }

        // A newly created spectator world still has political history. There is
        // no human issuer and no transfer of authority, even temporarily.
        if (!c.ObserverMode || c.HumanSeats.Count != 0) return;
        foreach (var country in c.Nations)
        {
            if (country.Population <= 0 || country.Movement is not null || c.IsRetired(country) ||
                c.Fallen.Contains(country.Id)) continue;
            PoliticalCareers.Begin(c, country);
            break;
        }
    }

    private (string Head, string Cabinet, string Government, string CabinetTitle, int Year, int ReviewDay, bool CanInspect, bool Estates) _snapshotKey;
    private System.Action<EstateCouncil, float, float> _refreshEstates;

    // Offices and party standings already in the world remain useful in older
    // saves and before a foreign country's first political review. Never invent
    // a history of past votes, terms or trust for them.
    private void ShowCurrentLeadership(Campaign c, Nation n, bool observer, bool samePage)
    {
        bool canInspect = observer || c.Player?.Id == n.Id || CampaignIntel.PlayerCanInspect(c, n.Id);
        var key = (n.HeadOfStateName, n.HeadOfGovernmentName, n.Government,
            n.Movement is null && n.Population > 0 && Rulers.HasDualExecutive(n)
                ? Rulers.HeadOfGovernment(c, n).Title : "", c.Date.Year,
            n.Parties?.LastReviewDay ?? -1, canInspect, EstateCouncil.Active(c));
        if (samePage && _snapshotKey == key && n.Movement is null && n.Population > 0)
        {
            if (_refreshEstates is not null)
                _refreshEstates(EstateCouncil.Read(n), n.Stability, StabilityCore.Preview(c, n));
            return;
        }
        _refreshEstates = null;
        _snapshotKey = key;
        if (samePage) ClearChildren(_careersDetails);
        if (n.Movement is not null || n.Population <= 0)
        {
            var movement = CareersCard(_careersDetails);
            CareersText(movement, n.DisplayName, "text.bright", 21);
            CareersText(movement, Loc.Get(Movements.DefinitionOf(n)?.Description ?? ""));
            return;
        }

        var state = Rulers.HeadOfState(c, n);
        AddOffice(state, "CareersCurrentRuler");
        if (Rulers.HasDualExecutive(n))
        {
            var cabinet = Rulers.HeadOfGovernment(c, n);
            if (cabinet.Name != state.Name) AddOffice(cabinet, "CareersCurrentExecutive");
        }
        if (EstateCouncil.Active(c))
        {
            var council = EstateCouncil.Read(n);
            var estates = CareersCard(_careersDetails);
            estates.Name = "EstateSupport";
            var title = CareersText(estates, "", "text.accent", 18);
            var interests = new HBoxContainer();
            interests.AddThemeConstantOverride("separation", 20);
            estates.AddChild(interests);
            var land = CareerMetric(interests, Loc.Get("court.land"));
            var clergy = CareerMetric(interests, Loc.Get("court.clergy"));
            var towns = CareerMetric(interests, Loc.Get("court.towns"));
            CareersText(estates, Loc.Get("court.help")).AutowrapMode = TextServer.AutowrapMode.WordSmart;
            var outlook = CareersCard(_careersDetails);
            CareersText(outlook, Loc.Get("Domestic outlook"), "text.accent", 17);
            var pair = new HBoxContainer();
            pair.AddThemeConstantOverride("separation", 20);
            outlook.AddChild(pair);
            var current = CareerMetric(pair, Loc.Get("Current stability"));
            var target = CareerMetric(pair, Loc.Get("Under current conditions"));
            _refreshEstates = (support, now, expected) =>
            {
                title.Text = Loc.Get("court.consent") + "    " + Fmt.Percent(support.Majority);
                land(support.Landholders);
                clergy(support.Clergy);
                towns(support.Towns);
                current(now);
                target(expected);
            };
            _refreshEstates(council, n.Stability, StabilityCore.Preview(c, n));
            if (!observer && c.Player?.Id == n.Id && n.IsHuman)
            {
                var links = new HBoxContainer();
                links.AddThemeConstantOverride("separation", 10);
                outlook.AddChild(links);
                CareersButton(links, "CourtBudget", "Budget", () => OpenEconomyTab("Budget"));
                if (c.FeatureEnabled("domestic_crises") && c.FeatureEnabled("laws"))
                    CareersButton(links, "CourtCrises", "Crises", () =>
                    {
                        OpenScreen("Laws");
                        SelectPolicyTab("Crises");
                    });
            }
            return;
        }
        if (c.Date.Year < 1986 || c.ScenarioId is "1619" or "1854" ||
            !PartyPolitics.CareersAvailable(c) || n.Parties is not { Initialized: true }) return;

        foreach (var party in PartyPolitics.PartiesOf(n))
        {
            if (!canInspect && party.Status != PartyStatus.Legal) continue;
            var group = CareersCard(_careersDetails);
            CareersText(group, Loc.Get(party.NameKey), "text.bright", 17);
            CareersText(group, CareerPartyStanding(c, n, party, "", PartyPolitics.ElectsParties(c, n)));
            CareersText(group, Loc.Get("careers.support") + " " + Fmt.Percent(party.Support) +
                "   ·   " + Loc.Get("careers.cohesion") + " " + Fmt.Percent(party.Cohesion), "text.accent");
        }

        void AddOffice(LeaderProfile holder, string id)
        {
            var card = CareersCard(_careersDetails, "text.accent");
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 14);
            card.AddChild(row);
            var identity = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            row.AddChild(identity);
            CareersText(identity, Loc.Get(holder.Title), "text.accent", 16);
            CareersText(identity, holder.DisplayName, "text.bright", 23).Name = id;
            CareersText(identity, Loc.Format("careers.age", holder.Age) + "   ·   " + Loc.Get(holder.TraitName));
            if (ShellOrchestrator.HasRealLeaderPortrait(holder))
                row.AddChild(BuildLeaderPortraitBadge(holder, n.Color, 84, 104));
        }
    }
}
