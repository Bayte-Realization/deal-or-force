using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class AllianceSystem
{
    internal static float Willingness(Campaign campaign, Nation asked, Nation asking, Breakdown why,
        bool refreshAssessment, OfferScan scan)
    {
        why?.Begin("Whether they would sign", "share");
        if (campaign is null || asked is null || asking is null) return 0f;
        return new Ministry(campaign, asked, asking, why).Score(scan, refreshAssessment, out _);
    }

    // Only the two consecutive, read-only AI previews share these facts.
    // The actual command refreshes intelligence and takes a fresh reading.
    internal static bool WorthOffering(Campaign campaign, Nation proposer, Nation target, OfferScan scan)
    {
        float threshold = campaign.Defines.AllianceWillingness;
        var proposerView = new Ministry(campaign, proposer, target);
        if (!(proposerView.Score(scan, false, out var facts) > threshold)) return false;
        return target.IsHuman || new Ministry(campaign, target, proposer).Reply(facts) > threshold;
    }

    private readonly record struct Ministry(Campaign World, Nation Asked, Nation Asking, Breakdown Why = null)
    {
        private Defines Rules => World.Defines;

        internal float Score(OfferScan scan, bool refresh, out OfferFacts facts)
        {
            // A preview cannot create or wake a tie just to read its opinion.
            float opinion = CampaignDiplomacy.Peek(World, Asked.Id, Asking.Id)?.Opinion ?? 0f;
            float score = Standing(opinion, refresh);
            facts = new OfferFacts(this, scan, opinion);
            return Complete(score, facts, facts.Ours, facts.Theirs);
        }

        internal float Reply(in OfferFacts facts) =>
            Complete(Standing(facts.Opinion, false), facts, facts.Theirs, facts.Ours);

        private float Standing(float opinion, bool refresh)
        {
            float score = opinion / 100f;
            Why?.Add("How we regard them", score);
            float image = SocialMemory.Esteem(World, Asked, Asking) * Rules.SocialAllianceWeight;
            score += image;
            Why?.Add(Loc.Get("Their standing in our society"), image);

            if (World.Caches.IsNationAtWar(World, Asking.Id))
            {
                score -= Rules.AllianceWarPenalty;
                Why?.Add("They are already fighting", -Rules.AllianceWarPenalty);
            }

            // Each ministry has its own estimate of the other side's strength.
            float mine = MathF.Max(0.01f, AiStatecraft.StrengthOf(World, Asked));
            float theirs = CampaignIntel.EstimatedStrength(World, Asked.Id, Asking, refresh);
            float shelter = M.Clamp(theirs / mine - 1f, -0.6f, 1.2f) * Rules.AllianceShelterWeight;
            score += shelter;
            Why?.Add("What they bring", shelter);

            if (Asking.Notoriety > 0f)
            {
                float cost = -M.Clamp(Asking.Notoriety / 100f, 0f, 1f) * Rules.AllianceNotorietyWeight;
                score += cost;
                Why?.Add("Their reputation", cost);
            }
            float prestige = PrestigeSystem.DiplomaticBonus(Asking);
            if (prestige > 0.0001f)
            {
                score += prestige;
                Why?.Add("Diplomatic prestige", prestige);
            }
            return score;
        }

        private float Complete(float score, in OfferFacts facts, in Bloc ours, in Bloc theirs)
        {
            if (facts.Rivals > 0)
            {
                float common = MathF.Min(facts.Rivals, 3) * Rules.AllianceSharedRivalWeight;
                score += common;
                Why?.Add(Loc.Format("We fear the same {0:N0} country(ies)", facts.Rivals), common);
            }
            float steady = M.Clamp(Asked.Stability - 0.5f, -0.3f, 0.3f);
            score += steady;
            Why?.Add("What we can afford to promise", steady);

            if (MathF.Abs(facts.Politics) >= 0.01f)
            {
                score += facts.Politics;
                Why?.Add(facts.Politics >= 0f ? "Governments alike" : "Governments opposed", facts.Politics);
            }
            float sway = ForeignSway.AllianceTerm(World, Asked, Asking);
            if (sway != 0f)
            {
                score += sway;
                Why?.Add(sway >= 0f ? "Their influence with us" : "We are in their rival's sphere", sway);
            }
            return Commitments(score, ours, theirs, facts.Distant);
        }

        private float Commitments(float score, in Bloc ours, in Bloc theirs, bool distant)
        {
            if (RivalAlly(ours, theirs) is { } rival)
            {
                score -= Rules.AllianceRivalCampPenalty;
                Why?.Add(Loc.Format("They are allied to {0}", rival.DisplayName), -Rules.AllianceRivalCampPenalty);
            }
            if (Objector(ours) is { } objector)
            {
                score -= Rules.AllianceAllyObjectionPenalty;
                Why?.Add(Loc.Format("Our ally {0} distrusts them", objector.DisplayName), -Rules.AllianceAllyObjectionPenalty);
            }
            if (distant)
            {
                score -= Rules.AllianceDistancePenalty;
                Why?.Add("Too far away to defend each other", -Rules.AllianceDistancePenalty);
            }

            float crowded = MathF.Max(0, ours.Additional - Rules.AllianceComfortableAllies) / 10f *
                Rules.AllianceCrowdingWeight;
            if (crowded > 0.001f)
            {
                score -= crowded;
                Why?.Add("We have allies enough", -crowded);
            }
            float entangled = MathF.Max(0, theirs.Additional - Rules.AllianceEntanglementAllies) / 12f *
                Rules.AllianceEntanglementWeight;
            if (entangled > 0.001f)
            {
                score -= entangled;
                Why?.Add("Their bloc's wars would be ours", -entangled);
            }
            return score;
        }

        private Nation Objector(in Bloc ours)
        {
            foreach (var friend in ours.Members)
            {
                if (friend.Id == Asking.Id) continue;
                var view = CampaignDiplomacy.Peek(World, friend.Id, Asking.Id);
                if (view is null || view.Opinion > Rules.AiRivalryThreshold) continue;
                return friend;
            }
            return null;
        }

        private Nation RivalAlly(in Bloc ours, in Bloc theirs)
        {
            if (theirs.Additional == 0) return null;
            int at = 0;
            HashSet<int> opponents = null;
            foreach (var friend in theirs.Members)
            {
                if (friend.Id == Asked.Id || ours.Contains(friend, ref at)) continue;
                if (HostileAlly(friend.Id, theirs.Additional, ref opponents)) return friend;
            }
            return null;
        }

        private bool HostileAlly(int id, int candidates, ref HashSet<int> opponents)
        {
            var view = CampaignDiplomacy.Peek(World, Asked.Id, id);
            if (view is null) return false;
            if (!(view.Opinion > Rules.AiRivalryThreshold)) return true;
            if (candidates == 1) return CampaignDiplomacy.AtWar(World, Asked.Id, id);
            opponents ??= Opponents(World, Asked.Id);
            return opponents.Contains(id);
        }
    }

    [ThreadStatic] private static HashSet<int> _allianceOpponents;

    // Scan the live belligerents at most once per answer. A country can
    // join either side between two proposals without changing the war count.
    private static HashSet<int> Opponents(Campaign world, int observer)
    {
        var opponents = _allianceOpponents ??= new HashSet<int>();
        opponents.Clear();
        var wars = Warfare.LiveWars(world);
        for (int i = 0; i < wars.Count; i++)
        {
            var war = wars[i];
            if (war.Ended) continue;
            if (war.IsAttacking(observer))
            {
                opponents.Add(war.DefenderId);
                foreach (int id in war.DefenderAllies) opponents.Add(id);
            }
            if (war.IsDefending(observer))
            {
                opponents.Add(war.AttackerId);
                foreach (int id in war.AttackerAllies) opponents.Add(id);
            }
        }
        return opponents;
    }

    // Ally lists from both OfferScan and AlliesOf are ordered by country ID.
    // The cursor only advances, so comparing two large blocs takes linear time.
    private readonly struct Bloc
    {
        internal readonly List<Nation> Members;
        internal readonly int Additional;

        internal Bloc(List<Nation> members, List<Nation> others, int partner)
        {
            Members = members;
            int at = 0;
            foreach (var member in members)
                if (member.Id != partner && !Contains(others, member, ref at)) Additional++;
        }

        internal bool Contains(Nation member, ref int at) => Contains(Members, member, ref at);

        private static bool Contains(List<Nation> members, Nation member, ref int at)
        {
            while (at < members.Count && members[at].Id < member.Id) at++;
            return at < members.Count && members[at] == member;
        }
    }

    private readonly struct OfferFacts
    {
        internal readonly float Opinion, Politics;
        internal readonly bool Distant;
        internal readonly int Rivals;
        internal readonly Bloc Ours, Theirs;

        internal OfferFacts(in Ministry ministry, OfferScan scan, float opinion)
        {
            var (world, actor, target, _) = ministry;
            Opinion = opinion;
            var rules = world.Defines;
            var powers = GreatPowers(world);
            Rivals = SharedRivals(ministry, powers);
            Politics = MathF.Min(rules.AllianceIdeologyBonusCap,
                (rules.AllianceIdeologyNeutral - PoliticsCore.IdeologicalDistance(actor, target)) * rules.AllianceIdeologyWeight);
            Distant = !powers.Contains(actor.Id) && !powers.Contains(target.Id) &&
                CapitalKm(actor, target) > rules.AllianceReachKm;
            // Player previews, command acceptance and AI offers all include
            // an archived relation whose stance changed before it woke.
            scan ??= AiStatecraft.AllianceScanFor(world);
            var ours = scan.Allies(world, actor);
            var theirs = scan.Allies(world, target);
            Ours = new Bloc(ours, theirs, target.Id);
            Theirs = new Bloc(theirs, ours, actor.Id);
        }

        // A common rival matters if it is a great power or at either border.
        // The score is capped at three, but a breakdown names the full count.
        private static int SharedRivals(in Ministry ministry, HashSet<int> powers)
        {
            var (world, left, right, why) = ministry;
            var candidates = _sharedRivalCandidates ??= new HashSet<int>();
            candidates.Clear();
            foreach (int id in powers) candidates.Add(id);
            AddBorderNationIds(world, CampaignDiplomacy.Neighbours(world, left.MapIndex), candidates);
            AddBorderNationIds(world, CampaignDiplomacy.Neighbours(world, right.MapIndex), candidates);
            candidates.Remove(left.Id);
            candidates.Remove(right.Id);
            int limit = why is null ? 3 : int.MaxValue;
            int shared = 0;
            foreach (int id in candidates)
            {
                if (!Rival(world, left.Id, id) || !Rival(world, right.Id, id)) continue;
                if (++shared == limit) break;
            }
            return shared;
        }

        private static bool Rival(Campaign world, int observer, int other) =>
            CampaignDiplomacy.Peek(world, observer, other) is { } view &&
            !(view.Opinion > world.Defines.AiRivalryThreshold);
    }
}
