using System;

namespace DealOrForce.Simulation;

public static partial class RegionalPolitics
{
    private static bool Current(Campaign c, Nation n, RegionalDesk d, ScenarioState s) =>
        d?.Current is { } a && Live(s, n) && s.MapIndex == a.Region &&
        d.Regions.TryGetValue(a.Region, out var m) && m.StateId == s.Id &&
        PoliticalCareers.Incumbent(c, n) == a.Leader && PartyPolitics.RulingOf(n)?.Id == a.Ruling &&
        (a.Partner == "" || Find(n, a.Partner)?.Role == PartyRole.Partner);

    private static float Price(Campaign c, Nation n, ScenarioState s) =>
        MathF.Max(.00001f, MathF.Max(0, n.Gdp) * Math.Clamp(s.Population / (float)Math.Max(1L, n.Population), 0f, 1f)
            * Math.Clamp(c.Defines.RegionalReliefShare, 0f, .05f));

    private static int DealDays(Campaign c) => Math.Clamp(c.Defines.RegionalAgreementDays, 28, 730);
    private static float Points(Campaign c) => Math.Clamp(c.Defines.RegionalPactPoints, 0f, 1000f);

    private static string Refusal(Campaign c, Nation n, RegionalDesk d, ScenarioState s, string action)
    {
        if (!Enabled(c) || !Current(c, n, d, s) || d.Current.Agreed || c.ElapsedDays >= d.Current.Deadline)
            return "stale";
        return action switch
        {
            "relief" => float.IsFinite(n.Treasury) && n.Treasury >= Price(c, n, s) ? "" : "money",
            "deal" => float.IsFinite(n.PoliticalPoints) && n.PoliticalPoints >= Points(c) ? "" : "points",
            "reject" => "",
            _ => "stale"
        };
    }

    public static bool HasPendingAnswer(Campaign c, Nation n)
    {
        var desk = Desk(c, n);
        return desk?.Current is { Agreed: false } a && Enabled(c) && c.ElapsedDays < a.Deadline &&
            Current(c, n, desk, c.StateByMapIndex(a.Region));
    }

    internal static void Answer(Campaign c, Nation n, int region, int openDay, string action)
    {
        var d = Desk(c, n);
        if (d?.Current is not { } a || a.Region != region || openDay != a.OpenDay || n.Movement is not null || c.IsRetired(n)) return;
        var state = c.StateByMapIndex(region);
        if (Refusal(c, n, d, state, action) != "") return;
        switch (action)
        {
            case "relief":
                var before = n.Treasury;
                n.Treasury -= Price(c, n, state);
                MoneyLedger.Book(n, MoneyFlow.EventsAndDecisions, n.Treasury - before);
                state.Radicalism = M.Clamp01(state.Radicalism - .035f);
                Close(c, n, d, "funded");
                break;
            case "deal":
                n.PoliticalPoints -= Points(c);
                a.Agreed = true;
                a.Deadline = c.ElapsedDays + DealDays(c);
                d.Deals++;
                RememberDecision(c, n, a.Leader, "agreement", state.Name);
                c.MarkStrategicChange();
                break;
            case "reject":
                Close(c, n, d, "rejected");
                break;
        }
    }

    private static void Consider(Campaign c, Nation n, RegionalDesk d, ScenarioState s)
    {
        var a = d.Current;
        // A delegated cabinet cannot spend an undelegated treasury or promise
        // new construction on the player's behalf without the works portfolio.
        bool budget = Delegation.RunByAi(n, Delegation.Budget);
        var fiscal = AiFiscalPolicy.Assess(c, n, c.Defines.AiTreasuryFloor);
        bool works = Delegation.RunByAi(n, Delegation.Construction) && c.FeatureEnabled("construction");
        bool canFund = budget && Price(c, n, s) <= fiscal.DiscretionaryCash * .20f;
        bool canAgree = works && n.PoliticalPoints >= Points(c);
        // Wait for a budget cycle before refusing. Only sign when the
        // existing trend or a specific, timely site can cover the gap.
        bool feasible = canAgree && (Jobs(s) >= a.Target ||
            Jobs(s) >= a.Low + (a.Target - a.Low) * .75f ||
            ProjectCanCloseGap(c, n, s, a.Target));
        if (!canFund && !feasible && c.ElapsedDays + 14 < a.Deadline) return;
        var choice = feasible ? "deal" : canFund ? "relief" : "reject";
        new RegionalResponseCommand { IssuerId = n.Id, StateMapIndex = a.Region, OpenDay = a.OpenDay, Choice = choice }.Apply(c);
    }

