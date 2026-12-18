using System;

namespace DealOrForce.Simulation;

public static partial class PoliticalCareers
{
    // One leader per live party, two executive offices and at most six former
    // holders. Indexes are local to the pool. References outside it use stable IDs.
    private static PoliticalCareer Register(Campaign c, Nation n, PoliticalRoster r,
        string name, int birth, string trait, int portrait)
    {
        int free = 0;
        PoliticalCareer oldest = null;
        foreach (var item in r.People)
        {
            if (item.PersonId == r.ExecutiveId || item.PersonId == r.StateId || item.PartyId.Length > 0 ||
                item.PersonId == r.Mandate?.PersonId || c.Characters.Records[item.Index].Role != CharacterRole.None)
                continue;
            free++;
            if (oldest is null || item.LeftOn < oldest.LeftOn) oldest = item;
        }
        var reuse = -1;
        if (free >= 6)
        {
            reuse = oldest.Index;
            r.People.Remove(oldest);
        }
        var index = c.Characters.AddPolitician(reuse, name, n.Id, (ushort)Math.Clamp(birth, 1, ushort.MaxValue),
            unchecked((ushort)portrait));
        var p = new PoliticalCareer { Index = index, PersonId = c.Characters.Records[index].CharacterId, Trait = trait };
        r.People.Add(p);
        return p;
    }

    private static PoliticalCareer Identify(Campaign c, Nation n, PoliticalRoster r, LeaderProfile profile)
    {
        foreach (var p in r.People)
        {
            ref readonly var record = ref c.Characters.Records[p.Index];
            if (record.BirthYear == profile.BirthYear && c.Characters.GetName(p.Index) == profile.Name &&
                (record.Flags & CharacterRecord.FlagAlive) != 0)
                return p;
        }
        return Register(c, n, r, profile.Name, profile.BirthYear, profile.TraitId, profile.PortraitSeed);
    }

    private static void Leave(Campaign c, PoliticalCareer p, bool died)
    {
        if (p.TookOffice >= 0)
        {
            p.DaysServed += Math.Max(0, c.ElapsedDays - p.TookOffice);
            p.TookOffice = -1;
        }
        p.LeftOn = c.ElapsedDays;
        if (died) p.PartyId = "";
        c.Characters.LeaveOffice(p.Index, died);
        Remember(c, p, died ? "died" : "left");
    }

    private static void TakeOffice(Campaign c, Nation n, PoliticalCareer p, CharacterRole role, int since)
    {
        var day = Math.Clamp(since, 0, c.ElapsedDays);
        if (c.Characters.Records[p.Index].Role != role)
            c.Characters.AssignRole(n.Id, role, p.Index, day);
        if (p.TookOffice >= 0) return;
        p.TookOffice = day;
        p.Terms++;
        Remember(c, p, p.Terms > 1 ? "returned" : "office");
    }

    private static void Recruit(Campaign c, Nation n, PoliticalRoster r, Party party)
    {
        var serial = 10000 + ++r.Serial;
        string name = "";
        for (var attempt = 0; attempt < 8; attempt++)
        {
            name = Rulers.NewOfficeName(c, n, serial, NewOffice.Candidate);
            var duplicate = false;
            foreach (var person in r.People)
                if (c.Characters.GetName(person.Index) == name) { duplicate = true; break; }
            if (!duplicate) break;
            serial = 10000 + ++r.Serial;
        }
        var seed = Rulers.StableHash(party.Id, unchecked(serial * 31 + c.Seed));
        var p = Register(c, n, r, name, c.Date.Year - 34 - seed % 27, Rulers.DefaultTraitFor(n, serial, false), seed);
        p.PartyId = party.Id;
        Remember(c, p, "leader");
    }

