using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;

namespace DealOrForce.Simulation;

public sealed class OrganizationCharter
{
    public string Id = "", Name = "", Description = "";
    public bool Defence, Unanimity;
    public float WeeklyGdpDues = .00001f;
    public int VoteDays = 30;
}

public sealed class OrganizationDoctrine
{
    public string Id = "", Name = "", Description = "";
    public Dictionary<string, float> Modifiers = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class OrganizationMotion
{
    public int Id, ProposerId, TargetId, EndsDay;
    public int LoanWeeks, LoanGrace;
    public string Kind = "", Subject = "";
    public float Amount;
    public Dictionary<int, bool> Votes = new();
}

public sealed partial class InternationalOrganization
{
    public int Id, FounderId, FoundedDay, LastReviewDay = -1, NextMotionId = 1;
    public string Name = "", CharterId = "", LastOutcome = "";
    public string GeneratedCountryTag = "";
    public string DoctrineId = "";
    public int LastYes, LastVoters;
    public float Budget, Cohesion = .65f;
    public bool Dissolved;
    public List<int> Members = new(), Invitations = new();
    public Dictionary<int, int> UnpaidWeeks = new();
    public OrganizationMotion Motion;
}

public sealed partial class Campaign
{
    public readonly List<InternationalOrganization> Organizations = new();
    public int NextOrganizationId = 1;
}

public sealed partial class Defines
{
    /// <summary>
    /// A customs union: the doctrine that makes an organisation one, how much more its members
    /// buy from each other, and how much less from outside it (the common external tariff).
    /// </summary>
    public string CustomsUnionDoctrine { get; set; } = "common_market";
    public float CustomsUnionInsideTrade { get; set; } = 1.6f;
    public float CustomsUnionOutsideTrade { get; set; } = 0.88f;

    public float OrganizationFoundingDeposit { get; set; } = .25f;
    public int OrganizationMembershipLimit { get; set; } = 6;
    public int OrganizationApplicationCooldownDays { get; set; } = 30;
    public float OrganizationArrearsCohesionLoss { get; set; } = .012f;
    public int OrganizationDepartureTruceDays { get; set; } = 180;
    public bool AiMayFoundOrganizations { get; set; } = true;
    public int AiOrganizationWorldLimit { get; set; } = 28;
    public int AiOrganizationExpansionLimit { get; set; } = 64;
    public bool OrganicOrganizationReachEnabled { get; set; } = true;
    public float AiOrganizationGlobalGdp { get; set; } = 1000;
    public float AiOrganizationFoundingPoliticalCost { get; set; } = 30;
}

/// <summary>Institutions are campaign entities, not manufactured bilateral alliances.
/// A common treasury and an assembly decide admission and grants. Every member can
/// propose/vote/leave; founders cannot force membership, confiscate funds or spend alone.</summary>
public static partial class InternationalOrganizations
{
    public static string DisplayName(Campaign c, InternationalOrganization o)
    {
        if (!string.IsNullOrEmpty(o.GeneratedCountryTag))
            return Loc.Format("Council of {0}", c.NationByTag(o.GeneratedCountryTag)?.DisplayName ?? o.GeneratedCountryTag);
        // A name made in play is a template and the capitals it names: "org.name.pact|Warsaw|Vilnius"
        // (OrganizationDynamics), read in the player's language.
        if (o.Name.Contains('|'))
        {
            var parts = o.Name.Split('|');
            var places = parts.Skip(1).Select(place => (object)Loc.GetOr("capital." + place, Loc.Get(place))).ToArray();
            return Loc.Format(parts[0], places);
        }
        return Loc.Get(o.Name);
    }
    private static Dictionary<string, OrganizationCharter> _charters;
    private static Dictionary<string, OrganizationDoctrine> _doctrines;
    public static IReadOnlyCollection<OrganizationCharter> Charters { get { Ensure(); return _charters.Values; } }
    public static IReadOnlyCollection<OrganizationDoctrine> Doctrines { get { Ensure(); return _doctrines.Values; } }
    public static OrganizationCharter Charter(string id) { Ensure(); return _charters.GetValueOrDefault(id ?? ""); }
    public static OrganizationDoctrine Doctrine(string id) { Ensure(); return _doctrines.GetValueOrDefault(id ?? ""); }
    public static void ResetCatalog()
    {
        _charters = null;
        _doctrines = null;
        InvalidateDefencePartners();
    }
    private static void Ensure()
    {
        if (_charters is not null && _doctrines is not null) return;
        _charters = new(StringComparer.OrdinalIgnoreCase);
        _doctrines = new(StringComparer.OrdinalIgnoreCase);
        foreach (var document in GameDataLoader.DataDocuments("common", "organizations"))
        using (document)
            Merge(document.RootElement, null);
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        Ensure();
        if (root.ValueKind != JsonValueKind.Object) return;
        if (root.TryGetProperty("charters", out var rows) && rows.ValueKind == JsonValueKind.Object)
        {
            foreach (var row in rows.EnumerateObject()) ReadCharter(row);
            InvalidateDefencePartners();
        }
        if (root.TryGetProperty("doctrines", out var docs) && docs.ValueKind == JsonValueKind.Object)
            foreach (var row in docs.EnumerateObject()) ReadDoctrine(row, errors);
    }

