using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed class AdoptedLaw
{
    public string Id = "";
    public string TargetTag = "";
    public int Region;
    public int AdoptedDay;
}

public sealed class PoliticalAgenda
{
    public string Id = "";
    public int DurationDays;
    public string Goal = "";
    public float GoalValue;
    public int ElapsedDays;
    public int SatisfiedDays;
    public bool Completed;
    public bool Succeeded;
}

public sealed partial class Nation
{
    public bool LawsActive = true;
    public bool AgendasActive = true;
    public Dictionary<string, AdoptedLaw> Laws = new(StringComparer.Ordinal);
    public Dictionary<string, int> PolicyReadyOnDay = new(StringComparer.Ordinal);
    public PoliticalAgenda Agenda;
    public int LastPolicyReviewDay = -1;
}

public static class PoliticalPolicies
{
    private static float WeeklyModifier(PoliticalPolicy policy, string id) =>
        policy.Modifiers.TryGetValue(id, out var value) ? value / 7f : 0f;

    public static string Slot(PoliticalPolicy p, string targetTag = "", int region = 0) =>
        p.Scope == "foreign" ? p.SlotKey + ":" + targetTag :
        p.Scope == "region" ? p.SlotKey + ":" + region : p.SlotKey;

    public static PoliticalPolicy Effective(Nation n, PoliticalPolicy p, string target = "", int region = 0) =>
        n.Laws.TryGetValue(Slot(p, target, region), out var law) ? PoliticalPolicyCatalog.Find(law.Id) :
            PoliticalPolicyCatalog.Baseline(p);

    public static IEnumerable<(string Source, IReadOnlyDictionary<string, float> Modifiers)> Sources(Nation n)
    {
        if (n.LawsActive)
            foreach (var category in PoliticalPolicyCatalog.NationalCategories)
                if (Effective(n, category) is { } law && law.Modifiers.Count > 0)
                    yield return (law.Name, law.Modifiers);
        if (n.AgendasActive && n.Agenda is { Completed: false } agenda &&
            PoliticalPolicyCatalog.Find(agenda.Id, true) is { } definition)
            yield return (definition.Name, definition.Modifiers);
    }

    /// <summary>
    /// The nationalities law a government nobody plays moves to, or null to keep the one it has:
    /// fascism settles; the liberal and social-democratic families give up settling and forcing
    /// for civic integration; everybody else keeps what history or an earlier government left.
    /// </summary>
    private static PoliticalPolicy NationalitiesFor(Nation n)
    {
        var current = PoliticalPolicyCatalog.Find("nationalities_integration") is { } any ? Effective(n, any)?.Id ?? "" : "";
        var wanted = n.Ideology switch
        {
            "fascism" => "nationalities_settlement",
            "liberalism" or "social_democracy" or "libertarianism"
                when current is "nationalities_settlement" or "nationalities_assimilation" => "nationalities_integration",
            _ => null
        };
        return wanted is null ? null : PoliticalPolicyCatalog.Find(wanted);
    }

    private static bool OwnsRegion(Campaign c, Nation n, int region)
    {
        var states = c.StatesOf(n);
        for (var i = 0; i < states.Length; i++)
            if (states[i].MapIndex == region) return true;
        return false;
    }

    private static bool InLiveWar(Campaign c, int nationId)
    {
        var wars = Warfare.LiveWars(c);
        for (var i = 0; i < wars.Count; i++)
            if (!wars[i].Ended && wars[i].Involves(nationId)) return true;
        return false;
    }

    private static bool IsInWarCached(Campaign c, int nationId, ref bool checkedFlag, ref bool cachedValue)
    {
        if (!checkedFlag)
        {
            checkedFlag = true;
            cachedValue = InLiveWar(c, nationId);
        }
        return cachedValue;
    }

