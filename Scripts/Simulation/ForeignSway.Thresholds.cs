using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// What the thresholds of foreign sway do (step 12 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md,
    /// II.3.4-II.3.6 and II.12): the political branch of submission, the influence asks and their
    /// refusal, the leverages, the parts of the price of war, the subjects' wish to be free, the
    /// backing of a coup, the change of power, the capacity and the regional alarm. false: none of it,
    /// and the world is the one step 11 left, bit for bit.
    /// </summary>
    public bool SwayThresholdsEnabled { get; set; } = true;

    /// <summary>The political branch of submission (II.12, the formula corrected): min(Max, (S − From) / Span), 0 at weight, 0.19 at sphere, 0.5 at 100.</summary>
    public float SwaySubmissionFrom { get; set; } = 35f;
    public float SwaySubmissionSpan { get; set; } = 130f;
    public float SwaySubmissionMax { get; set; } = 0.5f;

    /// <summary>What backing a government costs a power holding the country's sphere, as a share of the usual price (II.3.4: half).</summary>
    public float SwaySpherePoliticalCost { get; set; } = 0.5f;

    /// <summary>
    /// The debt leverage (II.12): DebtLeverage = lent / max(a year's income, all debt). Above From it adds
    /// up to Stake points to the level the stake goes to and up to Readiness to the political branch,
    /// both reached at Full.
    /// </summary>
    public float DebtLeverageFrom { get; set; } = 0.25f;
    public float DebtLeverageFull { get; set; } = 0.75f;
    public float DebtLeverageStake { get; set; } = 15f;
    public float DebtLeverageReadiness { get; set; } = 0.25f;

    /// <summary>What a country repays of what a power lent it a week, from a treasury in the black.</summary>
    public float SwayDebtRepayWeekly { get; set; } = 0.004f;

    /// <summary>The military leverage (II.12): a base by lease or the power's advisers there add this to the stake's level and to the political branch.</summary>
    public float MilLeverageStake { get; set; } = 10f;
    public float MilLeverageReadiness { get; set; } = 0.15f;

    /// <summary>A client government (II.12: the sphere and the holder's party in power) adds this to the readiness for the holder's asks.</summary>
    public float ClientGovernmentReadiness { get; set; } = 0.25f;

    /// <summary>
    /// Weight in alliances (II.3.4): the asking power's stake times this joins the asked country's
    /// willingness, beside its ideology (S / 500: the design's S / 5 is on a points scale, the
    /// willingness on a scale of one). A country in a sphere does not ally with its holder's rival.
    /// </summary>
    public float SwayAllianceWeight { get; set; } = 0.002f;
    public float SwaySphereRivalAlliance { get; set; } = 1f;

    /// <summary>The parts "sway_weight" and "sphere" of the price of war (II.3.4): S / 100 times this (half of it for weight).</summary>
    public float AiSwayWarCaution { get; set; } = 0.8f;

    /// <summary>What a war declared between a power and a country leaves of the stake of each in the other, once (II.3.1, II.3.4).</summary>
    public float SwayWarKeep { get; set; } = 0.5f;

    /// <summary>The subjects (II.3.4): the overlord's stake lowers the wish to be free by this · S / 100, the rivals' raise it by this · Σ S / 100.</summary>
    public float SwayLibertyOverlord { get; set; } = 0.15f;
    public float SwayLibertyRival { get; set; } = 0.10f;

    /// <summary>
    /// The backing of a coup (II.3.6): a power with weight backing a party of at least BackerPartySupport
    /// in a country under BackerStability adds this · S / 100 to the officers' readiness (the share
    /// below the coup's threshold), and a coup that succeeds puts that party's platform and creed in.
    /// </summary>
    public float CoupForeignBacking { get; set; } = 0.3f;
    public float CoupBackerStability { get; set; } = 0.35f;
    public float CoupBackerPartySupport { get; set; } = 0.25f;

    /// <summary>The change of power (II.3.6): the backers of the new ruling party times Winner, of the old one times Loser.</summary>
    public float SwayRegimeWinnerMult { get; set; } = 1.25f;
    public float SwayRegimeLoserMult { get; set; } = 0.7f;

    /// <summary>
    /// The capacity of influence (II.12): a power carries this much per place of its programmes (its
    /// rank by GDP, 1 to 6). A sphere costs √(GDP / median GDP), a subject that times its kind's
    /// capacity_upkeep_mult. Over capacity the growth of all its programmes is multiplied by OverCapacity.
    /// </summary>
    public float InfluenceCapacityPerPlace { get; set; } = 1f;
    public float InfluenceOverCapacityGrowth { get; set; } = 0.25f;

    /// <summary>
    /// Regional alarm (II.12): after a country is brought under a power without a war, its region's
    /// countries are Readiness less ready for that power's asks for Days, and the power's rivals'
    /// programmes there grow by RivalGrowth more.
    /// </summary>
    public int InfluenceAlarmDays { get; set; } = 3650;
    public float InfluenceAlarmReadiness { get; set; } = 0.35f;
    public float InfluenceAlarmRivalGrowth { get; set; } = 0.3f;

    /// <summary>A country born of a rising a power backed starts with this stake of the power (II.12, the second path to land).</summary>
    public float SponsoredSplinterStake { get; set; } = 80f;

    /// <summary>
    /// The era's norms the asks read (docs/PLAN_0_10_3_0_RU.md, II.12), held here until the eras line
    /// brings them: 1 is today's world. annex_infamy_mult also decides a pledged port (≤ 1.5: owned).
    /// </summary>
    public float AnnexInfamyMult { get; set; } = 1f;
    public float SubjectCreationInfamy { get; set; } = 1f;
    public float NationalismBacklash { get; set; } = 1f;
    public float UnrecognizedTransferSanction { get; set; } = 1f;
}

