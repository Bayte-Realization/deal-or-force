using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using RBush;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    /// <summary>
    /// Whether one side of a war has been overrun: its leader lost ground in this war and holds
    /// none of its own anywhere, and no country on that side has a formation left. A government
    /// in exile with an army, or an ally still in the field, is fighting on and is not this.
    /// </summary>
    [ThreadStatic] private static HashSet<int> _overrunSideScratch;

    internal static bool SideOverrun(Campaign campaign, StrategicWar war, bool attackers)
    {
        var control = campaign.ProvinceController;
        var leader = campaign.NationById(attackers ? war.AttackerId : war.DefenderId);
        if (control is null || leader is null) return false;
        var own = (ushort)leader.MapIndex;
        var lostHere = false;
        foreach (var (_, was) in war.OriginalController)
            if (was == own) { lostHere = true; break; }
        if (!lostHere) return false;
        var side = _overrunSideScratch ??= new HashSet<int>();
        side.Clear();
        foreach (var id in war.Side(attackers)) side.Add(id);
        var armies = campaign.Armies;
        for (var i = 0; i < armies.Count; i++)
            if (side.Contains(armies[i].NationId)) return false;
        // Nor fighters who scattered and can still take the field (Partisans): a rising with
        // no formation on the map and a detachment's worth of rifles hidden is not overrun.
        foreach (var id in side)
            if (Partisans.DetachmentsInHiding(campaign, campaign.NationById(id)) > 0) return false;
        for (var province = 1; province < control.Length; province++)
            if (control[province] == own) return false;
        return true;
    }

    /// <summary>
    /// Whether to ask for the country instead of asking for its provinces.
    ///
    /// A winner that can afford to annex a country annexes it. This is the other case, and
    /// it is the commoner one: a war won against somebody too large to swallow, where the
    /// choice used to be a strip of border provinces or nothing. What a state actually did
    /// there was leave the country standing and take its decisions - and until the AI could
    /// reach that, every dependency in the game had to be typed into the console by hand.
    ///
    /// Only for a war that is not already eating them. Half a country annexed and the other
    /// half made to answer is not a settlement any foreign ministry has written; it is a
    /// player with a budget left over.
    /// </summary>
    internal static void ConsiderSubjugation(Campaign campaign, Nation nation, StrategicWar war,
        PeaceLedger ledger, PeaceDemand demand, float budget)
    {
        var loser = campaign.NationById(war.EnemyLeaderOf(nation.Id));
        if (loser is null || loser.IsSubject) return;
        // A civil war ends with one state, not with the government's own rebels as a client.
        if (WarAims.IsRebel(nation) || AnnexationAmbition.IsCivilWarBetween(nation, loser)) return;

        var topology = campaign.ProvinceMap;
        if (topology is null) return;
        var claimable = loser.MapIndex > 0
            ? (int)campaign.Caches.OwnedProvinceBitmaps.ForOwner(campaign, loser.MapIndex).Cardinality
            : 0;
        if (claimable == 0) return;
        var takenFromSubject = 0;
        var ptn = topology.ProvinceToNation;
        var loserMap = (ushort)loser.MapIndex;
        foreach (var province in demand.Provinces)
            if (ptn[province] == loserMap) takenFromSubject++;
        if (takenFromSubject * 2 >= claimable) return;

        var left = budget - ledger.Cost(demand);
        var previous = demand.Subjugate;
        SubjectType best = null;
        var bestCost = 0f;
        foreach (var kind in SubjectCatalog.Imposable)
        {
            var cost = PeaceConference.SubjugationCost(campaign, nation, loser, kind.Id);
            if (cost > left || cost <= bestCost) continue;
            demand.Subjugate = kind.Id;
            if (!ledger.Fits(demand, budget)) continue;
            best = kind;
            bestCost = cost;
        }
        demand.Subjugate = best?.Id ?? previous;
    }

    /// <summary>
    /// Write a peace out of the ground a country is standing on.
    ///
    /// The rule this replaces was "cheapest first", which is what a spreadsheet would do
    /// and nothing a country has ever done. It produced the same treaty every time: a
    /// scatter of the emptiest provinces on the map, chosen because empty ground is cheap,
    /// leaving the winner with a border like a torn edge and none of what it went to war
    /// for.
    ///
    /// Four things decide instead, in the order a foreign ministry would weigh them.
    ///
    /// The war goal comes first. A country that declared for a province and then annexed
    /// three others because they were going cheap did not win its war; Paradox games make
    /// the war goal the one thing the AI will always take, and so does this.
    ///
    /// Then contiguity. Ground that touches what you already hold is worth far more than
    /// the same ground in the middle of theirs, because an enclave has to be garrisoned
    /// forever and cannot be defended at all. A province touching nothing of yours is
    /// nearly refused outright rather than merely discouraged.
    ///
    /// Then finishing what you started. Half a region is the worst of both: the loser keeps
    /// a grievance and a salient, and the winner gets neither the whole nor a straight
    /// border. Each province already taken from a region makes the rest of it cheaper to
    /// want.
    ///
    /// And only then value for money - people per point of war score - which is what the
    /// old rule used alone.
    /// </summary>
    [ThreadStatic] private static HashSet<ushort> _demandLosersScratch;

    private static bool HasOccupiedClaimable(Campaign campaign, StrategicWar war, Nation nation,
        ProvinceTopology topology, ushort[] controllers)
    {
        var losers = _demandLosersScratch ??= new HashSet<ushort>();
        losers.Clear();
        foreach (var enemyId in war.EnemiesOf(nation.Id))
            if (campaign.NationById(enemyId) is { MapIndex: > 0 } enemy)
                losers.Add((ushort)enemy.MapIndex);
        if (losers.Count == 0) return false;
        var nationMap = (ushort)nation.MapIndex;
        var ptn = topology.ProvinceToNation;
        var limit = Math.Min(topology.ProvinceCount, controllers.Length - 1);
        for (var province = 1; province <= limit; province++)
        {
            if (controllers[province] == nationMap && losers.Contains(ptn[province]))
            {
                losers.Clear();
                return true;
            }
        }
        losers.Clear();
        return false;
    }

    internal static void WriteDemand(Campaign campaign, Nation nation, StrategicWar war,
        PeaceLedger ledger, PeaceDemand demand, float budget)
    {
        foreach (var _ in WriteDemandStages(campaign, nation, war, ledger, demand, budget)) { }
    }

    private static IEnumerable<int> WriteDemandStages(Campaign campaign, Nation nation, StrategicWar war,
        PeaceLedger ledger, PeaceDemand demand, float budget)
    {
        var topology = campaign.ProvinceMap;
        var controllers = campaign.ProvinceController;
        if (topology is null || controllers is null || budget <= 0f) yield break;

        budget = Math.Min(budget, ledger.Budget);
        if (budget <= 0f) yield break;
        var held = HasOccupiedClaimable(campaign, war, nation, topology, controllers);
        if (Campaign.StageOverdue()) yield return 0;

        // Region by region, from the border outwards, and settled so neither side is left in
        // pieces (PeaceShape). The province-by-province greedy that stood here wrote treaties out
        // of wherever the front had stopped, then rounded them into whole regions - no cuts
        // inside a region, and a patchwork of regions dropped anywhere in the loser's country.
        if (held) PeaceShape.Write(campaign, nation, war, ledger, demand, budget);
        if (Campaign.StageOverdue()) yield return 0;

        if (!war.CivilConflict && !WarAims.IsRebel(nation) && !nation.IsHuman &&
            (war.IsAttacking(nation.Id) ? war.WarScore : -war.WarScore) > 0f)
        {
            NegotiateBorders(campaign, nation, war, ledger, demand, budget);
            if (Campaign.StageOverdue()) yield return 0;
            WriteNegotiatedTerms(campaign, nation, war, ledger, demand, budget);
        }
        else WriteTerms(campaign, nation, war, ledger, demand, budget);
    }

    /// <summary>
    /// Spend what the land did not on the rest of the treaty.
    ///
    /// A settlement is not only a border. A winner with war score left over and nothing
    /// worth annexing with it was, until now, simply throwing it away - it signed for the
    /// provinces and walked out, leaving an indemnity it had earned on the table. These are
    /// taken in the order a foreign ministry would take them, which is not the order of
    /// their price.
    ///
    /// Money first, because an indemnity costs the winner nothing and is spent the day it
    /// arrives. Then a decade of quiet rather than five years, because a country that has
    /// just taken land is a country that expects to be asked for it back. Then trade, then
    /// their army - and humiliation last and only against an opponent already broken, since
    /// against anyone else it buys nothing but a grievance that outlives the treaty.
    /// </summary>
    private static void WriteTerms(Campaign campaign, Nation nation, StrategicWar war,
        PeaceLedger ledger, PeaceDemand demand, float budget)
    {
        var defines = campaign.Defines;
        var spent = ledger.Cost(demand);

        bool Afford(float price) => spent + price <= budget;

        if (Afford(defines.PeaceCostReparations))
        {
            demand.Reparations = true;
            spent += defines.PeaceCostReparations;
        }
        if (demand.Provinces.Count > 0 && WantsLongTruce(campaign, nation, war, demand) && Afford(defines.PeaceCostLongTruce))
        {
            demand.LongTruce = true;
            spent += defines.PeaceCostLongTruce;
        }
        if (Afford(defines.PeaceCostTradeConcessions))
        {
            demand.TradeConcessions = true;
            spent += defines.PeaceCostTradeConcessions;
        }
        if (Afford(defines.PeaceCostDemilitarise))
        {
            demand.Demilitarise = true;
            spent += defines.PeaceCostDemilitarise;
        }

        var opponentSupport = OpponentMoraleEstimate(war, nation.Id);
        if (opponentSupport <= defines.AiCapitulationWarSupport && Afford(defines.PeaceCostHumiliate))
            demand.Humiliate = true;
    }

    // ------------------------------------------------------------------ helpers --------

    /// <summary>
    /// What a country is worth in a fight: the divisions it has, weighted by what state
    /// they are in, plus what its economy could raise if the war lasted.
    ///
    /// Not only the AI's own decisions read it - whether an ally can afford to honour a
    /// promise is the same figure, and answering that with a different yardstick is how a
    /// guarantee starts meaning two things at once.
    /// </summary>
    public static float StrengthOf(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null) return 0;
        // Diplomacy/UI can query before the first AI tick or between commands. Never
        // read another campaign's daily cache, or a stale pre-settlement army total.
        var strength = nation.Gdp * campaign.Defines.AiEconomicWeight;
        foreach (var army in campaign.Armies)
            if (army.NationId == nation.Id)
                strength += ArmyStrengthTerm(army);
        return strength;
    }

    /// <summary>One formation's share of a country's strength. Shared by the daily table and
    /// the cold-cache fallback on purpose: the two answers must be the same number, or a
    /// client whose tables are cold reads a different army than the host whose are warm.</summary>
    internal static float ArmyStrengthTerm(Army army) =>
        army.Divisions * army.Strength * M.Max(.15f, army.Organisation) *
        // A warehouse war is a war: the same divisions count for less when the
        // depot is empty, and the staff pricing a neighbour reads that too.
        (0.62f + army.Equipment * 0.38f);

    /// <summary>A country's strength from today's cache when it is this campaign's, and counted afresh when it is not.</summary>
    internal static float CachedStrength(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null) return 0f;
        var tables = TablesOf(campaign);
        if (tables.Day == campaign.ElapsedDays &&
            tables.TryGetStrength(nation.Id, out var value)) return value;
        return StrengthOf(campaign, nation);
    }

    private static float Strength(Campaign campaign, Nation nation) => CachedStrength(campaign, nation);

    /// <summary>A nation by its map index, without walking the whole list to find it.</summary>
    private static Nation ByMapIndex(Campaign campaign, int mapIndex) =>
        campaign?.NationByMapIndex(mapIndex);

    /// <summary>
    /// A deterministic value in [0, 1) for one country on one day. Same campaign, same
    /// answer, every time - and independent of everything else that draws randomness.
    /// </summary>
    private static float Roll(int seed, int nationId, int day)
    {
        var hash = (uint)seed * 2654435761u ^ (uint)nationId * 2246822519u ^ (uint)day * 3266489917u;
        hash ^= hash >> 15;
        hash *= 2246822519u;
        hash ^= hash >> 13;
        hash *= 3266489917u;
        hash ^= hash >> 16;
        return (hash >> 8) * (1f / 16777216f);
    }

    /// <summary>Whether anybody next door is at war, which is reason enough to spend.</summary>
    /// <summary>
    /// Ask somebody large to stand behind us against the country we are afraid of.
    ///
    /// Who is worth asking is not who is heaviest. Nepal, frightened of India, could reach
    /// China, the United States and Russia; the first version of this asked Russia, because
    /// Russia is the largest thing within reach - and Russia is on good terms with India and
    /// fighting a war of its own, so Russia said no, and the country that would have said
    /// yes was never asked. Measured, in a probe, after three guesses that were not.
    ///
    /// So the choice and the answer are one question. Each candidate is scored by what it
    /// would actually answer - what it thinks of us, whether it is steady, whether it is
    /// already fighting, and above all whether it is wary of the same country - and the
    /// request goes to the best of them, if that is good enough at all.
    /// </summary>
    [ThreadStatic] private static HashSet<int> _shelterAtWarScratch;

    // This is an AI turn, not a preview. Both requests can share the index
    // rebuilt on the first read after a treaty change. Preserve the order of
    // strength estimates and do not cache the answer across a deal.
    private static bool HasCounterweight(Campaign c, Nation nation, float rivalStrength)
    {
        foreach (var edge in c.Caches.Protectors.ProtectorsOf(c, nation.Id))
        {
            var patron = c.NationById(edge.ProtectorId);
            if (patron is not null && CampaignIntel.EstimatedStrength(c, nation.Id, patron) > rivalStrength)
                return true;
        }
        return false;
    }

    internal static bool AskForShelter(Campaign campaign, Nation nation, Nation rival)
    {
        var defines = campaign.Defines;
        var rivalStrength = CampaignIntel.EstimatedStrength(campaign, nation.Id, rival);

        // Somebody already stands behind us against this: stop shopping.
        //
        // Without this a country asked again every week it was frightened, and since it only
        // ever skipped the ONE country it had already asked, it collected protectors: 483
        // guarantees stood in a world of 280 countries, and a world where everybody is
        // guaranteed is a world where nothing can be attacked - wars fell from 29 to 24 and
        // annexations from 61 to 38, which is not peace, it is a mechanic overreaching.
        if (HasCounterweight(campaign, nation, rivalStrength)) return false;

        // Its own circle, built here rather than read out of the shared one: this used to
        // read whatever the weekly pass had left in the static list, which is right exactly
        // when that pass is the caller and silently wrong the moment anybody else asks.
        BuildCircle(campaign, nation, rival);

        var tables = campaign.AiStatecraftTables;
        var hasWarTable = tables is not null && ReferenceEquals(tables.WarSummaryCampaign, campaign) &&
                          tables.WarSummaryDay == campaign.ElapsedDays && tables.WarSummaryRev == campaign.WarRevision;
        HashSet<int> atWar = null;
        if (!hasWarTable)
        {
            atWar = _shelterAtWarScratch ??= new HashSet<int>();
            atWar.Clear();
            var live = Warfare.LiveWars(campaign);
            for (var index = 0; index < live.Count; index++)
            {
                var war = live[index];
                if (war.Ended) continue;
                atWar.Add(war.AttackerId);
                atWar.Add(war.DefenderId);
                foreach (var allyId in war.AttackerAllies) atWar.Add(allyId);
                foreach (var allyId in war.DefenderAllies) atWar.Add(allyId);
            }
        }

        Nation best = null;
        var bestAnswer = float.MinValue;
        var circleList = Circle;
        for (var ci = 0; ci < circleList.Count; ci++)
        {
            var other = circleList[ci];
            // A human decides whether their country guarantees somebody, so a plea to a player
            // is a request that waits for them (Guarantee.Ask) rather than a promise made on
            // their behalf - and it is not put to a player already holding as many as they
            // should. This used to skip players altogether, which meant the countries best able
            // to shelter anybody could never be asked.
            if (other.Id == rival.Id || other.Id == nation.Id || other.IsSubject) continue;
            if (campaign.IsHumanControlled(other) && !Guarantee.CanAskQuiet(campaign, nation, other)) continue;

            var ours = CampaignDiplomacy.Peek(campaign, nation.Id, other.Id);
            if (ours is not null && (ours.GuaranteedBy(other.Id) || ours.Stance == DiplomaticStance.AtWar)) continue;
            // A country you merely mistrust is a country you can still ask; one you have
            // named a rival is not.
            if (ours is { Stance: DiplomaticStance.Rival }) continue;

            var theirs = CampaignDiplomacy.Peek(campaign, other.Id, rival.Id);
            if (theirs is { Stance: DiplomaticStance.Allied }) continue;
            if (CampaignIntel.EstimatedStrength(campaign, nation.Id, other) <= rivalStrength) continue;

            // What they would say. Their opinion of us counts for half of what it would in
            // an alliance - a great power does not shelter a small country because it is
            // fond of it - and what the shelter is against counts for most of it.
            var answer = (ours?.Opinion ?? 0f) / 200f + M.Clamp(other.Stability - 0.5f, -0.3f, 0.3f);
            if (theirs is not null && theirs.Opinion <= defines.AiRivalryThreshold)
                answer += defines.AiShelterSharedRival;
            var otherAtWar = hasWarTable && (uint)other.Id < (uint)tables.WarSummaryLen
                ? tables.AtWarDense[other.Id]
                : (atWar is not null ? atWar.Contains(other.Id) : InAnyWar(campaign, other.Id));
            if (otherAtWar)
            {
                // Not a refusal: a guarantee commits nothing today, and a power already
                // fighting is if anything more interested in who else is drawn in. It
                // makes them harder to ask, not impossible.
                answer -= defines.AiShelterWarPenalty;
            }

            if (answer <= bestAnswer) continue;
            bestAnswer = answer;
            best = other;
        }

        if (best is null || bestAnswer < defines.AiShelterWillingness) return false;

        if (campaign.IsHumanControlled(best))
        {
            // The question is the move. Nothing is promised on a player's behalf; it lands on
            // their table, it is answered there or it lapses, and the country that asked has
            // still spent its week asking (Guarantee.Ask bounds the repeat).
            Guarantee.Ask(campaign, nation, best, out _);
            if (CampaignDiplomacy.Peek(campaign, nation.Id, best.Id) is not { } asked ||
                !Guarantee.Pending(campaign, asked)) return false;
            Count("shelter_asked");
            if (DiagnosticLogs.Enabled)
                DiagnosticLogs.Write("simulation",
                    $"SHELTER_ASK {nation.Tag} asks {best.Tag} against {rival.Tag} " +
                    $"answer={bestAnswer:0.00} day={campaign.ElapsedDays}");
            return true;
        }

        new GuaranteeCommand { IssuerId = best.Id, TargetId = nation.Id, Guarantee = true }
            .Apply(campaign);
        Count("shelter_granted");
        CampaignDiplomacy.Get(campaign, nation.Id, best.Id).LastActionDay = campaign.ElapsedDays;
        if (DiagnosticLogs.Enabled)
            DiagnosticLogs.Write("simulation",
                $"SHELTER {best.Tag} guarantees {nation.Tag} against {rival.Tag} " +
                $"answer={bestAnswer:0.00} day={campaign.ElapsedDays}");
        return true;
    }

    /// <summary>
    /// Buy a neighbour's peace with the treasury instead of waiting for the war.
    ///
    /// A weak country beside a strong one has one currency the stronger side values: cash.
    /// It offers a slice of its treasury for a pact, and the answer comes from the same
    /// deal table the player bargains on - the strong side does not sell a peace it could
    /// take, so the offer only ever lands where fear or fondness already did the work.
    /// Returns whether the bargain was struck.
    /// </summary>
    internal static bool BuyPeace(Campaign campaign, Nation buyer, Nation seller)
    {
        if (campaign is null || buyer is null || seller is null || buyer == seller) return false;
        if (campaign.IsHumanControlled(buyer) || !MechanicFeatures.SystemEnabled(campaign, nameof(AiStatecraft))) return false;
        if (!Ultimatum.CanNegotiateDeal(campaign, buyer, seller, out _)) return false;
        var relation = CampaignDiplomacy.Peek(campaign, buyer.Id, seller.Id);
        if (relation is null || relation.NonAggressionPact || relation.Stance == DiplomaticStance.AtWar) return false;
        if (buyer.DecisionAvailableDay.Count > 0 &&
            buyer.DecisionAvailableDay.GetValueOrDefault(BuyPeaceKey(seller.Id)) > campaign.ElapsedDays) return false;

        // The strong side does not buy what it could take for free: the offer only makes
        // sense from the weaker chair, and only while something is still worth defending.
        var mine = Strength(campaign, buyer);
        var theirs = CampaignIntel.EstimatedStrength(campaign, buyer.Id, seller);
        if (mine >= theirs) return false;

        var fiscal = AiFiscalPolicy.Assess(campaign, buyer, campaign.Defines.AiTreasuryFloor);
        var offer = DiplomacyRulesHook.BuyPeaceOffer(buyer.Treasury, fiscal.DiscretionaryCash, mine, theirs);
        if (offer <= 0f) return false;

        var command = new ProposeDealCommand
        {
            IssuerId = buyer.Id, ToId = seller.Id, FromCash = offer, FromNonAggression = true
        };
        command.Apply(campaign);
        if (command.Outcome.PendingOfferId > 0)
        {
            Count("peace_offered");
            return true; // This week's action was delivery, not a signed pact.
        }
        if (!command.Outcome.Accepted)
        {
            // A player's standing rule answered it at delivery. A waiting paper kept the buyer from
            // asking again for as long as it lay on the table; an answer at once must keep it as
            // long, or the same cheque goes out and is turned down every week.
            if (!DealNegotiations.AnsweredByRuleToday(campaign, buyer.Id, seller.Id)) return false;
            buyer.DecisionAvailableDay[BuyPeaceKey(seller.Id)] =
                campaign.ElapsedDays + Math.Clamp(campaign.Defines.DealOfferDays, 1, 365);
            Count("peace_offered");
            return true;
        }
        Count("peace_bought");
        if (DiagnosticLogs.Enabled)
            DiagnosticLogs.Write("simulation",
                $"DEAL {buyer.Tag} buys a pact from {seller.Tag} for {offer:0} day={campaign.ElapsedDays}");
        return true;
    }

    private static readonly string[] BuyPeaceKeys = BuildPrefixedIdKeys("buy_peace/", 384);

    internal static string BuyPeaceKey(int sellerId) =>
        (uint)sellerId < (uint)BuyPeaceKeys.Length ? BuyPeaceKeys[sellerId] : "buy_peace/" + sellerId;

    internal static bool Threatened(Campaign campaign, Nation nation)
    {
        // The live wars are one list for the whole question, asked once rather than once a neighbour.
        var live = Warfare.LiveWars(campaign);
        var neighbours = NeighboursOf(campaign, nation.MapIndex);
        if (neighbours is HashSet<int> neighbourSet)
        {
            foreach (var mapIndex in neighbourSet)
                if (ThreatenedBy(campaign, nation, mapIndex, live)) return true;
            return false;
        }
        foreach (var mapIndex in neighbours)
            if (ThreatenedBy(campaign, nation, mapIndex, live)) return true;
        return false;
    }

    private static bool ThreatenedBy(Campaign campaign, Nation nation, int mapIndex, IReadOnlyList<StrategicWar> live)
    {
        var other = ByMapIndex(campaign, mapIndex);
        if (other is null) return false;
        for (var index = 0; index < live.Count; index++)
        {
            var war = live[index];
            if (!war.Ended && war.Involves(other.Id)) return true;
        }
        return CampaignDiplomacy.Peek(campaign, nation.Id, other.Id)?.Stance == DiplomaticStance.Rival;
    }

    // ------------------------------------------------------- coordinated partition ------------

    /// <summary>
    /// What allied great powers did in every imperial age and what the post-UN world
    /// outlawed: agree on a weak common neighbour and divide it by simultaneous demands,
    /// each taking the slice that touches its own ground.
    ///
    /// No new instrument: every slice is the existing ultimatum path (Assess, then
    /// Resolve), and "they cannot yield what they do not hold" makes the same-day demands
    /// disjoint by themselves - what one taker received, the next cannot ask for. The
    /// victim either yields to each demander in turn (a partition without a war, which is
    /// what Poland got) or refuses each and hands them all a reason (a partition by war,
    /// which is also what Poland got, a century earlier). Assess counts the demander alone
    /// against the victim and its defenders, so what makes the demands land is the
    /// coalition gate below, not a new arithmetic.
    ///
    /// Off in the shipped scenario, because a treaty partition of a sovereign is a pre-UN
    /// norm and the base world is 2024: <see cref="Defines.AiMayCoordinatePartitions"/>.
    /// A mod for an imperial age switches it on with one row of data, which is exactly the
    /// room-for-modders rule this repository runs on. The same switch lights the player's button
    /// (PartitionCoordination.ProposePartitionCommand), because a rule only the computer may use
    /// is not a rule.
    /// </summary>
    [ThreadStatic] private static List<Nation> _partitionCoalition;
    [ThreadStatic] private static HashSet<int> _partitionCoalitionIds;

    internal static bool TryCoordinatePartition(Campaign campaign, Nation nation)
    {
        var defines = campaign.Defines;
        if (!defines.AiMayCoordinatePartitions) return false;
        if (campaign.IsHumanControlled(nation) || nation.Movement is not null) return false;
        if (nation.DecisionAvailableDay.GetValueOrDefault("partition") > campaign.ElapsedDays) return false;

        var minDemanders = M.Max(2, defines.AiPartitionMinimumDemanders);

        // The coalition: ourselves and every allied government the computer plays. A human
        // ally counts towards the weight of the agreement but is not handed a slice - a human's
        // demands are their own to make (PartitionCoordination.ProposePartitionCommand), so the
        // instrument is one rule with two callers and not two rules.
        var coalition = _partitionCoalition ??= new List<Nation>();
        var coalitionIds = _partitionCoalitionIds ??= new HashSet<int>();
        coalition.Clear();
        coalitionIds.Clear();
        coalition.Add(nation);
        coalitionIds.Add(nation.Id);
        var aiMembers = 1;
        var nations = campaign.ActiveNations;
        for (var i = 0; i < nations.Count; i++)
        {
            var other = nations[i];
            if (other is null || other.Id == nation.Id || other.Movement is not null) continue;
            if (CampaignDiplomacy.Peek(campaign, nation.Id, other.Id) is { Stance: DiplomaticStance.Allied })
            {
                coalition.Add(other);
                coalitionIds.Add(other.Id);
                if (!campaign.IsHumanControlled(other)) aiMembers++;
            }
        }
        if (aiMembers < minDemanders) return false;

        var coalitionStrength = 0f;
        for (var i = 0; i < coalition.Count; i++) coalitionStrength += StrengthOf(campaign, coalition[i]);
        var strengthMultiple = M.Max(1f, defines.AiPartitionStrengthMultiple);

        Nation victim = null;
        var bestTakers = 0;
        for (var ci = 0; ci < nations.Count; ci++)
        {
            var candidate = nations[ci];
            if (candidate is null || candidate.Movement is not null) continue;
            if (coalitionIds.Contains(candidate.Id) || !campaign.HasOwnedLand(candidate)) continue;

            var takers = 0;
            for (var mi = 0; mi < coalition.Count; mi++)
            {
                var member = coalition[mi];
                if (!campaign.IsHumanControlled(member) && CampaignDiplomacy.SharesLandBorder(campaign, member.MapIndex, candidate.MapIndex))
                    takers++;
            }
            if (takers < minDemanders || takers <= bestTakers) continue;
            if (coalitionStrength < StrengthOf(campaign, candidate) * strengthMultiple) continue;

            // Nobody in the coalition may be the victim's friend or already fighting it:
            // an ally is not for dividing, and a war is conquest, not a partition.
            var disqualified = false;
            for (var mi = 0; mi < coalition.Count; mi++)
            {
                var bond = CampaignDiplomacy.Peek(campaign, coalition[mi].Id, candidate.Id);
                if (bond is { Stance: DiplomaticStance.Allied } or { Stance: DiplomaticStance.AtWar }) { disqualified = true; break; }
            }
            if (disqualified) continue;

            // And nobody outside it may stand behind the victim - an ally or a guarantor
            // turns a carve-up into a general war, which is not what was proposed.
            var partTables = TablesOf(campaign);
            if (partTables.Built && partTables.Day == campaign.ElapsedDays &&
                partTables.SignedWithTreatyVersion == DiplomaticRelation.TreatyMutationVersion &&
                partTables.SignedWithRelationCount == campaign.Relations.Count)
            {
                var signed = partTables.GetSignedWith(candidate.Id);
                if (signed is not null)
                {
                    for (var si = 0; si < signed.Count; si++)
                    {
                        var otherId = signed[si];
                        if (otherId == candidate.Id || coalitionIds.Contains(otherId)) continue;
                        if ((uint)otherId >= (uint)partTables.ActiveNationCap || !partTables.ActiveNationDense[otherId]) continue;
                        var bond = CampaignDiplomacy.Peek(campaign, otherId, candidate.Id);
                        if (bond is { Stance: DiplomaticStance.Allied } || (bond is not null && bond.GuaranteedBy(otherId)))
                        { disqualified = true; break; }
                    }
                }
            }
            else
            {
                for (var oi = 0; oi < nations.Count; oi++)
                {
                    var other = nations[oi];
                    if (other is null || other.Id == candidate.Id || coalitionIds.Contains(other.Id)) continue;
                    var bond = CampaignDiplomacy.Peek(campaign, other.Id, candidate.Id);
                    if (bond is { Stance: DiplomaticStance.Allied } || (bond is not null && bond.GuaranteedBy(other.Id)))
                    { disqualified = true; break; }
                }
            }
            if (disqualified) continue;

            bestTakers = takers;
            victim = candidate;
        }
        if (victim is null) return false;

        // A government does not carve up a neighbour every time it could. The die is the
        // campaign's own: same seed, same day, same answer on every machine.
        nation.DecisionAvailableDay[PartitionCoordination.CadenceKey] =
            campaign.ElapsedDays + M.Max(7, defines.AiPartitionCadenceDays);
        Count("partition_attempted");
        if (!PartitionAppetiteFavours(campaign, nation)) return false;

        var slices = 0;
        for (var mi = 0; mi < coalition.Count; mi++)
        {
            var member = coalition[mi];
            if (campaign.IsHumanControlled(member)) continue;
            if (!CampaignDiplomacy.SharesLandBorder(campaign, member.MapIndex, victim.MapIndex)) continue;
            if (PartitionDemand(campaign, member, victim)) slices++;
        }
        if (slices < 2) return false;
        Count("partition_coordinated");
        if (DiagnosticLogs.Enabled)
            DiagnosticLogs.Write("ai",
                $"AI_PARTITION coalition={coalition.Count} slices={slices} victim={victim.Tag} day={campaign.ElapsedDays}");
        return true;
    }

    /// <summary>
    /// The die a government throws before it agrees to carve up a neighbour.
    ///
    /// Thrown for itself when it is the one proposing, and thrown again for every ally a player's
    /// proposal puts to - one place, so that an invitation from a human is answered on the same
    /// arithmetic the computer uses for its own plans and not on a rule written later beside it.
    /// Same campaign, same day, same answer on every machine.
    /// </summary>
    internal static bool PartitionAppetiteFavours(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null) return false;
        return Roll(campaign.Seed, nation.Id, campaign.ElapsedDays) <
            M.Clamp(campaign.Defines.AiPartitionAppetite, 0f, 1f);
    }

    /// <summary>
    /// One taker's slice: the most populous of the victim's regions that touches the
    /// taker's own ground and can still be demanded. No case is required - the agreement
    /// is the case, and the notoriety of a demand nobody can justify is priced by the same
    /// ultimatum path as any other. The slice is chosen by PartitionCoordination, the player's
    /// half of the same instrument, because a distinct rule for a human's slice would be a
    /// second partition.
    /// </summary>
    internal static bool PartitionDemand(Campaign campaign, Nation member, Nation victim)
    {
        if (Ultimatum.PendingBetween(campaign, member.Id, victim.Id)) return false;
        var key = UltimatumKey(victim.Id);
        if (member.DecisionAvailableDay.Count > 0 &&
            member.DecisionAvailableDay.GetValueOrDefault(key) > campaign.ElapsedDays) return false;
        var best = PartitionCoordination.Slice(campaign, member, victim);
        if (best is null) return false;

        var demand = new Ultimatum.Demand { Regions = new[] { best.MapIndex } };
        // A player is never answered for: the demand is delivered rather than assessed, so a
        // victim who plays keeps the same right to refuse that a computer government exercises
        // here. This used to be the one hole in the instrument - an AI coalition could divide
        // every neighbour except one with a human in it.
        if (campaign.IsHumanControlled(victim))
        {
            if (!Ultimatum.ValidateTerms(campaign, member, victim, demand, out _)) return false;
            member.DecisionAvailableDay[key] = campaign.ElapsedDays + M.Max(30, campaign.Defines.AiUltimatumIntervalDays);
            if (!Ultimatum.Deliver(campaign, member, victim, demand).Accepted) return false;
            Count("partition_slice_delivered");
            return true;
        }
        var assessment = Ultimatum.Assess(campaign, member, victim, demand);
        if (!assessment.Valid) return false;
        member.DecisionAvailableDay[key] = campaign.ElapsedDays + M.Max(30, campaign.Defines.AiUltimatumIntervalDays);
        Ultimatum.Resolve(campaign, member, victim, demand, assessment.Response);
        Count(assessment.Response == Ultimatum.Answer.Yield ? "partition_slice_yielded" : "partition_slice_refused");
        return true;
    }
}

