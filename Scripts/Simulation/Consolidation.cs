using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public sealed partial class Nation
{
    /// <summary>The union this country is working to bring together (a formable id), or empty.</summary>
    public string ConsolidationProject = "";
    /// <summary>The country it is working on this month for it, or -1.</summary>
    public int ConsolidationFocusId = -1;
    /// <summary>How hard it is pushing, 0 to 1 (Consolidation.Ambition), as of its last review.</summary>
    public float ConsolidationAmbition;
}

public sealed partial class Defines
{
    /// <summary>How often a country reviews its union project, in days (staggered by country).</summary>
    public int ConsolidationReviewDays { get; set; } = 30;
    /// <summary>No union projects before this day: the world of January 2024 settles first.</summary>
    public int ConsolidationEarliestDay { get; set; } = 120;
    /// <summary>The ambition from which a government counts a member holding out as a reason for war.</summary>
    public float ConsolidationForceAmbition { get; set; } = 0.55f;
    /// <summary>What a member holding out is worth to a war judgement, at full ambition and the whole project.</summary>
    public float AiConsolidationAppetite { get; set; } = 1.4f;
    /// <summary>Opinion above the accession minimum a government courts a partner to before it asks.</summary>
    public float ConsolidationCourtingMargin { get; set; } = 15f;
    /// <summary>The ambition from which a government courts a kindred people (one of the same family, not the same nation).</summary>
    public float ConsolidationCourtingAmbition { get; set; } = 0.30f;
    /// <summary>How kindred, on average, a union's other members must be for a country to take it up as its own project.</summary>
    public float ConsolidationMinimumKinship { get; set; } = 0.25f;
    /// <summary>How often small splinters or cultural shards review potential unifications.</summary>
    public int ShardConsolidationReviewDays { get; set; } = 30;
    /// <summary>No shard consolidation before this day.</summary>
    public int ShardConsolidationEarliestDay { get; set; } = 90;
    /// <summary>Willingness required for two shards of the same culture to merge.</summary>
    public float ShardConsolidationAcceptance { get; set; } = 55f;
    /// <summary>Maximum number of states a nation can hold to be considered a splinter or shard.</summary>
    public int ShardMaxStates { get; set; } = 6;
    /// <summary>Maximum population a nation can hold to be considered a splinter or shard.</summary>
    public long ShardMaxPopulation { get; set; } = 35_000_000;
}

/// <summary>
/// A state that sets out to bring its kin together - Serbia and the lands of Yugoslavia, Russia
/// and the Union, Somalia and the Somali territories - and works at it for years.
///
/// The pieces were already in the game: unions a country may proclaim with peaceful accession
/// (common/formable_nations), the treaty that brings a willing partner in (PeacefulFormation),
/// the willingness a partner has - opinion, kinship, an alliance, a trade agreement, shared
/// politics - and the reasons for war a divided people gives (irredentism, lost land). What was
/// missing was the intention: the accession AI asked only once a founder already held most of
/// the union, so a Serbia holding a third of Yugoslavia never began.
///
/// So once a month the natural leader of each union - the eligible state holding most of it -
/// reviews it. A partner willing to join is invited. One that is not is courted, a step at a
/// time: relations, then a trade agreement, then an alliance, which are exactly the things its
/// willingness is made of. And a government that wants the union badly enough - an
/// authoritarian or nationalist one, settled at home, not held back by its own constitution -
/// also counts a member that holds out as a reason for war (WarValue). It still needs a cause
/// the world would accept: its own people across the border, ground that was once its own, an
/// ultimatum refused. A liberal Croatia is courted; a Republika Srpska's Bosnia may be fought.
/// </summary>
public static class Consolidation
{
    private sealed class Board
    {
        public readonly List<Nation> Nations = new();
    }