    private static string Text(JsonElement data, string key) =>
        data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : "";

    private static bool Flag(JsonElement data, string key) =>
        data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    private static void ReadCharter(JsonProperty row)
    {
        var data = row.Value;
        if (data.ValueKind != JsonValueKind.Object) return;
        if (GameDataLoader.IsRemoved(data, $"common/organizations:charters.{row.Name}"))
        {
            _charters.Remove(row.Name);
            return;
        }
        var charter = new OrganizationCharter
        {
            Id = row.Name, Name = Text(data, "name"), Description = Text(data, "description"),
            Defence = Flag(data, "defence"), Unanimity = Flag(data, "unanimity")
        };
        if (data.TryGetProperty("weekly_gdp_dues", out var dues) && dues.ValueKind == JsonValueKind.Number &&
            dues.TryGetSingle(out var cost) && float.IsFinite(cost))
            charter.WeeklyGdpDues = Math.Clamp(cost, 0, .001f);
        if (data.TryGetProperty("vote_days", out var days) && days.ValueKind == JsonValueKind.Number &&
            days.TryGetInt32(out var duration))
            charter.VoteDays = Math.Clamp(duration, 7, 365);
        _charters[row.Name] = charter;
    }

    private static void ReadDoctrine(JsonProperty row, List<string> errors)
    {
        var data = row.Value;
        if (data.ValueKind != JsonValueKind.Object) return;
        if (GameDataLoader.IsRemoved(data, $"common/organizations:doctrines.{row.Name}"))
        {
            _doctrines.Remove(row.Name);
            return;
        }
        var definition = new OrganizationDoctrine
        {
            Id = row.Name, Name = Text(data, "name"), Description = Text(data, "description")
        };
        if (data.TryGetProperty("modifiers", out var mods))
            definition.Modifiers = NationalModifiers.Read(mods, "organizations.doctrines." + row.Name, errors);
        _doctrines[row.Name] = definition;
    }

    public static IEnumerable<InternationalOrganization> Active(Campaign c) => c.Organizations.Where(o => !o.Dissolved);
    public static IEnumerable<InternationalOrganization> Memberships(Campaign c, int nationId) => Active(c).Where(o => o.Members.Contains(nationId));

    internal static void FillMemberships(Campaign c, int nationId, List<InternationalOrganization> into)
    {
        into.Clear();
        var orgs = c?.Organizations;
        if (orgs is null) return;
        for (var i = 0; i < orgs.Count; i++)
        {
            var o = orgs[i];
            if (!o.Dissolved && o.Members.Contains(nationId)) into.Add(o);
        }
    }

    // DefencePartners answers inside pair/third-country loops (CanDeclareWar, guarantees,
    // war aims): the LINQ chain allocated a membership enumeration, a Distinct buffer and
    // an OrderBy array per ask, per country, per day. The count stays small, so the answers
    // are kept per country and refilled only when the organization table changes.
    // The diplomacy worker and live questions share one published snapshot.
    // Rebuilding never clears a table a previous reader might still hold.
    private sealed class DefenceCache
    {
        public DefenceTable Current;
    }

