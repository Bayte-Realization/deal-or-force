using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    // ---- elections from parties (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.4; step 6) ---------

    /// <summary>
    /// Whether a multi-party country's elections are fought by its parties: votes, seats, a coalition
    /// by the computer's rule and the course from its seats. false gives the elections of step 5 (the
    /// incumbent's vote and ElectoralPolitics.Alternate) and the parliament of before; the control run
    /// of the measurements.
    /// </summary>
    public bool PartyElections { get; set; } = true;

    /// <summary>How far a party's vote strays from its support: ± this · √support (0.06: ±3 points at 25%).</summary>
    public float ElectionNoise { get; set; } = 0.06f;

    /// <summary>What the executive's institutional control (ElectionState.Control) adds to the ruling party's vote: control · this.</summary>
    public float ElectionControlWeight { get; set; } = 0.15f;

    /// <summary>A majoritarian form's seats: vote^k / Σ vote^k.</summary>
    public float MajoritarianPower { get; set; } = 2.2f;

    /// <summary>The farthest (PoliticsCore.IdeologicalDistance) a partner may stand from the party that leads a coalition.</summary>
    public float CoalitionMaxDistance { get; set; } = 0.2f;

    /// <summary>The course changes only when the candidate stands nearer the coalition's seats than the course by more than this.</summary>
    public float IdeologyHysteresis { get; set; } = 0.1f;

    /// <summary>Days a government that lost its majority has to find a partner before a snap election is called...</summary>
    public int CoalitionDeadlineDays { get; set; } = 90;

    /// <summary>...and the days from the call to the snap election.</summary>
    public int SnapElectionNoticeDays { get; set; } = 45;

    /// <summary>Days before an election the poll is shown.</summary>
    public int PollDays { get; set; } = 90;

    /// <summary>What share of the ruling party's power over its attraction (its departure from 1) a coalition partner has.</summary>
    public float PartnerIncumbencyShare { get; set; } = 0.25f;

    /// <summary>
    /// The fatigue of a ruling party where the parties fight the elections (PartyPolitics.ElectsParties):
    /// ElectedFatigue · years^ElectedFatiguePower up to ElectedFatigueCap, in place of PartyFatigue's
    /// 0.04 a year up to 0.3. A first term costs about what it did (0.16 after four years), a second
    /// much more (0.64 after eight): with step 5's fatigue the party in power kept the lift its
    /// organisation and IncumbencyBase give it for good once the vote had chosen it, and won 96-97% of
    /// the second wave of elections (step 6 review, SimBench --parties 3650).
    /// </summary>
    public float ElectedFatigue { get; set; } = 0.01f;
    public float ElectedFatiguePower { get; set; } = 2f;
    public float ElectedFatigueCap { get; set; } = 0.7f;

    /// <summary>What a ruling party loses in cohesion when an election puts it out of power.</summary>
    public float CohesionLostElection { get; set; } = 0.15f;

    /// <summary>Days after a course changed by an election during which alliances and organisations read the nearer of the old and the new course (PoliticsCore.SettledDistance).</summary>
    public int IdeologyGraceDays { get; set; } = 365;

    /// <summary>
    /// Whether a country somebody plays lives by the same politics as the computer's: the elections'
    /// governments and courses, the transitions of GovernanceEvents, the drift of a successor's
    /// ideology, a coup paid for from abroad. On by default (the owner's decision of 7 December 2026).
    /// Off is the campaign option <c>politics_players</c> for a player who wants the country's politics
    /// changed only by its own hand; SettingsApply writes it, it is not read from common/defines.
    /// </summary>
    public bool PoliticsStrikesPlayers { get; set; } = true;
}

/// <summary>
/// Elections from parties (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.4; step 6 of the build
/// order). The calendar stays ElectoralPolitics' (common/rulers); in a multi-party country the vote
/// goes to the legal parties, seats follow the form's rule, the largest party leads a government with
/// partners added nearest first until it holds more than half the seats, and the course is the
/// ideology of a party in government nearest the coalition's seat-weighted position, changed only by
/// a margin. Each new partner asks for a government promise; a broken one takes it out, and a
/// government left short of a majority has a while to mend it before a snap election. The same rules
/// for every country, played or not (Defines.PoliticsStrikesPlayers); the rolls are Escalation.Roll.
/// </summary>
public static partial class PartyPolitics
{
    /// <summary>The salt of a party's vote, kept for it since step 5.</summary>
    internal const int ElectionSalt = 0x5A10;