    public static bool CanAdopt(Campaign c, Nation n, PoliticalPolicy p, string target, int region, bool agenda, out string reason)
    {
        if (!agenda && ForeignSway.LawUnavailable(c, p?.Id))
        {
            reason = Loc.Get("sway.law.off");
            return false;
        }
        if (!agenda && c is not null && n is not null && p is not null &&
            !Availability.Allowed(c, n, Availability.Laws, p.Id))
        {
            var eraReason = Availability.Refusal(c, n, Availability.Laws, p.Id);
            reason = eraReason.Length > 0 ? eraReason : Loc.Get("Not available in this era.");
            return false;
        }
        var hasNation = n is not null;
        var hasPolicy = p is not null;
        var featureEnabled = c is not null && hasPolicy && c.FeatureEnabled(agenda ? "political_agendas" : "laws");
        var scopeCode = !hasPolicy ? 0 : p.Scope == "region" ? 1 : p.Scope == "foreign" ? 2 : 0;
        var ownsRegion = scopeCode == 1 && hasNation && c is not null && OwnsRegion(c, n, region);
        var validForeignTarget = scopeCode == 2 && hasNation && c is not null &&
            c.NationByTag(target) is { } other && other.Id != n.Id && !c.Fallen.Contains(other.Id);
        var atWar = hasNation && c is not null && hasPolicy && p.RequiresWar && InLiveWar(c, n.Id);
        var slot = hasPolicy ? Slot(p, target, region) : "";
        var alreadyEnacted = !agenda && hasNation && hasPolicy && Effective(n, p, target, region)?.Id == p.Id;
        var hasSlotKey = hasNation && hasPolicy && n.Laws.ContainsKey(slot);
        var readyOnDay = hasNation && hasPolicy ? n.PolicyReadyOnDay.GetValueOrDefault(agenda ? "agenda" : slot) : 0;

        var code = DealOrForce.Rules.PoliticalPolicyRules.EvaluateAdoption(
            hasNation,
            hasPolicy,
            featureEnabled,
            agenda,
            hasNation && n.Agenda is { Completed: false },
            scopeCode,
            ownsRegion,
            validForeignTarget,
            hasPolicy && p.RequiresWar,
            atWar,
            alreadyEnacted,
            hasNation ? n.Laws.Count : 0,
            hasSlotKey,
            readyOnDay,
            c?.ElapsedDays ?? 0,
            hasNation ? n.Treasury : 0f,
            hasNation ? n.Gdp : 0f,
            hasPolicy ? p.CostShare : 0f);

        reason = code switch
        {
            DealOrForce.Rules.PolicyAdoptRefusal.Allowed => "",
            DealOrForce.Rules.PolicyAdoptRefusal.MechanicUnavailable => "Mechanic unavailable",
            DealOrForce.Rules.PolicyAdoptRefusal.AgendaInProgress => "An agenda is already in progress",
            DealOrForce.Rules.PolicyAdoptRefusal.InvalidRegion => "Choose a region you govern",
            DealOrForce.Rules.PolicyAdoptRefusal.InvalidForeignTarget => "Choose an existing foreign country or movement",
            DealOrForce.Rules.PolicyAdoptRefusal.RequiresActiveWar => "Requires an active war",
            DealOrForce.Rules.PolicyAdoptRefusal.AlreadyEnacted => "Already enacted",
            DealOrForce.Rules.PolicyAdoptRefusal.TooManyTargetedLaws => "Too many targeted laws",
            DealOrForce.Rules.PolicyAdoptRefusal.CoolingOff => "Reform cooling-off period",
            DealOrForce.Rules.PolicyAdoptRefusal.InsufficientTreasury => "Insufficient treasury for reform",
            _ => "Mechanic unavailable"
        };
        return reason.Length == 0;
    }

    public static bool Adopt(Campaign c, Nation n, PoliticalPolicy p, string target = "", int region = 0, bool agenda = false) =>
        Adopt(c, n, p, target, region, agenda, out _);

    public static bool Adopt(Campaign c, Nation n, PoliticalPolicy p, string target, int region, bool agenda, out string reason)
    {
        if (!CanAdopt(c, n, p, target, region, agenda, out reason)) return false;
        { var ledgerBefore = n.Treasury; n.Treasury -= MathF.Max(0, n.Gdp * p.CostShare); MoneyLedger.Book(n, MoneyFlow.EventsAndDecisions, n.Treasury - ledgerBefore); }
        n.PolicyReadyOnDay[agenda ? "agenda" : Slot(p, target, region)] = c.ElapsedDays + p.CooldownDays;
        if (agenda) n.Agenda = new PoliticalAgenda { Id = p.Id, DurationDays = p.DurationDays, Goal = p.Goal, GoalValue = p.GoalValue };
        else n.Laws[Slot(p, target, region)] = new AdoptedLaw { Id = p.Id, TargetTag = target, Region = region, AdoptedDay = c.ElapsedDays };
        NationalModifiers.Invalidate(n);
        c.Chronicle.Record(c, agenda ? "agenda_announced" : "law_enacted", n.Id, c.NationByTag(target)?.Id ?? -1, p.Name);
        ParliamentaryPolitics.OnLawAdopted(c, n, p);
        c.MarkStrategicChange(); return true;
    }

