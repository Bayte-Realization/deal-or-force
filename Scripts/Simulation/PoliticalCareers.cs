using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public bool PoliticalCareersAvailable { get; set; } = true;
    public float CareerKeptTrust { get; set; } = .10f;
    public float CareerBrokenTrust { get; set; } = .14f;
    public float CareerElectionSwing { get; set; } = .12f;
    public int CareerRetirementAge { get; set; } = 78;
    public int CareerDefeatLimit { get; set; } = 3;
}

public sealed partial class Campaign
{
    // Null on every legacy save until the player explicitly opts in.
    internal Dictionary<int, PoliticalRoster> PoliticalRosters;
}

public sealed class StartPoliticalCareersCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public void Apply(Campaign c)
    {
        if (c is null || !MechanicFeatures.Allows(c, this)) return;
        var n = c.NationById(IssuerId);
        if (n is { IsHuman: true }) PoliticalCareers.Begin(c, n);
    }
}

public sealed record PoliticalLeaderView(int PersonId, string Name, int Age, string PartyId, string PartyName,
    string Trait, string Role, int Terms, int DaysInOffice, int Victories, int Defeats, float Trust,
    float Support, float Cohesion, bool Governing, bool Incumbent, string[] History);

public sealed class PoliticalRoster
{
    public int ExecutiveId, StateId, Serial;
    public List<PoliticalCareer> People = new();
    public PoliticalMandate Mandate;
    public RegionalDesk Regional;
}

public sealed class PoliticalCareer
{
    public int Index, PersonId;
    public string Trait = "", PartyId = "";
    public int Terms, Victories, Defeats, ConsecutiveLosses, DaysServed;
    public int TookOffice = -1;
    public int LeftOn = -1;
    public List<CareerEvent> Events = new();
}

public sealed class CareerEvent
{
    public int Day, Year;
    public string Kind = "", Goal = "";
}

public static partial class PoliticalCareers
{
    public static bool Enabled(Campaign c) => c?.PoliticalRosters is not null && c.FeatureEraOpen("parties");

    public static string EnableRefusal(Campaign c, Nation n)
    {
        if (c is null || n is null || n.Population <= 0 || n.Movement is not null || c.IsRetired(n))
            return Loc.Get("career.need_country");
        if (Enabled(c)) return Loc.Get("career.active");
        if (c.HumanSeats.Count > 1) return Loc.Get("career.single_player");
        if (c.Date.Year < 1986 || !c.Defines.PoliticalCareersAvailable || !PartyPolitics.CareersAvailable(c) ||
            !MechanicFeatures.OnUnlessOff(c, "politics")) return Loc.Get("career.unavailable");
        return "";
    }

    public static void Begin(Campaign c, Nation n)
    {
        if (EnableRefusal(c, n).Length != 0) return;
        c.PoliticalRosters = new();
        PartyPolitics.PrepareForCareers(c, n);
        Sync(c, n);
        RegionalPolitics.Review(c, n);
        c.MarkStrategicChange();
    }

    private static PoliticalRoster Roster(Campaign c, Nation n) =>
        n is not null && c?.PoliticalRosters is { } all && all.TryGetValue(n.Id, out var r) ? r : null;

    private static PoliticalCareer ById(PoliticalRoster roster, int id)
    {
        if (roster is null || id <= 0) return null;
        foreach (var p in roster.People) if (p.PersonId == id) return p;
        return null;
    }

    private static PoliticalCareer Leader(PoliticalRoster roster, string partyId)
    {
        if (roster is null || string.IsNullOrEmpty(partyId)) return null;
        foreach (var p in roster.People) if (p.PartyId == partyId) return p;
        return null;
    }

    private static Party PartyOf(Nation n, string id)
    {
        if (id.Length != 0 && n.Parties?.Parties is { } parties)
            foreach (var p in parties) if (p.Id == id) return p;
        return null;
    }

    public static int Incumbent(Campaign c, Nation n) => Roster(c, n)?.ExecutiveId ?? 0;
    public static PoliticalMandate Mandate(Campaign c, Nation n) => Roster(c, n)?.Mandate;
    public static void SetMandate(Campaign c, Nation n, PoliticalMandate m)
    {
        if (Roster(c, n) is not { } r) return;
        r.Mandate = m;
        if (m is { Active: true } && ById(r, m.PersonId) is { } p)
            Remember(c, p, "pledged", m.Goal);
    }

    private static void Remember(Campaign c, PoliticalCareer p, string kind, string goal = "")
    {
        if (p.Events.Count == 8) p.Events.RemoveAt(0);
        p.Events.Add(new CareerEvent { Day = c.ElapsedDays, Year = c.Date.Year, Kind = kind, Goal = goal });
    }

    private static void Trust(Campaign c, PoliticalCareer p, float difference)
    {
        if (float.IsFinite(difference)) c.Characters.AdjustSupport(p.Index, (int)MathF.Round(Math.Clamp(difference, -1, 1) * 10000));
    }

    internal static void RecordRegionalDecision(Campaign c, Nation n, int personId, string outcome, string region)
    {
        if (ById(Roster(c, n), personId) is { } p)
            Remember(c, p, "region." + outcome, region);
    }

    public static void RecordMandate(Campaign c, Nation n, int personId, string goal, bool kept)
    {
        if (ById(Roster(c, n), personId) is not { } p) return;
        Trust(c, p, kept ? MathF.Max(0, c.Defines.CareerKeptTrust) : -MathF.Max(0, c.Defines.CareerBrokenTrust));
        Remember(c, p, kept ? "kept" : "broken", goal);
    }

    public static void InterruptMandate(Campaign c, Nation n, int personId, string goal)
    {
        if (ById(Roster(c, n), personId) is { } p) Remember(c, p, "interrupted", goal);
    }

    public static float VoteFactor(Campaign c, Nation n, string partyId)
    {
        if (!Enabled(c) || Leader(Roster(c, n), partyId) is not { } p || !PartyPolitics.ElectsParties(c, n))
            return 1f;
        var trust = c.Characters.Records[p.Index].PopularityBps / 10000f;
        return 1f + (2f * trust - 1f) * Math.Clamp(c.Defines.CareerElectionSwing, 0f, .5f);
    }

    internal static void Review(Campaign c, Nation n)
    {
        if (!Enabled(c)) return;
        Sync(c, n);
        PoliticalMandates.Review(c, n);
        RegionalPolitics.Review(c, n);
    }
}

public static partial class PartyPolitics
{
    internal static bool CareersAvailable(Campaign c) => Enabled(c);

    internal static void PrepareForCareers(Campaign c, Nation n)
    {
        if (!Enabled(c) || n.Parties is { Initialized: true }) return;
        var plan = CurrentPlan();
        if (plan.Count == 0) return;
        Align(c, plan);
        Initialize(c, n, plan);
    }
}