    private sealed class DefenceTable
    {
        internal readonly Dictionary<int, List<int>> ByNation = new();
        internal readonly HashSet<long> Pairs = new(PairKeyComparer.Instance);
        internal readonly int Stamp, Epoch;

        public DefenceTable(Campaign c, int stamp, int epoch)
        {
            Stamp = stamp;
            Epoch = epoch;
            foreach (var org in c.Organizations)
                if (ActivePact(org) && Charter(org.CharterId)?.Defence == true) Add(org.Members);
        }

        private void Add(List<int> members)
        {
            for (int i = 0; i < members.Count; i++)
            for (int j = i + 1; j < members.Count; j++)
            {
                int a = members[i], b = members[j];
                if (a == b || !Pairs.Add(CampaignDiplomacy.PairKey(a, b))) continue;
                AddPartner(a, b);
                AddPartner(b, a);
            }
        }

        private void AddPartner(int member, int other)
        {
            if (!ByNation.TryGetValue(member, out var list)) ByNation[member] = list = new();
            list.Add(other);
        }
    }

    private static readonly ConditionalWeakTable<Campaign, DefenceCache> DefenceCaches = new();
    private static int _defenceEpoch;
    internal static int DefenceRevision => Volatile.Read(ref _defenceEpoch);
    public static void InvalidateDefencePartners() => Interlocked.Increment(ref _defenceEpoch);

    private static bool ActivePact(InternationalOrganization org) => !org.Dissolved && org.Cohesion >= .25f;

    internal static int DefenceStamp(Campaign c)
    {
        // Count and eligibility in order. With XOR, two same-size pacts crossing the
        // threshold together used to cancel each other, keeping both obligations stale.
        var orgs = c.Organizations;
        int stamp = orgs.Count;
        for (int i = 0; i < orgs.Count; i++)
        {
            var org = orgs[i];
            int state = ActivePact(org) ? org.Members.Count + 1 : 0;
            stamp = unchecked(stamp * 1000003 + state);
        }
        // Every membership edit also changes the epoch, even at the same headcount.
        return stamp;
    }

    private static DefenceTable EnsureDefencePartners(Campaign c)
    {
        var slot = DefenceCaches.GetOrCreateValue(c);
        int stamp = DefenceStamp(c), epoch = DefenceRevision;
        var current = Volatile.Read(ref slot.Current);
        if (current != null && current.Epoch == epoch && current.Stamp == stamp) return current;
        lock (slot)
        {
            current = slot.Current;
            if (current != null && current.Epoch == epoch && current.Stamp == stamp) return current;
            var fresh = new DefenceTable(c, stamp, epoch);
            Volatile.Write(ref slot.Current, fresh);
            return fresh;
        }
    }

    internal static IReadOnlySet<long> DefencePairs(Campaign c) => EnsureDefencePartners(c).Pairs;

    internal static void WarmDefencePartners(Campaign c)
    {
        if (c is not null && c.FeatureEnabled("organizations")) EnsureDefencePartners(c);
    }

    public static IReadOnlyList<int> DefencePartners(Campaign c, int nationId)
    {
        if (!c.FeatureEnabled("organizations")) return Array.Empty<int>();
        var cache = EnsureDefencePartners(c);
        return cache.ByNation.TryGetValue(nationId, out var list) ? list : Array.Empty<int>();
    }

    // A read-only view over the same membership lists used by DefencePartners. Acquire
    // it once per uninterrupted batch when no organization can change between queries.
    internal readonly struct DefenceView
    {
        private readonly Dictionary<int, List<int>> _byNation;

        internal DefenceView(Campaign c) =>
            _byNation = c.FeatureEnabled("organizations") ? EnsureDefencePartners(c).ByNation : null;

        internal bool Contains(int nationId, int otherId) =>
            _byNation is not null && _byNation.TryGetValue(nationId, out var list) && list.Contains(otherId);
    }

