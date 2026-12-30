using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>What a country that leaves a coalition war early leaves behind it.</summary>
public enum SeparatePeaceTerms
{
    /// <summary>It goes home, and every province between it and the other side goes back to its owner.</summary>
    WhiteExit,
    /// <summary>The other side keeps what it holds of the leaver - the peace of Brest-Litovsk.</summary>
    Concede,
    /// <summary>The leaver pays the other side's leader to let it go.</summary>
    Indemnity,
    /// <summary>The other side pays the leaver to go: a coalition split with money.</summary>
    Bought
}

/// <summary>One member that left a war before it ended, and on what terms.</summary>
public sealed class SeparatePeaceRecord
{
    public int NationId;
    public int WithId;
    public int Day;
    public SeparatePeaceTerms Terms;
    public bool SwitchedSides;
    public float Payment;
    public int ProvincesCeded;
    /// <summary>Provinces the country leaving took from the other side (SeparatePeace.SignWritten).</summary>
    public int ProvincesGained;
    /// <summary>The treaty in one sentence, in the language it was signed in; empty in older saves.</summary>
    public string Summary = "";
    /// <summary>That language (Loc.Language), so a screen in another language falls back to its own words.</summary>
    public string SummaryLanguage = "";
}

public sealed partial class StrategicWar
{
    /// <summary>
    /// Members that made their own peace and left while the war went on (SeparatePeace). Public
    /// readonly, like the allies, because the save populates rather than replaces.
    /// </summary>
    public readonly List<SeparatePeaceRecord> SeparatePeaces = new();
}

public sealed partial class Defines
{
    public bool SeparatePeaceEnabled { get; set; } = true;
    /// <summary>Days a war must have lasted before a member may leave it on its own.</summary>
    public int SeparatePeaceMinimumDays { get; set; } = 60;
    public int SeparatePeaceTruceDays { get; set; } = PeaceConference.StandardTruceDays;
    /// <summary>How badly a member must want out (0-100, SeparatePeace.Wish) before a government nobody plays asks.</summary>
    public float SeparatePeaceAiThreshold { get; set; } = 50f;
    /// <summary>And past this, with its side losing and the other side closer to it, it changes sides.</summary>
    public float SeparatePeaceSwitchThreshold { get; set; } = 82f;
    /// <summary>Share of the payer's GDP an indemnity or a bribe costs.</summary>
    public float SeparatePeaceIndemnityShare { get; set; } = .02f;
    public float SeparatePeaceBribeShare { get; set; } = .015f;
    /// <summary>The side it left loses this much war support for every whole of its own strength that left.</summary>
    public float SeparatePeaceCoalitionMorale { get; set; } = .25f;
    /// <summary>A war-weary country is glad of the peace; a resolved one resents it.</summary>
    public float SeparatePeaceStabilityShift { get; set; } = .04f;
    /// <summary>Share of GDP a war leader pays a wavering ally to stay, and the support it buys.</summary>
    public float SeparatePeaceSubsidyShare { get; set; } = .004f;
    public float SeparatePeaceSubsidySupport { get; set; } = .06f;
    public int SeparatePeaceCooldownDays { get; set; } = 120;
}

/// <summary>
/// Leaving a coalition war before it ends.
///
/// A war joined through an alliance used to hold every member until the leaders settled it:
/// Romania in a war Russia was losing had no way out but Russia's peace. Now a member - never a
/// leader, whose peace is the war's own (PeaceNegotiation) - can make its own with the other
/// side, on four kinds of terms, and the war goes on without it. What follows is the politics of
/// it: the allies left behind remember (`separate_peace_betrayal`), the alliance breaks, a defence
/// pact loses cohesion, the coalition's war support drops by the share of its strength that left,
/// and a weary home front is glad. The other side can buy a member out; a leader can pay a
/// wavering ally to stay; and a member losing badly beside a coalition it no longer believes in
/// can change sides. One path for players and for governments nobody plays (AI parity).
/// </summary>
public static partial class SeparatePeace
{
    public static bool IsLeader(StrategicWar war, int nationId) => war.AttackerId == nationId || war.DefenderId == nationId;