    /// <summary>The chronicle kinds of a government: a coalition put together, a partner that left, a snap election called.</summary>
    public const string CoalitionKind = "coalition_formed", PartnerLeftKind = "coalition_left", SnapKind = "snap_election";

    /// <summary>How many parties each government put together since the process began had, by count (7 for seven or more). Diagnostics; never read by the simulation.</summary>
    public static readonly long[] GovernmentSizes = new long[8];

    [ThreadStatic] private static List<Party> _members, _joined;

    // ---- who holds elections from parties ------------------------------------------------------

    /// <summary>Whether the country's elections are fought by its parties: the parties are on, it has been seeded, its form is multi-party.</summary>
    public static bool ElectsParties(Campaign c, Nation n)
    {
        if (c is null || n?.Parties is not { Initialized: true, Parties.Count: > 0 } || !c.Defines.PartyElections || !Enabled(c)) return false;
        return PoliticsCore.GovernmentOf(n).PartySystem == PartySystemKind.Multi;
    }

    /// <summary>Whether an election's result may put another government and course in: every country, the player's too unless the campaign option keeps its politics its own.</summary>
    public static bool ElectionsGovern(Campaign c, Nation n) => n is not null && (!n.IsHuman || c.Defines.PoliticsStrikesPlayers);

    private static bool Competes(Plan plan, Nation nation, int form) =>
        form >= 0 ? plan.PartySystems[form] == PartySystemKind.Multi : PoliticsCore.GovernmentOf(nation).PartySystem == PartySystemKind.Multi;

    private static bool HasSeats(PartySystemState state)
    {
        foreach (var party in state.Parties)
            if (party.Seats > 0f) return true;
        return false;
    }

    /// <summary>The share of the seats the ruling party and its partners hold.</summary>
    private static float GovernmentSeats(PartySystemState state)
    {
        double total = 0, government = 0;
        foreach (var party in state.Parties)
        {
            if (!(party.Seats > 0f)) continue;
            total += party.Seats;
            if (party.Role is PartyRole.Ruling or PartyRole.Partner) government += party.Seats;
        }
        return total > 0 ? (float)(government / total) : 0f;
    }

    /// <summary>No seats, no partners' conditions, no government count under a form where parties do not compete.</summary>
    private static void Unseat(PartySystemState state)
    {
        foreach (var party in state.Parties)
        {
            party.Seats = 0f;
            party.Votes = 0f;
        }
        state.GovernmentFormedDay = -1;
        state.CoalitionDeadlineDay = -1;
        state.SnapElectionDay = -1;
        state.Minority = false;
    }

    // ---- the vote and the seats -------------------------------------------------------------------

    /// <summary>
    /// The vote of an election (I.3.4): each legal party's support, strayed by ElectionNoise · √S on
    /// its own roll, the ruling party's raised by the executive's control; votes as shares of all cast,
    /// seats by the form's rule. Returns the party with the most seats (votes, then the list's order on
    /// a tie) and the ruling party's share of the votes; null where the parties do not fight elections.
    /// </summary>
    public static Party Vote(Campaign c, Nation n, float control, out float rulingVote)
    {
        rulingVote = 0f;
        if (!ElectsParties(c, n)) return null;
        var state = n.Parties;
        var parties = state.Parties;
        var d = c.Defines;
        var noise = MathF.Max(0f, d.ElectionNoise);
        var weight = MathF.Max(0f, d.ElectionControlWeight);
        for (var p = 0; p < parties.Count; p++)
        {
            var party = parties[p];
            if (party.Status != PartyStatus.Legal || party.Role == PartyRole.Wing) { party.Votes = 0f; continue; }
            var support = MathF.Max(0f, party.Support) * PoliticalCareers.VoteFactor(c, n, party.Id) *
                RegionalPolitics.VoteFactor(c, n, party.Id);
            var roll = Escalation.Roll(c.Seed, n.Id, Serial(party), c.ElapsedDays, ElectionSalt);
            var vote = MathF.Max(0f, support + noise * (2f * roll - 1f) * MathF.Sqrt(support));
            if (party.Role == PartyRole.Ruling) vote += M.Clamp01(control) * weight;
            party.Votes = float.IsFinite(vote) ? vote : 0f;
        }
        Apportion(c, n, state);
        Events[(int)PartyEvent.Election]++;
        Party senior = null;
        foreach (var party in parties)
        {
            if (party.Role == PartyRole.Ruling) rulingVote = party.Votes;
            if (party.Status != PartyStatus.Legal || !(party.Seats > 0f)) continue;
            if (senior is null || party.Seats > senior.Seats || party.Seats == senior.Seats && party.Votes > senior.Votes) senior = party;
        }
        return senior;
    }