    private static readonly ConditionalWeakTable<Campaign, Board> Boards = new();
    [ThreadStatic] private static List<(Nation Partner, float Score, int Held)> _partnersScratch;

    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    /// <summary>The same consolidation pass, yielded between batches of countries.</summary>
    public static IEnumerable<int> TickStages(Campaign c)
    {
        if (c is null || !MechanicFeatures.SystemEnabled(c, nameof(Consolidation))) yield break;
        if (c.ProvinceMap is null || c.ProvinceController is null) yield break;
        var defines = c.Defines;
        if (c.ElapsedDays < defines.ConsolidationEarliestDay) yield break;
        var every = Math.Max(7, defines.ConsolidationReviewDays);
        var nations = Boards.GetOrCreateValue(c).Nations;
        nations.Clear();
        nations.AddRange(c.Nations);
        var ticked = 0;
        for (var ni = 0; ni < nations.Count; ni++)
        {
            var nation = nations[ni];
            if ((c.ElapsedDays + (long)nation.Id * 7) % every != 0) continue;
            if (ticked++ > 0 && Campaign.StageOverdue()) yield return 0;
            // A player's country pursues a union only when the player has handed diplomacy over.
            if (nation.IsHuman && !Delegation.Holds(nation, Delegation.Diplomacy)) continue;
            if (!FormableProclamationAi.EstablishedCountry(nation) || nation.Landless || nation.IsSubject || nation.Population <= 0 || !c.HasOwnedLand(nation))
            {
                Clear(nation);
                continue;
            }
            Review(c, nation);
            if (string.IsNullOrEmpty(nation.ConsolidationProject))
            {
                ReviewShardConsolidation(c, nation);
            }
        }
    }

    private static void Clear(Nation nation)
    {
        nation.ConsolidationProject = "";
        nation.ConsolidationFocusId = -1;
        nation.ConsolidationAmbition = 0f;
    }

    /// <summary>
    /// How hard a government pushes for its union: authoritarian creeds and nationalism push,
    /// a settled country can afford to, and a constitution that holds back wars of choice
    /// holds this back too (AiStatecraft.Restraint). Zero to one.
    /// </summary>
    public static float Ambition(Campaign c, Nation nation)
    {
        var ideology = PoliticsCore.IdeologyOf(nation);
        var nationalist = string.Equals(nation.Ideology, "nationalism", StringComparison.OrdinalIgnoreCase);
        var restraint = AiStatecraft.Restraint(c, nation);
        return DiplomacyRulesHook.ConsolidationAmbition(ideology.Authority, nationalist, nation.Stability, restraint);
    }

    private static void Review(Campaign c, Nation founder)
    {
        var project = Project(c, founder);
        if (project is null) { Clear(founder); return; }
        var (definition, owners, total) = project.Value;
        founder.ConsolidationProject = definition.Id;
        founder.ConsolidationAmbition = Ambition(c, founder);

        // Diplomacy pursues a project; only the shared situational policy proclaims it.
        // Do not bypass its fiscal reserve, recovery period or identity comparison here.
        if (FormableNations.CanForm(c, founder, definition)) return;

        // The members still outside, the most willing first: one step a month, on the one most
        // likely to give. Not one whose foreign policy another capital holds - it cannot sign.
        var partners = _partnersScratch ??= new List<(Nation Partner, float Score, int Held)>();
        partners.Clear();
        foreach (var (mapIndex, held) in owners)
        {
            if (mapIndex == founder.MapIndex || mapIndex == 0) continue;
            var n = c.NationByMapIndex(mapIndex);
            if (n is not { Population: > 0 } || !FormableProclamationAi.EstablishedCountry(n) || n.Landless ||
                n.AnswersTo(founder.Id) || founder.AnswersTo(n.Id) || n.IsSubject) continue;
            partners.Add((n, PeacefulFormation.Willingness(c, founder, n), held));
        }
        partners.Sort(static (left, right) =>
        {
            var cmp = right.Score.CompareTo(left.Score);
            if (cmp != 0) return cmp;
            cmp = right.Held.CompareTo(left.Held);
            return cmp != 0 ? cmp : left.Partner.Id.CompareTo(right.Partner.Id);
        });
        for (var pi = 0; pi < partners.Count; pi++)
        {
            var (partner, willing, _) = partners[pi];
            var relation = CampaignDiplomacy.Get(c, founder.Id, partner.Id);
            if (relation is null || relation.Stance == DiplomaticStance.AtWar) continue;
            // Kin only. The same people is courted by any government; a kindred people of the same
            // family only by one that wants the union; a foreign one by nobody - liberal Norway does
            // not set out to absorb Denmark, and a Turkish Byzantium does not court Athens.
            var kinship = PeacefulFormation.CulturalAffinity(founder, partner);
            if (kinship < 0.5f) continue;
            if (kinship < 1f && founder.ConsolidationAmbition < c.Defines.ConsolidationCourtingAmbition) continue;
            founder.ConsolidationFocusId = partner.Id;
            if (willing >= c.Defines.UnionAiAcceptance && PeacefulFormation.Refusal(c, founder, partner, definition).Length == 0)
            {
                new InviteFormationCommand { IssuerId = founder.Id, PartnerId = partner.Id, FormableId = definition.Id }.Apply(c);
                return;
            }
            // Courted, in the order its willingness is made of.
            if (relation.Opinion < c.Defines.UnionMinimumOpinion + c.Defines.ConsolidationCourtingMargin)
            {
                new ImproveRelationsCommand { IssuerId = founder.Id, TargetId = partner.Id }.Apply(c);
                return;
            }
            if (!relation.TradeAgreement)
            {
                DealTally.Count("trade_agreement.asked.union_courting");
                // Courting toward a union is free trade, the one kind of agreement a union is made of.
            new ProposeAgreementCommand { IssuerId = founder.Id, TargetId = partner.Id, Kind = AgreementKind.TradeAgreement,
                Trade = TradeTermsCatalog.Build(c, TradeTermsCatalog.Find("free_trade"), founder, partner) }.Apply(c);
                return;
            }
            if (relation.Stance != DiplomaticStance.Allied)
            {
                new ProposeAllianceCommand { IssuerId = founder.Id, TargetId = partner.Id }.Apply(c);
                return;
            }
            // Allied, trading and friendly and still not willing: nothing more diplomacy can do
            // this month. The next partner may be readier.
        }
    }

