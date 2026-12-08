using System;
using System.Collections.Generic;
using System.Numerics;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// The programmes of foreign sway (step 10 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, II.3.1,
    /// II.3.3, II.5). false: no programme starts, runs or is paid, the computer chooses none, a public
    /// campaign gives no stake, and the world is the one step 9 left bit for bit.
    /// </summary>
    public bool SwayProgrammesEnabled { get; set; } = true;

    /// <summary>The share of a programme's growth taken from the other powers' stakes there, in proportion to them (II.3.1, the tug of war).</summary>
    public float SwayErosion { get; set; } = 0.25f;

    /// <summary>The growth of every power but the one holding the sphere is multiplied by this there (II.3.4).</summary>
    public float SwaySphereDamping { get; set; } = 0.85f;

    /// <summary>Each sphere a power holds makes all its programmes this much dearer in political credit (II.3.3).</summary>
    public float SphereUpkeep { get; set; } = 0.15f;

    /// <summary>Prices grow by this share at the far end of <see cref="SwayPriceDistanceKm"/> between the capitals (II.3.3).</summary>
    public float DistancePriceFactor { get; set; } = 0.5f;
    public float SwayPriceDistanceKm { get; set; } = 8000f;

    /// <summary>After so many weeks without money or credit, a power's weekly programmes in a country end (II.3.3).</summary>
    public int SwayUnpaidWeeksEnd { get; set; } = 4;

    /// <summary>aff = base + span · (1 − ideological distance): 0.6 to 1.4 (II.3.1).</summary>
    public float SwayAffinityBase { get; set; } = 0.6f;
    public float SwayAffinitySpan { get; set; } = 0.8f;

    /// <summary>
    /// The country's resistance R (II.3.1): base + authority · max(0, its authority) + closed · (1 −
    /// sway_openness of its government) + counter-intelligence · CI, from 0 to max. The laws of step 13
    /// add to it when they come.
    /// </summary>
    public float SwayResistanceBase { get; set; } = 0.15f;
    public float SwayResistanceAuthority { get; set; } = 0.4f;
    public float SwayResistanceClosed { get; set; } = 0.3f;
    public float SwayResistanceCounterIntelligence { get; set; } = 0.3f;
    public float SwayResistanceMax { get; set; } = 0.8f;

    /// <summary>The computer looks at its programmes once in so many days, each country on its own day (II.5).</summary>
    public int SwayAiCycleDays { get; set; } = 30;

    /// <summary>At most so many countries the computer weighs for a programme in a month (II.5).</summary>
    public int SwayAiCandidates { get; set; } = 12;

    /// <summary>A programme is started when its score is above this (II.5).</summary>
    public float SwayAiStartScore { get; set; } = 0.35f;

    /// <summary>The share of its weekly income a country will put into one programme: afford = 1 − price / (this · income) (II.5).</summary>
    public float SwayBudgetShare { get; set; } = 0.03f;

    /// <summary>How much the risk of a programme being found out weighs: rate · 52 weeks · CI · this (II.5).</summary>
    public float SwayAiCaution { get; set; } = 1f;

    /// <summary>What a country is worth to the computer as a candidate: its own subject, a rival's sphere (or its own weight under pressure), anyone else 1 (II.5).</summary>
    public float SwayAiSubjectValue { get; set; } = 1.5f;
    public float SwayAiRivalSphereValue { get; set; } = 1.2f;

    /// <summary>A programme that has held the stake under <see cref="SwayAiKeepAbove"/> for so many days is stopped by the computer (II.5).</summary>
    public int SwayAiPatienceDays { get; set; } = 182;
    public float SwayAiKeepAbove { get; set; } = 15f;

    /// <summary>
    /// The computer spreads its instruments: each programme of a kind it already runs makes the next of
    /// that kind worth 1 / (1 + this · how many), so a power with several places mixes the kinds.
    /// </summary>
    public float SwayAiKindSpread { get; set; } = 0.5f;

    /// <summary>
    /// The computer layers its programmes: a country where it already runs one is worth this much more
    /// to the next (1 + this), so instruments gather into weight and spheres instead of spreading thin.
    /// </summary>
    public float SwayAiFocus { get; set; } = 1.5f;

    /// <summary>With no place or no money for a programme the computer runs a public campaign instead (II.5)...</summary>
    public bool SwayAiOutreach { get; set; } = true;

    /// <summary>...one at a time, and no sooner than so many days after it began the last one.</summary>
    public int SwayAiOutreachDays { get; set; } = 180;
}

/// <summary>
/// One kind of programme (common/foreign_sway, <c>programmes</c>; II.3.3): what it grows, what it
/// costs, what it needs and what it does besides. Its bit in <see cref="SwayStake.Programmes"/> is
/// <see cref="Index"/>, given in the order the data names the kinds.
/// </summary>
public sealed class SwayProgramme
{
    public string Id = "";
    public string Name = "";
    public string Reach = "public";
    public int Index;
    public float Growth;
    public float GdpCostShare;
    public float PoliticalPoints;
    public float Exposure;
    /// <summary>0: runs until stopped; more: ends by itself after so many weeks (the stake counts them in <see cref="SwayStake.InvestmentWeeksLeft"/>).</summary>
    public int Weeks;
    public float OneOffGdpShare;
    public float OneOffToTarget;
    public float TradeAgreementGrowth = 1f;
    public bool NotAtWar = true;
    public bool HasMinOpinion;
    public float MinOpinion;
    public bool OrAlliance;
    public float PublicImageWeekly;
    public float ArmyExperienceWeekly;
    /// <summary>
    /// How the computer weighs the kind (II.5): its base fit, times <see cref="AiTradeAgreement"/> in a
    /// country it holds a trade agreement with, times <see cref="AiAlly"/> in its ally or subject. One
    /// leaves the score as the design writes it.
    /// </summary>
    public float AiWeight = 1f;
    public float AiTradeAgreement = 1f;
    public float AiAlly = 1f;

    // ---- step 11, the seam with the parties (II.3.3, II.3.6, II.4) ----

    /// <summary>The programme works through one party of the target (<see cref="SwayStake.BackedPartyId"/>): support of a party, covert funding.</summary>
    public bool BacksParty;
    /// <summary>A secret programme: found out, the stake keeps SwayExposedCovertKeep and the network riding it is cut down (II.3.6).</summary>
    public bool Covert;
    /// <summary>While it runs, the target's ideologies are pulled towards the power's (II.4): culture and media.</summary>
    public bool IdeologyPull;
    /// <summary>The power's stake in the target it needs to start (support of a party: presence, 15).</summary>
    public float MinStake;
    /// <summary>Only a legal party may be backed; one banned or driven underground loses this programme (II.3.7).</summary>
    public bool LegalPartyOnly;
    /// <summary>The covert operation (common/covert_operations) whose network the programme rides: it needs the operation's strength of network and a network not lying low.</summary>
    public string CovertOperation = "";
    /// <summary>The weekly chance of being found out besides <see cref="Exposure"/>: this · counter-intelligence · (1 − the power's network there).</summary>
    public float ExposureWatch;
    /// <summary>The reason (common/opinion_modifiers) the target's government holds against the power while it backs a party in opposition; "" none.</summary>
    public string OppositionOpinion = "";
    /// <summary>The reason the target holds against the power when the programme is found out; "" none.</summary>
    public string ExposedOpinion = "";