    /// <summary>The votes (as written) made shares of all cast, and the seats by the form's rule: proportional above its threshold, or majoritarian.</summary>
    private static void Apportion(Campaign c, Nation n, PartySystemState state)
    {
        var parties = state.Parties;
        double total = 0;
        foreach (var party in parties) total += MathF.Max(0f, party.Votes);
        if (!(total > 0))
        {
            foreach (var party in parties) { party.Votes = 0f; party.Seats = 0f; }
            return;
        }
        foreach (var party in parties) party.Votes = (float)(MathF.Max(0f, party.Votes) / total);
        var form = PoliticsCore.GovernmentOf(n);
        if (form.Seats == SeatRule.Majoritarian)
        {
            var power = Math.Max(1.0, c.Defines.MajoritarianPower);
            double sum = 0;
            foreach (var party in parties) sum += Math.Pow(party.Votes, power);
            foreach (var party in parties) party.Seats = sum > 0 ? (float)(Math.Pow(party.Votes, power) / sum) : 0f;
            return;
        }
        var threshold = M.Clamp01(form.SeatThreshold);
        double above = 0;
        foreach (var party in parties) if (party.Votes >= threshold) above += party.Votes;
        foreach (var party in parties)
            party.Seats = above > 0 ? (party.Votes >= threshold ? (float)(party.Votes / above) : 0f) : party.Votes;
    }

    /// <summary>
    /// Seats for a multi-party country that has none - seeded today, a save from step 5, a form that
    /// has just become multi-party - from its parties' support, nothing drawn; then a coalition round
    /// the ruling party if it has no majority, its course kept until the next government (I.7).
    /// </summary>
    private static void SeatFromSupport(Campaign c, Nation nation, PartySystemState state, Plan plan, int form)
    {
        if (!c.Defines.PartyElections || !Competes(plan, nation, form) || RulingOf(nation) is not { } ruling) return;
        foreach (var party in state.Parties)
            party.Votes = party.Status == PartyStatus.Legal && party.Role != PartyRole.Wing ? MathF.Max(0f, party.Support) : 0f;
        Apportion(c, nation, state);
        Assemble(c, nation, state, plan, ruling, RegimeCause.Coalition, fresh: true, course: false, promises: false, count: false);
    }

    // ---- the government ---------------------------------------------------------------------------

    /// <summary>
    /// The government after a vote (ElectoralPolitics.Hold, when the ruling party kept the most seats)
    /// or at the hand-over to the party that won (ElectoralPolitics.Transfer): led by the party named,
    /// or by the largest legal party if that one is gone; partners by the computer's rule, the course
    /// from the seats.
    /// </summary>
    public static void FormGovernment(Campaign c, Nation n, string partyId)
    {
        if (!ElectsParties(c, n)) return;
        var state = n.Parties;
        Party senior = null;
        foreach (var party in state.Parties)
            if (party.Id == partyId && party.Status == PartyStatus.Legal) { senior = party; break; }
        if (senior is null)
            foreach (var party in state.Parties)
                if (party.Status == PartyStatus.Legal && (senior is null || party.Seats > senior.Seats)) senior = party;
        if (senior is null) return;
        var plan = CurrentPlan();
        PartyScratch(plan.Count, plan.Values.Length, plan.Governments.Length);
        Assemble(c, n, state, plan, senior, RegimeCause.Election, fresh: true, course: true, promises: true, count: true);
        Tally(c, n, state, plan, FormAt(plan, n));
    }

