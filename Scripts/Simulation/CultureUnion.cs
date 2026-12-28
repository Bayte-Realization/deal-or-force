using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>Relations at or above this may open union talks between kindred peoples.</summary>
    public float CultureUnionMinimumOpinion { get; set; } = 0f;
    /// <summary>How often the kindred map is reviewed for consolidation, in days.</summary>
    public int CultureUnionReviewDays { get; set; } = 30;
    /// <summary>No unions before the bookmark world has settled.</summary>
    public int CultureUnionEarliestDay { get; set; } = 365;
    /// <summary>Relations a partner wants before it signs itself away, on top of the minimum.</summary>
    public float CultureUnionAcceptanceOpinion { get; set; } = 20f;

    /// <summary>
    /// The most regions a country can have and still join a kindred neighbour by consent, unless it
    /// was born in play. A union is for the scattered pieces of one people, not for nations.
    /// </summary>
    public int CultureUnionMaxJoinerRegions { get; set; } = 3;
}

/// <summary>
/// Kindred one-region states joining into one country, by consent.
///
/// Rises and referendums scatter a people across a handful of single-region states that
/// share a flag's people and nothing else - and the map reads as confetti. Where the
/// formable unions cover the classic cases (Germany, the Samoas), this covers the small
/// ones: a state may propose to a KINDRED neighbour - the same people, at peace, relations
/// not hostile - that they become one country. The smaller joins the larger: ground, people
/// and treasury move; the joining state's tag retires the way an absorbed belligerent's does.
///
/// The AI pursues this the way such unions actually happen. A healthy kindred neighbour is
/// courted - it signs when relations are warm. A failing one (stability collapsing, treasury
/// drained) signs at mere neutrality: joining the kin beat is better than rotting alone. The
/// war path is deliberately absent - this is the diplomatic door; conquest of kin is the
/// warmaking system's business and already exists.
/// </summary>
public static class CultureUnion
{
    public static string CooldownKey(int initiator) => "culture_union:" + initiator;

    /// <summary>
    /// The computer's proposal to a player, remembered on the player's country for
    /// <see cref="PlayerOfferDays"/>: the same question is not put to the same person every month.
    /// </summary>
    public static string OfferKey(int initiator) => "culture_union_offer:" + initiator;

    /// <summary>How long a country nobody plays waits before proposing to the same player again.</summary>
    public const int PlayerOfferDays = 365;

    /// <summary>How long a country that said no is not asked again by the same country (Refusal reports it).</summary>
    public const int DeclineDays = 180;

    /// <summary>How long a proposal waits on a player's desk.</summary>
    public const int ProposalExpiryDays = 30;