    /// <summary>
    /// The union a country leads: one it may proclaim, open to peaceful accession, not yet
    /// proclaimed by anybody, whose politics it already has, of which it holds a part - and more
    /// of it than any other country that could lead it. The one nearest completion wins.
    /// </summary>
    public static (FormableNation Definition, Dictionary<int, int> Owners, int Total)? Project(Campaign c, Nation founder)
    {
        if (c?.ProvinceMap is null || founder is null || !c.FeatureEnabled("formable_nations")) return null;
        if (!CanPursueNation(c, founder)) return null;
        (FormableNation, Dictionary<int, int>, int)? best = null;
        var bestShare = 0f;
        HashSet<int> founderIdentity = null;
        var all = FormableNations.AllList;
        for (var di = 0; di < all.Count; di++)
        {
            var definition = all[di];
            if (!definition.AiFoundation || !definition.PeacefulAccession || !CanPursueDefinitionFast(c, founder, definition))
                continue;
            if (HasFormedNation(c, definition.Id)) continue;
            var (owners, total) = Owners(c, definition);
            if (total == 0) continue;
            var mine = owners.GetValueOrDefault(founder.MapIndex);
            if (mine == 0 || mine == total) continue;
            founderIdentity ??= FormableNations.CountryIdentity(c, founder);
            var idSet = string.Equals(founder.FormedNationId, definition.Id, StringComparison.OrdinalIgnoreCase)
                ? null : founderIdentity;
            if (FormableNations.SmallerThanCountry(c, founder, definition, idSet)) continue;
            if (!FormableNations.ReligionMandate(c, founder, definition)) continue;
            // The natural leader only: nobody else who could lead it holds more of it.
            var outranked = false;
            foreach (var (mapIndex, count) in owners)
            {
                if (mapIndex == founder.MapIndex || count <= mine) continue;
                var other = c.NationByMapIndex(mapIndex);
                if (other is not null && CanPursue(c, other, definition)) { outranked = true; break; }
            }
            if (outranked) continue;
            // A union of kin: how kindred the rest of it is to us, weighted by how much each holds.
            var kinWeight = 0f;
            var otherCount = 0;
            foreach (var (mapIndex, count) in owners)
            {
                if (mapIndex == founder.MapIndex) continue;
                var other = c.NationByMapIndex(mapIndex);
                if (other is null) continue;
                kinWeight += PeacefulFormation.CulturalAffinity(founder, other) * count;
                otherCount += count;
            }
            var kinship = otherCount > 0 ? kinWeight / otherCount : 0f;
            if (kinship < c.Defines.ConsolidationMinimumKinship) continue;
            var share = mine / (float)total * (0.5f + kinship);
            if (share <= bestShare) continue;
            bestShare = share;
            best = (definition, owners, total);
        }
        return best;
    }

    private static bool HasFormedNation(Campaign c, string definitionId)
    {
        for (var i = 0; i < c.Nations.Count; i++)
            if (c.Nations[i].FormedNationId == definitionId) return true;
        return false;
    }