    public int Bit => 1 << Index;
    public bool Timed => Weeks > 0;
}

/// <summary>What a <see cref="SwayCommand"/> does: begin a programme or end it. Step 12 and 13 add asks, restrictions and counter-campaigns.</summary>
public enum SwayAction : byte { Start, Stop }

/// <summary>Why a <see cref="SwayCommand"/> cannot be carried out; one list for the player and the computer.</summary>
public enum SwayRefusal : byte
{
    None, Off, NoCountry, UnknownProgramme, Running, NotRunning, AtWar, Barred, Opinion, Places, NoRoom, Treasury, PoliticalCredit,
    // Step 11, the programmes through a party (II.3.3).
    NoParty, PartyNotLegal, OtherParty, Stake, Network, NetworkQuiet
}

/// <summary>
/// The one command of foreign sway's programmes (II.5): the player's dossier and the computer's month
/// issue it alike, with one check (<see cref="ForeignSway.Check"/>) and one price.
/// </summary>
public sealed class SwayCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public SwayAction Action { get; init; }
    public string Programme { get; init; } = "";
    /// <summary>The party of the target a party programme backs (its id, "SRB.p7"); "" for the other kinds and for a stop.</summary>
    public string Party { get; init; } = "";
    public bool Done { get; private set; }
    public SwayRefusal Refused { get; private set; }

    public void Apply(Campaign c)
    {
        Refused = ForeignSway.Check(c, IssuerId, TargetId, Action, Programme, partyId: Party);
        Done = Refused == SwayRefusal.None && ForeignSway.Carry(c, IssuerId, TargetId, Action, Programme, Party);
    }

    /// <summary>Why it cannot be done now, in words; empty when it can.</summary>
    public string Refusal(Campaign c) => ForeignSway.Refusal(c, IssuerId, TargetId, Action, Programme, Party);
}

public sealed partial class Campaign
{
    /// <summary>For each power, the countries it holds a stake in (ForeignSway.HeldIndex). Built when first asked; not saved.</summary>
    internal ForeignSway.HeldIndex SwayHeld;

    /// <summary>What foreign sway's programmes have done in this run, for the bench and the tests. Not saved, never read by the simulation.</summary>
    public ForeignSway.Counters SwayCounters { get; } = new();
}

/// <summary>
/// Step 10 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md: the programmes (II.3.1, II.3.3, II.5).
///
/// A power pays each week for programmes in a country - culture and media, investment, advisers -
/// and each adds its growth times eff to the stake there: the two countries' ideological affinity,
/// the country's resistance, the room left in the stake, the crowd of powers there and another
/// power's sphere all bend it, and the era's norm multiplies it. A quarter of what a programme grows
/// is taken from the others there in proportion to their stakes, so stakes share a country rather
/// than add up. A power runs as many programmes as its GDP gives places (1 to 6), and each sphere it
/// holds makes all of them dearer.
///
/// The player starts and stops programmes from the dossier, the computer once a month on its own
/// day, both through <see cref="SwayCommand"/> with one check and one price. The computer weighs at
/// most a dozen countries from lists it already has - its own stakes, its land neighbours, its three
/// largest trade partners - by its character (sway_appetite and sway_programmes of
/// common/ai_strategy). Nothing is drawn; no pair of countries is walked.
/// </summary>
public static partial class ForeignSway
{
    /// <summary>Whether programmes run in this world: sway on, its programme switch on and at least one kind in the data.</summary>
    public static bool ProgrammesOn(Campaign c) =>
        Enabled(c) && c.Defines.SwayProgrammesEnabled && ForeignSwayCatalog.Programmes.Count > 0;

    // ---- what a run did, for the bench and the tests ---------------------------------------------

    /// <summary>Counts of what the programmes did in this run (per campaign, not saved, read by nothing in the simulation).</summary>
    public sealed class Counters
    {
        public readonly int[] StartedByKind = new int[ForeignSwayCatalog.MaxProgrammes];
        public readonly int[] StartedByComputer = new int[ForeignSwayCatalog.MaxProgrammes];
        public int Stopped, StoppedByComputer, EndedUnpaid, EndedAtWar, OutreachByComputer, WeeksPaid, WeeksUnpaid;
        public double MoneyPaid;
        /// <summary>Step 11: programmes found out (in all and by kind), party programmes ended by their party gone or banned.</summary>
        public int Exposed, PartyGone, PartyBanned;
        public readonly int[] ExposedByKind = new int[ForeignSwayCatalog.MaxProgrammes];
        /// <summary>Step 12: changes of the ruling party, those with a foreign backer of the winner, splinters born with their sponsor's stake.</summary>
        public int RulingChanges, RulingChangesBacked, SplintersBacked, CoupsBacked;
        /// <summary>Step 12: every influence ask put and how it ended, in order (rare; the bench reads it).</summary>
        public readonly List<InfluenceAskRecord> Asks = new();
    }

    // ---- the index of held stakes ------------------------------------------------------------------

    /// <summary>
    /// For each power, the countries it holds a stake in, ascending: what a power's places, spheres
    /// and the computer's candidates are read from, so nothing walks every country for one power. Built
    /// by one walk of the stakes when first asked (after a load too) and kept by the places that make
    /// and remove a stake. A reader always finds the stake itself, so an entry the index still holds
    /// for a stake that went another way changes no answer.
    /// </summary>
    public sealed class HeldIndex
    {
        public List<int>[] ByActor = Array.Empty<List<int>>();

        public void Add(int actor, int target)
        {
            if (actor < 0 || target < 0) return;
            if (ByActor.Length <= actor) Array.Resize(ref ByActor, Math.Max(actor + 1, ByActor.Length * 2));
            var list = ByActor[actor] ??= new List<int>(4);
            var at = list.BinarySearch(target);
            if (at < 0) list.Insert(~at, target);
        }

        public void Remove(int actor, int target)
        {
            if ((uint)actor >= (uint)ByActor.Length || ByActor[actor] is not { } list) return;
            var at = list.BinarySearch(target);
            if (at >= 0) list.RemoveAt(at);
        }

        public List<int> Of(int actor) => (uint)actor < (uint)ByActor.Length ? ByActor[actor] : null;
    }

    internal static HeldIndex Held(Campaign c)
    {
        if (c.SwayHeld is { } built) return built;
        var index = new HeldIndex();
        var nations = c.Nations;
        for (var id = 0; id < nations.Count; id++)
        {
            if (nations[id]?.SwayStakes is not { Count: > 0 } stakes) continue;
            for (var i = 0; i < stakes.Count; i++) index.Add(stakes[i].Actor, nations[id].Id);
        }
        c.SwayHeld = index;
        return index;
    }

    private static void NoteHeld(Campaign c, int actor, int target) => c?.SwayHeld?.Add(actor, target);

    private static void NoteUnheld(Campaign c, int actor, int target) => c?.SwayHeld?.Remove(actor, target);

    /// <summary>How many programmes a power runs in all countries together (its places used).</summary>
    public static int ProgrammesRun(Campaign c, int actorId)
    {
        var held = c is null ? null : Held(c).Of(actorId);
        if (held is null) return 0;
        var count = 0;
        for (var i = 0; i < held.Count; i++)
            if (StakeOf(c.NationById(held[i]), actorId) is { Programmes: not 0 } stake)
                count += BitOperations.PopCount((uint)stake.Programmes);
        return count;
    }

