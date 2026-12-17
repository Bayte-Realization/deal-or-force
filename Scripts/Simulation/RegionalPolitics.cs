using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public bool RegionalPoliticsEnabled { get; set; } = true;
    public int RegionalReviewDays { get; set; } = 28;
    public float RegionalJobShock { get; set; } = .025f;
    public float RegionalJobsGap { get; set; } = .06f;
    public int RegionalAnswerDays { get; set; } = 42;
    public int RegionalAgreementDays { get; set; } = 182;
    public int RegionalAppealPause { get; set; } = 120;
    public float RegionalReliefShare { get; set; } = .0025f;
    public float RegionalPactPoints { get; set; } = 8f;
    public float RegionalElectoralWeight { get; set; } = .14f;
    public float RegionalMonthlyRetention { get; set; } = .96f;
}

public sealed record RegionalPoliticsView(int Region, string Name, float EmploymentBefore, float EmploymentNow,
    float Memory, string Sponsor, bool Coalition, string Status, string Detail, string History, int DaysLeft,
    bool Active, bool CanAnswer, string SponsorColor, float[] EmploymentHistory);

public sealed record RegionalResponseView(string Id, string Name, string Detail, string Refusal, int OpenDay);

public sealed class RegionalResponseCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int StateMapIndex { get; init; }
    public int OpenDay { get; init; }
    public string Choice { get; init; } = "";
    public void Apply(Campaign c)
    {
        if (MechanicFeatures.Allows(c, this) && c.NationById(IssuerId) is { } n)
            RegionalPolitics.Answer(c, n, StateMapIndex, OpenDay, Choice);
    }
}

public sealed class RegionalDesk
{
    public Dictionary<int, RegionalMemory> Regions = new();
    public int LastSurvey = -1, NextAppeal, Opened, Coalition, Relief, Deals, Rejected, Kept, Broken, Walkouts;
    public RegionalAppeal Current;
}

public sealed class RegionalMemory
{
    public string StateId = "", Party = "", PreviousParty = "";
    public float Memory, PreviousMemory;
    public float[] Jobs = new float[6];
    public int Count, LastDay, LastOutcomeYear;
    public string LastOutcome = "", LastParty = "";
    public bool Walkout;
    public float Before => Jobs[Math.Max(0, Count - 2)];
    public float Latest => Jobs[Math.Max(0, Count - 1)];

    internal void Remember(string party, float delta)
    {
        if (string.IsNullOrEmpty(party)) return;
        if (party != Party)
        {
            var past = PreviousParty == party ? PreviousMemory : 0f;
            PreviousParty = Party;
            PreviousMemory = Memory;
            Party = party;
            Memory = past;
        }
        Memory = Math.Clamp(Memory + delta, -1, 1);
    }

    internal void Observe(int day, float jobs)
    {
        if (Count == Jobs.Length) Array.Copy(Jobs, 1, Jobs, 0, Jobs.Length - 1);
        else Count++;
        Jobs[Count - 1] = jobs;
        LastDay = day;
    }
}

public sealed class RegionalAppeal
{
    public int Region, Leader, OpenDay, Deadline;
    public string Ruling = "", Partner = "";
    public float Before, Low, Target;
    public bool Agreed, Severe;
}

public static partial class RegionalPolitics
{
    public static bool Enabled(Campaign c) => PoliticalCareers.Enabled(c) && c.Defines.RegionalPoliticsEnabled &&
        PartyPolitics.CareersAvailable(c) && MechanicFeatures.OnUnlessOff(c, "politics");

    private static RegionalDesk Desk(Campaign c, Nation n) =>
        n is not null && c?.PoliticalRosters is { } all && all.TryGetValue(n.Id, out var r) ? r.Regional : null;

    public static (int Tracked, int Opened, int Coalition, int Relief, int Deals, int Rejected,
        int Kept, int Broken, int Walkouts, int Active) Stats(Campaign c, Nation n) =>
        Desk(c, n) is { } d ? (d.Regions.Count, d.Opened, d.Coalition, d.Relief, d.Deals, d.Rejected,
            d.Kept, d.Broken, d.Walkouts, d.Current is null ? 0 : 1) : default;

    private static float Jobs(ScenarioState s) => M.Clamp01(s.EmploymentTarget);

    internal static float RecentEmploymentGain(Campaign c, Nation n)
    {
        if (!Enabled(c) || Desk(c, n) is not { } d) return 0f;
        double residents = 0, gain = 0;
        foreach (var s in c.StatesOf(n))
        {
            if (!Live(s, n)) continue;
            residents += s.Population;
            if (d.Regions.TryGetValue(s.MapIndex, out var m) && m.StateId == s.Id && m.Count >= 2)
                gain += s.Population * (double)(m.Latest - m.Before);
        }
        return residents > 0 ? (float)(gain / residents) : 0f;
    }
    private static bool Live(ScenarioState s, Nation n) => s is { MapIndex: > 0, Population: > 0 } &&
        s.NationMapIndex == n.MapIndex && float.IsFinite(s.EmploymentTarget);

    private static Party Find(Nation n, string id)
    {
        if (id.Length > 0 && n.Parties?.Parties is { } parties)
            foreach (var p in parties) if (p.Id == id) return p;
        return null;
    }