    public static float ForeignTrust(Campaign c, Nation n, Nation target)
    {
        if (n.Laws.Count == 0 || !c.FeatureEnabled("laws")) return 0;
        var sum = 0f;
        foreach (var law in n.Laws.Values)
            if (law.TargetTag == target.Tag && PoliticalPolicyCatalog.Find(law.Id) is { Scope: "foreign" } d) sum += d.ForeignTrust;
        return Math.Clamp(sum, -.3f, .3f);
    }

    public static bool GoalMet(Campaign c, Nation n, PoliticalAgenda a)
    {
        var kind = DealOrForce.Rules.PoliticalPolicyRules.GoalKind(a.Goal);
        // Only peace goals inspect wars, preserving the old short-circuit cost.
        var atWar = kind == 3 && InLiveWar(c, n.Id);
        return DealOrForce.Rules.PoliticalPolicyRules.GoalMet(kind,a.GoalValue,n.StandardOfLiving,
            n.PublicDebt,n.Gdp,(int)n.DebtCondition,atWar,n.Stability,(int)DebtCondition.Default);
    }

    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    internal static IEnumerable<int> TickStages(Campaign c)
    {
        var coursesEnumerator = NationalCourses.TickStages(c).GetEnumerator();
        try
        {
            while (true)
            {
                bool moved;
                using (SimProfiler.Measure("  mod:policies"))
                    moved = coursesEnumerator.MoveNext();
                if (!moved) break;
                yield return 0;
            }
        }
        finally
        {
            coursesEnumerator.Dispose();
        }
        var lawsEnabled = c.FeatureEnabled("laws");
        var agendasEnabled = c.FeatureEnabled("political_agendas");
        var reformDay = c.ElapsedDays > 0 && c.ElapsedDays % 90 == 0;
        var nations = c.Nations;
        // A country at a time, with the frame budget asked after each one: on a reform day every
        // government nobody plays adopts a law and perhaps an agenda, and sixty-four of those were
        // one indivisible 25 ms piece. Same countries, same order, same review - only where a
        // frame may end has changed, which is nothing the world can see.
        var ni = 0;
        while (ni < nations.Count)
        {
            var overdue = false;
            using (SimProfiler.Measure("  mod:policies"))
            {
                var end = Math.Min(nations.Count, ni + 64);
                while (ni < end)
                {
                    ReviewNation(c, nations[ni++], lawsEnabled, agendasEnabled, reformDay);
                    if (ni < nations.Count && Campaign.StageOverdue()) { overdue = true; break; }
                }
            }
            if (overdue) yield return 0;
        }
    }