    /// <summary>How many spheres a power holds (II.3.4), each one making its programmes dearer.</summary>
    public static int SpheresHeld(Campaign c, int actorId)
    {
        var held = c is null ? null : Held(c).Of(actorId);
        if (held is null) return 0;
        var count = 0;
        for (var i = 0; i < held.Count; i++)
            if (StakeOf(c.NationById(held[i]), actorId) is { Tier: 3 }) count++;
        return count;
    }

    /// <summary>How many programmes this power may run in all countries together, by its GDP (II.3.3).</summary>
    public static int Places(Nation actor) => actor is null ? 0 : ForeignSwayCatalog.SlotsFor(actor.Gdp);

    // ---- prices ----------------------------------------------------------------------------------------

    /// <summary>1 + DistancePriceFactor · min(1, km between the capitals / SwayPriceDistanceKm): a small neighbour is cheap, a large far country dear.</summary>
    public static float DistanceFactor(Defines d, Nation actor, Nation target)
    {
        if (actor is null || target is null) return 1f;
        var km = AllianceSystem.CapitalKm(actor, target);
        var span = MathF.Max(1f, d.SwayPriceDistanceKm);
        var factor = 1f + MathF.Max(0f, d.DistancePriceFactor) * Math.Clamp(float.IsFinite(km) ? km / span : 1f, 0f, 1f);
        return factor;
    }

    /// <summary>The money a week of this programme costs: its share of the target's GDP times the distance factor.</summary>
    public static float WeeklyMoney(Defines d, SwayProgramme p, Nation actor, Nation target) =>
        p is null || target is null ? 0f : p.GdpCostShare * MathF.Max(0f, target.Gdp) * DistanceFactor(d, actor, target);

    /// <summary>The money paid once at the start (investment), the same way.</summary>
    public static float OneOffMoney(Defines d, SwayProgramme p, Nation actor, Nation target) =>
        p is null || target is null ? 0f : p.OneOffGdpShare * MathF.Max(0f, target.Gdp) * DistanceFactor(d, actor, target);

    /// <summary>The political credit a week of this programme costs the power: dearer by SphereUpkeep for each sphere it holds.</summary>
    public static float WeeklyCredit(Campaign c, SwayProgramme p, int actorId)
    {
        if (p is null || !(p.PoliticalPoints > 0f)) return 0f;
        return p.PoliticalPoints * SphereFee(c, actorId);
    }

    private static float SphereFee(Campaign c, int actorId) =>
        1f + MathF.Max(0f, c.Defines.SphereUpkeep) * SpheresHeld(c, actorId);

    // ---- the week's terms ---------------------------------------------------------------------------

    /// <summary>aff = 0.6 + 0.8 · (1 − ideological distance): how readily a country takes to this power's programmes.</summary>
    public static float Affinity(Defines d, Nation target, Nation actor) =>
        d.SwayAffinityBase + d.SwayAffinitySpan * (1f - Math.Clamp(PoliticsCore.IdeologicalDistance(target, actor), 0f, 1f));

    /// <summary>The country's resistance R to all programmes (II.3.1), 0 to SwayResistanceMax; it walks the live wars once (counter-intelligence).</summary>
    public static float Resistance(Campaign c, Nation target)
    {
        var d = c.Defines;
        var authority = MathF.Max(0f, PoliticsCore.IdeologyOf(target)?.Authority ?? 0f);
        var openness = Math.Clamp(PoliticsCore.GovernmentOf(target)?.SwayOpenness ?? 0.7f, 0f, 1f);
        var ci = IntelNetworks.CounterIntelligence(c, target);
        var r = d.SwayResistanceBase + d.SwayResistanceAuthority * authority + d.SwayResistanceClosed * (1f - openness) +
                d.SwayResistanceCounterIntelligence * ci;
        return Math.Clamp(r, 0f, Math.Clamp(d.SwayResistanceMax, 0f, 1f));
    }

    /// <summary>Whether the target's government stands this programme this week: its opinion of the power, or an alliance.</summary>
    private static bool Holds(SwayProgramme p, DiplomaticRelation relation)
    {
        if (!p.HasMinOpinion) return true;
        if (p.OrAlliance && relation is { Stance: DiplomaticStance.Allied }) return true;
        return (relation?.Opinion ?? 0f) >= p.MinOpinion;
    }

    private static int TimedMask()
    {
        var mask = 0;
        var all = ForeignSwayCatalog.Programmes;
        for (var i = 0; i < all.Count; i++) if (all[i].Timed) mask |= all[i].Bit;
        return mask;
    }