    /// <summary>Why this member cannot leave this war on its own, or an empty string when it can.</summary>
    public static string Refusal(Campaign c, StrategicWar war, int memberId)
    {
        if (c?.Defines is not { SeparatePeaceEnabled: true } d) return Loc.Get("Separate peace is switched off.");
        if (war is null || war.Ended) return Loc.Get("That war is over.");
        var member = c.NationById(memberId);
        if (member is null || !war.Involves(memberId)) return Loc.Get("Not in that war.");
        // A leader may go too, when somebody on its side carries the war on (France in 1940); a civil
        // war, and a side with nobody else in it, end only with a peace for the whole side.
        // The leader may be the member itself, or a dependency that would leave with it (Bloc).
        if ((!d.SeparatePeaceLeaderMayLeave || war.CivilConflict) &&
            (IsLeader(war, memberId) || Bloc(c, war, memberId).Any(id => IsLeader(war, id))))
            return Loc.Get("A war's leader ends it with a peace for its whole side.");
        if (Successor(c, war, memberId) < 0)
            return Loc.Get("Nobody on its side would carry the war on: it ends with a peace for the whole side.");
        if (c?.Defines is { ForcePeaceOnTotalOccupationOrFullScore: true } && PeaceNegotiation.IsTotallyOccupiedInWar(c, war, member))
            return "";
        if (c.ElapsedDays - war.StartedDay < Math.Max(0, d.SeparatePeaceMinimumDays))
            return Loc.Format("The war has not lasted {0} days", d.SeparatePeaceMinimumDays);
        // A dependency that came on its overlord's orders goes home on them too.
        if (member.IsSubject && war.Involves(member.OverlordId) && !war.Opposes(member.Id, member.OverlordId) &&
            SubjectCatalog.Of(member.SubjectType) is { } kind && (kind.DraggedIntoWars || kind.JoinsWars))
            return Loc.Format("It answers to {0}, who is still fighting.", c.NationById(member.OverlordId)?.DisplayName ?? "?");
        return "";
    }

    /// <summary>How much a member's own strength is of its side's (0-1): what leaving takes away.</summary>
    public static float Weight(Campaign c, StrategicWar war, int memberId)
    {
        var attacking = war.IsAttacking(memberId);
        var side = new HashSet<int>(war.Side(attacking));
        float own = 0f, total = 0f;
        foreach (var army in c.Armies)
        {
            if (!side.Contains(army.NationId)) continue;
            total += army.Divisions;
            if (army.NationId == memberId) own += army.Divisions;
        }
        if (total <= 0f)
        {
            long people = 0, ownPeople = 0;
            foreach (var id in side) people += c.NationById(id)?.Population ?? 0;
            ownPeople = c.NationById(memberId)?.Population ?? 0;
            return people <= 0 ? 0f : Math.Clamp(ownPeople / (float)people, 0f, 1f);
        }
        return Math.Clamp(own / total, 0f, 1f);
    }

    /// <summary>Share of the member's own provinces the other side holds.</summary>
    public static float OccupiedShare(Campaign c, StrategicWar war, Nation member)
    {
        var map = c.ProvinceMap;
        var controls = c.ProvinceController;
        if (map is null || controls is null || member.MapIndex <= 0) return 0f;
        var own = 0;
        var held = 0;
        var byMap = c.NationsByMapIndex();
        for (var p = 1; p <= map.ProvinceCount && p < controls.Length; p++)
        {
            if (map.ProvinceToNation[p] != member.MapIndex) continue;
            own++;
            var controller = controls[p];
            if (controller != member.MapIndex && byMap.TryGetValue(controller, out var holder) && war.Opposes(member.Id, holder.Id)) held++;
        }
        return own == 0 ? 0f : held / (float)own;
    }