/// <summary>
/// Step 12 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md: what the thresholds do (II.3.4-II.3.6, II.12).
///
/// Weight opens the political branch of submission - min(0.50, (S − 35) / 130) - and a sphere
/// halves its price; two leverages are inputs, not states: the debt a country owes a power (what
/// the investment paid into its treasury) and the power's hold on its arms (a leased base or its
/// advisers). Weight and sphere enter the price of war as named parts, the overlord's stake keeps a
/// subject and the rivals' stir it, a power backing a party in a shaky country stiffens the officers,
/// and a change of power pays the backers of the winner and costs those of the loser. Each power
/// carries as many spheres and subjects as its capacity, and a country brought under one without a
/// war alarms its region. The influence asks themselves are <see cref="InfluenceAsks"/>.
///
/// Same rules for every country; nothing walks every pair; nothing is drawn but by Escalation.Roll.
/// </summary>
public static partial class ForeignSway
{
    /// <summary>Whether the thresholds act in this world: sway on and its step-12 switch on.</summary>
    public static bool ThresholdsOn(Campaign c) => Enabled(c) && c.Defines.SwayThresholdsEnabled;

    // ---- the political branch (II.12) --------------------------------------------------------------

    /// <summary>min(Max, (S − From) / Span), never below 0: what a stake adds to the political branch of submission.</summary>
    public static float SubmissionStakeTerm(Defines d, float stake) =>
        Math.Clamp((stake - d.SwaySubmissionFrom) / MathF.Max(1f, d.SwaySubmissionSpan), 0f, MathF.Max(0f, d.SwaySubmissionMax));

    /// <summary>The share of From..Full a leverage has reached, 0..1.</summary>
    private static float DebtShare(Defines d, float leverage) =>
        leverage <= d.DebtLeverageFrom ? 0f
            : Math.Clamp((leverage - d.DebtLeverageFrom) / MathF.Max(1e-3f, d.DebtLeverageFull - d.DebtLeverageFrom), 0f, 1f);

    /// <summary>What the stake's two leverages add to the level it goes to, from what the month worked out.</summary>
    public static float LeverageStake(Defines d, SwayStake stake) =>
        stake is null ? 0f : MathF.Max(0f, d.DebtLeverageStake) * DebtShare(d, stake.DebtLeverage) + (stake.MilLeverage ? MathF.Max(0f, d.MilLeverageStake) : 0f);