    /// <summary>
    /// Puts a government together round <paramref name="senior"/> (I.3.4). <paramref name="fresh"/>
    /// starts from the senior party alone (an election); otherwise the partners it has stay and the
    /// rule adds to them (a coalition mended). Partners are the legal parties with seats nearest the
    /// senior party's ideology, no farther than CoalitionMaxDistance, added until the government holds
    /// more than half the seats; without such a majority no partner is added and the government
    /// governs on what it has. The course (with <paramref name="course"/>) is the ideology of a party
    /// in government nearest the government's seat-weighted position, kept while the course it has is
    /// in government and no farther than IdeologyHysteresis beyond the nearest. New partners ask for
    /// a promise (with <paramref name="promises"/>). Returns whether the government has a majority.
    /// </summary>
    private static bool Assemble(Campaign c, Nation n, PartySystemState state, Plan plan, Party senior, RegimeCause cause,
        bool fresh, bool course, bool promises, bool count)
    {
        var d = c.Defines;
        var parties = state.Parties;
        var members = _members ??= new List<Party>(6);
        members.Clear();
        members.Add(senior);
        double seats = MathF.Max(0f, senior.Seats);
        if (!fresh)
            foreach (var party in parties)
                if (party != senior && party.Role == PartyRole.Partner && party.Status == PartyStatus.Legal)
                {
                    members.Add(party);
                    seats += MathF.Max(0f, party.Seats);
                }
        var kept = members.Count;
        var lead = IdeologyAt(plan, senior);
        // A party that walked out over a broken promise is not asked back before the next election.
        if (fresh) foreach (var party in parties) party.LeftGovernmentDay = -1;
        var reach = MathF.Max(0f, d.CoalitionMaxDistance);
        while (seats <= 0.5)
        {
            Party best = null;
            var bestApart = float.MaxValue;
            foreach (var party in parties)
            {
                if (members.Contains(party) || party.Status != PartyStatus.Legal || party.Role == PartyRole.Wing || !(party.Seats > 0f) ||
                    party.LeftGovernmentDay >= 0) continue;
                var j = IdeologyAt(plan, party);
                var apart = lead >= 0 && j >= 0 ? plan.Apart[lead * plan.Count + j] : 1f;
                if (apart > reach) continue;
                if (best is null || apart < bestApart ||
                    apart == bestApart && (party.Seats > best.Seats || party.Seats == best.Seats && string.CompareOrdinal(party.Id, best.Id) < 0))
                {
                    best = party;
                    bestApart = apart;
                }
            }
            if (best is null) break;
            members.Add(best);
            seats += best.Seats;
        }
        var majority = seats > 0.5;
        if (!majority) members.RemoveRange(kept, members.Count - kept);

        // The roles: the senior party rules, the members are partners, the rest are in opposition.
        var joined = _joined ??= new List<Party>(6);
        joined.Clear();
        var changed = false;
        foreach (var party in parties)
        {
            if (party == senior || party.Role == PartyRole.Wing) continue;
            if (members.Contains(party))
            {
                if (party.Role == PartyRole.Partner) continue;
                if (party.Role == PartyRole.Ruling) party.RulingSinceDay = -1;
                party.Role = PartyRole.Partner;
                party.PromiseId = "";
                joined.Add(party);
                changed = true;
            }
            else if (party.Role == PartyRole.Ruling)
            {
                party.Role = PartyRole.Opposition;
                party.RulingSinceDay = -1;
                party.PromiseId = "";
                party.Cohesion = M.Clamp01(party.Cohesion - (cause == RegimeCause.Election ? d.CohesionLostElection : d.CohesionLeaveGovernment));
                changed = true;
            }
            else if (party.Role == PartyRole.Partner)
            {
                LeaveGovernment(c, party);
                changed = true;
            }
        }
        if (senior.Role != PartyRole.Ruling)
        {
            senior.Role = PartyRole.Ruling;
            senior.RulingSinceDay = c.ElapsedDays;
            senior.Status = PartyStatus.Legal;
            senior.PromiseId = "";
            Events[(int)PartyEvent.RulingChanged]++;
            changed = true;
        }

        // The course: the ideology of a party in government nearest the government's seats.
        var target = n.Ideology ?? "";
        if (course) target = Course(c, n, plan, members);
        var moved = !string.Equals(target, n.Ideology, StringComparison.Ordinal);
        state.GoverningIdeology = target;
        if (moved && PoliticsCore.SetRegime(c, n, null, target, cause, partyId: senior.Id).Length == 0)
        {
            n.PoliticsChangedDay = c.ElapsedDays;
            NationalModifiers.Invalidate(n);
            Events[(int)PartyEvent.CourseChanged]++;
        }
        state.GoverningIdeology = n.Ideology ?? "";
        Office(n, senior);
        if (changed || moved || fresh) state.GovernmentFormedDay = c.ElapsedDays;
        // A government put together afresh knows whether it is a minority; one mended keeps seeking
        // (Maintain) until it has a majority again or its deadline passes.
        if (fresh) state.Minority = !majority;
        else if (majority) state.Minority = false;
        if (majority) state.CoalitionDeadlineDay = -1;
        if (fresh) state.SnapElectionDay = -1;

        if (count && (changed || moved || fresh))
        {
            Events[(int)PartyEvent.Government]++;
            GovernmentSizes[Math.Min(GovernmentSizes.Length - 1, members.Count)]++;
            if (members.Count > 1) Events[(int)PartyEvent.Coalition]++;
            if (!majority) Events[(int)PartyEvent.Minority]++;
        }
        if (joined.Count > 0 && count)
            c.Chronicle.Record(c, CoalitionKind, n.Id, -1, senior.NameKey, joined[0].NameKey);
        if (promises)
            foreach (var partner in joined) Condition(c, n, partner);
        if (changed || moved) c.MarkStrategicChange();
        return majority;
    }