    private static bool ContainsIgnoreCase(string[] items, string value)
    {
        for (var i = 0; i < items.Length; i++)
            if (string.Equals(items[i], value, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool CanPursueNation(Campaign c, Nation n) => n.Population > 0 && !n.IsSubject &&
        !n.Landless && !c.Fallen.Contains(n.Id) && c.HasOwnedLand(n) && FormableProclamationAi.EstablishedCountry(n);

    private static bool CanPursueDefinitionFast(Campaign c, Nation n, FormableNation d) =>
        FormableNations.CompatibleProclamation(n, d) &&
        (d.RequiredIdeology.Length == 0 || ContainsIgnoreCase(d.RequiredIdeology, n.Ideology)) &&
        (d.RequiredGovernment.Length == 0 || ContainsIgnoreCase(d.RequiredGovernment, n.Government)) &&
        FormableNations.Eligible(c, n, d);

    // A larger holder only has precedence if it could actually lead this project. A
    // subject or a country with an incompatible prior identity must not freeze it forever.
    private static bool CanPursue(Campaign c, Nation n, FormableNation d) =>
        CanPursueNation(c, n) && CanPursueDefinitionFast(c, n, d) &&
        FormableNations.ReligionMandate(c, n, d) &&
        !FormableNations.SmallerThanCountry(c, n, d);

    private sealed class OwnersBoard
    {
        public int Revision = int.MinValue;
        public int StateCount = -1;
        public readonly Dictionary<string, (Dictionary<int, int> Owners, int Total)> Cache = new(StringComparer.Ordinal);
        public readonly Stack<Dictionary<int, int>> Pool = new();
    }

    private static readonly ConditionalWeakTable<Campaign, OwnersBoard> OwnersBoards = new();

    /// <summary>Who holds the union's ground, province by province, by map index. Kept for the layout.</summary>
    private static (Dictionary<int, int> Owners, int Total) Owners(Campaign c, FormableNation definition)
    {
        var board = OwnersBoards.GetOrCreateValue(c);
        if (board.Revision != c.OwnershipRevision || board.StateCount != c.States.Count)
        {
            foreach (var entry in board.Cache.Values)
                if (entry.Owners.Count > 0) { entry.Owners.Clear(); board.Pool.Push(entry.Owners); }
            board.Cache.Clear();
            board.Revision = c.OwnershipRevision;
            board.StateCount = c.States.Count;
        }
        if (board.Cache.TryGetValue(definition.Id, out var cached)) return cached;
        var map = c.ProvinceMap;
        var owners = board.Pool.Count > 0 ? board.Pool.Pop() : new Dictionary<int, int>();
        var total = 0;
        foreach (var province in PeacefulFormation.Territory(c, definition))
        {
            if (province <= 0 || province > map.ProvinceCount || map.WaterByProvince[province]) continue;
            var owner = map.ProvinceToNation[province];
            if (owner == 0) continue;
            owners[owner] = owners.GetValueOrDefault(owner) + 1;
            total++;
        }
        return board.Cache[definition.Id] = (owners, total);
    }

    /// <summary>
    /// What a member of our union holding out is worth to a war judgement: nothing for a
    /// government that does not want the union badly enough, and for one that does, its
    /// ambition times the share of the union the other holds.
    /// </summary>
    public static float WarValue(Campaign c, Nation nation, Nation other)
    {
        if (c is null || nation is null || other is null || !c.FeatureEnabled("formable_nations") ||
            string.IsNullOrEmpty(nation.ConsolidationProject)) return 0f;
        if (nation.ConsolidationAmbition < c.Defines.ConsolidationForceAmbition) return 0f;
        var definition = FormableNations.Find(nation.ConsolidationProject);
        if (definition is null || !definition.AiFoundation || !FormableNations.Eligible(c, nation, definition) ||
            !FormableNations.CompatibleProclamation(nation, definition) || !FormableNations.ReligionMandate(c, nation, definition) ||
            (definition.RequiredIdeology.Length > 0 && !ContainsIgnoreCase(definition.RequiredIdeology, nation.Ideology)) ||
            (definition.RequiredGovernment.Length > 0 && !ContainsIgnoreCase(definition.RequiredGovernment, nation.Government))) return 0f;
        var (owners, total) = Owners(c, definition);
        if (total == 0) return 0f;
        var theirs = owners.GetValueOrDefault(other.MapIndex) / (float)total;
        // Kindred holders only: a union is never a reason to fight a foreign people.
        var kinship = PeacefulFormation.CulturalAffinity(nation, other);
        return DiplomacyRulesHook.ConsolidationWarValue(
            nation.ConsolidationAmbition, c.Defines.ConsolidationForceAmbition,
            theirs, kinship, c.Defines.AiConsolidationAppetite);
    }

    /// <summary>Checks whether a nation is an emergent splinter, rebel shard, or micro-state.</summary>
    public static bool IsSplinterOrShard(Campaign c, Nation n)
    {
        if (n is null || n.Population <= 0 || n.Movement is not null || n.IsSubject || c.Fallen.Contains(n.Id)) return false;
        if (!c.HasOwnedLand(n)) return false;
        if (n.Tag.StartsWith("R_") || n.Tag.StartsWith("M_")) return true;
        // A shard is a piece the game's own risings and releases made. A small country of 2024 is
        // a nation, not a shard: counted as one, Switzerland "consolidated" Austria on day 143.
        if (!CultureUnion.BornInPlay(n)) return false;
        if (n.Population > c.Defines.ShardMaxPopulation) return false;
        var maxStates = c.Defines.ShardMaxStates;
        var count = 0;
        var states = c.States;
        for (var i = 0; i < states.Count; i++)
            if (states[i].NationMapIndex == n.MapIndex && ++count > maxStates) return false;
        return true;
    }

    /// <summary>Willingness of a kindred shard to unify into a coherent state.</summary>
    public static float ShardWillingness(Campaign c, Nation founder, Nation partner)
    {
        var relation = CampaignDiplomacy.Peek(c, founder.Id, partner.Id);
        var opinion = relation?.Opinion ?? 0f;
        var culture = PeacefulFormation.CulturalAffinity(founder, partner);
        var distance = PoliticsCore.IdeologicalDistance(founder, partner);
        var allied = relation?.Stance == DiplomaticStance.Allied ? 20f : 0f;
        var trade = relation?.TradeAgreement == true ? 15f : 0f;
        var nonAggression = relation?.NonAggressionPact == true ? 10f : 0f;
        var govMatch = founder.Government == partner.Government ? 10f : 0f;
        var stability = (founder.Stability - 0.5f) * 20f;
        var relativeSize = Math.Clamp((float)founder.Population / Math.Max(1, partner.Population), 0.5f, 3.0f);
        var sizeBonus = (relativeSize - 1f) * 10f;

        return M.Clamp(opinion * 0.40f + culture * 30f + allied + trade + nonAggression + govMatch + stability + sizeBonus - distance * 25f, 0f, 100f);
    }

    private static bool InLiveWar(Campaign c, int nationId)
    {
        var live = Warfare.LiveWars(c);
        for (var i = 0; i < live.Count; i++)
        {
            var war = live[i];
            if (!war.Ended && war.Involves(nationId)) return true;
        }
        return false;
    }

    /// <summary>Reviews adjacent kindred splinters and initiates courting or organic unification.</summary>
    public static void ReviewShardConsolidation(Campaign c, Nation founder)
    {
        if (c?.ProvinceMap is null || founder is null) return;
        if (c.ElapsedDays < c.Defines.ShardConsolidationEarliestDay) return;
        if (!IsSplinterOrShard(c, founder)) return;
        if (InLiveWar(c, founder.Id)) return;

        Nation partner = null;
        var bestWilling = float.NegativeInfinity;
        foreach (var neighborMapIndex in CampaignDiplomacy.Neighbours(c, founder.MapIndex))
        {
            var other = c.NationByMapIndex(neighborMapIndex);
            if (other is null || other.Id == founder.Id ||
                c.Fallen.Contains(other.Id) || other.Movement is not null || other.IsSubject ||
                !IsSplinterOrShard(c, other) || InLiveWar(c, other.Id) ||
                PeacefulFormation.CulturalAffinity(founder, other) < 0.5f ||
                PoliticsCore.IdeologicalDistance(founder, other) > 0.65f)
                continue;
            var score = ShardWillingness(c, founder, other);
            if (partner is null || score > bestWilling || (score == bestWilling && other.Id < partner.Id))
            {
                partner = other;
                bestWilling = score;
            }
        }

        if (partner is null) return;

        // If partner is substantially larger than founder and not a rebel tag, let the larger one initiate
        if (partner.Population > founder.Population * 1.5f && !partner.Tag.StartsWith("R_")) return;

        var offerKey = ShardOfferKey(founder.Id, partner.Id);
        if (partner.DecisionAvailableDay.GetValueOrDefault(offerKey) > c.ElapsedDays) return;

        var willing = bestWilling;
        if (willing >= c.Defines.ShardConsolidationAcceptance)
        {
            partner.DecisionAvailableDay[offerKey] = c.ElapsedDays + ShardOfferDays;
            if (!partner.IsHuman || c.NobodyPlays)
            {
                ExecuteShardConsolidation(c, founder, partner);
                return;
            }

            RaiseShardProposal(c, founder, partner);
            return;
        }

        // Court them if willingness is not yet high enough
        var relation = CampaignDiplomacy.Get(c, founder.Id, partner.Id);
        if (relation is null || relation.Stance == DiplomaticStance.AtWar) return;

        if (relation.Opinion < 35f)
        {
            new ImproveRelationsCommand { IssuerId = founder.Id, TargetId = partner.Id }.Apply(c);
            return;
        }
        if (!relation.TradeAgreement)
        {
            DealTally.Count("trade_agreement.asked.union_courting");
            // Courting toward a union is free trade, the one kind of agreement a union is made of.
            new ProposeAgreementCommand { IssuerId = founder.Id, TargetId = partner.Id, Kind = AgreementKind.TradeAgreement,
                Trade = TradeTermsCatalog.Build(c, TradeTermsCatalog.Find("free_trade"), founder, partner) }.Apply(c);
            return;
        }
        if (relation.Stance != DiplomaticStance.Allied)
        {
            new ProposeAllianceCommand { IssuerId = founder.Id, TargetId = partner.Id }.Apply(c);
            return;
        }
    }

    /// <summary>The proposal one splinter has made to another, remembered on the one asked.</summary>
    public static string ShardOfferKey(int founder, int partner) => "shard_offer/" + founder + "/" + partner;

    /// <summary>How long a splinter that was asked is not asked again by the same one.</summary>
    public const int ShardOfferDays = 60;

    /// <summary>
    /// Why these two splinters cannot merge, or empty: the conditions the computer's own review
    /// (ReviewShardConsolidation) asks, for whoever proposes. Both are splinters or shards born in play,
    /// neighbours, at peace, kindred (affinity 0.5 or more) and not too far apart in politics (0.65 at
    /// most); the larger leads; and the one asked was not asked by the same splinter in the last
    /// <see cref="ShardOfferDays"/> days - which an answer to that very proposal ignores.
    /// </summary>
    public static string ShardRefusal(Campaign c, Nation founder, Nation partner, bool ignoreOfferCooldown = false)
    {
        if (c is null || founder is null || partner is null || founder.Id == partner.Id)
            return Loc.Get("Choose a kindred splinter state to merge with.");
        if (!MechanicFeatures.SystemEnabled(c, nameof(Consolidation)) || c.ProvinceMap is null || c.ProvinceController is null)
            return Loc.Get("Mergers of splinter states are disabled in this scenario.");
        if (c.ElapsedDays < c.Defines.ShardConsolidationEarliestDay)
            return Loc.Format("No mergers before day {0}: the new map settles first.", c.Defines.ShardConsolidationEarliestDay);
        if (!IsSplinterOrShard(c, founder) || !IsSplinterOrShard(c, partner))
            return Loc.Get("Only small states born of risings and releases merge this way.");
        if (InLiveWar(c, founder.Id) || InLiveWar(c, partner.Id))
            return Loc.Get("A merger is a peace-time act; neither state may be at war.");
        // The same neighbours the review walks (CampaignDiplomacy.Neighbours).
        if (!CampaignDiplomacy.SharesLandBorder(c, founder.MapIndex, partner.MapIndex))
            return Loc.Get("The two states must be neighbours.");
        if (PeacefulFormation.CulturalAffinity(founder, partner) < 0.5f)
            return Loc.Get("A merger needs kindred peoples.");
        if (PoliticsCore.IdeologicalDistance(founder, partner) > 0.65f)
            return Loc.Get("Their politics are too far from ours for one state.");
        if (partner.Population > founder.Population * 1.5f && !partner.Tag.StartsWith("R_"))
            return Loc.Get("The larger state leads a merger; it is theirs to propose.");
        if (!ignoreOfferCooldown && partner.DecisionAvailableDay.GetValueOrDefault(ShardOfferKey(founder.Id, partner.Id)) > c.ElapsedDays)
            return Loc.Get("This state was asked recently; give it time.");
        return "";
    }

    /// <summary>
    /// Propose a merger of two splinters, as the computer's review proposes one: a splinter somebody plays
    /// finds the proposal on its desk (the same one the review sends); one nobody plays merges when its
    /// willingness reaches ShardConsolidationAcceptance. Either way the one asked is not asked again for
    /// <see cref="ShardOfferDays"/> days.
    /// </summary>
    public static UnionAnswer Propose(Campaign c, Nation founder, Nation partner, out string result)
    {
        result = ShardRefusal(c, founder, partner);
        if (result.Length != 0) return UnionAnswer.Refused;
        partner.DecisionAvailableDay[ShardOfferKey(founder.Id, partner.Id)] = c.ElapsedDays + ShardOfferDays;
        if (partner.IsHuman && !c.NobodyPlays)
        {
            RaiseShardProposal(c, founder, partner);
            result = Loc.Format("The proposal is with {0}.", partner.DisplayName);
            return UnionAnswer.Asked;
        }
        if (ShardWillingness(c, founder, partner) >= c.Defines.ShardConsolidationAcceptance)
        {
            var name = partner.DisplayName;
            ExecuteShardConsolidation(c, founder, partner);
            result = Loc.Format("{0} has merged with us.", name);
            return UnionAnswer.Accepted;
        }
        c.MarkStrategicChange();
        DiagnosticLogs.Write("simulation",
            $"SHARD_MERGER_DECLINED founder={founder.Tag} partner={partner.Tag} day={c.ElapsedDays}");
        result = Loc.Format("{0} declines the merger.", partner.DisplayName);
        return UnionAnswer.Declined;
    }

    /// <summary>The merger proposal on a player's desk; the review and a proposal by command send the same one.</summary>
    private static void RaiseShardProposal(Campaign c, Nation founder, Nation partner)
    {
        var id = c.PendingEvents.Count == 0 ? 1 : c.PendingEvents.Max(e => e.Id) + 1;
        c.PendingEvents.Add(new PendingCampaignEvent
        {
            Id = id,
            NationId = partner.Id,
            CreatedDay = c.ElapsedDays,
            ExpiresDay = c.ElapsedDays + 30,
            Title = Loc.Format("Unification Proposal from {0}", founder.DisplayName),
            Description = Loc.Format("{0} invites our kindred peoples to merge our lands, armed forces, and institutions into a single unified sovereign state.", founder.DisplayName),
            Options = new[]
            {
                new CampaignEventOption
                {
                    Title = "Agree to national unification",
                    Consequence = "Integrate our territory and army into the union.",
                    ShardConsolidateFounderId = founder.Id
                },
                new CampaignEventOption
                {
                    Title = "Remain an independent state",
                    Consequence = "Decline the unification proposal."
                }
            }
        });
        c.MarkStrategicChange();
    }

    /// <summary>Executes the diplomatic consolidation of two kindred splinter nations.</summary>
    public static void ExecuteShardConsolidation(Campaign c, Nation founder, Nation partner)
    {
        if (c is null || founder is null || partner is null || founder.Id == partner.Id) return;
        if (c.Fallen.Contains(founder.Id) || c.Fallen.Contains(partner.Id)) return;

        // If founder is a generic rebel tag while partner is an established nation, let partner absorb founder
        if (founder.Tag.StartsWith("R_") && !partner.Tag.StartsWith("R_"))
        {
            (founder, partner) = (partner, founder);
        }

        PeacefulFormation.IntegratePartner(c, founder, partner);
        c.Chronicle.Record(c, "shard_consolidated", founder.Id, partner.Id, subject: partner.DisplayName);
        c.MarkStrategicChange();
    }
}

/// <summary>
/// Propose a merger of two kindred splinter states (Consolidation.Propose). It merges nothing without
/// the other side's consent: a splinter nobody plays answers at once, a player's finds it on their desk.
/// </summary>
public sealed class ConsolidateSplintersCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int PartnerId { get; init; }
    public UnionAnswer Answer { get; private set; } = UnionAnswer.Refused;
    public string Result { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        Answer = Consolidation.Propose(campaign, campaign?.NationById(IssuerId), campaign?.NationById(PartnerId), out var result);
        Result = result;
    }
}