    /// <summary>
    /// The programmes' week in one country (II.3.1), on its day, before the stakes move: each power's
    /// programmes are paid (money and credit, or a week unpaid; the fourth ends them), a war ends
    /// them, a week without the opinion one needs neither pays nor grows it, and what is paid grows:
    /// gain = Σ growth · eff, eff = aff · (1 − R) · (1 − S/100) · crowding · damping · the era's norm.
    /// Then each gain takes SwayErosion of itself from the others' stakes in proportion to them.
    /// Fills <paramref name="gains"/> and <paramref name="erosion"/> by the stake's place; false when
    /// nothing grows, and the week is then step 9's.
    /// </summary>
    private static bool ProgrammeWeek(Campaign c, Nation target, List<SwayStake> stakes, float[] gains, float[] erosion)
    {
        var count = Math.Min(stakes.Count, gains.Length);
        Array.Clear(gains, 0, count);
        Array.Clear(erosion, 0, count);
        var running = false;
        for (var i = 0; i < count; i++)
            if (stakes[i].Programmes != 0) { running = true; break; }
        if (!running) return false;
        // Step 11: parties checked and programmes found out before anything is counted or grows.
        if (SeamOn(c)) SeamWeek(c, target, stakes, count);

        var d = c.Defines;
        var day = c.ElapsedDays;
        var counters = c.SwayCounters;
        var total = 0f;
        for (var i = 0; i < count; i++) total += stakes[i].Stake;
        var crowd = total > 100f ? 100f / total : 1f;
        var sphere = Largest(target) is { Tier: 3 } holder ? holder.Actor : -1;
        var damping = Math.Clamp(d.SwaySphereDamping, 0f, 1f);
        var norm = SponsorshipNorm(c);
        var resistance = -1f;
        var any = false;
        var thresholds = ThresholdsOn(c);
        for (var i = 0; i < count; i++)
        {
            var stake = stakes[i];
            if (stake.Programmes == 0) continue;
            var actor = c.NationById(stake.Actor);
            if (actor is null || !IsCountry(c, actor))
            {
                EndProgrammes(c, target, stake, -1, null);
                continue;
            }
            var relation = CampaignDiplomacy.Peek(c, target.Id, actor.Id);
            if (CampaignDiplomacy.AtWar(c, target.Id, actor.Id))
            {
                var warMask = 0;
                for (var bits = stake.Programmes; bits != 0; bits &= bits - 1)
                    if (ForeignSwayCatalog.ProgrammeAt(BitOperations.TrailingZeroCount(bits)) is not { NotAtWar: false })
                        warMask |= 1 << BitOperations.TrailingZeroCount(bits);
                if (warMask != 0)
                {
                    EndProgrammes(c, target, stake, warMask, "sway_programmes_ended_war");
                    counters.EndedAtWar++;
                }
                if (stake.Programmes == 0) continue;
            }

            // Which kinds run this week, and what the weekly ones cost together.
            var runnable = 0;
            var money = 0f;
            var credit = 0f;
            var distance = -1f;
            for (var bits = stake.Programmes; bits != 0; bits &= bits - 1)
            {
                var bit = BitOperations.TrailingZeroCount(bits);
                var p = ForeignSwayCatalog.ProgrammeAt(bit);
                if (p is null) { stake.Programmes &= ~(1 << bit); continue; }
                if (!Holds(p, relation)) continue;
                runnable |= p.Bit;
                if (p.Timed) continue;
                if (distance < 0f) distance = DistanceFactor(d, actor, target);
                money += p.GdpCostShare * MathF.Max(0f, target.Gdp) * distance;
                credit += MathF.Max(0f, p.PoliticalPoints);
            }
            if (credit > 0f) credit *= SphereFee(c, actor.Id);
            var paid = true;
            if (money > 0f || credit > 0f)
            {
                if (float.IsFinite(actor.Treasury) && float.IsFinite(actor.PoliticalPoints) &&
                    actor.Treasury >= money && actor.PoliticalPoints >= credit)
                {
                    var ledgerBefore = actor.Treasury;
                    actor.Treasury -= money;
                    actor.PoliticalPoints -= credit;
                    MoneyLedger.Book(actor, MoneyFlow.Diplomacy, actor.Treasury - ledgerBefore);
                    stake.UnpaidWeeks = 0;
                    stake.LastPaidDay = day;
                    counters.WeeksPaid++;
                    counters.MoneyPaid += money;
                }
                else
                {
                    paid = false;
                    counters.WeeksUnpaid++;
                    if (stake.UnpaidWeeks < byte.MaxValue) stake.UnpaidWeeks++;
                    if (stake.UnpaidWeeks >= Math.Max(1, d.SwayUnpaidWeeksEnd))
                    {
                        EndProgrammes(c, target, stake, ~TimedMask(), "sway_programmes_ended_unpaid");
                        counters.EndedUnpaid++;
                        runnable &= stake.Programmes;
                    }
                }
            }

            var growth = 0f;
            for (var bits = runnable; bits != 0; bits &= bits - 1)
            {
                var p = ForeignSwayCatalog.ProgrammeAt(BitOperations.TrailingZeroCount(bits));
                if (p.Timed)
                {
                    if (stake.InvestmentWeeksLeft > 0)
                    {
                        growth += p.Growth * (relation is { TradeAgreement: true } ? p.TradeAgreementGrowth : 1f);
                        stake.InvestmentWeeksLeft--;
                    }
                    if (stake.InvestmentWeeksLeft == 0) EndProgrammes(c, target, stake, p.Bit, null);
                    continue;
                }
                if (!paid) continue;
                growth += p.Growth;
                if (p.PublicImageWeekly > 0f && SocialMemory.ImagesEnabled(c))
                    SocialMemory.AddIncident(SocialMemory.Image(target, SocialMemory.NationKey(actor), create: true),
                        p.PublicImageWeekly, p.Name, day);
                if (p.ArmyExperienceWeekly > 0f && float.IsFinite(target.ArmyExperience))
                    target.ArmyExperience += p.ArmyExperienceWeekly;
            }
            if (!(growth > 0f)) continue;
            if (relation is not null && relation.Opinion < d.SwayNoGrowthOpinion) continue;
            if (resistance < 0f) resistance = Resistance(c, target);
            var eff = Affinity(d, target, actor) * (1f - resistance) * MathF.Max(0f, 1f - stake.Stake / 100f) * crowd *
                      (sphere >= 0 && sphere != stake.Actor ? damping : 1f) * norm;
            var gain = growth * eff;
            // Step 12 (II.12): a power over its capacity grows slowly, a rival of the alarming power faster.
            if (thresholds) gain *= ThresholdGrowth(c, target, actor);
            if (!(gain > 0f) || !float.IsFinite(gain)) continue;
            gains[i] = gain;
            any = true;
        }
        if (!any) return false;

        // The tug of war: a quarter of each gain comes out of the others' stakes, by their size.
        var share = Math.Clamp(d.SwayErosion, 0f, 1f);
        if (share > 0f)
            for (var b = 0; b < count; b++)
            {
                if (!(gains[b] > 0f)) continue;
                var others = total - stakes[b].Stake;
                if (others <= 1e-4f) continue;
                var each = share * gains[b] / others;
                for (var a = 0; a < count; a++)
                    if (a != b) erosion[a] += each * stakes[a].Stake;
            }
        return true;
    }

    /// <summary>Ends the programmes of <paramref name="mask"/> on a stake; a private line in the chronicle when <paramref name="chronicle"/> names one.</summary>
    private static void EndProgrammes(Campaign c, Nation target, SwayStake stake, int mask, string chronicle)
    {
        var ending = stake.Programmes & mask;
        if (ending == 0) return;
        stake.Programmes &= ~mask;
        if ((stake.Programmes & TimedMask()) == 0) stake.InvestmentWeeksLeft = 0;
        if (stake.BackedPartyId.Length > 0 && (stake.Programmes & PartyMask()) == 0) stake.BackedPartyId = "";
        if (stake.Programmes == 0)
        {
            stake.ProgrammesSinceDay = -1;
            stake.UnpaidWeeks = 0;
        }
        if (chronicle is not null) c.Chronicle.Record(c, chronicle, stake.Actor, target.Id, isPublic: false);
    }

    // ---- the command ---------------------------------------------------------------------------------

    /// <summary>Whether a new power finds a place in the country: fewer than six, or a stake under the floor with no programme to take the place of (II.3.7).</summary>
    private static bool HasRoom(Campaign c, Nation target)
    {
        var stakes = target.SwayStakes;
        var max = Math.Clamp(c.Defines.SwayMaxStakes, 1, 16);
        if (stakes is null || stakes.Count < max) return true;
        for (var i = 0; i < stakes.Count; i++)
            if (stakes[i].Programmes == 0 && stakes[i].Stake < c.Defines.SwayEvictionFloor) return true;
        return false;
    }

    /// <summary>
    /// The one check of <see cref="SwayCommand"/> for the player and the computer. <paramref name="run"/>
    /// is the power's programmes already running when the caller has counted them (-1: counted here).
    /// </summary>
    public static SwayRefusal Check(Campaign c, int issuer, int target, SwayAction action, string programmeId, int run = -1,
        string partyId = "")
    {
        if (!ProgrammesOn(c)) return SwayRefusal.Off;
        var actor = c.NationById(issuer);
        var host = c.NationById(target);
        if (actor is null || host is null || actor.Id == host.Id || !IsCountry(c, actor) || !IsCountry(c, host))
            return SwayRefusal.NoCountry;
        var p = ForeignSwayCatalog.Programme(programmeId);
        if (p is null) return SwayRefusal.UnknownProgramme;
        return Check(c, actor, host, p, action, run, CampaignDiplomacy.AtWar(c, actor.Id, host.Id), DistanceFactor(c.Defines, actor, host),
            partyId);
    }