    private static void ReviewNation(Campaign c, Nation n, bool lawsEnabled, bool agendasEnabled, bool reformDay)
    {
        // A retired country (LongCampaign) reviews no policy.
        if (c.IsRetired(n)) return;
        n.LawsActive = lawsEnabled; n.AgendasActive = agendasEnabled;
        if (n.LastPolicyReviewDay == c.ElapsedDays) return;
        n.LastPolicyReviewDay = c.ElapsedDays;
        if (reformDay && Delegation.ComputerRuns(n, Delegation.Cabinet) && !c.Fallen.Contains(n.Id))
        {
            var warChecked = false;
            var inWar = false;
            var desired = n.DebtCondition >= DebtCondition.Stressed ? "fiscal_discipline" :
                n.Stability < .42f ? "security_civic_ombudsman" :
                n.Stability < .50f ? "security_community" :
                n.Ideology == "liberalism" ? "rights_association" :
                n.Ideology == "social_democracy" ? "labour_corporatist" :
                n.Ideology == "communism" ? "industry_champions" :
                n.Ideology == "fascism" ? (IsInWarCached(c, n.Id, ref warChecked, ref inWar) ? "service_total_levy" : "service_reserve") :
                "education_technical";
            var desiredPolicy = PoliticalPolicyCatalog.Find(desired);
            if (desiredPolicy is not null && !Availability.Allowed(c, n, Availability.Laws, desiredPolicy.Id))
            {
                // Fall back to era-appropriate policies in early starts (e.g. 1619 / 1854).
                var fallback = IsInWarCached(c, n.Id, ref warChecked, ref inWar)
                    ? (PoliticalPolicyCatalog.Find("service_estate_levy") ?? PoliticalPolicyCatalog.Find("service_mass"))
                    : n.Stability < .50f
                        ? (PoliticalPolicyCatalog.Find("administration_chancery") ?? PoliticalPolicyCatalog.Find("security_community"))
                        : PoliticalPolicyCatalog.Find("education_classical");
                if (fallback is not null && Availability.Allowed(c, n, Availability.Laws, fallback.Id))
                    desiredPolicy = fallback;
            }
            if (n.LawsActive && desiredPolicy is not null &&
                !string.Equals(Effective(n, desiredPolicy)?.Id, desiredPolicy.Id, StringComparison.Ordinal))
                Adopt(c, n, desiredPolicy);
            if (ForeignSway.RecommendedLaw(c, n) is { } response && Effective(n, response)?.Id != response.Id)
                Adopt(c, n, response);
            // What a state does about its minorities changes with what it believes, and
            // only then: a fascist state settles, a liberal one stops settling and forcing.
            if (n.LawsActive && NationalitiesFor(n) is { } nationalities &&
                !string.Equals(Effective(n, nationalities).Id, nationalities.Id, StringComparison.Ordinal))
                Adopt(c, n, nationalities);
            if (n.AgendasActive && n.Agenda is not { Completed: false } &&
                n.PolicyReadyOnDay.GetValueOrDefault("agenda") <= c.ElapsedDays &&
                (n.DebtCondition >= DebtCondition.Stressed || n.Stability >= .56f || n.StandardOfLiving >= .61f))
            {
                var promise = n.DebtCondition >= DebtCondition.Stressed ? "fiscal_recovery" :
                    n.Stability >= .62f && !IsInWarCached(c, n.Id, ref warChecked, ref inWar) ? "peace_dividend" :
                    n.StandardOfLiving >= .61f ? "social_compact" : "national_reconciliation";
                Adopt(c, n, PoliticalPolicyCatalog.Find(promise, true), agenda: true);
            }
        }
        if (n.LawsActive && n.Laws.Count > 0)
            foreach (var law in n.Laws.Values)
            {
                if (PoliticalPolicyCatalog.Find(law.Id) is not { Scope: "region" } p) continue;
                var region = c.StateByMapIndex(law.Region);
                if (region is null || region.NationMapIndex != n.MapIndex) continue; // no effects in lost/foreign territory
                region.Radicalism = M.Clamp01(region.Radicalism + WeeklyModifier(p, "radicalism_weekly"));
                region.StandardOfLiving = M.Clamp01(region.StandardOfLiving + WeeklyModifier(p, "living_weekly"));
                region.Stability = M.Clamp01(region.Stability + WeeklyModifier(p, "stability_weekly"));
            }
        if (!n.AgendasActive || n.Agenda is not { Completed: false } a) return;
        a.ElapsedDays++;
        if (GoalMet(c, n, a)) a.SatisfiedDays++;
        if (a.ElapsedDays < a.DurationDays) return;
        a.Completed = true;
        a.Succeeded = GoalMet(c, n, a) && a.SatisfiedDays >= Math.Max(14, a.DurationDays / 3);
        n.StabilityGovernance = Math.Clamp(n.StabilityGovernance + (a.Succeeded ? .015f : -.02f), -.20f, .20f);
        var name = PoliticalPolicyCatalog.Find(a.Id, true)?.Name ?? a.Id;
        c.Chronicle.Record(c, a.Succeeded ? "agenda_fulfilled" : "agenda_failed", n.Id, subject: name);
        NationalModifiers.Invalidate(n); c.MarkStrategicChange();
    }
}

public sealed class AdoptPoliticalPolicyCommand : ICampaignCommand
{
    public int IssuerId { get; set; }
    public string PolicyId { get; set; } = "";
    public string TargetTag { get; set; } = "";
    public int Region { get; set; }
    public bool Agenda { get; set; }
    internal bool Applied { get; private set; }
    internal string Refusal { get; private set; } = "";
    public void Apply(Campaign c)
    {
        Applied = PoliticalPolicies.Adopt(c, c.NationById(IssuerId),
            PoliticalPolicyCatalog.Find(PolicyId, Agenda), TargetTag, Region, Agenda, out var reason);
        Refusal = reason;
    }
}