    /// <summary>
    /// The same people is the whole premise: the main people of both. Sharing any one of their
    /// peoples made every country of several a bridge - Switzerland, German, French and Italian,
    /// joined France, and the union then took Germany and Italy as kin of its own.
    /// </summary>
    public static bool SamePeople(Nation a, Nation b)
    {
        if (a is null || b is null) return false;
        var mine = DemographyCatalog.PrimaryCulture(a.Tag);
        var theirs = DemographyCatalog.PrimaryCulture(b.Tag);
        return !string.IsNullOrWhiteSpace(mine) && string.Equals(mine, theirs, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>An authored faction has a parent for civil claims, but existed before play began.</summary>
    public static bool BornInPlay(Nation nation) =>
        nation is not null && string.IsNullOrEmpty(nation.FactionId) &&
        (!string.IsNullOrEmpty(nation.FoundNameKind) || nation.SecededFromId >= 0 || nation.ReleasedFromId >= 0);

    /// <summary>A union of neighbours: any of the partner's regions touching the initiator's ground.</summary>
    public static bool SharesBorder(Campaign c, Nation initiator, Nation partner)
    {
        foreach (var state in c.StatesOf(partner))
            if (TerritorialCoherence.TouchesOwnedGround(c, initiator, state.MapIndex)) return true;
        return false;
    }

    public static string Refusal(Campaign c, Nation initiator, Nation partner)
    {
        if (c is null || initiator is null || partner is null || initiator.Id == partner.Id)
            return Loc.Get("Choose a kindred country to unite with.");
        if (!c.FeatureEnabled("culture_union") || c.ProvinceMap is null) return Loc.Get("Cultural unions are disabled in this scenario.");
        if (!SamePeople(initiator, partner)) return Loc.Get("A union of peoples needs peoples that are the same.");
        if (c.Fallen.Contains(initiator.Id) || c.Fallen.Contains(partner.Id) ||
            initiator.Population <= 0 || partner.Population <= 0)
            return Loc.Get("Both countries must be alive to unite.");
        if (initiator.IsSubject || partner.IsSubject || initiator.Movement is not null || partner.Movement is not null)
            return Loc.Get("Both countries must be sovereign to unite by consent.");
        if (CampaignDiplomacy.AtWar(c, initiator.Id, partner.Id))
            return Loc.Get("Union is a peace-time act; neither country may be at war.");
        var liveWars = Warfare.LiveWars(c);
        for (var wi = 0; wi < liveWars.Count; wi++)
        {
            var w = liveWars[wi];
            if (!w.Ended && (w.Involves(initiator.Id) || w.Involves(partner.Id)))
                return Loc.Get("Union is a peace-time act; neither country may be at war.");
        }
        if (partner.IsHuman && c.HumanSeats.Count > 1) return Loc.Get("Human countries cannot merge in multiplayer.");
        if ((CampaignDiplomacy.Peek(c, initiator.Id, partner.Id)?.Opinion ?? 0f) < c.Defines.CultureUnionMinimumOpinion)
            return Loc.Get("Relations must not be hostile before union talks.");
        if (initiator.Stability < 0.40f || partner.Stability < 0.30f)
            return Loc.Get("Both governments need enough standing to carry a union.");
        if (!SharesBorder(c, initiator, partner))
            return Loc.Get("The countries must share a border to become one.");
        var joiner = partner.Population > initiator.Population ? initiator : partner;
        if (!BornInPlay(joiner) && c.StatesOf(joiner).Length > c.Defines.CultureUnionMaxJoinerRegions)
            return Loc.Get("A nation of this size does not sign itself away; a union is for the scattered pieces of one people.");
        if (partner.DecisionAvailableDay.TryGetValue(CooldownKey(initiator.Id), out var until) && until > c.ElapsedDays)
            return Loc.Get("This country declined recently; give it time.");
        return "";
    }

    /// <summary>
    /// Whether the country asked says yes - the rule the computer has always used for itself, now asked
    /// of whoever is asked. The smaller of the two is the one that signs itself away (Unite): it signs when
    /// relations are warm, or at mere neutrality when it is failing and the kin state is steady. The larger
    /// gives nothing up and says yes to any union the rules allow.
    /// </summary>
    public static bool Consents(Campaign c, Nation asker, Nation answerer)
    {
        if (c is null || asker is null || answerer is null || asker.Id == answerer.Id) return false;
        // Unite: the one asked joins unless it is the larger.
        if (answerer.Population <= asker.Population)
        {
            var opinion = CampaignDiplomacy.Peek(c, asker.Id, answerer.Id)?.Opinion ?? 0f;
            var wantsIt = opinion >= c.Defines.CultureUnionAcceptanceOpinion ||
                (answerer.Stability < 0.35f && asker.Stability > 0.55f);
            if (!wantsIt) return false;
        }
        return Refusal(c, asker, answerer).Length == 0;
    }

    /// <summary>
    /// Propose a union. A country somebody plays finds the proposal on its desk (the answer re-checks
    /// <see cref="Refusal"/>); one nobody plays answers at once by <see cref="Consents"/>, and a "no" is
    /// remembered for <see cref="DeclineDays"/>, which Refusal then reports.
    /// </summary>
    public static UnionAnswer Propose(Campaign c, Nation initiator, Nation partner, out string result)
    {
        result = Refusal(c, initiator, partner);
        if (result.Length != 0) return UnionAnswer.Refused;
        if (PeacefulFormation.HumanControlled(c, partner))
        {
            if (Proposed(c, initiator, partner))
            {
                result = Loc.Format("{0} is considering the proposal.", partner.DisplayName);
                return UnionAnswer.Refused;
            }
            RaiseProposal(c, initiator, partner);
            result = Loc.Format("The proposal is with {0}.", partner.DisplayName);
            return UnionAnswer.Asked;
        }
        if (Consents(c, initiator, partner))
        {
            var joined = partner.Population > initiator.Population ? initiator : partner;
            var name = joined.DisplayName;
            if (Unite(c, initiator, partner))
            {
                result = Loc.Format("{0} has joined the union.", name);
                return UnionAnswer.Accepted;
            }
            result = Loc.Get("The union could not be concluded.");
            return UnionAnswer.Refused;
        }
        partner.DecisionAvailableDay[CooldownKey(initiator.Id)] = c.ElapsedDays + DeclineDays;
        c.MarkStrategicChange();
        DiagnosticLogs.Write("simulation",
            $"CULTURE_UNION_DECLINED initiator={initiator.Tag} partner={partner.Tag} day={c.ElapsedDays}");
        result = Loc.Format("{0} declines the union.", partner.DisplayName);
        return UnionAnswer.Declined;
    }

    private static bool Proposed(Campaign c, Nation initiator, Nation partner)
    {
        foreach (var e in c.PendingEvents)
        {
            if (e.NationId != partner.Id || e.ExpiresDay <= c.ElapsedDays) continue;
            foreach (var o in e.Options)
                if (o.CultureUnionFounderId == initiator.Id) return true;
        }
        return false;
    }

    private static void RaiseProposal(Campaign c, Nation initiator, Nation partner)
    {
        var weJoin = partner.Population <= initiator.Population;
        var id = c.PendingEvents.Count == 0 ? 1 : c.PendingEvents.Max(e => e.Id) + 1;
        c.PendingEvents.Add(new PendingCampaignEvent
        {
            Id = id,
            NationId = partner.Id,
            CreatedDay = c.ElapsedDays,
            ExpiresDay = c.ElapsedDays + ProposalExpiryDays,
            Title = Loc.Format("{0} proposes one country for one people", initiator.DisplayName),
            Description = weJoin
                ? Loc.Format("{0} and we are one people. It proposes that we become one country: our land, treasury, armies and institutions would join it, and we would govern the united country from its capital.", initiator.DisplayName)
                : Loc.Format("{0} and we are one people. It proposes to join us: its land, treasury, armies and institutions would become ours.", initiator.DisplayName),
            Options = new[]
            {
                new CampaignEventOption
                {
                    Title = "Become one country",
                    Consequence = weJoin ? "Our country joins theirs, and we govern the union." : "Their country joins ours.",
                    CultureUnionFounderId = initiator.Id
                },
                new CampaignEventOption
                {
                    Title = "Remain two countries",
                    Consequence = "Decline the union."
                }
            }
        });
        partner.DecisionAvailableDay[OfferKey(initiator.Id)] = c.ElapsedDays + PlayerOfferDays;
        c.MarkStrategicChange();
    }

    /// <summary>The smaller country joins the larger; the tags and books of the joiner retire.</summary>
    public static bool Unite(Campaign c, Nation initiator, Nation partner)
    {
        if (Refusal(c, initiator, partner).Length != 0) return false;
        if (partner.Population > initiator.Population) (initiator, partner) = (partner, initiator);
        var map = c.ProvinceMap;
        var provinces = new List<int>();
        foreach (var state in c.StatesOf(partner))
        {
            foreach (var province in map.ProvincesOfState(state.MapIndex))
                if (map.ProvinceToNation[province] == (ushort)partner.MapIndex && !map.IsWater(province))
                    provinces.Add(province);
        }
        if (provinces.Count == 0) return false;

        var place = partner.DisplayName;
        // The whole country joins, as every union by consent does (PeacefulFormation.IntegratePartner):
        // treasury and debts, armies and fleets, research, its own subjects, and the seat of a person
        // who played it. Moving the land alone left the joiner's money and divisions with a country of
        // no ground, where they vanished.
        PeacefulFormation.IntegratePartner(c, initiator, partner);
        partner.DecisionAvailableDay.Clear();
        initiator.DecisionAvailableDay.Remove(CooldownKey(initiator.Id));
        foreach (var other in c.Nations)
            other.DecisionAvailableDay.Remove(CooldownKey(partner.Id));
        c.Chronicle.Record(c, "culture_union", initiator.Id, partner.Id, place);
        DiagnosticLogs.Write("simulation",
            $"CULTURE_UNION initiator={initiator.Tag} joined={partner.Tag} regions={provinces.Count} day={c.ElapsedDays}");
        c.MarkMapChanged();
        c.MarkStrategicChange();
        return true;
    }

    /// <summary>Monthly, staggered: the larger of two kindred neighbours proposes to the smaller.
    /// A thriving neighbour signs when relations are genuinely warm; a failing one signs at
    /// mere neutrality, because the kin state is the better fate. Nothing is proposed across
    /// a war or a grudge.</summary>
    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    /// <summary>The same union pass, yielded between kindred countries.</summary>
    public static IEnumerable<int> TickStages(Campaign c)
    {
        if (c is null || !MechanicFeatures.SystemEnabled(c, nameof(CultureUnion))) yield break;
        if (c.ProvinceMap is null || c.ElapsedDays < c.Defines.CultureUnionEarliestDay) yield break;
        if (c.ElapsedDays % Math.Max(1, c.Defines.CultureUnionReviewDays) != 0) yield break;

        var eligible = KindredList(c);
        var bornInPlayByCulture = new Dictionary<string, List<Nation>>(StringComparer.OrdinalIgnoreCase);
        for (var j = 0; j < eligible.Count; j++)
        {
            var partner = eligible[j];
            // A state of 2024 does not dissolve itself into a kindred neighbour on its own
            // initiative; the pieces a people was scattered into by the game's own risings do.
            if (!BornInPlay(partner)) continue;
            var culture = DemographyCatalog.PrimaryCulture(partner.Tag);
            if (string.IsNullOrWhiteSpace(culture)) continue;
            if (!bornInPlayByCulture.TryGetValue(culture, out var list))
                bornInPlayByCulture[culture] = list = new List<Nation>();
            list.Add(partner);
        }
        // A person's country born in play is proposed to as well: the proposal goes on its desk, once a
        // year at most from the same country. With nobody playing nothing is added, and the world runs
        // exactly as it always has.
        var played = c.NobodyPlays ? null : AddPlayedKin(c, bornInPlayByCulture);
        if (bornInPlayByCulture.Count == 0) yield break;

        var ticked = 0;
        for (var i = 0; i < eligible.Count; i++)
        {
            var initiator = eligible[i];
            if (c.Fallen.Contains(initiator.Id)) continue;
            var myCulture = DemographyCatalog.PrimaryCulture(initiator.Tag);
            if (string.IsNullOrWhiteSpace(myCulture) ||
                !bornInPlayByCulture.TryGetValue(myCulture, out var partners)) continue;
            if (++ticked % 8 == 0 || Campaign.StageOverdue()) yield return 0;
            for (var j = 0; j < partners.Count; j++)
            {
                var partner = partners[j];
                if (partner.Id == initiator.Id || c.Fallen.Contains(partner.Id)) continue;
                if (partner.Population > initiator.Population) continue;
                if (played is not null && played.Contains(partner.Id))
                {
                    // The person answers for their country; the computer only decides whether to ask.
                    if (partner.DecisionAvailableDay.GetValueOrDefault(OfferKey(initiator.Id)) > c.ElapsedDays) continue;
                    if (Propose(c, initiator, partner, out _) == UnionAnswer.Asked) break;
                    continue;
                }
                var opinion = CampaignDiplomacy.Peek(c, initiator.Id, partner.Id)?.Opinion ?? 0f;
                if (opinion < c.Defines.CultureUnionMinimumOpinion) continue;
                // The partner's answer, by the rule every proposal is answered by.
                if (!Consents(c, initiator, partner)) continue;
                if (Unite(c, initiator, partner)) break;
            }
        }
    }

    /// <summary>
    /// The countries people play that may be proposed to: sovereign, at peace, born in play. Added to the
    /// partner lists after the computer's own, so a person is asked only by a country that found no
    /// partner of its own this month. Returns their ids.
    /// </summary>
    private static HashSet<int> AddPlayedKin(Campaign c, Dictionary<string, List<Nation>> byCulture)
    {
        var played = new HashSet<int>();
        var liveWars = Warfare.LiveWars(c);
        foreach (var seat in c.HumanSeats)
        {
            var n = c.NationById(seat);
            if (n is null || played.Contains(n.Id) || !PeacefulFormation.HumanControlled(c, n) || n.IsSubject ||
                n.Movement is not null || n.Population <= 0 || c.Fallen.Contains(n.Id) || !BornInPlay(n)) continue;
            var fighting = false;
            for (var wi = 0; wi < liveWars.Count && !fighting; wi++)
                fighting = !liveWars[wi].Ended && liveWars[wi].Involves(n.Id);
            if (fighting) continue;
            var culture = DemographyCatalog.PrimaryCulture(n.Tag);
            if (string.IsNullOrWhiteSpace(culture)) continue;
            if (!byCulture.TryGetValue(culture, out var list)) byCulture[culture] = list = new List<Nation>();
            list.Add(n);
            played.Add(n.Id);
        }
        return played;
    }

    /// <summary>Independent AI countries, the largest first - the large propose, the small answer.</summary>
    private static List<Nation> KindredList(Campaign c)
    {
        var atWar = new HashSet<int>();
        var liveWars = Warfare.LiveWars(c);
        for (var wi = 0; wi < liveWars.Count; wi++)
        {
            var w = liveWars[wi];
            if (w.Ended) continue;
            atWar.Add(w.AttackerId);
            atWar.Add(w.DefenderId);
            foreach (var ally in w.AttackerAllies) atWar.Add(ally);
            foreach (var ally in w.DefenderAllies) atWar.Add(ally);
        }
        var list = new List<Nation>();
        var active = c.ActiveNations;
        for (var i = 0; i < active.Count; i++)
        {
            var n = active[i];
            if (n.IsHuman || n.IsSubject || n.Movement is not null || n.Population <= 0 ||
                c.Fallen.Contains(n.Id) || atWar.Contains(n.Id)) continue;
            list.Add(n);
        }
        list.Sort(static (a, b) =>
        {
            var cmp = b.Population.CompareTo(a.Population);
            return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
        });
        return list;
    }
}

/// <summary>
/// Propose the union of two kindred countries (CultureUnion.Propose). Nothing is concluded without the
/// other side's consent: a country nobody plays answers at once, a player's finds it on their desk.
/// </summary>
public sealed class CultureUnionCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int PartnerId { get; init; }
    public UnionAnswer Answer { get; private set; } = UnionAnswer.Refused;
    /// <summary>Whether the two became one country now.</summary>
    public bool Changed => Answer == UnionAnswer.Accepted;
    public string Result { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        Answer = CultureUnion.Propose(campaign, campaign?.NationById(IssuerId), campaign?.NationById(PartnerId), out var result);
        Result = result;
    }
}