    /// <summary>DebtLeverage = lent / max(a year's income, all debt) (II.12), 0..1, worked out now.</summary>
    public static float DebtLeverageNow(Campaign c, Nation target, SwayStake stake)
    {
        if (stake is null || !(stake.Lent > 0f) || target is null) return 0f;
        var income = ConstructionQueue.WeeklyIncome(c, target) * 52f;
        var debt = MathF.Max(0f, target.PublicDebt) + stake.Lent;
        var basis = MathF.Max(MathF.Max(1e-3f, float.IsFinite(income) ? income : 0f), debt);
        return Math.Clamp(stake.Lent / basis, 0f, 1f);
    }

    /// <summary>
    /// The month's leverages of one stake (II.12), worked out with its passive base and kept on it:
    /// the debt and whether the power holds the country's arms - a base it leases there, or its
    /// advisers (a programme whose reach is "military"). Returns what they add to the stake's level.
    /// </summary>
    private static float Leverage(Campaign c, Nation target, SwayStake stake, List<(int Owner, int Holder)> leases)
    {
        stake.DebtLeverage = DebtLeverageNow(c, target, stake);
        var arms = false;
        for (var i = 0; i < leases.Count && !arms; i++)
            if (leases[i].Owner == target.Id && leases[i].Holder == stake.Actor) arms = true;
        if (!arms && stake.Programmes != 0)
            for (var bits = stake.Programmes; bits != 0 && !arms; bits &= bits - 1)
                if (ForeignSwayCatalog.ProgrammeAt(System.Numerics.BitOperations.TrailingZeroCount(bits)) is { Reach: "military" })
                    arms = true;
        stake.MilLeverage = arms;
        return LeverageStake(c.Defines, stake);
    }

    /// <summary>(owner, tenant) of every lease in force, once a run of reviews; nothing with the thresholds off.</summary>
    private static void CollectLeases(Campaign c, bool on, List<(int Owner, int Holder)> into)
    {
        into.Clear();
        if (!on) return;
        var all = c.LandArrangements;
        for (var i = 0; i < all.Count; i++)
            if (all[i].Kind == LandArrangementSystem.Lease) into.Add((all[i].OwnerId, all[i].HolderId));
    }

    /// <summary>A week of repayment: the country pays back a share of what it owes from a treasury in the black.</summary>
    private static void RepayWeek(Campaign c, Nation target, SwayStake stake)
    {
        var actor = c.NationById(stake.Actor);
        var due = stake.Lent * Math.Clamp(c.Defines.SwayDebtRepayWeekly, 0f, 1f);
        if (stake.Lent < 1e-4f || actor is null) { stake.Lent = 0f; return; }
        if (!(due > 0f) || !float.IsFinite(target.Treasury) || target.Treasury < due) return;
        Pay(target, actor, due);
        stake.Lent = MathF.Max(0f, stake.Lent - due);
    }

    /// <summary>Money from one treasury to another, booked on both ledgers.</summary>
    internal static void Pay(Nation from, Nation to, float amount)
    {
        if (from is null || to is null || !(amount > 0f) || !float.IsFinite(amount)) return;
        var fromBefore = from.Treasury;
        from.Treasury -= amount;
        MoneyLedger.Book(from, MoneyFlow.Diplomacy, from.Treasury - fromBefore);
        var toBefore = to.Treasury;
        to.Treasury += amount;
        MoneyLedger.Book(to, MoneyFlow.Diplomacy, to.Treasury - toBefore);
    }

    /// <summary>The investment's money paid into a country's treasury is a credit it owes the power (II.12).</summary>
    internal static void NoteLent(Campaign c, SwayStake stake, float amount)
    {
        if (stake is not null && amount > 0f && float.IsFinite(amount) && ThresholdsOn(c)) stake.Lent += amount;
    }