    /// <summary>
    /// How badly a member wants out of the war, 0-100: a tired public, a losing side, its own land
    /// under the enemy, a long war, and little left binding it to the leader it came in behind.
    /// </summary>
    public static float Wish(Campaign c, StrategicWar war, Nation member)
    {
        if (member is null || war is null || war.Ended || !war.Involves(member.Id)) return 0f;
        var leading = TakesLeaderOut(c, war, member.Id);
        if (leading && (c?.Defines is not { SeparatePeaceLeaderMayLeave: true } || war.CivilConflict)) return 0f;
        if (c?.Defines is { ForcePeaceOnTotalOccupationOrFullScore: true } && PeaceNegotiation.IsTotallyOccupiedInWar(c, war, member))
            return 100f;
        var attacking = war.IsAttacking(member.Id);
        var sideScore = attacking ? war.WarScore : -war.WarScore;
        var leaderId = attacking ? war.AttackerId : war.DefenderId;
        // A leader is bound by nothing but its own war: no leader to be loyal to, and the war is its own.
        var bond = IsLeader(war, member.Id) ? null : CampaignDiplomacy.Peek(c, member.Id, leaderId);
        var years = (c.ElapsedDays - war.StartedDay) / 365f;
        var wish = (1f - Math.Clamp(member.WarSupport, 0f, 1f)) * 40f
                 + Math.Clamp(-sideScore * .5f, 0f, 30f)
                 + Math.Clamp(OccupiedShare(c, war, member) * 60f, 0f, 30f)
                 + Math.Clamp(years * 5f, 0f, 15f)
                 + WarWeariness.Weariness(c, war) * .2f
                 - Math.Clamp((bond?.Opinion ?? 0f) / 4f, -10f, 25f);
        // Somebody else's war far from home: no border with any enemy and none of its own ground lost.
        // A leader's war is its own, wherever it is fought.
        if (!leading && !war.EnemiesOf(member.Id).Any(enemy => c.NationById(enemy) is { } e &&
                CampaignDiplomacy.SharesLandBorder(c, member.MapIndex, e.MapIndex)) && OccupiedShare(c, war, member) <= 0f)
            wish += 12f;
        // And a war it can no longer pay for.
        if (member.Treasury < 0f) wish += 10f;
        if (bond?.Stance == DiplomaticStance.Allied) wish -= 10f;
        if (!leading && InternationalOrganizations.DefencePartners(c, member.Id).Contains(leaderId)) wish -= 8f;
        if (leading) wish -= Math.Max(0f, c.Defines.SeparatePeaceLeaderWishPenalty);
        // A war the member is fighting for its own ground is not somebody else's war.
        if (war.ClaimedStateMapIndex >= 0 && c.States.Find(s => s.MapIndex == war.ClaimedStateMapIndex) is { } goal &&
            goal.NationMapIndex == member.MapIndex) wish -= 25f;
        return Math.Clamp(wish, 0f, 100f);
    }

    /// <summary>
    /// How willing the other side's leader is to let this member go on these terms, 0-100: the standing
    /// terms written out as a treaty (Draft) and weighed the way every separate peace is weighed
    /// (OtherSideBalance), 50 being the line where it signs.
    /// </summary>
    public static float Acceptance(Campaign c, StrategicWar war, int memberId, SeparatePeaceTerms terms)
    {
        if (Refusal(c, war, memberId).Length > 0) return 0f;
        var member = c.NationById(memberId);
        var enemyLeader = c.NationById(war.EnemyLeaderOf(memberId));
        if (member is null || enemyLeader is null) return 0f;
        var rounded = Round(c, war, Draft(c, war, memberId, terms));
        if (SeparateLandBudget.Measure(c, rounded).Over) return 0f;
        if (terms == SeparatePeaceTerms.Concede && c.Defines.ForcePeaceOnTotalOccupationOrFullScore &&
            PeaceNegotiation.IsTotallyOccupiedInWar(c, war, member)) return 100f;
        var value = Math.Clamp(50f + OtherSideBalance(c, war, rounded), 0f, 100f);
        return enemyLeader.IsHuman ? value : AiTemper.Accepting(c, value);
    }