    /// <summary>
    /// The course of a government (I.3.4): with one party, its ideology; with partners, the ideology of
    /// a member nearest the members' seat-weighted position (more seats, then the list's order on a
    /// tie), unless the course the country holds is a member's and no farther than IdeologyHysteresis
    /// beyond it. Distances are PoliticsCore.IdeologicalDistance's, from the positions.
    /// </summary>
    private static string Course(Campaign c, Nation n, Plan plan, List<Party> members)
    {
        var senior = members[0];
        if (members.Count == 1) return senior.Ideology;
        double economic = 0, authority = 0, weight = 0;
        foreach (var member in members)
        {
            var j = IdeologyAt(plan, member);
            if (j < 0 || !(member.Seats > 0f)) continue;
            economic += member.Seats * plan.Economic[j];
            authority += member.Seats * plan.Authority[j];
            weight += member.Seats;
        }
        if (!(weight > 0)) return senior.Ideology;
        economic /= weight;
        authority /= weight;
        Party best = null;
        var bestDistance = float.MaxValue;
        var current = float.NaN;
        foreach (var member in members)
        {
            var j = IdeologyAt(plan, member);
            if (j < 0) continue;
            var de = plan.Economic[j] - economic;
            var da = plan.Authority[j] - authority;
            var distance = (float)(Math.Sqrt(de * de + da * da) / 2.8284);
            if (string.Equals(member.Ideology, n.Ideology, StringComparison.Ordinal)) current = float.IsNaN(current) ? distance : MathF.Min(current, distance);
            if (best is null || distance < bestDistance || distance == bestDistance && member.Seats > best.Seats)
            {
                best = member;
                bestDistance = distance;
            }
        }
        if (best is null) return senior.Ideology;
        if (!float.IsNaN(current) && current <= bestDistance + MathF.Max(0f, c.Defines.IdeologyHysteresis)) return n.Ideology;
        return best.Ideology;
    }

    /// <summary>
    /// A new partner's condition (I.3.4, from the project "readability"): the first promise of its
    /// template's, then its ideology's list that the government already holds, or else may make - made
    /// through the same command the player's button issues. A partner with nothing it could ask for
    /// joins without a condition.
    /// </summary>
    private static void Condition(Campaign c, Nation n, Party partner)
    {
        if (!c.FeatureEnabled("government_promises")) return;
        if (partner.Template.Length > 0)
            foreach (var template in PartyCatalog.Templates)
                if (template.Id == partner.Template && Ask(c, n, partner, template.Promises)) return;
        Ask(c, n, partner, IdeologyCatalog.Of(partner.Ideology).Promises);
    }

    private static bool Ask(Campaign c, Nation n, Party partner, List<string> promises)
    {
        if (promises is null) return false;
        foreach (var id in promises)
        {
            if (PromiseCatalog.Find(id) is not { } definition) continue;
            if (!Holds(n, id))
            {
                if (GovernmentPromises.IsBlocked(c, n, definition)) continue;
                new MakePromiseCommand { IssuerId = n.Id, PromiseId = id }.Apply(c);
                if (!Holds(n, id)) continue;
            }
            partner.PromiseId = id;
            return true;
        }
        return false;
    }