    /// <summary>
    /// What the political branch of submission adds for a power in a country, each term named (II.12):
    /// the stake, the debt and the arms leverages, a client government, and the regional alarm against
    /// the power. 0 with the thresholds off.
    /// </summary>
    public static float PoliticalTerms(Campaign c, Nation target, Nation asker, Breakdown why = null)
    {
        if (!ThresholdsOn(c) || target is null || asker is null) return 0f;
        var d = c.Defines;
        var sum = 0f;
        if (StakeOf(target, asker.Id) is { } stake)
        {
            var term = SubmissionStakeTerm(d, stake.Stake);
            if (term > 0f) { sum += term; why?.Add("Our influence there", term); }
            var debt = MathF.Max(0f, d.DebtLeverageReadiness) * DebtShare(d, stake.DebtLeverage);
            if (debt > 0f) { sum += debt; why?.Add("What they owe us", debt); }
            if (stake.MilLeverage && d.MilLeverageReadiness > 0f) { sum += d.MilLeverageReadiness; why?.Add("We hold their arms", d.MilLeverageReadiness); }
        }
        if (ClientGovernment(c, target, asker.Id) && d.ClientGovernmentReadiness > 0f)
        {
            sum += d.ClientGovernmentReadiness;
            why?.Add("Our party governs them", d.ClientGovernmentReadiness);
        }
        if (Alarmed(c, target, asker.Id) && d.InfluenceAlarmReadiness > 0f)
        {
            sum -= d.InfluenceAlarmReadiness;
            why?.Add("Their region is alarmed at us", -d.InfluenceAlarmReadiness);
        }
        return sum;
    }

    /// <summary>A client government (II.12): the power holds the sphere and the party it backs rules. No new state: read from the stake and the parties.</summary>
    public static bool ClientGovernment(Campaign c, Nation target, int actorId)
    {
        if (StakeOf(target, actorId) is not { Tier: 3 } stake || stake.BackedPartyId.Length == 0) return false;
        return PartyPolitics.RulingOf(target) is { } ruling && string.Equals(ruling.Id, stake.BackedPartyId, StringComparison.Ordinal);
    }

    /// <summary>Whether the country's region is alarmed at this power (II.12).</summary>
    public static bool Alarmed(Campaign c, Nation target, int actorId) =>
        target is not null && target.InfluenceAlarmHolder == actorId && target.InfluenceAlarmUntilDay > c.ElapsedDays;

    /// <summary>The sphere waives the opinion a lease needs (II.12, the first path to land); a subject's own kind already does.</summary>
    public static bool WaivesLeaseOpinion(Campaign c, Nation owner, Nation holder) =>
        holder is not null && ThresholdsOn(c) && HoldsSphere(owner, holder.Id);

    /// <summary>Whether the power holds the country's sphere.</summary>
    public static bool HoldsSphere(Nation target, int actorId) => StakeOf(target, actorId) is { Tier: 3 };

    /// <summary>What backing a government costs: half for the holder of the sphere (II.3.4), with the thresholds on.</summary>
    public static float PoliticalCostMult(Campaign c, Nation target, Nation asker) =>
        asker is not null && ThresholdsOn(c) && HoldsSphere(target, asker.Id) ? Math.Clamp(c.Defines.SwaySpherePoliticalCost, 0f, 1f) : 1f;

    // ---- alliances, war, subjects (II.3.4) ----------------------------------------------------------

    /// <summary>
    /// What weight and sphere do to the asked country's willingness to ally with the asking power: the
    /// asker's stake there times SwayAllianceWeight once it holds weight; minus SwaySphereRivalAlliance
    /// when another power holds the sphere and is the asker's rival. 0 with the thresholds off.
    /// </summary>
    public static float AllianceTerm(Campaign c, Nation asked, Nation asking)
    {
        if (!ThresholdsOn(c) || asked is null || asking is null) return 0f;
        var d = c.Defines;
        var term = 0f;
        if (StakeOf(asked, asking.Id) is { Tier: >= 2 } mine) term += mine.Stake * MathF.Max(0f, d.SwayAllianceWeight);
        if (Largest(asked) is { Tier: 3 } sphere && sphere.Actor != asking.Id &&
            CampaignDiplomacy.Peek(c, sphere.Actor, asking.Id) is { Stance: DiplomaticStance.Rival })
            term -= MathF.Max(0f, d.SwaySphereRivalAlliance);
        return term;
    }