    /// <summary>Whether the member's armies hold any ground of the side it is fighting in this war.</summary>
    public static bool HoldsEnemyGround(Campaign c, StrategicWar war, Nation member)
    {
        var controls = c.ProvinceController;
        if (controls is null) return false;
        foreach (var province in war.OriginalController.Keys)
            if (province > 0 && province < controls.Length && controls[province] == member.MapIndex) return true;
        return false;
    }

    /// <summary>What a member gets out of these terms on top of wanting out, for a member nobody plays deciding an offer.</summary>
    public static float MemberGain(SeparatePeaceTerms terms) => terms switch
    {
        SeparatePeaceTerms.Bought => 20f,
        SeparatePeaceTerms.WhiteExit => 5f,
        SeparatePeaceTerms.Indemnity => -10f,
        _ => -20f
    };

    /// <summary>
    /// The member leaves the war on these standing terms; with <paramref name="switchSides"/> it joins the
    /// other side of the same war straight away. The terms are written out as a treaty (Draft) and signed
    /// the way every separate peace is (SignWritten). The caller has already had the answer - a player's
    /// yes, or a government's own weighing - so the treaty is not weighed again here.
    /// </summary>
    public static bool Sign(Campaign c, StrategicWar war, int memberId, SeparatePeaceTerms terms, bool switchSides = false)
    {
        if (c is null || war is null || Refusal(c, war, memberId).Length > 0) return false;
        return SignWritten(c, war, Draft(c, war, memberId, terms, switchSides), checkWillingness: false);
    }