    internal static bool HasDefencePartner(Campaign c, int nationId, int otherId) =>
        new DefenceView(c).Contains(nationId, otherId);
    public static float Dues(Campaign c, InternationalOrganization o, Nation n) =>
        Math.Max(0, n.Gdp) * (Charter(o.CharterId)?.WeeklyGdpDues ?? 0);
    public static bool Eligible(Campaign c, Nation n) => n is { Population: > 0, Movement: null } && !c.Fallen.Contains(n.Id) && c.HasOwnedLand(n);

    public static InternationalOrganization Seed(Campaign c, string name, string charter, IEnumerable<int> ids)
    {
        if (!c.FeatureEnabled("organizations") || Charter(charter) is null) return null;
        var members = ids.Distinct().Where(id => c.NationById(id) is not null).OrderBy(id => id).ToList();
        if (members.Count < 2) return null;
        var exists = Active(c).FirstOrDefault(o => o.Name == name);
        if (exists is not null) return exists;
        var org = new InternationalOrganization { Id = c.NextOrganizationId++, Name = name, CharterId = charter,
            FounderId = members[0], FoundedDay = c.ElapsedDays, Members = members };
        c.Organizations.Add(org); InvalidateDefencePartners(); return org;
    }

    // Keep the existing define name for saved rules/mods, but apply the same
    // price to every founder. The AI wrapper must not charge it a second time.
    public static float FoundingPoliticalCost(Campaign c) => c.Defines.OrganicOrganizationReachEnabled
        ? c.Defines.AiOrganizationFoundingPoliticalCost : 0f;

    private static string ApplicationKey(int organizationId) => "organization_application/" + organizationId;