    /// <summary>
    /// The parts of the price of war (II.3.4) when <paramref name="nation"/> weighs a war on
    /// <paramref name="other"/>: "sway_weight" S / 100 · caution / 2 where it holds weight there, "sphere"
    /// S / 100 · caution where it holds the sphere, and the same where <paramref name="other"/> holds its
    /// own sphere. Nothing with the thresholds off.
    /// </summary>
    public static void WarCaution(Campaign c, Nation nation, Nation other, out float weight, out float sphere)
    {
        weight = 0f;
        sphere = 0f;
        if (!ThresholdsOn(c) || nation is null || other is null) return;
        var k = MathF.Max(0f, c.Defines.AiSwayWarCaution);
        if (StakeOf(other, nation.Id) is { Tier: >= 2 } mine)
        {
            if (mine.Tier == 3) sphere += mine.Stake / 100f * k;
            else weight += mine.Stake / 100f * k * 0.5f;
        }
        if (Largest(nation) is { Tier: 3 } held && held.Actor == other.Id) sphere += held.Stake / 100f * k;
    }

    /// <summary>A war declared (Statecraft.RecordDeclaration): the stake of each side in the other is cut once (II.3.1, II.3.4).</summary>
    public static void OnWarDeclared(Campaign c, Nation attacker, Nation defender)
    {
        if (!ThresholdsOn(c) || attacker is null || defender is null) return;
        var keep = Math.Clamp(c.Defines.SwayWarKeep, 0f, 1f);
        if (StakeOf(defender, attacker.Id) is { } a) a.Stake *= keep;
        if (StakeOf(attacker, defender.Id) is { } b) b.Stake *= keep;
    }

    /// <summary>
    /// What the stakes do to a subject's wish to be free (II.3.4): −SwayLibertyOverlord · S of the
    /// overlord / 100 + SwayLibertyRival · Σ S of the others / 100. 0 with the thresholds off.
    /// </summary>
    public static float LibertyTerm(Campaign c, Nation subject, Nation overlord)
    {
        if (!ThresholdsOn(c) || subject?.SwayStakes is not { Count: > 0 } stakes || overlord is null) return 0f;
        var own = 0f;
        var rivals = 0f;
        for (var i = 0; i < stakes.Count; i++)
        {
            if (stakes[i].Actor == overlord.Id) own += stakes[i].Stake;
            else rivals += stakes[i].Stake;
        }
        var d = c.Defines;
        return -MathF.Max(0f, d.SwayLibertyOverlord) * own / 100f + MathF.Max(0f, d.SwayLibertyRival) * rivals / 100f;
    }

    // ---- the backing of a coup and the change of power (II.3.6) ----------------------------------------

    /// <summary>
    /// The power that backs a coup in this country (II.3.6), or null: it holds weight or more, backs a
    /// party there by support or covert funding (paid this week), the party is out of power and has at
    /// least CoupBackerPartySupport, the country's stability is under CoupBackerStability and it is no
    /// subject. A passive stake never backs a coup. Spared in a player's country with
    /// PoliticsStrikesPlayers off. The largest stake first, the lower id among equals.
    /// </summary>
    public static SwayStake CoupBacker(Campaign c, Nation target, out Party party)
    {
        party = null;
        if (!ThresholdsOn(c) || !SeamOn(c) || target?.SwayStakes is not { Count: > 0 } stakes || target.IsSubject) return null;
        var d = c.Defines;
        if (!(target.Stability < d.CoupBackerStability)) return null;
        if (target.IsHuman && !d.PoliticsStrikesPlayers) return null;
        var mask = PartyMask();
        SwayStake best = null;
        for (var i = 0; i < stakes.Count; i++)
        {
            var stake = stakes[i];
            if (stake.Tier < 2 || (stake.Programmes & mask) == 0 || stake.UnpaidWeeks != 0 || stake.BackedPartyId.Length == 0) continue;
            var backed = FindParty(target, stake.BackedPartyId);
            if (backed is null || backed.Role == PartyRole.Ruling || backed.Support < d.CoupBackerPartySupport) continue;
            if (best is not null && stake.Stake <= best.Stake) continue;
            best = stake;
            party = backed;
        }
        return best;
    }