    /// <summary>A war leader pays a wavering ally to stay in: cash for its treasury, a little resolve for its public.</summary>
    public static string Subsidise(Campaign c, StrategicWar war, int payerId, int memberId)
    {
        if (war is null || war.Ended || !war.Involves(payerId) || !war.Involves(memberId) || war.Opposes(payerId, memberId) || payerId == memberId)
            return Loc.Get("Not allies in that war.");
        var payer = c.NationById(payerId);
        var member = c.NationById(memberId);
        var key = "separate_peace_subsidy/" + war.Id;
        if (member.DecisionAvailableDay.GetValueOrDefault(key) > c.ElapsedDays) return Loc.Get("Paid recently.");
        var amount = MathF.Max(0.05f, payer.Gdp * c.Defines.SeparatePeaceSubsidyShare);
        if (payer.Treasury < amount) return Loc.Get("Not enough money in the treasury.");
        { var ledgerBefore = payer.Treasury; payer.Treasury -= amount; MoneyLedger.Book(payer, MoneyFlow.Reparations, payer.Treasury - ledgerBefore); }
        { var ledgerBefore = member.Treasury; member.Treasury += amount; MoneyLedger.Book(member, MoneyFlow.Reparations, member.Treasury - ledgerBefore); }
        member.WarSupport = Math.Clamp(member.WarSupport + c.Defines.SeparatePeaceSubsidySupport, 0f, 1f);
        member.DecisionAvailableDay[key] = c.ElapsedDays + 90;
        OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, payerId, memberId), "kept_us_in_the_war");
        c.Chronicle.Record(c, "war_subsidy", payerId, memberId, isPublic: false);
        c.MarkStrategicChange();
        return "";
    }

    // ------------------------------------------------------------------ governments nobody plays

    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    /// <summary>The same weekly review, yielded between wars so a coalition-heavy week does
    /// not settle every separate peace in one frame.</summary>
    public static System.Collections.Generic.IEnumerable<int> TickStages(Campaign c)
    {
        if (c?.Defines is not { SeparatePeaceEnabled: true } d || !c.StepOpensNewDay) yield break;
        var forcePeace = d.ForcePeaceOnTotalOccupationOrFullScore;
        foreach (var war in Warfare.OpenWars(c))
        {
            yield return 0;
            if (war.Ended || war.AttackerAllies.Count + war.DefenderAllies.Count == 0) continue;
            var weekly = (c.ElapsedDays + war.Id) % 7 == 0;
            if (!weekly && !forcePeace) continue;
            var hasMinDays = c.ElapsedDays - war.StartedDay >= Math.Max(0, d.SeparatePeaceMinimumDays);
            if (!hasMinDays && !forcePeace) continue;

            // Every member, and the two leaders when a leader may make its own peace: a leader that has
            // lost its war goes only near the end (SeparatePeaceSwitchThreshold), and only when somebody
            // on its side carries the war on (Refusal).
            var candidates = new List<int>(war.AttackerAllies.Count + war.DefenderAllies.Count + 2);
            candidates.AddRange(war.AttackerAllies);
            candidates.AddRange(war.DefenderAllies);
            if (d.SeparatePeaceLeaderMayLeave && !war.CivilConflict) { candidates.Add(war.AttackerId); candidates.Add(war.DefenderId); }
            foreach (var memberId in candidates.Distinct().OrderBy(id => id).ToArray())
            {
                if (war.Ended || !war.Involves(memberId)) continue;
                var member = c.NationById(memberId);
                if (member is null || Refusal(c, war, memberId).Length > 0) continue;
                var totallyOccupied = forcePeace && PeaceNegotiation.IsTotallyOccupiedInWar(c, war, member);
                if (!weekly && !totallyOccupied) continue;
                if (!hasMinDays && !totallyOccupied) continue;

                var leading = TakesLeaderOut(c, war, memberId);
                var wish = Wish(c, war, member);
                var attacking = war.IsAttacking(memberId);
                var leader = c.NationById(attacking ? war.AttackerId : war.DefenderId);
                var enemyLeader = c.NationById(war.EnemyLeaderOf(memberId));
                if (leader is null || enemyLeader is null) continue;
                var cooldownKey = "separate_peace/" + war.Id;

                if (totallyOccupied)
                {
                    // An overrun leader is the whole war's business: the peace that ends it (PeaceNegotiation).
                    if (leading) continue;
                    if (enemyLeader.IsHuman && !c.NobodyPlays)
                        PeaceAnnexation.OfferTotallyOccupiedSeparatePeace(c, war, enemyLeader, member, cooldownKey, d.SeparatePeaceCooldownDays);
                    else SurrenderOccupied(c, war, memberId);
                    continue;
                }

                // The leader holds a wavering ally with money before it goes.
                if (!leading && !leader.IsHuman && wish >= d.SeparatePeaceAiThreshold - 15f && leader.Treasury > leader.Gdp * .02f)
                    Subsidise(c, war, leader.Id, memberId);

                if (member.DecisionAvailableDay.GetValueOrDefault(cooldownKey) > c.ElapsedDays) continue;

                // The other side buys out a member that is close to going anyway.
                if (!leading && !enemyLeader.IsHuman && wish >= d.SeparatePeaceAiThreshold - 20f &&
                    enemyLeader.Treasury > enemyLeader.Gdp * d.SeparatePeaceBribeShare * 2f &&
                    Acceptance(c, war, memberId, SeparatePeaceTerms.Bought) >= 50f)
                {
                    member.DecisionAvailableDay[cooldownKey] = c.ElapsedDays + d.SeparatePeaceCooldownDays;
                    if (member.IsHuman && !c.NobodyPlays) { Offer(c, war, member, enemyLeader, SeparatePeaceTerms.Bought, fromMember: false); continue; }
                    if (SignWritten(c, war, Draft(c, war, memberId, SeparatePeaceTerms.Bought))) continue;
                }

                // A player who is losing badly is put the other side's terms in writing, as a computer
                // government would be: the ground they stand on, and money once the country is desperate.
                if (member.IsHuman && !c.NobodyPlays)
                {
                    // A leader is put the whole war's peace instead (PeaceOffers from PeaceNegotiation).
                    if (!leading && !enemyLeader.IsHuman && wish >= d.SeparatePeaceDemandWish && PutDemand(c, war, member, enemyLeader))
                        member.DecisionAvailableDay[cooldownKey] = c.ElapsedDays + d.SeparatePeaceCooldownDays;
                    continue;
                }
                wish = Wish(c, war, member);
                if (wish < (leading ? d.SeparatePeaceSwitchThreshold : d.SeparatePeaceAiThreshold)) continue;
                member.DecisionAvailableDay[cooldownKey] = c.ElapsedDays + d.SeparatePeaceCooldownDays;

                // Changing sides: the side it is on losing badly, and the other one nearer to it.
                var sideScore = attacking ? war.WarScore : -war.WarScore;
                var toLeader = CampaignDiplomacy.Peek(c, memberId, leader.Id)?.Opinion ?? 0f;
                var toEnemy = CampaignDiplomacy.Peek(c, memberId, enemyLeader.Id)?.Opinion ?? 0f;
                var switchSides = !leading && !war.CivilConflict && !war.Limited && LeavesPlayedDependency(c, war, memberId) is null &&
                                  wish >= d.SeparatePeaceSwitchThreshold && sideScore < -35f && toEnemy > toLeader + 30f &&
                                  PoliticsCore.IdeologicalDistance(member, enemyLeader) < PoliticsCore.IdeologicalDistance(member, leader);

                var settled = false;
                foreach (var terms in PreferredTerms(c, war, member))
                {
                    if (enemyLeader.IsHuman && !c.NobodyPlays) { Offer(c, war, enemyLeader, member, terms, fromMember: true); settled = true; break; }
                    if (Acceptance(c, war, memberId, terms) < 50f) continue;
                    settled = Sign(c, war, memberId, terms, switchSides);
                    break;
                }
                // Nothing it asked for was enough: the other side writes its own terms, Brest-Litovsk
                // fashion, and the member signs them if it is beaten enough to.
                if (!settled && !enemyLeader.IsHuman && wish >= d.SeparatePeaceDemandWish)
                    DemandAndSign(c, war, member, enemyLeader);
            }
        }
    }

    /// <summary>The terms a member asks for, in its order: free if it can, paying if it must, ground only when desperate.</summary>
    private static IEnumerable<SeparatePeaceTerms> PreferredTerms(Campaign c, StrategicWar war, Nation member)
    {
        if (c?.Defines is { ForcePeaceOnTotalOccupationOrFullScore: true } && PeaceNegotiation.IsTotallyOccupiedInWar(c, war, member))
        {
            yield return SeparatePeaceTerms.Concede;
            yield break;
        }
        yield return SeparatePeaceTerms.WhiteExit;
        if (member.Treasury > member.Gdp * c.Defines.SeparatePeaceIndemnityShare) yield return SeparatePeaceTerms.Indemnity;
        if (Wish(c, war, member) >= 75f && OccupiedShare(c, war, member) > .05f) yield return SeparatePeaceTerms.Concede;
    }

    /// <summary>
    /// A separate peace put to a player as a question: either a member asking the player's side to
    /// let it go, or the player's enemy offering to let the player go.
    /// </summary>
    internal static void Offer(Campaign c, StrategicWar war, Nation to, Nation from, SeparatePeaceTerms terms, bool fromMember)
    {
        var memberId = fromMember ? from.Id : to.Id;
        if (terms == SeparatePeaceTerms.Concede && OverConcessionLimit(c, war, memberId)) return;
        if (c.PendingEvents.Any(e => e.NationId == to.Id && e.Options.Any(o => o.SeparatePeaceWarId == war.Id && o.SeparatePeaceMemberId == memberId)))
            return;
        var id = c.PendingEvents.Count == 0 ? 1 : c.PendingEvents.Max(e => e.Id) + 1;
        var described = TermsSentence(terms);
        c.PendingEvents.Add(new PendingCampaignEvent
        {
            Id = id,
            NationId = to.Id,
            CreatedDay = c.ElapsedDays,
            ExpiresDay = c.ElapsedDays + 20,
            Title = fromMember
                ? Loc.Format("{0} asks for a separate peace", from.DisplayName)
                : Loc.Format("{0} offers us a separate peace", from.DisplayName),
            Description = fromMember
                ? Loc.Format("{0} wants to leave the war against us on its own, while its allies fight on. {1}", from.DisplayName, described)
                : Loc.Format("{0} offers to let us leave the war while our allies fight on. They will remember it. {1}", from.DisplayName, described),
            Options = new[]
            {
                new CampaignEventOption
                {
                    Title = fromMember ? "Let them go" : "Accept and leave the war",
                    Consequence = described,
                    SeparatePeaceWarId = war.Id,
                    SeparatePeaceMemberId = memberId,
                    SeparatePeaceTermsId = (int)terms
                },
                new CampaignEventOption
                {
                    Title = fromMember ? "They stay in this war to its end" : "Stand by our allies",
                    Consequence = "The war goes on as it was."
                }
            }
        });
        c.MarkStrategicChange();
    }

    public static string TermsSentence(SeparatePeaceTerms terms) => Loc.Get(terms switch
    {
        SeparatePeaceTerms.Concede => "The leaver gives up the ground the other side holds of it.",
        SeparatePeaceTerms.Indemnity => "The leaver pays an indemnity; every occupation between them goes back.",
        SeparatePeaceTerms.Bought => "The other side pays the leaver to go; every occupation between them goes back.",
        _ => "Every occupation between them goes back, and a four-year truce."
    });

    public static string TermsName(SeparatePeaceTerms terms) => Loc.Get(terms switch
    {
        SeparatePeaceTerms.Concede => "Cede the occupied ground",
        SeparatePeaceTerms.Indemnity => "Pay an indemnity",
        SeparatePeaceTerms.Bought => "Paid to leave",
        _ => "Leave on the old lines"
    });
}