    public static string Refusal(Campaign c, OrganizationCommand cmd)
    {
        if (c is null || !c.FeatureEnabled("organizations")) return Loc.Get("International organizations are disabled.");
        var n = c.NationById(cmd.IssuerId);
        if (!Eligible(c, n)) return Loc.Get("Only a country with land of its own can take part.");
        if (cmd.Action == OrganizationLoans.Repayment) return OrganizationLoans.Repay(c, cmd, n, commit: false);
        var ownCount = Memberships(c, n.Id).Count();
        if (cmd.Action == "create")
        {
            if (!float.IsFinite(n.Treasury) || !float.IsFinite(c.Defines.OrganizationFoundingDeposit)) return Loc.Get("Invalid treasury or deposit.");
            var politicalCost = FoundingPoliticalCost(c);
            if (!float.IsFinite(politicalCost) || politicalCost < 0 || !float.IsFinite(n.PoliticalPoints))
                return Loc.Get("Invalid political capital or founding cost.");
            if (Charter(cmd.CharterId) is null) return Loc.Get("Choose an organization charter.");
            if (string.IsNullOrWhiteSpace(cmd.Name) || cmd.Name.Trim().Length > 80 || cmd.Name.Any(char.IsControl)) return Loc.Get("Use a name of 1 to 80 characters.");
            if (Active(c).Any(o => string.Equals(o.Name, cmd.Name.Trim(), StringComparison.OrdinalIgnoreCase))) return Loc.Get("An organization already uses that name.");
            if (ownCount >= MembershipLimit(c)) return Loc.Get("This country's organization membership limit is reached.");
            if (n.Treasury < Math.Max(0, c.Defines.OrganizationFoundingDeposit)) return Loc.Get("Not enough treasury for the founding deposit.");
            if (n.PoliticalPoints < politicalCost) return Loc.Get("Not enough political capital to found an organization.");
            return "";
        }
        var org = Active(c).FirstOrDefault(o => o.Id == cmd.OrganizationId);
        if (org is null || Charter(org.CharterId) is null) return Loc.Get("That organization no longer exists.");
        var member = org.Members.Contains(n.Id);
        if (cmd.Action == "request_membership")
        {
            if (member || org.Invitations.Contains(n.Id)) return Loc.Get("That country is already a member or invited.");
            if (org.Suspended.ContainsKey(n.Id)) return Loc.Get("Your country's seat is suspended; only the assembly can give it back.");
            if (ownCount >= MembershipLimit(c)) return Loc.Get("This country's organization membership limit is reached.");
            if (FightingMember(c, org, n.Id)) return Loc.Get("A country cannot join while fighting a member.");
            if (org.Motion is not null) return Loc.Get("Finish the current assembly vote first.");
            var ready = n.DecisionAvailableDay.GetValueOrDefault(ApplicationKey(org.Id));
            if (ready > c.ElapsedDays) return Loc.Format("Another membership application can be submitted in {0} days.", ready - c.ElapsedDays);
            return "";
        }
        if (cmd.Action == "withdraw_application")
        {
            if (member || org.Motion is not { Kind: "admission" } application ||
                application.ProposerId != n.Id || application.TargetId != n.Id)
                return Loc.Get("Your country has no pending membership application here.");
            return application.EndsDay <= c.ElapsedDays ? Loc.Get("That assembly vote is closed.") : "";
        }
        if (cmd.Action is "join" or "decline")
        {
            if (member || !org.Invitations.Contains(n.Id)) return Loc.Get("There is no approved invitation to answer.");
            if (cmd.Action == "decline") return "";
            if (ownCount >= MembershipLimit(c)) return Loc.Get("This country's organization membership limit is reached.");
            if (FightingMember(c, org, n.Id)) return Loc.Get("A country cannot join while fighting a member.");
            return "";
        }
        // A suspended member keeps one right: to give up its seat (OrganizationDiscipline).
        if (!member && cmd.Action == "leave" && org.Suspended.ContainsKey(n.Id)) return "";
        if (!member) return Loc.Get("Only members can decide the organization's affairs.");
        if (cmd.Action == "leave") return "";
        // A membership crisis: demanding better terms, or buying a member back (OrganizationCrises).
        if (cmd.Action == "demand_terms") return OrganizationCrises.DemandRefusal(c, org, n);
        if (cmd.Action == "concede") return OrganizationCrises.ConcedeRefusal(c, org, n);
        if (cmd.Action == "defend")
        {
            var war = c.Wars.Find(w => w.Id == cmd.WarId && !w.Ended);
            if (war is null || war.CivilConflict || war.Limited || war.Involves(n.Id) || Charter(org.CharterId)?.Defence != true ||
                org.Cohesion < .25f || !org.Members.Any(war.IsDefending)) return Loc.Get("There is no active collective-defence call for this country.");
            foreach (var enemy in war.EnemiesOf(war.DefenderId))
                if (!CampaignDiplomacy.CanDeclareWar(c, n.Id, enemy, out var why, onOwnInitiative: false)) return why;
            return "";
        }
        if (cmd.Action == "vote") return org.Motion is null || org.Motion.Id != cmd.MotionId || org.Motion.EndsDay <= c.ElapsedDays
            ? Loc.Get("That assembly vote is closed.") : "";
        if (cmd.Action != "propose") return Loc.Get("Unknown organization action.");
        if (org.Motion is not null) return Loc.Get("Finish the current assembly vote first.");
        if (cmd.Kind == "doctrine")
        {
            if (Doctrine(cmd.Subject) is null) return Loc.Get("Choose an organization doctrine.");
            if (string.Equals(org.DoctrineId, cmd.Subject, StringComparison.OrdinalIgnoreCase)) return Loc.Get("That doctrine is already in force.");
            return "";
        }
        var target = c.NationById(cmd.TargetId);
        if (cmd.Kind == OrganizationLoans.Kind) return OrganizationLoans.Refusal(c, org, target, n.Id, cmd.Amount, FundTerms.From(cmd));
        if (!Eligible(c, target)) return Loc.Get("Choose a living country.");
        if (cmd.Kind is "suspend" or "expel" or "readmit")
        {
            if (target.Id == n.Id) return Loc.Get("A member cannot table a motion on its own seat.");
            if (cmd.Kind == "suspend" && !org.Members.Contains(target.Id)) return Loc.Get("Only a seated member can be suspended.");
            if (cmd.Kind == "suspend" && org.Members.Count < 3) return Loc.Get("Too few members to sit in judgement of one of them.");
            if (cmd.Kind == "expel" && !org.Members.Contains(target.Id) && !org.Suspended.ContainsKey(target.Id))
                return Loc.Get("Only a member can be expelled.");
            if (cmd.Kind == "readmit" && !org.Suspended.ContainsKey(target.Id)) return Loc.Get("That country's seat is not suspended.");
            return "";
        }
        if (cmd.Kind == "admission")
        {
            if (org.Members.Contains(target.Id) || org.Invitations.Contains(target.Id)) return Loc.Get("That country is already a member or invited.");
            if (org.Suspended.ContainsKey(target.Id)) return Loc.Get("That country's seat is suspended; vote to give it back instead.");
            if (FightingMember(c, org, target.Id)) return Loc.Get("A country cannot join while fighting a member.");
            return "";
        }
        if (cmd.Kind == "sanction")
        {
            if (org.Members.Contains(target.Id)) return Loc.Get("An organization cannot vote collective sanctions against its own member.");
            if (org.Members.All(id => CampaignDiplomacy.Peek(c, id, target.Id)?.EmbargoBy(id) == true))
                return Loc.Get("Every member already enforces an embargo on that country.");
            return "";
        }
        if (cmd.Kind == "lift_sanction")
        {
            if (!org.Members.Any(id => CampaignDiplomacy.Peek(c, id, target.Id)?.EmbargoBy(id) == true))
                return Loc.Get("No member is enforcing an embargo on that country.");
            return "";
        }
        if (cmd.Kind != "grant" || !org.Members.Contains(target.Id)) return Loc.Get("A common-fund grant must name a member.");
        if (!float.IsFinite(cmd.Amount) || cmd.Amount <= 0 || cmd.Amount > org.Budget ||
            !float.IsFinite(target.Treasury + cmd.Amount)) return Loc.Get("The grant must fit the existing common fund.");
        return "";
    }