    /// <summary>What the backing adds to the officers' readiness (the share under the coup threshold): CoupForeignBacking · S / 100.</summary>
    public static float CoupReadiness(Campaign c, Nation target) =>
        CoupBacker(c, target, out _) is { } backer ? MathF.Max(0f, c.Defines.CoupForeignBacking) * backer.Stake / 100f : 0f;

    /// <summary>
    /// The regime was written (PoliticsCore.SetRegime) and the ruling party may have changed: the
    /// backers of the new one gain (×1.25, at most 100) and are remembered as having helped it to
    /// power; the backers of the old one lose (×0.7) (II.3.6). A public line names the backers.
    /// </summary>
    public static void OnRegimeChanged(Campaign c, Nation n, string rulingBefore, RegimeCause cause)
    {
        if (c is null || n is null || !ThresholdsOn(c)) return;
        var now = PartyPolitics.RulingOf(n)?.Id ?? "";
        rulingBefore ??= "";
        if (string.Equals(now, rulingBefore, StringComparison.Ordinal)) return;
        var counters = c.SwayCounters;
        counters.RulingChanges++;
        if (n.SwayStakes is not { Count: > 0 } stakes) return;
        var d = c.Defines;
        var mask = PartyMask();
        var backers = 0;
        var first = -1;
        for (var i = 0; i < stakes.Count; i++)
        {
            var stake = stakes[i];
            if ((stake.Programmes & mask) == 0 || stake.BackedPartyId.Length == 0) continue;
            if (now.Length > 0 && string.Equals(stake.BackedPartyId, now, StringComparison.Ordinal))
            {
                stake.Stake = MathF.Min(100f, stake.Stake * MathF.Max(0f, d.SwayRegimeWinnerMult));
                if (CampaignDiplomacy.Get(c, n.Id, stake.Actor) is { } grateful)
                    OpinionSystem.Remember(c, grateful, "helped_us_to_power");
                if (first < 0) first = stake.Actor;
                backers++;
            }
            else if (rulingBefore.Length > 0 && string.Equals(stake.BackedPartyId, rulingBefore, StringComparison.Ordinal))
                stake.Stake *= Math.Clamp(d.SwayRegimeLoserMult, 0f, 1f);
        }
        if (backers == 0) return;
        counters.RulingChangesBacked++;
        c.Chronicle.Record(c, "sway_regime_backed", first, n.Id, isPublic: true);
    }

    // ---- the capacity of influence (II.12) ----------------------------------------------------------

    private sealed class CapacityFrame
    {
        public int MedianDay = int.MinValue;
        public float Median = 1f;
        public float[] Load = Array.Empty<float>();
        public int[] LoadDay = Array.Empty<int>();
        public readonly List<float> Gdps = new(256);
    }

    private static readonly ConditionalWeakTable<Campaign, CapacityFrame> Capacities = new();

    /// <summary>The median GDP of the world's countries, worked out once a day (O(N log N), no pair).</summary>
    public static float MedianGdp(Campaign c)
    {
        var frame = Capacities.GetOrCreateValue(c);
        if (frame.MedianDay == c.ElapsedDays) return frame.Median;
        frame.MedianDay = c.ElapsedDays;
        var gdps = frame.Gdps;
        gdps.Clear();
        var nations = c.Nations;
        for (var i = 0; i < nations.Count; i++)
            if (nations[i] is { } n && IsCountry(c, n) && float.IsFinite(n.Gdp)) gdps.Add(MathF.Max(0f, n.Gdp));
        if (gdps.Count == 0) { frame.Median = 1f; return 1f; }
        gdps.Sort();
        frame.Median = MathF.Max(1e-3f, gdps[gdps.Count / 2]);
        return frame.Median;
    }

    /// <summary>How much a power may carry: its places times InfluenceCapacityPerPlace.</summary>
    public static float Capacity(Campaign c, Nation actor) => Places(actor) * MathF.Max(0f, c.Defines.InfluenceCapacityPerPlace);