    /// <summary>
    /// The check itself, for two countries and a kind already found, with what the caller has worked
    /// out once for the pair (whether they are at war, the distance factor): the computer's month asks
    /// it for every kind in a country without working those out again. The same rules either way.
    /// </summary>
    private static SwayRefusal Check(Campaign c, Nation actor, Nation host, SwayProgramme p, SwayAction action, int run,
        bool atWar, float distance, string partyId = "")
    {
        var stake = StakeOf(host, actor.Id);
        if (action == SwayAction.Stop)
            return stake is not null && (stake.Programmes & p.Bit) != 0 ? SwayRefusal.None : SwayRefusal.NotRunning;
        if (stake is not null && ((stake.Programmes & p.Bit) != 0 || (p.Timed && (stake.Programmes & TimedMask()) != 0)))
            return SwayRefusal.Running;
        if (p.NotAtWar && atWar) return SwayRefusal.AtWar;
        if (stake is not null && stake.BlockedUntilDay > c.ElapsedDays) return SwayRefusal.Barred;
        if (!Holds(p, CampaignDiplomacy.Peek(c, host.Id, actor.Id))) return SwayRefusal.Opinion;
        if ((p.BacksParty || p.MinStake > 0f || p.CovertOperation.Length > 0) &&
            PartyCheck(c, actor, host, p, stake, partyId) is var party and not SwayRefusal.None) return party;
        if ((run >= 0 ? run : ProgrammesRun(c, actor.Id)) >= Places(actor)) return SwayRefusal.Places;
        if (stake is null && !HasRoom(c, host)) return SwayRefusal.NoRoom;
        var d = c.Defines;
        var money = Price(p, host, distance);
        if (!float.IsFinite(actor.Treasury) || !float.IsFinite(money) || actor.Treasury < money) return SwayRefusal.Treasury;
        if (p.PoliticalPoints > 0f)
        {
            if (!float.IsFinite(actor.PoliticalPoints)) return SwayRefusal.PoliticalCredit;
            // The spheres are counted only when the credit could fall short: at most every held stake is one.
            var most = p.PoliticalPoints * (1f + MathF.Max(0f, d.SphereUpkeep) * (Held(c).Of(actor.Id)?.Count ?? 0));
            if (actor.PoliticalPoints < most && actor.PoliticalPoints < WeeklyCredit(c, p, actor.Id)) return SwayRefusal.PoliticalCredit;
        }
        return SwayRefusal.None;
    }

    /// <summary>What starting the kind costs in money now: the first week, or the whole of a timed one, at this distance factor.</summary>
    private static float Price(SwayProgramme p, Nation host, float distance) =>
        (p.Timed ? p.OneOffGdpShare : p.GdpCostShare) * MathF.Max(0f, host.Gdp) * distance;

    /// <summary>Why the command cannot be carried out now, in the player's words; empty when it can.</summary>
    public static string Refusal(Campaign c, int issuer, int target, SwayAction action, string programmeId, string partyId = "") =>
        RefusalText(c, Check(c, issuer, target, action, programmeId, partyId: partyId), issuer, target, programmeId);

    public static string RefusalText(Campaign c, SwayRefusal why, int issuer, int target, string programmeId)
    {
        if (why == SwayRefusal.None) return "";
        var actor = c?.NationById(issuer);
        var host = c?.NationById(target);
        var p = ForeignSwayCatalog.Programme(programmeId);
        return why switch
        {
            SwayRefusal.Off => Loc.Get("sway.refuse.off"),
            SwayRefusal.NoCountry => Loc.Get("sway.refuse.country"),
            SwayRefusal.UnknownProgramme => Loc.Get("sway.refuse.unknown"),
            SwayRefusal.Running => Loc.Get("sway.refuse.running"),
            SwayRefusal.NotRunning => Loc.Get("sway.refuse.not_running"),
            SwayRefusal.AtWar => Loc.Get("sway.refuse.war"),
            SwayRefusal.Barred => Loc.Format("sway.refuse.barred_fmt",
                Math.Max(0, (StakeOf(host, issuer)?.BlockedUntilDay ?? 0) - c.ElapsedDays)),
            SwayRefusal.Opinion => Loc.Format("sway.refuse.opinion_fmt", Fmt.Number(p?.MinOpinion ?? 0f, "+0;-0")),
            SwayRefusal.Places => Loc.Format("sway.refuse.places_fmt", Places(actor)),
            SwayRefusal.NoRoom => Loc.Format("sway.refuse.no_room_fmt", host?.DisplayName ?? "",
                Math.Clamp(c.Defines.SwayMaxStakes, 1, 16), Fmt.Number(c.Defines.SwayEvictionFloor, "0")),
            SwayRefusal.Treasury => Loc.Format("sway.refuse.treasury_fmt", Fmt.Money(p is null ? 0f :
                p.Timed ? OneOffMoney(c.Defines, p, actor, host) : WeeklyMoney(c.Defines, p, actor, host))),
            SwayRefusal.PoliticalCredit => Loc.Format("sway.refuse.credit_fmt", Fmt.Number(WeeklyCredit(c, p, issuer), "0.##"),
                Fmt.Number(actor?.PoliticalPoints ?? 0f, "0.##")),
            SwayRefusal.NoParty => Loc.Get("sway.refuse.no_party"),
            SwayRefusal.PartyNotLegal => Loc.Get("sway.refuse.party_not_legal"),
            SwayRefusal.OtherParty => Loc.Get("sway.refuse.other_party"),
            SwayRefusal.Stake => Loc.Format("sway.refuse.stake_fmt", Fmt.Number(p?.MinStake ?? 0f, "0"),
                Fmt.Number(Stake(host, issuer), "0")),
            SwayRefusal.Network => Loc.Format("sway.refuse.network_fmt",
                Fmt.Percent(CovertOperations.Find(p?.CovertOperation ?? "")?.MinimumStrength ?? 0f),
                Fmt.Percent(IntelNetworks.Strength(c, issuer, target))),
            SwayRefusal.NetworkQuiet => Loc.Format("sway.refuse.network_quiet_fmt",
                Math.Max(0, (actor?.CovertQuietUntil.GetValueOrDefault(target) ?? 0) - c.ElapsedDays)),
            _ => Loc.Get("sway.refuse.unknown")
        };
    }