    public static void Apply(Campaign c, OrganizationCommand cmd)
    {
        cmd.Changed = false;
        if (Refusal(c, cmd).Length > 0) return;
        var n = c.NationById(cmd.IssuerId);
        if (cmd.Action == "create")
        {
            var deposit = Math.Max(0, c.Defines.OrganizationFoundingDeposit);
            { var ledgerBefore = n.Treasury; n.Treasury -= deposit; MoneyLedger.Book(n, MoneyFlow.Organizations, n.Treasury - ledgerBefore); }
            n.PoliticalPoints -= FoundingPoliticalCost(c);
            c.Organizations.Add(new InternationalOrganization { Id = c.NextOrganizationId++, FounderId = n.Id,
                Name = cmd.Name.Trim(), CharterId = cmd.CharterId, FoundedDay = c.ElapsedDays, Members = new() { n.Id }, Budget = deposit });
            OrganizationLedger.Book(c.Organizations[^1], OrganizationFlow.FoundingDeposit, deposit);
            c.Chronicle.Record(c, "organization_founded", n.Id, -1, DisplayName(c, c.Organizations.Last()));
        }
        else
        {
            var org = c.Organizations.First(o => o.Id == cmd.OrganizationId);
            switch (cmd.Action)
            {
                case "request_membership":
                    // Applicants ask the assembly; they are not a member and receive no vote.
                    org.Motion = new OrganizationMotion { Id = org.NextMotionId++, ProposerId = n.Id,
                        TargetId = n.Id, Kind = "admission", EndsDay = c.ElapsedDays + Charter(org.CharterId).VoteDays };
                    n.DecisionAvailableDay[ApplicationKey(org.Id)] = org.Motion.EndsDay +
                        Math.Clamp(c.Defines.OrganizationApplicationCooldownDays, 1, 3650);
                    break;
                case "withdraw_application": org.Motion = null; break;
                case "join": org.Invitations.Remove(n.Id); org.Members.Add(n.Id); org.Members.Sort(); break;
                case "decline": org.Invitations.Remove(n.Id); break;
                case "leave" when org.Suspended.ContainsKey(n.Id) && !org.Members.Contains(n.Id):
                    OrganizationDiscipline.Withdraw(c, org, n, "organization_left");
                    break;
                case "leave":
                    foreach (var id in org.Members.Where(id => id != n.Id))
                    {
                        var bond = CampaignDiplomacy.Get(c, n.Id, id);
                        bond.TruceUntil = Math.Max(bond.TruceUntil, c.ElapsedDays + Math.Clamp(c.Defines.OrganizationDepartureTruceDays, 0, 3650));
                    }
                    org.Members.Remove(n.Id); org.UnpaidWeeks.Remove(n.Id); org.Motion?.Votes.Remove(n.Id);
                    org.Cohesion = Math.Max(0, org.Cohesion - .05f);
                    if (org.Members.Count == 0) { n.Treasury += org.Budget; MoneyLedger.Book(n, MoneyFlow.Organizations, org.Budget); OrganizationLedger.Book(org, OrganizationFlow.Returned, -org.Budget); org.Budget = 0; org.Dissolved = true; org.Motion = null; }
                    break;
                case OrganizationLoans.Repayment:
                    cmd.Changed = OrganizationLoans.Repay(c, cmd, n, commit: true).Length == 0;
                    return;
                case "vote": org.Motion.Votes[n.Id] = cmd.Yes; break;
                case "demand_terms": OrganizationCrises.Demand(c, org, n); break;
                case "concede": OrganizationCrises.Concede(c, org, n); break;
                case "defend":
                    var war = c.Wars.Find(w => w.Id == cmd.WarId);
                    if (!CampaignDiplomacy.JoinWar(c, war, n.Id, defending: true, "declared_war_on_us")) return;
                    org.Cohesion = Math.Min(1, org.Cohesion + .02f);
                    break;
                case "propose": org.Motion = new OrganizationMotion { Id = org.NextMotionId++, ProposerId = n.Id,
                    TargetId = cmd.TargetId, Kind = cmd.Kind, Subject = cmd.Subject ?? "", Amount = cmd.Amount,
                    LoanWeeks = cmd.Kind == OrganizationLoans.Kind ? cmd.LoanWeeks : 0,
                    LoanGrace = cmd.Kind == OrganizationLoans.Kind ? cmd.LoanGrace : 0,
                    EndsDay = c.ElapsedDays + Charter(org.CharterId).VoteDays, Votes = new() { [n.Id] = true } }; break;
            }
        }
        cmd.Changed = true; InvalidateDefencePartners(); c.MarkStrategicChange();
    }