    /// <summary>What one country costs the power that holds its sphere or has it as a subject: √(GDP / median), times the kind's capacity_upkeep_mult.</summary>
    public static float UpkeepOf(Campaign c, Nation target, int actorId)
    {
        if (target is null) return 0f;
        var subject = target.IsSubject && target.OverlordId == actorId;
        if (!subject && !HoldsSphere(target, actorId)) return 0f;
        var weight = MathF.Sqrt(MathF.Max(0f, target.Gdp) / MedianGdp(c));
        return subject ? weight * MathF.Max(0f, SubjectCatalog.Of(target.SubjectType)?.CapacityUpkeepMult ?? 1f) : weight;
    }

    /// <summary>What a power's spheres and subjects cost its capacity now; worked out once a day per power, from its own stakes.</summary>
    public static float Load(Campaign c, int actorId)
    {
        if (actorId < 0) return 0f;
        var frame = Capacities.GetOrCreateValue(c);
        if (frame.Load.Length <= actorId)
        {
            var size = Math.Max(actorId + 1, Math.Max(64, frame.Load.Length * 2));
            Array.Resize(ref frame.Load, size);
            var old = frame.LoadDay.Length;
            Array.Resize(ref frame.LoadDay, size);
            for (var i = old; i < size; i++) frame.LoadDay[i] = int.MinValue;
        }
        if (frame.LoadDay[actorId] == c.ElapsedDays) return frame.Load[actorId];
        var load = 0f;
        if (Held(c).Of(actorId) is { } held)
            for (var i = 0; i < held.Count; i++) load += UpkeepOf(c, c.NationById(held[i]), actorId);
        frame.Load[actorId] = load;
        frame.LoadDay[actorId] = c.ElapsedDays;
        return load;
    }

    /// <summary>Whether taking one more country of this upkeep keeps the power within its capacity.</summary>
    public static bool CapacityRoom(Campaign c, Nation actor, float more) => Load(c, actor.Id) + more <= Capacity(c, actor) + 1e-4f;

    /// <summary>
    /// What the thresholds do to a programme's week of growth (II.12): a power over its capacity grows
    /// InfluenceOverCapacityGrowth as fast; a rival of the power the country's region is alarmed at grows
    /// faster by InfluenceAlarmRivalGrowth.
    /// </summary>
    private static float ThresholdGrowth(Campaign c, Nation target, Nation actor)
    {
        var d = c.Defines;
        var factor = 1f;
        if (Load(c, actor.Id) > Capacity(c, actor) + 1e-4f) factor *= Math.Clamp(d.InfluenceOverCapacityGrowth, 0f, 1f);
        if (target.InfluenceAlarmHolder >= 0 && target.InfluenceAlarmHolder != actor.Id && target.InfluenceAlarmUntilDay > c.ElapsedDays &&
            CampaignDiplomacy.Peek(c, target.InfluenceAlarmHolder, actor.Id) is { Stance: DiplomaticStance.Rival })
            factor *= 1f + MathF.Max(0f, d.InfluenceAlarmRivalGrowth);
        return factor;
    }

    /// <summary>
    /// A country brought under a power without a war (II.12): every country of its region but the two
    /// is alarmed at the power for InfluenceAlarmDays. One walk of the countries, on an event that is rare.
    /// </summary>
    internal static void RaiseAlarm(Campaign c, Nation holder, Nation target)
    {
        if (holder is null || target is null) return;
        var region = string.IsNullOrEmpty(target.Region) ? target.Continent : target.Region;
        if (string.IsNullOrEmpty(region)) return;
        var until = c.ElapsedDays + Math.Max(0, c.Defines.InfluenceAlarmDays);
        var nations = c.Nations;
        for (var i = 0; i < nations.Count; i++)
        {
            var n = nations[i];
            if (n is null || n.Id == holder.Id || n.Id == target.Id || !IsCountry(c, n)) continue;
            var theirs = string.IsNullOrEmpty(n.Region) ? n.Continent : n.Region;
            if (!string.Equals(theirs, region, StringComparison.Ordinal)) continue;
            n.InfluenceAlarmHolder = holder.Id;
            n.InfluenceAlarmUntilDay = until;
        }
    }

    // ---- the second path to land: a country born of a backed rising (II.12) ---------------------------