    internal static void Review(Campaign c, Nation n)
    {
        if (!Enabled(c) || !c.PoliticalRosters.TryGetValue(n.Id, out var r)) return;
        var d = r.Regional ??= new RegionalDesk();
        if (d.LastSurvey < 0 || c.ElapsedDays - d.LastSurvey >= Math.Clamp(c.Defines.RegionalReviewDays, 7, 91))
            Survey(c, n, d);
        if (d.Current is not { } a) return;
        var state = c.StateByMapIndex(a.Region);
        if (!Current(c, n, d, state)) { Close(c, n, d, "interrupted"); return; }
        if (a.Agreed)
        {
            if (c.ElapsedDays >= a.Deadline) Close(c, n, d, Jobs(state) >= a.Target ? "kept" : "broken");
            return;
        }
        if (c.ElapsedDays >= a.Deadline) { Close(c, n, d, "expired"); return; }
        if (Delegation.RunByAi(n)) Consider(c, n, d, state);
    }

    private static void Survey(Campaign c, Nation n, RegionalDesk d)
    {
        var day = c.ElapsedDays;
        var rules = c.Defines;
        var ruling = PartyPolitics.RulingOf(n);
        var states = c.StatesOf(n);
        // The default .9 employment before household accounts open must never
        // become a baseline, a vote shift or a demand for compensation.
        var unemployment = PoliticalMandates.MeasuredUnemployment(states);
        if (!float.IsFinite(unemployment)) return;
        var canOpen = d.Current is null && day >= d.NextAppeal && ruling is not null && d.LastSurvey >= 0;
        var average = 1f - unemployment;
        var retention = M.Clamp01(rules.RegionalMonthlyRetention);
        ScenarioState hardest = null;
        var high = 0f;
        foreach (var state in states)
        {
            if (!Live(state, n)) continue;
            var id = state.MapIndex;
            if (!d.Regions.TryGetValue(id, out var m) || m.StateId != state.Id)
            {
                if (m is not null) PoliticalMandates.ForgetEmploymentRegion(c, n, id);
                m = d.Regions[id] = new RegionalMemory { StateId = state.Id };
                m.Observe(day, Jobs(state));
                continue;
            }
            m.Observe(day, Jobs(state));
            m.Memory *= retention;
            m.PreviousMemory *= retention;
            var decline = m.Before - m.Latest;
            if (ruling is not null && MathF.Abs(decline) > .001f)
                m.Remember(ruling.Id, Math.Clamp(-decline * 1.5f, -.18f, .12f));
            if (!canOpen) continue;
            var gap = average - m.Latest;
            bool shock = decline >= Math.Clamp(rules.RegionalJobShock, .005f, 1f);
            // The same structural gap warrants a fresh petition only after
            // a new annual budget. A fresh shock always reopens the case.
            bool persistent = m.LastOutcomeYear < c.Date.Year && m.Count >= 3 && gap >= Math.Clamp(rules.RegionalJobsGap, .01f, 1f) &&
                average - m.Before >= rules.RegionalJobsGap && decline >= -.002f;
            if (!shock && !persistent) continue;
            var score = MathF.Max(decline, .5f * gap) * (1f + M.Clamp01(state.Radicalism)) *
                (1f + MathF.Sqrt(Math.Clamp(state.Population / (float)Math.Max(1L, n.Population), 0f, 1f)));
            if (score > high || score == high && hardest is not null && id < hardest.MapIndex)
            { hardest = state; high = score; }
        }
        // Borders can move between surveys. Never transfer an obligation with a map slot.
        List<int> gone = null;
        foreach (var pair in d.Regions)
            if (pair.Value.LastDay != day) (gone ??= new()).Add(pair.Key);
        if (gone is not null) foreach (var id in gone)
        {
            d.Regions.Remove(id);
            PoliticalMandates.ForgetEmploymentRegion(c, n, id);
        }
        d.LastSurvey = day;
        if (hardest is null) return;
        var regional = d.Regions[hardest.MapIndex];
        var sponsor = Sponsor(c, n, hardest);
        var drop = MathF.Max(regional.Before, average) - regional.Latest;
        d.Current = new RegionalAppeal
        {
            Region = hardest.MapIndex, Ruling = ruling.Id, Partner = sponsor?.Id ?? "",
            Leader = PoliticalCareers.Incumbent(c, n), Before = regional.Before, Low = regional.Latest,
            OpenDay = day, Deadline = day + Math.Clamp(rules.RegionalAnswerDays, 14, 180),
            Target = MathF.Min(1, regional.Latest + Math.Clamp(drop * .4f, .005f, .04f)),
            Severe = drop >= .08f || regional.Memory < -.3f
        };
        d.Opened++;
        if (sponsor is not null) d.Coalition++;
        c.MarkStrategicChange();
    }

    // Only at the opening of a case. Ask the partner with the strongest local constituency.
    private static Party Sponsor(Campaign c, Nation n, ScenarioState s)
    {
        Party chosen = null;
        float best = -1;
        IReadOnlyList<PoliticalMoodShare> shares = null;
        foreach (var p in n.Parties.Parties)
        {
            if (p.Role != PartyRole.Partner || p.Status != PartyStatus.Legal) continue;
            shares ??= PoliticalMood.RegionShares(c, s, n);
            var weight = 0f;
            foreach (var item in shares) if (item.Ideology == p.Ideology) { weight = item.Share; break; }
            weight += .15f * p.Seats;
            if (weight > best) { best = weight; chosen = p; }
        }
        return chosen;
    }
}