    public static bool WouldJoin(Campaign c, InternationalOrganization org, Nation target)
    {
        if (Memberships(c, target.Id).Count() >= MembershipLimit(c)) return false;
        if (FightingMember(c, org, target.Id)) return false;
        return org.Cohesion >= .35f && target.Treasury >= Dues(c, org, target) * 4 &&
            org.Members.Average(id => CampaignDiplomacy.Peek(c, id, target.Id)?.Opinion ?? 0) >= 5;
    }

    private static bool AiVote(Campaign c, InternationalOrganization org, Nation voter, OrganizationMotion m)
    {
        if (m.Kind is "suspend" or "expel" or "readmit") return OrganizationDiscipline.Vote(c, org, voter, m);
        if (m.Kind == "doctrine")
        {
            if (Doctrine(m.Subject) is null) return false;
            if (string.Equals(PreferredDoctrine(c, org, voter), m.Subject, StringComparison.OrdinalIgnoreCase)) return true;
            var proposer = c.NationById(m.ProposerId);
            return proposer is not null && (CampaignDiplomacy.Peek(c, voter.Id, proposer.Id)?.Opinion ?? 0) >= 25;
        }
        var target = c.NationById(m.TargetId);
        if (!Eligible(c, target)) return false;
        if (m.Kind == OrganizationLoans.Kind) return OrganizationLoans.Supports(c, org, voter, target, m);
        if (m.Kind == "admission") return !CampaignDiplomacy.AtWar(c, voter.Id, target.Id) &&
            (CampaignDiplomacy.Peek(c, voter.Id, target.Id)?.Opinion ?? 0) >= -10;
        if (m.Kind == "sanction")
        {
            if (CampaignDiplomacy.AtWar(c, voter.Id, target.Id)) return true;
            var rel = CampaignDiplomacy.Peek(c, voter.Id, target.Id);
            if (rel is { Stance: DiplomaticStance.Allied }) return false;
            return (rel?.Opinion ?? 0) <= -15 || target.Notoriety >= 25f;
        }
        if (m.Kind == "lift_sanction")
        {
            if (CampaignDiplomacy.AtWar(c, voter.Id, target.Id)) return false;
            return (CampaignDiplomacy.Peek(c, voter.Id, target.Id)?.Opinion ?? 0) >= -5;
        }
        // Grants rescue an insolvent partner, but a proposer cannot routinely empty the
        // assembly treasury into its own healthy country. Target need and a reserve matter.
        return target.Treasury < Math.Max(1, target.Gdp * .005f) && m.Amount <= org.Budget * .6f;
    }