    // A country "born of a backed rising" (II.12: born with stake 80 to its sponsor) is marked on two days, the
    // same rule on both: a power arming it (ProxyWars, a sponsorship still live) in a war against the state it
    // broke from (SecededFromId on the other side), while it is a country and no faction - a faction fights for
    // the whole state, not to leave it, and the one that wins takes the state over (Factions.TakeOver,
    // SettleCivilWarSurvivors clear SecededFromId then). The first day is its first review: a movement armed
    // before it took its ground is backed the week it is born. The second is the day its war ends with it
    // standing (SecessionStands): a country born in a civil war is reviewed within a week of its birth, mostly
    // before anybody backs it, and ProxyWars ends the backing as "war over" before the next review would see it.

    /// <summary>The first review of a country that seceded: each power arming its rising has its stake raised once.</summary>
    private static void SplinterBorn(Campaign c, Nation target)
    {
        if (target.SecededFromId < 0 || target.FactionId.Length > 0) return;
        var all = c.Sponsorships;
        for (var i = 0; i < all.Count; i++)
            if (all[i].ClientId == target.Id && BacksRising(c, all[i], target))
                MarkSplinter(c, target, all[i].SponsorId);
    }

    /// <summary>
    /// A war has ended and the peace has settled who stands (Factions.SettleCivilWarSurvivors): each power whose
    /// arming of a rising in it was live to the end has its stake in the country that stands raised once, the
    /// stake made if there is none (a place freed for it as for a counterweight). Reads the war's own
    /// sponsorships, before ProxyWars ends them; a war no power armed a rising in costs a walk of the list.
    /// </summary>
    internal static void SecessionStands(Campaign c, StrategicWar war)
    {
        if (c is null || war is null || !ThresholdsOn(c) || c.Sponsorships.Count == 0) return;
        var all = c.Sponsorships;
        for (var i = 0; i < all.Count; i++)
        {
            var s = all[i];
            if (s.Ended || s.WarId != war.Id || c.NationById(s.ClientId) is not { } client || !c.HasOwnedLand(client) ||
                !BacksRising(c, s, client)) continue;
            MarkSplinter(c, client, s.SponsorId);
        }
    }

    /// <summary>A live sponsorship of this country by a country, in a war against the state it rose against.</summary>
    private static bool BacksRising(Campaign c, Sponsorship s, Nation client)
    {
        if (s.Ended || s.WarId < 0 || s.SponsorId == client.Id || client.SecededFromId < 0 || client.FactionId.Length > 0 ||
            !IsCountry(c, client) || !IsCountry(c, c.NationById(s.SponsorId))) return false;
        var war = c.WarById(s.WarId);
        return war is not null && war.Involves(client.Id) && war.Involves(client.SecededFromId) &&
               war.IsAttacking(client.Id) != war.IsAttacking(client.SecededFromId);
    }

    /// <summary>The sponsor's stake in the country raised to SponsoredSplinterStake once, made if there is none.</summary>
    private static void MarkSplinter(Campaign c, Nation target, int sponsorId)
    {
        var scratch = Scratch;
        var removedBefore = scratch.Removed.Count;
        var stake = StakeOf(target, sponsorId) ?? Admit(c, target, sponsorId, float.PositiveInfinity);
        if (stake is { SplinterBacked: false })
        {
            stake.Stake = MathF.Max(stake.Stake, Math.Clamp(c.Defines.SponsoredSplinterStake, 0f, 100f));
            stake.SplinterBacked = true;
            c.SwayCounters.SplintersBacked++;
            Tiers(c.Defines, target.SwayStakes);
        }
        for (var i = scratch.Removed.Count - 1; i >= removedBefore; i--)
        {
            WritePairTerm(c, target, scratch.Removed[i]);
            scratch.Removed.RemoveAt(i);
        }
    }

    // ---- warnings (II.1) ---------------------------------------------------------------------------------

    /// <summary>The foreign power that holds weight or the sphere in this country and is largest there, or null; for the player's alerts.</summary>
    public static SwayStake ForeignWeight(Campaign c, Nation nation) =>
        ThresholdsOn(c) && Largest(nation) is { Tier: >= 2 } held ? held : null;
}