/// <summary>
/// A separate peace, from either end: the member asking the other side to let it go, or the other
/// side offering to let a member go. A government nobody plays answers at once; a player is asked.
/// </summary>
public sealed class SeparatePeaceCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int WarId { get; init; }
    public int MemberId { get; init; }
    public SeparatePeaceTerms Terms { get; init; }
    public bool SwitchSides { get; init; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var war = campaign.Wars.FirstOrDefault(candidate => candidate.Id == WarId);
        if (war is null || SeparatePeace.Refusal(campaign, war, MemberId).Length > 0) return;
        var member = campaign.NationById(MemberId);
        var enemyLeader = campaign.NationById(war.EnemyLeaderOf(MemberId));
        if (member is null || enemyLeader is null) return;
        if (IssuerId == MemberId)
        {
            if (enemyLeader.IsHuman && !campaign.NobodyPlays) { SeparatePeace.Offer(campaign, war, enemyLeader, member, Terms, fromMember: true); return; }
            if (SeparatePeace.Acceptance(campaign, war, MemberId, Terms) >= 50f) SeparatePeace.Sign(campaign, war, MemberId, Terms, SwitchSides);
            else war.LastNegotiation = Loc.Format("{0} refused to let {1} go on those terms.", enemyLeader.DisplayName, member.DisplayName);
            return;
        }
        if (IssuerId != enemyLeader.Id) return;
        if (member.IsHuman && !campaign.NobodyPlays) { SeparatePeace.Offer(campaign, war, member, campaign.NationById(IssuerId), Terms, fromMember: false); return; }
        // The other side's offer, written out and weighed by the member as any separate peace is.
        if (!SeparatePeace.SignWritten(campaign, war, SeparatePeace.Draft(campaign, war, MemberId, Terms, proposerId: IssuerId)))
            war.LastNegotiation = Loc.Format("{0} will not leave its allies.", member.DisplayName);
    }
}

/// <summary>A war leader's subsidy to a wavering ally.</summary>
public sealed class SubsidiseAllyCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int WarId { get; init; }
    public int MemberId { get; init; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var war = campaign.Wars.FirstOrDefault(candidate => candidate.Id == WarId);
        var refused = SeparatePeace.Subsidise(campaign, war, IssuerId, MemberId);
        if (war is not null && refused.Length > 0) war.LastNegotiation = refused;
    }
}