    /// <summary>
    /// Carries out a command its check allowed. Start: the stake is made if there is none (taking the
    /// place of a stake under the floor with no programme), the bit set, a timed programme paid once
    /// (part of it into the target's treasury) and its weeks counted. The weekly ones pay on the
    /// country's day. Stop: the bit cleared; nothing is refunded.
    /// </summary>
    internal static bool Carry(Campaign c, int issuer, int target, SwayAction action, string programmeId, string partyId = "")
    {
        var actor = c.NationById(issuer);
        var host = c.NationById(target);
        var p = ForeignSwayCatalog.Programme(programmeId);
        var counters = c.SwayCounters;
        if (action == SwayAction.Stop)
        {
            var held = StakeOf(host, issuer);
            if (held is null) return false;
            EndProgrammes(c, host, held, p.Bit, "sway_programme_stopped");
            counters.Stopped++;
            if (!c.IsHumanControlled(actor)) counters.StoppedByComputer++;
            c.MarkStrategicChange();
            return true;
        }
        var scratch = Scratch;
        var removedBefore = scratch.Removed.Count;
        var stake = StakeOf(host, issuer) ?? Admit(c, host, issuer, float.PositiveInfinity);
        if (stake is null) return false;
        if (stake.Programmes == 0)
        {
            stake.ProgrammesSinceDay = c.ElapsedDays;
            stake.UnpaidWeeks = 0;
        }
        stake.Programmes |= p.Bit;
        if (p.BacksParty)
        {
            // Step 11: the party it works through; an open backing of the opposition is held against
            // the power by the government at once, and each week it lasts (SeamWeek).
            stake.BackedPartyId = partyId ?? "";
            if (p.OppositionOpinion.Length > 0 && FindParty(host, partyId) is { Role: PartyRole.Opposition } &&
                CampaignDiplomacy.Get(c, host.Id, issuer) is { } grudge)
                OpinionSystem.Remember(c, grudge, p.OppositionOpinion);
        }
        if (p.Timed)
        {
            var price = OneOffMoney(c.Defines, p, actor, host);
            var ledgerBefore = actor.Treasury;
            actor.Treasury -= price;
            MoneyLedger.Book(actor, MoneyFlow.Diplomacy, actor.Treasury - ledgerBefore);
            var given = price * Math.Clamp(p.OneOffToTarget, 0f, 1f);
            if (given > 0f)
            {
                var hostBefore = host.Treasury;
                host.Treasury += given;
                MoneyLedger.Book(host, MoneyFlow.ForeignAid, host.Treasury - hostBefore);
                // Step 12 (II.12): what went into the treasury is owed (the debt leverage).
                NoteLent(c, stake, given);
            }
            stake.InvestmentWeeksLeft = (byte)Math.Clamp(p.Weeks, 1, byte.MaxValue);
        }
        c.Chronicle.Record(c, "sway_programme_started", issuer, target, isPublic: false);
        counters.StartedByKind[p.Index]++;
        if (!c.IsHumanControlled(actor)) counters.StartedByComputer[p.Index]++;
        // A newcomer that took the place of a small stake: that pair's term goes with it.
        for (var i = scratch.Removed.Count - 1; i >= removedBefore; i--)
        {
            WritePairTerm(c, host, scratch.Removed[i]);
            scratch.Removed.RemoveAt(i);
        }
        c.MarkStrategicChange();
        return true;
    }

    // ---- public campaigns ---------------------------------------------------------------------------

    /// <summary>
    /// A public campaign started (PublicOutreachActions.Start): it raises the power's stake there once
    /// by the campaign's <c>sway_stake</c> (II.3.3: 4 for a cultural exchange, 6 for a public dialogue),
    /// making the stake if there is room for that claim. The thresholds and the pair's term follow on
    /// the country's day.
    /// </summary>
    public static void NoteOutreach(Campaign c, Nation actor, Nation target, float points)
    {
        if (!ProgrammesOn(c) || actor is null || target is null || actor.Id == target.Id || !(points > 0f) ||
            !IsCountry(c, actor) || !IsCountry(c, target)) return;
        var scratch = Scratch;
        var removedBefore = scratch.Removed.Count;
        var stake = StakeOf(target, actor.Id) ?? Admit(c, target, actor.Id, points);
        if (stake is not null) stake.Stake = MathF.Min(100f, stake.Stake + points);
        for (var i = scratch.Removed.Count - 1; i >= removedBefore; i--)
        {
            WritePairTerm(c, target, scratch.Removed[i]);
            scratch.Removed.RemoveAt(i);
        }
    }

    // ---- the computer's month ------------------------------------------------------------------------