    internal static void Sync(Campaign c, Nation n)
    {
        if (!Enabled(c) || n is null || n.Movement is not null || n.Population <= 0 || c.IsRetired(n)) return;
        if (!c.PoliticalRosters.TryGetValue(n.Id, out var r)) c.PoliticalRosters[n.Id] = r = new();
        var dual = Rulers.OfficeOf(n).Dual;
        var state = Identify(c, n, r, Rulers.HeadOfState(c, n));
        var executive = dual ? Identify(c, n, r, Rulers.HeadOfGovernment(c, n)) : state;
        var prior = ById(r, r.ExecutiveId);
        var head = ById(r, r.StateId);
        if (prior is not null && prior != executive && prior != state) Leave(c, prior, false);
        if (head is not null && head != prior && head != executive && head != state) Leave(c, head, false);
        state.Trait = n.HeadOfStateTrait.Length > 0 ? n.HeadOfStateTrait : state.Trait;
        if (dual && n.HeadOfGovernmentTrait.Length > 0) executive.Trait = n.HeadOfGovernmentTrait;
        r.StateId = state.PersonId;
        r.ExecutiveId = executive.PersonId;
        TakeOffice(c, n, state, CharacterRole.HeadOfState, n.HeadOfStateSinceDay);
        if (executive != state) TakeOffice(c, n, executive, CharacterRole.HeadOfGovernment, n.HeadOfGovernmentSinceDay);
        var ruling = PartyPolitics.RulingOf(n);
        foreach (var p in r.People)
        {
            if (p == executive || p.PartyId.Length == 0) continue;
            var party = PartyOf(n, p.PartyId);
            var lostSeat = party is null || party == ruling || p == state;
            var age = c.Date.Year - c.Characters.Records[p.Index].BirthYear;
            var retirement = age >= Math.Clamp(c.Defines.CareerRetirementAge, 60, 100);
            // A small party retaining its coalition seat or gaining support has a
            // reason to keep its leader even without a plurality.
            var challenged = p.ConsecutiveLosses >= Math.Max(1, c.Defines.CareerDefeatLimit) &&
                party is { Role: PartyRole.Opposition, Momentum: <= 0 };
            // A pending ballot belongs to the candidate named on election night.
            if (!lostSeat && (!retirement && !challenged || n.Elections is { TransferOnDay: >= 0 })) continue;
            p.PartyId = "";
            p.LeftOn = c.ElapsedDays;
            Remember(c, p, lostSeat ? "replaced" : retirement ? "retired" : "challenge");
        }
        var partyId = ruling?.Id ?? "";
        if (executive.PartyId != partyId && partyId.Length > 0 && prior is not null && prior == executive)
            Remember(c, executive, "succeeded");
        executive.PartyId = partyId;
        PoliticalMandates.InterruptIfChanged(c, n);
        if (n.Parties?.Parties is not { } parties) return;
        foreach (var party in parties)
            if (party.Id.Length != 0 && Leader(r, party.Id) is null) Recruit(c, n, r, party);
    }

    internal static void BeforeDeath(Campaign c, Nation n, bool headOfState)
    {
        if (Roster(c, n) is not { } r) return;
        var id = headOfState ? r.StateId : r.ExecutiveId;
        if (ById(r, id) is not { } deceased) return;
        Leave(c, deceased, true);
        if (id == r.ExecutiveId) r.ExecutiveId = 0;
        if (id == r.StateId) r.StateId = 0;
    }

    internal static bool Nominate(Campaign c, Nation n, Party senior)
    {
        if (Leader(Roster(c, n), senior.Id) is not { } leader) return false;
        var e = n.Elections;
        e.Winner = c.Characters.GetName(leader.Index);
        e.WinnerTrait = leader.Trait;
        e.WinnerBirthYear = c.Characters.Records[leader.Index].BirthYear;
        return true;
    }

    internal static void Result(Campaign c, Nation n, Party winner, Party ruling)
    {
        if (Roster(c, n) is not { } r || winner is null) return;
        foreach (var party in n.Parties.Parties)
        {
            if (party.Status != PartyStatus.Legal || party.Role == PartyRole.Wing || Leader(r, party.Id) is not { } p)
                continue;
            if (party == winner)
            {
                p.Victories++;
                p.ConsecutiveLosses = 0;
                if (winner == ruling) p.Terms++;
                Remember(c, p, winner == ruling ? "renewed" : "won");
            }
            else
            {
                p.Defeats++;
                p.ConsecutiveLosses++;
                Remember(c, p, "lost");
            }
        }
    }

    internal static void Refused(Campaign c, Nation n)
    {
        if (Roster(c, n) is not { } r) return;
        if (ById(r, r.ExecutiveId) is { } p)
        {
            Remember(c, p, "refused");
            Trust(c, p, -MathF.Max(0, c.Defines.CareerBrokenTrust));
        }
        if (Leader(r, n.Elections.WinnerPartyId) is { } winner) Remember(c, winner, "blocked");
    }
}