    private static bool Holds(Nation n, string promiseId)
    {
        foreach (var promise in n.Promises)
            if (string.Equals(promise.Id, promiseId, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>
    /// A government promise came due (GovernmentPromises): a partner that joined on a kept one stays
    /// without a condition; on a broken one it leaves the government, and a government that is left
    /// short of a majority looks for another partner (I.3.4, «Распад коалиции»).
    /// </summary>
    public static void OnPromiseConcluded(Campaign c, Nation n, string promiseId, bool kept)
    {
        if (c is null || n?.Parties is not { Dormant: false, Parties: { Count: > 0 } parties } || string.IsNullOrEmpty(promiseId)) return;
        var left = false;
        foreach (var party in parties)
        {
            if (!string.Equals(party.PromiseId, promiseId, StringComparison.Ordinal)) continue;
            party.PromiseId = "";
            if (kept || party.Role != PartyRole.Partner) continue;
            LeaveGovernment(c, party);
            party.LeftGovernmentDay = c.ElapsedDays;
            Events[(int)PartyEvent.PartnerLeft]++;
            c.Chronicle.Record(c, PartnerLeftKind, n.Id, -1, party.NameKey, PromiseCatalog.Find(promiseId)?.Name ?? promiseId);
            left = true;
        }
        if (!left || !Enabled(c)) return;
        var plan = CurrentPlan();
        PartyScratch(plan.Count, plan.Values.Length, plan.Governments.Length);
        var form = FormAt(plan, n);
        Maintain(c, n, n.Parties, plan, form);
        Tally(c, n, n.Parties, plan, form);
    }

    /// <summary>
    /// The incumbent refused an election it lost (ElectionAction.RefuseResult): the government that
    /// was voted out stays as it stands. Without a majority of the new seats it is a minority
    /// government that seeks no partner - the party it kept from power among them - and calls no snap
    /// election until the next election.
    /// </summary>
    public static void OnResultRefused(Campaign c, Nation n)
    {
        if (!ElectsParties(c, n)) return;
        var state = n.Parties;
        if (!HasSeats(state)) return;
        state.CoalitionDeadlineDay = -1;
        state.SnapElectionDay = -1;
        state.Minority = !(GovernmentSeats(state) > 0.5f);
        c.MarkStrategicChange();
    }

    /// <summary>
    /// The government between elections, on each weekly review: seats for a multi-party country that
    /// has none; a course no party in government holds any more (its partner left) worked out again;
    /// a majority lost (a split, a partner gone) mended by the computer's rule, or else
    /// CoalitionDeadlineDays to find a partner and then a snap election in SnapElectionNoticeDays.
    /// </summary>
    private static void Maintain(Campaign c, Nation nation, PartySystemState state, Plan plan, int form)
    {
        if (!c.Defines.PartyElections || !Competes(plan, nation, form)) return;
        // A government voted out waits for its hand-over (ElectoralPolitics.Transfer) as it stands: it
        // takes in no partner, makes no promise and calls no snap election while the winner is about
        // to take office.
        if (nation.Elections is { TransferOnDay: >= 0 }) return;
        if (!HasSeats(state))
        {
            SeatFromSupport(c, nation, state, plan, form);
            return;
        }
        if (RulingOf(nation) is not { } ruling) return;
        var held = GovernmentHolds(state, nation.Ideology ?? "");
        if (held && (state.Minority || GovernmentSeats(state) > 0.5f))
        {
            if (!state.Minority) state.CoalitionDeadlineDay = -1;
            return;
        }
        if (!ElectionsGovern(c, nation))
        {
            // The player's country with the option off: it governs on what it has.
            if (!held && ruling.Ideology.Length > 0) Assemble(c, nation, state, plan, ruling, RegimeCause.Coalition, fresh: false, course: true, promises: false, count: false);
            state.Minority = true;
            return;
        }
        // The course is worked out again only when no party in government holds it any more: a
        // coalition mended keeps the course it had (it is put together "only when a government is").
        if (Assemble(c, nation, state, plan, ruling, RegimeCause.Coalition, fresh: false, course: !held, promises: true, count: true) || state.Minority)
            return;
        var day = c.ElapsedDays;
        if (state.CoalitionDeadlineDay < 0)
        {
            state.CoalitionDeadlineDay = day + Math.Max(1, c.Defines.CoalitionDeadlineDays);
            return;
        }
        if (day < state.CoalitionDeadlineDay) return;
        // No partner found in time: the country goes to the polls early.
        var snap = day + Math.Max(1, c.Defines.SnapElectionNoticeDays);
        state.SnapElectionDay = snap;
        state.CoalitionDeadlineDay = -1;
        state.Minority = true;
        if (nation.NextElectionDay < 0 || nation.NextElectionDay > snap) nation.NextElectionDay = snap;
        Events[(int)PartyEvent.SnapElection]++;
        c.Chronicle.Record(c, SnapKind, nation.Id, -1, ruling.NameKey);
        c.MarkStrategicChange();
    }

    // ---- reading them -------------------------------------------------------------------------------

    /// <summary>
    /// The chamber from the seats (ParliamentaryPolitics, I.3.4): the share of the seats the ruling
    /// party and its partners hold, and Σ seats · dovish of the parties' ideologies, the floor under
    /// the peace caucus. False where the parties hold no seats (elections from parties off, a form
    /// without competing parties, a country not seeded yet).
    /// </summary>
    public static bool Seated(Campaign c, Nation n, out float government, out float dovish)
    {
        var seated = Seated(c, n, out government, out var governmentDoves, out var oppositionDoves);
        dovish = governmentDoves + oppositionDoves;
        return seated;
    }

    /// <summary>
    /// The same, with the seats' doves where they sit: Σ seats · dovish of the parties in government
    /// and of the parties outside it, each as a share of all the seats.
    /// </summary>
    public static bool Seated(Campaign c, Nation n, out float government, out float governmentDoves, out float oppositionDoves)
    {
        government = governmentDoves = oppositionDoves = 0f;
        if (c is null || !c.Defines.PartyElections || !Enabled(c) || n?.Parties?.Parties is not { Count: > 0 } parties) return false;
        double total = 0, inGovernment = 0, doves = 0, outDoves = 0;
        foreach (var party in parties)
        {
            if (!(party.Seats > 0f)) continue;
            total += party.Seats;
            var dove = party.Seats * M.Clamp01(IdeologyCatalog.Of(party.Ideology).Dovish);
            if (party.Role is PartyRole.Ruling or PartyRole.Partner)
            {
                inGovernment += party.Seats;
                doves += dove;
            }
            else outDoves += dove;
        }
        if (!(total > 0)) return false;
        government = (float)(inGovernment / total);
        governmentDoves = (float)(doves / total);
        oppositionDoves = (float)(outDoves / total);
        return true;
    }

    /// <summary>
    /// The poll in the last PollDays before an election (I.3.4): each legal party's share of the legal
    /// parties' support and its spread ±ElectionNoise · √S; the roll itself is never shown. Largest
    /// first; empty outside the window or where the parties fight no elections. Allocates its answer.
    /// </summary>
    public static List<(Party Party, float Share, float Spread)> Poll(Campaign c, Nation n)
    {
        var list = new List<(Party Party, float Share, float Spread)>();
        if (!ElectsParties(c, n) || n.NextElectionDay < c.ElapsedDays || n.NextElectionDay - c.ElapsedDays > Math.Max(0, c.Defines.PollDays)) return list;
        double legal = 0;
        foreach (var party in n.Parties.Parties)
            if (party.Status == PartyStatus.Legal && party.Role != PartyRole.Wing) legal += MathF.Max(0f, party.Support);
        if (!(legal > 0)) return list;
        foreach (var party in n.Parties.Parties)
        {
            if (party.Status != PartyStatus.Legal || party.Role == PartyRole.Wing) continue;
            var support = MathF.Max(0f, party.Support);
            list.Add((party, (float)(support / legal), (float)(MathF.Max(0f, c.Defines.ElectionNoise) * MathF.Sqrt(support) / legal)));
        }
        list.Sort(static (a, b) => b.Share.CompareTo(a.Share) is var by && by != 0 ? by : string.CompareOrdinal(a.Party.Id, b.Party.Id));
        return list;
    }

    /// <summary>The parties in government: the ruling party first, then its partners by seats. Allocates its answer; for windows.</summary>
    public static List<Party> GovernmentOf(Nation n)
    {
        var list = new List<Party>(4);
        if (n?.Parties is not { Dormant: false, Parties: { } parties }) return list;
        foreach (var party in parties) if (party.Role == PartyRole.Ruling) list.Add(party);
        var start = list.Count;
        foreach (var party in parties) if (party.Role == PartyRole.Partner) list.Add(party);
        list.Sort(start, list.Count - start, Comparer<Party>.Create(static (a, b) => b.Seats.CompareTo(a.Seats) is var by && by != 0 ? by : string.CompareOrdinal(a.Id, b.Id)));
        return list;
    }
}