    /// <summary>
    /// The computer's programmes, once a month on the country's own day (II.5), through the player's
    /// command. First it stops what does not pay off: a programme that has held the stake under 15 for
    /// half a year, or one it can no longer afford. Then, with a place free, it weighs at most a dozen
    /// countries - its stakes, its land neighbours, its three largest trade partners - and every kind
    /// its check allows there: score = value · aff · afford · room · fit · liking − risk, where value is
    /// its appetite (its character) times the country's place (its subject 1.5, a rival's sphere or its
    /// own weight under pressure 1.2) times (1 + the share of its trade with it), room the share of the
    /// stake still to win (less under another's sphere, more where it already runs a programme:
    /// SwayAiFocus), fit the kind's weight for the computer there (ai_weight, times ai_trade_agreement
    /// with a trade agreement and ai_ally in an ally or subject, less for each of that kind it already
    /// runs: SwayAiKindSpread), liking its character's taste for the kind (sway_programmes), and risk the yearly chance of being found
    /// out times the country's counter-intelligence. It starts the best above SwayAiStartScore. With no
    /// place or no money left it runs a public campaign instead, one at a time, half a year apart.
    /// </summary>
    internal static void AiMonth(Campaign c, Nation actor)
    {
        var d = c.Defines;
        var profile = AiStrategyCatalog.Of(c, actor);
        var appetite = MathF.Max(0f, profile.SwayAppetite);
        var counters = c.SwayCounters;
        var income = ConstructionQueue.WeeklyIncome(c, actor);
        var budget = MathF.Max(0f, d.SwayBudgetShare) * (float.IsFinite(income) ? MathF.Max(0f, income) : 0f);
        var day = c.ElapsedDays;
        var held = Held(c).Of(actor.Id);

        // 1. What does not pay off is stopped, and nothing is started in that country the same month: a
        // programme stopped for holding the stake low is not started again at once (with an investment still
        // running there its half year would never begin anew, and the two would follow each other monthly).
        var stopped = Scratch.AiStopped;
        stopped.Clear();
        if (held is not null)
            for (var h = 0; h < held.Count; h++)
            {
                var host = c.NationById(held[h]);
                if (StakeOf(host, actor.Id) is not { Programmes: not 0 } stake) continue;
                var patient = stake.ProgrammesSinceDay < 0 || day - stake.ProgrammesSinceDay < d.SwayAiPatienceDays ||
                              stake.Stake >= d.SwayAiKeepAbove;
                for (var bits = stake.Programmes; bits != 0; bits &= bits - 1)
                {
                    var p = ForeignSwayCatalog.ProgrammeAt(BitOperations.TrailingZeroCount(bits));
                    if (p is null || p.Timed) continue;
                    if (patient && Afford(WeeklyMoney(d, p, actor, host), budget) > 0f) continue;
                    var stop = new SwayCommand { IssuerId = actor.Id, TargetId = host.Id, Action = SwayAction.Stop, Programme = p.Id };
                    stop.Apply(c);
                    if (stop.Done && (stopped.Count == 0 || stopped[^1] != host.Id)) stopped.Add(host.Id);
                }
            }
        if (!(appetite > 0f)) return;

        // 2. The candidates, from the lists it has.
        var candidates = Scratch.AiCandidates;
        Gather(c, actor, held, candidates, appetite);
        if (candidates.Count == 0) return;
        var run = ProgrammesRun(c, actor.Id);
        var free = Places(actor) - run;
        var byKind = Scratch.KindsRun;
        Array.Clear(byKind);
        if (held is not null && run > 0)
            for (var h = 0; h < held.Count; h++)
                if (StakeOf(c.NationById(held[h]), actor.Id) is { Programmes: not 0 } running)
                    for (var bits = running.Programmes; bits != 0; bits &= bits - 1)
                        byKind[BitOperations.TrailingZeroCount(bits)]++;
        var bestScore = float.NegativeInfinity;
        SwayProgramme best = null;
        var bestTarget = -1;
        var bestParty = "";
        // Step 11: the kinds through a party only with the seam on; off, they are left out of every
        // bound and score, so the choice is step 10's.
        var seam = SeamOn(c);
        var partyWeight = Math.Clamp(d.SwayAiPartyCloseness, 0f, 1f);
        if (free > 0)
        {
            var programmes = ForeignSwayCatalog.Programmes;
            var focus = 1f + MathF.Max(0f, d.SwayAiFocus);
            var spread = MathF.Max(0f, d.SwayAiKindSpread);
            var caution = MathF.Max(0f, d.SwayAiCaution);
            // The most any kind can be worth anywhere, so the candidates (in order of value) left
            // once even that cannot beat the best are not weighed at all: the choice is the same.
            var anyKind = 0f;
            for (var k = 0; k < programmes.Count; k++)
            {
                var p = programmes[k];
                if (p.BacksParty && !seam) continue;
                anyKind = MathF.Max(anyKind, MathF.Max(0f, p.AiWeight) * MathF.Max(1f, p.AiTradeAgreement) * MathF.Max(1f, p.AiAlly) *
                                             profile.SwayPreference(p.Id) / (1f + spread * byKind[p.Index]));
            }
            var mostAff = MathF.Max(0f, d.SwayAffinityBase) + MathF.Max(0f, d.SwayAffinitySpan);
            for (var ci = 0; ci < candidates.Count; ci++)
            {
                var (targetId, value) = candidates[ci];
                if (value * mostAff * focus * anyKind is var ceiling && (ceiling <= d.SwayAiStartScore || ceiling < bestScore)) break;
                if (stopped.Count > 0 && stopped.Contains(targetId)) continue;
                var host = c.NationById(targetId);
                var stake = StakeOf(host, actor.Id);
                var relation = CampaignDiplomacy.Peek(c, host.Id, actor.Id);
                var close = relation is { Stance: DiplomaticStance.Allied } || (host.IsSubject && host.OverlordId == actor.Id);
                var top = Largest(host);
                var room = MathF.Max(0f, 1f - (stake?.Stake ?? 0f) / 100f) *
                           (top is { Tier: 3 } && top.Actor != actor.Id ? Math.Clamp(d.SwaySphereDamping, 0f, 1f) : 1f) *
                           (stake is { Programmes: not 0 } ? focus : 1f);
                var aff = Affinity(d, host, actor);
                var kinds = Scratch.KindWorth;
                var worthMost = 0f;
                for (var k = 0; k < programmes.Count; k++)
                {
                    var p = programmes[k];
                    if (p.BacksParty && !seam) { kinds[k] = 0f; continue; }
                    var fit = MathF.Max(0f, p.AiWeight) *
                              (relation is { TradeAgreement: true } ? MathF.Max(0f, p.AiTradeAgreement) : 1f) *
                              (close ? MathF.Max(0f, p.AiAlly) : 1f) / (1f + spread * byKind[p.Index]);
                    kinds[k] = value * aff * room * fit * profile.SwayPreference(p.Id);
                    worthMost = MathF.Max(worthMost, kinds[k]);
                }
                if (worthMost <= d.SwayAiStartScore || worthMost < bestScore) continue;
                var atWar = CampaignDiplomacy.AtWar(c, actor.Id, host.Id);
                var distance = DistanceFactor(d, actor, host);
                var watch = -1f;
                // The party it would back here (II.5): the one it backs already, else the nearest to its
                // creed by support; worked out once per country and kind of party (legal only or any).
                Party legalParty = null, anyParty = null;
                float legalNear = -1f, anyNear = -1f;
                for (var k = 0; k < programmes.Count; k++)
                {
                    var p = programmes[k];
                    if (kinds[k] <= d.SwayAiStartScore || kinds[k] < bestScore) continue;
                    Party party = null;
                    var near = 1f;
                    if (p.BacksParty)
                    {
                        if (p.LegalPartyOnly)
                        {
                            if (legalNear < 0f) legalParty = ChooseParty(c, actor, host, p, out legalNear);
                            (party, near) = (legalParty, legalNear);
                        }
                        else
                        {
                            if (anyNear < 0f) anyParty = ChooseParty(c, actor, host, p, out anyNear);
                            (party, near) = (anyParty, anyNear);
                        }
                        if (party is null) continue;
                    }
                    if (Check(c, actor, host, p, SwayAction.Start, run, atWar, distance, party?.Id ?? "") != SwayRefusal.None) continue;
                    var weekly = Price(p, host, distance) / (p.Timed ? Math.Max(1, p.Weeks) : 1);
                    var afford = Afford(weekly, budget);
                    if (afford <= 0f) continue;
                    var score = kinds[k] * afford;
                    if (party is not null)
                    {
                        score *= 1f - partyWeight + partyWeight * near;
                        // Backing the opposition of a government far from its creed is worth more to it.
                        if (party.Role == PartyRole.Opposition) score *= OppositionLean(d, host, actor);
                    }
                    if (score <= d.SwayAiStartScore || score < bestScore) continue;
                    if (p.ExposureWatch > 0f && caution > 0f)
                    {
                        // A secret programme's chance already holds the country's watch and the network's cover.
                        var seen = watch;
                        score -= MathF.Min(1f, ExposureRate(c, p, actor, host, ref seen) * 52f) * caution;
                        watch = seen;
                    }
                    else if (p.Exposure > 0f && caution > 0f)
                    {
                        if (watch < 0f) watch = IntelNetworks.CounterIntelligence(c, host);
                        score -= MathF.Min(1f, p.Exposure * 52f) * watch * caution;
                    }
                    if (score > bestScore || (score == bestScore && (host.Id < bestTarget || (host.Id == bestTarget && p.Index < best.Index))))
                    {
                        bestScore = score;
                        best = p;
                        bestTarget = host.Id;
                        bestParty = party?.Id ?? "";
                    }
                }
            }
        }
        if (best is not null && bestScore > d.SwayAiStartScore)
        {
            new SwayCommand { IssuerId = actor.Id, TargetId = bestTarget, Action = SwayAction.Start, Programme = best.Id, Party = bestParty }.Apply(c);
            return;
        }

        // 3. No place, or no money for a programme worth its price: a public campaign in the country worth most.
        if (!d.SwayAiOutreach) return;
        if (TryOutreach(c, actor, candidates)) counters.OutreachByComputer++;
    }

    private static float Afford(float weekly, float budget) =>
        budget > 0f && float.IsFinite(weekly) ? MathF.Max(0f, 1f - weekly / budget) : 0f;