    private static bool ProjectCanCloseGap(Campaign c, Nation n, ScenarioState s, float target)
    {
        var labour = HouseholdEconomy.Labour(s);
        if (labour <= 0) return false;
        float gain = (target - Jobs(s)) * labour;
        float JobsAdded(BuildingKind kind) =>
            EconomyValueAdded.AdaptiveStaffingJobs(c, n, s, BuildingCatalog.Get(kind).Jobs) *
            (1 - M.Clamp01(s.WarDamage) * .5f);

        int sites = 0;
        foreach (var project in c.Construction)
        {
            if (project.NationId != n.Id) continue;
            sites++;
            if (project.StateMapIndex == s.MapIndex && ConstructionCost.ExpectedDays(c, n, project.Building) <= DealDays(c))
                gain -= JobsAdded(project.Building) * project.Size;
        }
        if (gain <= 0) return true;
        const BuildingKind kind = BuildingKind.CivilianIndustry;
        if (sites >= ConstructionCost.Limit(c, n, c.Defines.AiMaxConcurrentProjects) ||
            n.EmployedShare < c.Defines.AiBuildLabourFloor || JobsAdded(kind) * CivilianSites.OrderSize(c, n, s, kind) < gain ||
            ConstructionCost.ExpectedDays(c, n, kind) + 30 > DealDays(c) || AiFiscalPolicy.AtWar(c, n)) return false;
        var fiscal = AiFiscalPolicy.Assess(c, n, c.Defines.AiBuildTreasuryFloor);
        return fiscal.CanSpend && AiFiscalPolicy.CanStartProject(c, n, kind, fiscal);
    }

    private static void Close(Campaign c, Nation n, RegionalDesk desk, string result)
    {
        if (desk.Current is not { } a) return;
        desk.Current = null;
        desk.NextAppeal = c.ElapsedDays + Math.Clamp(c.Defines.RegionalAppealPause, 28, 730);
        if (!desk.Regions.TryGetValue(a.Region, out var m)) return;
        m.Walkout = false;
        m.LastOutcome = result;
        m.LastOutcomeYear = c.Date.Year;
        m.LastParty = Find(n, a.Ruling)?.NameKey ?? "";
        if (result == "interrupted") { c.MarkStrategicChange(); return; }
        var region = c.StateByMapIndex(a.Region);
        bool failed = result is "rejected" or "expired" or "broken";
        if (result == "kept") desk.Kept++;
        else if (result == "funded") desk.Relief++;
        else if (result == "broken") desk.Broken++;
        else desk.Rejected++;
        m.Remember(a.Ruling, result switch { "kept" => .28f, "funded" => .14f, "broken" => -.32f, _ => -.18f });
        if (failed) region.Radicalism = M.Clamp01(region.Radicalism + (a.Severe ? .035f : .015f));
        RememberDecision(c, n, a.Leader, result, region.Name);
        if (Find(n, a.Partner) is { Role: PartyRole.Partner } partner)
        {
            if (failed && a.Severe && PartyPolitics.RegionalWalkout(c, n, partner))
            {
                desk.Walkouts++;
                m.Walkout = true;
            }
            else partner.Cohesion = M.Clamp01(partner.Cohesion + (failed ? -.04f : .025f));
        }
        c.MarkStrategicChange();
    }

    internal static bool NeedsSite(Campaign c, Nation n, ScenarioState s)
    {
        if (Desk(c, n)?.Current is not { Agreed: true } a || !Current(c, n, Desk(c, n), s) ||
            Jobs(s) >= a.Target || ConstructionCost.ExpectedDays(c, n, BuildingKind.CivilianIndustry) > a.Deadline - c.ElapsedDays)
            return false;
        foreach (var project in c.Construction)
            if (project.NationId == n.Id && project.StateMapIndex == s.MapIndex) return false;
        return true;
    }

    internal static int JobsRegion(Campaign c, Nation n) =>
        Desk(c, n)?.Current is { Agreed: true } a && Enabled(c) && a.Deadline >= c.ElapsedDays ? a.Region : -1;

    internal static float VoteFactor(Campaign c, Nation n, string partyId)
    {
        if (!Enabled(c) || Desk(c, n) is not { } desk || string.IsNullOrEmpty(partyId)) return 1f;
        double people = 0, weighted = 0;
        foreach (var state in c.StatesOf(n))
        {
            if (state.Population <= 0) continue;
            people += state.Population;
            if (!desk.Regions.TryGetValue(state.MapIndex, out var m) || m.StateId != state.Id) continue;
            var rating = m.Party == partyId ? m.Memory : m.PreviousParty == partyId ? m.PreviousMemory : 0f;
            weighted += state.Population * (double)rating;
        }
        return people <= 0 ? 1f : 1f + (float)(weighted / people) * Math.Clamp(c.Defines.RegionalElectoralWeight, 0, .35f);
    }

    private static void RememberDecision(Campaign c, Nation n, int personId, string outcome, string region) =>
        PoliticalCareers.RecordRegionalDecision(c, n, personId, outcome, region);
}

public static partial class PartyPolitics
{
    internal static bool RegionalWalkout(Campaign c, Nation n, Party partner)
    {
        if (partner?.Role != PartyRole.Partner || !ElectsParties(c, n) || !ElectionsGovern(c, n)) return false;
        LeaveGovernment(c, partner);
        partner.LeftGovernmentDay = c.ElapsedDays;
        Events[(int)PartyEvent.PartnerLeft]++;
        c.Chronicle.Record(c, PartnerLeftKind, n.Id, -1, partner.NameKey, "regional.case.agreement");
        var plan = CurrentPlan();
        PartyScratch(plan.Count, plan.Values.Length, plan.Governments.Length);
        var form = FormAt(plan, n);
        Maintain(c, n, n.Parties, plan, form);
        Tally(c, n, n.Parties, plan, form);
        return true;
    }
}