    private static Nation DiplomaticDelegate(Campaign c, int id)
    {
        var member = c.NationById(id);
        return member != null && Delegation.ComputerRuns(member, Delegation.Diplomacy) ? member : null;
    }
}

/// <summary>The AI's political initiative wraps the existing institution and voting
/// commands. No direct wallet write in the planner and no forced partner membership.</summary>
public sealed class FoundCooperationForumCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public string CharterId { get; init; } = "cooperation";
    public string OrganizationName { get; init; } = "";
    public bool Changed { get; private set; }
    public void Apply(Campaign c)
    {
        Changed=false;
        if (!MechanicFeatures.Allows(c,this) || !c.FeatureEnabled("organizations")) return;
        var n=c.NationById(IssuerId); var friend=c.NationById(TargetId);
        var price=InternationalOrganizations.FoundingPoliticalCost(c);
        if (n is null || friend is null || n.Id==friend.Id || !InternationalOrganizations.Eligible(c,friend) ||
            !float.IsFinite(price) || price<0 || !float.IsFinite(n.PoliticalPoints) || n.PoliticalPoints<price ||
            CampaignDiplomacy.AtWar(c,n.Id,friend.Id) || !OrganizationDynamics.FoundingRelevant(c,n,friend)) return;
        var charter = string.IsNullOrEmpty(CharterId) ? "cooperation" : CharterId;
        var orgName = string.IsNullOrEmpty(OrganizationName)
            ? OrganizationDynamics.DetermineOrganizationName(c, charter, n, friend, new[] { n, friend })
            : OrganizationName;
        var create=new OrganizationCommand { IssuerId=n.Id,Action="create",Name=orgName,CharterId=charter };
        create.Apply(c); if (!create.Changed) return;
        var org=c.Organizations.Last();
        if (string.IsNullOrEmpty(OrganizationName) && orgName.StartsWith("Council "))
            org.GeneratedCountryTag=n.Tag;
        new OrganizationCommand { IssuerId=n.Id,OrganizationId=org.Id,Action="propose",Kind="admission",TargetId=friend.Id }.Apply(c);
        // The invitation is not membership or a bilateral alliance. The partner
        // keeps the same right to decline as when a player founds the institution.
        Changed=true; c.MarkStrategicChange();
    }
}

public sealed class OrganizationCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int OrganizationId { get; init; }
    public int TargetId { get; init; } = -1;
    public int MotionId { get; init; } = -1;
    public int LoanWeeks { get; init; }
    public int LoanGrace { get; init; }
    public float ExpectedLoanBalance { get; init; }
    public int WarId { get; init; } = -1;
    public string Action { get; init; } = "";
    public string Name { get; init; } = "";
    public string CharterId { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Subject { get; init; } = "";
    public float Amount { get; init; }
    public bool Yes { get; init; }
    public bool Changed { get; internal set; }
    public void Apply(Campaign c) { if (MechanicFeatures.Allows(c, this)) InternationalOrganizations.Apply(c, this); }
}