    /// <summary>
    /// The computer's candidates (II.5), at most SwayAiCandidates: the countries it holds a stake in,
    /// its land neighbours and its three largest trade partners, each with its value; the most valuable
    /// kept, the lower id first among equals. From lists the world keeps; no country is walked.
    /// </summary>
    internal static void Gather(Campaign c, Nation actor, List<int> held, List<(int Id, float Value)> into, float appetite)
    {
        into.Clear();
        if (held is not null)
            for (var i = 0; i < held.Count; i++)
                if (StakeOf(c.NationById(held[i]), actor.Id) is not null) into.Add((held[i], 0f));
        if (CampaignDiplomacy.Neighbours(c, actor.MapIndex) is HashSet<int> borders)
            foreach (var mapIndex in borders)
                if (c.NationByMapIndex(mapIndex) is { } neighbour) into.Add((neighbour.Id, 0f));
        // The three largest trade partners, the lower id first among equals: no order of the table is read.
        int t1 = -1, t2 = -1, t3 = -1;
        float v1 = 0f, v2 = 0f, v3 = 0f;
        foreach (var (partner, worth) in actor.TradePartners)
        {
            if (!(worth > 0f) || partner == actor.Id) continue;
            if (worth > v1 || (worth == v1 && partner < t1)) { t3 = t2; v3 = v2; t2 = t1; v2 = v1; t1 = partner; v1 = worth; }
            else if (worth > v2 || (worth == v2 && partner < t2)) { t3 = t2; v3 = v2; t2 = partner; v2 = worth; }
            else if (worth > v3 || (worth == v3 && partner < t3)) { t3 = partner; v3 = worth; }
        }
        if (t1 >= 0) into.Add((t1, 0f));
        if (t2 >= 0) into.Add((t2, 0f));
        if (t3 >= 0) into.Add((t3, 0f));
        // Step 11: the countries where it keeps an intelligence network, which covert funding rides (the
        // list is sorted by id below, so the table's order is never read).
        if (SeamOn(c) && actor.IntelNetworks.Count > 0)
            foreach (var (networked, strength) in actor.IntelNetworks)
                if (strength > 0f) into.Add((networked, 0f));

        // In the order of ids, each once, the ones that are no country dropped; then each its value.
        into.Sort(static (x, y) => x.Id.CompareTo(y.Id));
        var kept = 0;
        for (var i = 0; i < into.Count; i++)
        {
            var id = into[i].Id;
            if (id == actor.Id || (kept > 0 && into[kept - 1].Id == id)) continue;
            var host = c.NationById(id);
            if (host is null || !IsCountry(c, host)) continue;
            into[kept++] = (id, Value(c, actor, host, appetite));
        }
        into.RemoveRange(kept, into.Count - kept);
        into.Sort(static (x, y) => x.Value != y.Value ? y.Value.CompareTo(x.Value) : x.Id.CompareTo(y.Id));
        var cap = Math.Clamp(c.Defines.SwayAiCandidates, 1, 64);
        if (into.Count > cap) into.RemoveRange(cap, into.Count - cap);
    }

    /// <summary>What a country is worth to this power's programmes before price and kind (II.5).</summary>
    private static float Value(Campaign c, Nation actor, Nation host, float appetite)
    {
        var d = c.Defines;
        var place = 1f;
        if (host.IsSubject && host.OverlordId == actor.Id) place = MathF.Max(place, d.SwayAiSubjectValue);
        var top = Largest(host);
        if (top is { Tier: 3 } && top.Actor != actor.Id && Hostile(c, actor.Id, top.Actor)) place = MathF.Max(place, d.SwayAiRivalSphereValue);
        if (StakeOf(host, actor.Id) is { Tier: >= 2 } own && host.SwayStakes is { } stakes)
            for (var i = 0; i < stakes.Count; i++)
                if (stakes[i] != own && stakes[i].WeeklyDelta > 1f && Hostile(c, actor.Id, stakes[i].Actor))
                {
                    place = MathF.Max(place, d.SwayAiRivalSphereValue);
                    break;
                }
        return appetite * place * (1f + actor.TradeDependenceOn(host.Id));
    }

    /// <summary>A rival for these purposes: declared rivals, or a power it thinks badly of.</summary>
    private static bool Hostile(Campaign c, int a, int b)
    {
        var relation = CampaignDiplomacy.Peek(c, a, b);
        return relation is not null && (relation.Stance == DiplomaticStance.Rival || relation.Opinion < 0f);
    }

    /// <summary>
    /// A public campaign in the most valuable of the first three candidates that can take one, the
    /// cheapest kind first: the same StartPublicOutreachCommand the player issues.
    /// </summary>
    private static bool TryOutreach(Campaign c, Nation actor, List<(int Id, float Value)> candidates)
    {
        if (!SocialMemory.ImagesEnabled(c)) return false;
        // One campaign of its own at a time, and not one sooner than SwayAiOutreachDays after the last began.
        var last = int.MinValue;
        foreach (var programme in actor.Outreach.Values)
        {
            if (programme.Active) return false;
            last = Math.Max(last, programme.StartedDay);
        }
        if (last != int.MinValue && c.ElapsedDays - last < Math.Max(0, c.Defines.SwayAiOutreachDays)) return false;
        var kinds = OutreachCatalog.Ordered;
        for (var ci = 0; ci < candidates.Count && ci < 3; ci++)
        {
            var host = c.NationById(candidates[ci].Id);
            if (host is null) continue;
            var existing = PublicOutreachActions.Existing(actor, host);
            if (existing is not null && (existing.Active || c.ElapsedDays < existing.CooldownUntilDay)) continue;
            OutreachDefinition cheapest = null;
            for (var k = 0; k < kinds.Length; k++)
                if (cheapest is null || PublicOutreachActions.Cost(actor, kinds[k]) < PublicOutreachActions.Cost(actor, cheapest))
                    cheapest = kinds[k];
            if (cheapest is null || PublicOutreachActions.Cost(actor, cheapest) > actor.Treasury) return false;
            var command = new StartPublicOutreachCommand { IssuerId = actor.Id, TargetId = host.Id, ActionId = cheapest.Id };
            command.Apply(c);
            if (command.Started) return true;
        }
        return false;
    }

    // ---- saves ------------------------------------------------------------------------------------------

    /// <summary>The ids of the kinds in the order of their bits, as a save writes them.</summary>
    public static string[] ProgrammeOrder()
    {
        var all = ForeignSwayCatalog.Programmes;
        var ids = new string[all.Count];
        for (var i = 0; i < ids.Length; i++) ids[i] = all[i].Id;
        return ids;
    }

    /// <summary>
    /// A save written with another order of kinds (a mod added or removed one): each stake's bits are
    /// put where today's data has those kinds; a kind the data no longer has is dropped with a line in
    /// the diagnostics (II.8).
    /// </summary>
    private static void RemapProgrammes(Campaign c, string[] saved)
    {
        if (saved is null) return;
        var now = ForeignSwayCatalog.Programmes;
        var same = saved.Length <= now.Count;
        for (var i = 0; same && i < saved.Length; i++) same = string.Equals(saved[i], now[i].Id, StringComparison.Ordinal);
        if (same) return;
        foreach (var nation in c.Nations)
        {
            if (nation?.SwayStakes is not { } stakes) continue;
            foreach (var stake in stakes)
            {
                if (stake.Programmes == 0) continue;
                var mask = 0;
                for (var bits = stake.Programmes; bits != 0; bits &= bits - 1)
                {
                    var bit = BitOperations.TrailingZeroCount(bits);
                    var p = bit < saved.Length ? ForeignSwayCatalog.Programme(saved[bit]) : null;
                    if (p is not null) mask |= p.Bit;
                    else DiagnosticLogs.Write("sway", $"PROGRAMME_DROPPED kind={(bit < saved.Length ? saved[bit] : bit.ToString())} actor={stake.Actor} target={nation.Id}");
                }
                stake.Programmes = mask;
                if (mask == 0) { stake.ProgrammesSinceDay = -1; stake.UnpaidWeeks = 0; stake.InvestmentWeeksLeft = 0; }
            }
        }
    }
}
