using System;
using System.Collections.Generic;
using System.Numerics;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// The seam of foreign sway with the parties (step 11 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md,
    /// II.3.3, II.3.6, II.4). false: no party is backed, no ideology pulled, no programme found out,
    /// and the world is the one step 10 left, bit for bit.
    /// </summary>
    public bool SwayPartiesEnabled { get; set; } = true;

    /// <summary>
    /// The pull of culture and media on the target's ideologies a week (II.4): Σ (S / 100) · this ·
    /// max(0, 1 − distance(ideology, the power's) / <see cref="SwayIdeologyPullReach"/>).
    /// </summary>
    public float SwayIdeologyPull { get; set; } = 0.004f;

    /// <summary>The ideological distance (0..1, PoliticsCore.IdeologicalDistance) at which the pull, and a party's closeness to a power, fall to nothing.</summary>
    public float SwayIdeologyPullReach { get; set; } = 0.5f;

    /// <summary>What foreign pull may add to or take from one ideology's popularity in a week (II.4, the parties' cap).</summary>
    public float ForeignPullWeeklyCap { get; set; } = 0.015f;

    /// <summary>A backed party's backing b = (S / 100) · this, at most 1 (II.4).</summary>
    public float SwayPartyBacking { get; set; } = 0.8f;

    /// <summary>A party's attraction is multiplied by 1 + this · b (I.3.2, 2).</summary>
    public float BackingAppeal { get; set; } = 0.3f;

    /// <summary>A party's organisation moves towards √S + this · b + … (I.3.2, 6).</summary>
    public float OrganisationBacking { get; set; } = 0.3f;

    /// <summary>
    /// The most of a party foreign backing may make (II.4): no more than this share of the people and no
    /// more than <see cref="ForeignSupportPartyShare"/> of the party. The attraction's factor is held
    /// to it, and <see cref="Party.ForeignSupport"/> never shows more.
    /// </summary>
    public float ForeignSupportCap { get; set; } = 0.15f;
    public float ForeignSupportPartyShare { get; set; } = 0.5f;

    /// <summary>What a programme found out leaves of the stake: a secret one, an open one (II.3.6).</summary>
    public float SwayExposedCovertKeep { get; set; } = 0.6f;
    public float SwayExposedOpenKeep { get; set; } = 0.85f;

    /// <summary>A backed party whose backing is found out loses this share of its support, through its wave (Momentum, II.3.6).</summary>
    public float SwayExposedPartyLoss { get; set; } = 0.2f;

    /// <summary>For so many weeks after a programme is found out the power's ideology is pushed down in the country and the ideologies of backlash up (II.3.6)...</summary>
    public int SwayBacklashWeeks { get; set; } = 26;

    /// <summary>...by this much a week (within <see cref="ForeignPullWeeklyCap"/>).</summary>
    public float SwayBacklashPull { get; set; } = 0.003f;

    /// <summary>The weight of a party's closeness to the computer's creed in what a party programme is worth to it (II.5): score · (1 − w + w · closeness).</summary>
    public float SwayAiPartyCloseness { get; set; } = 1f;

    /// <summary>
    /// A party in opposition is worth 1 + this · the ideological distance of its government from the
    /// power's (II.5): the power backs the government of its own kind and the opposition of the other.
    /// </summary>
    public float SwayAiOpposition { get; set; } = 1f;
}

/// <summary>
/// Step 11 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md: the seam of foreign sway with the parties (II.4),
/// the programmes that work through a party - support of a party, open, and covert funding, the
/// covert operation "opposition" aimed at a party and riding its network - and what is found out
/// (II.3.6).
///
/// Sway writes neither popularity nor a party's support; the parties read two things from it on
/// their own day: <see cref="IdeologyPull"/> (culture and media pull the target's ideologies towards
/// the power's, and a programme found out pushes the other way for half a year) and
/// <see cref="PartyBacking"/> (a party backed by a power with a stake S has b = S/100 · 0.8). The
/// parties cap both (ForeignPullWeeklyCap, ForeignSupportCap). Both are worked out from the stakes
/// as they stand, never stored, so a loaded save reads the same pull and backing as the run that
/// wrote it. Two places write across the seam, as the design asks: a backing found out takes a fifth
/// of the party's support through its wave, and a party that merges passes its backers to the party
/// that took it in.
///
/// The player and the computer start and stop these programmes through the one SwayCommand with one
/// check; the computer backs the party nearest its own creed, weighed by its support. Each week, on
/// the target's day, every programme is found out with its own chance - a die of the pair and the
/// day (Escalation.Roll), nothing drawn from the campaign's stream.
/// </summary>
public static partial class ForeignSway
{
    /// <summary>The salt of a programme's weekly exposure roll: this plus the kind's bit (II.3.6).</summary>
    private const int ExposureSalt = 0x5B10;

    /// <summary>Whether the seam is live: programmes on and the seam's switch on.</summary>
    public static bool SeamOn(Campaign c) => ProgrammesOn(c) && c.Defines.SwayPartiesEnabled && c.FeatureEraOpen("parties");

    /// <summary>The bits of the kinds that work through a party.</summary>
    public static int PartyMask()
    {
        var mask = 0;
        var all = ForeignSwayCatalog.Programmes;
        for (var i = 0; i < all.Count; i++) if (all[i].BacksParty) mask |= all[i].Bit;
        return mask;
    }

    /// <summary>The bits of the kinds that pull the target's ideologies.</summary>
    private static int PullMask()
    {
        var mask = 0;
        var all = ForeignSwayCatalog.Programmes;
        for (var i = 0; i < all.Count; i++) if (all[i].IdeologyPull) mask |= all[i].Bit;
        return mask;
    }

    /// <summary>The party of this id in the country, or null.</summary>
    public static Party FindParty(Nation nation, string partyId)
    {
        if (string.IsNullOrEmpty(partyId) || nation?.Parties is not { Dormant: false, Parties: { } parties }) return null;
        for (var i = 0; i < parties.Count; i++)
            if (string.Equals(parties[i].Id, partyId, StringComparison.Ordinal)) return parties[i];
        return null;
    }

    // ---- what the parties read (II.4) ---------------------------------------------------------------

    /// <summary>
    /// How far two ideologies' positions stand, 0..1, as PoliticsCore.IdeologicalDistance measures two
    /// countries: both axes over the diagonal of the 2 × 2 square.
    /// </summary>
    private static float Apart(float economicA, float authorityA, float economicB, float authorityB)
    {
        var e = economicA - economicB;
        var a = authorityA - authorityB;
        return Math.Clamp(MathF.Sqrt(e * e + a * a) / 2.8284f, 0f, 1f);
    }

    /// <summary>max(0, 1 − distance / reach): how near an ideology stands to a power's for the pull and for the computer's choice of a party.</summary>
    public static float Closeness(Defines d, IdeologyDefinition ideology, IdeologyDefinition power)
    {
        if (ideology is null || power is null) return 0f;
        var reach = MathF.Max(1e-3f, d.SwayIdeologyPullReach);
        return MathF.Max(0f, 1f - PoliticsCore.IdeologicalDistance(ideology, power) / reach);
    }

    /// <summary>
    /// The week's pull of foreign sway on a country's ideologies (II.4), into <paramref name="into"/> in
    /// the order of <paramref name="ids"/> (the parties' plan, with each ideology's position): for each
    /// power running a programme of <c>ideology_pull</c> there and paid,
    /// (S / 100) · SwayIdeologyPull · max(0, 1 − distance(i, the power's ideology) / reach); and for
    /// each power found out in the last SwayBacklashWeeks, −SwayBacklashPull on its ideology and
    /// +SwayBacklashPull on every ideology of <c>backlash_target</c>. Not capped here: the parties cap it.
    /// False, with <paramref name="into"/> cleared, when nothing pulls; then the parties' arithmetic is
    /// the one without sway. Worked out from the stakes as they stand; nothing is stored.
    /// </summary>
    internal static bool IdeologyPull(Campaign c, Nation target, string[] ids, float[] economic, float[] authority, int count, float[] into)
    {
        Array.Clear(into, 0, count);
        if (!SeamOn(c) || target?.SwayStakes is not { Count: > 0 } stakes) return false;
        var d = c.Defines;
        var day = c.ElapsedDays;
        var pullMask = PullMask();
        var weight = MathF.Max(0f, d.SwayIdeologyPull);
        var reach = MathF.Max(1e-3f, d.SwayIdeologyPullReach);
        var backlash = MathF.Max(0f, d.SwayBacklashPull);
        var any = false;
        for (var s = 0; s < stakes.Count; s++)
        {
            var stake = stakes[s];
            var pulls = (stake.Programmes & pullMask) != 0 && stake.UnpaidWeeks == 0 && weight > 0f;
            var lashes = stake.BacklashUntilDay > day && backlash > 0f;
            if (!pulls && !lashes) continue;
            var actor = c.NationById(stake.Actor);
            if (actor is null) continue;
            var creed = PoliticsCore.IdeologyOf(actor);
            if (pulls)
            {
                var strength = Math.Clamp(stake.Stake, 0f, 100f) / 100f * weight;
                for (var i = 0; i < count; i++)
                {
                    var near = 1f - Apart(economic[i], authority[i], creed.Economic, creed.Authority) / reach;
                    if (near <= 0f) continue;
                    into[i] += strength * near;
                    any = true;
                }
            }
            if (lashes)
            {
                for (var i = 0; i < count; i++)
                {
                    if (string.Equals(ids[i], creed.Id, StringComparison.OrdinalIgnoreCase)) into[i] -= backlash;
                    else if (IdeologyCatalog.Of(ids[i]) is { BacklashTarget: true }) into[i] += backlash;
                    else continue;
                    any = true;
                }
            }
        }
        return any;
    }

    /// <summary>
    /// The foreign backing of one party (II.4), 0..1: Σ over the powers backing it through a party
    /// programme paid this week of (S / 100) · SwayPartyBacking; <paramref name="actorId"/> the largest of
    /// them, -1 for none. 0 with the seam off.
    /// </summary>
    public static float PartyBacking(Campaign c, Nation target, Party party, out int actorId)
    {
        actorId = -1;
        if (party is null || string.IsNullOrEmpty(party.Id) || !SeamOn(c) || target?.SwayStakes is not { Count: > 0 } stakes) return 0f;
        var mask = PartyMask();
        var per = MathF.Max(0f, c.Defines.SwayPartyBacking) * ChannelFactor(c, target, "party");
        var b = 0f;
        var largest = 0f;
        for (var s = 0; s < stakes.Count; s++)
        {
            var stake = stakes[s];
            if ((stake.Programmes & mask) == 0 || stake.UnpaidWeeks != 0 ||
                !string.Equals(stake.BackedPartyId, party.Id, StringComparison.Ordinal)) continue;
            b += Math.Clamp(stake.Stake, 0f, 100f) / 100f * per;
            if (actorId < 0 || stake.Stake > largest) { largest = stake.Stake; actorId = stake.Actor; }
        }
        return Math.Clamp(b, 0f, 1f);
    }

    /// <summary>Whether any power backs a party in this country this week (one look at the stakes; the parties' review skips the rest without one).</summary>
    internal static bool AnyBacking(Campaign c, Nation target)
    {
        if (!SeamOn(c) || target?.SwayStakes is not { Count: > 0 } stakes) return false;
        var mask = PartyMask();
        for (var s = 0; s < stakes.Count; s++)
            if ((stakes[s].Programmes & mask) != 0 && stakes[s].UnpaidWeeks == 0 && !string.IsNullOrEmpty(stakes[s].BackedPartyId)) return true;
        return false;
    }

    /// <summary>
    /// The attraction's factor of a backing (I.3.2, 2): 1 + BackingAppeal · b, held so the part of the
    /// party it makes, S · (m − 1) / m, stays within min(ForeignSupportCap, ForeignSupportPartyShare · S)
    /// at the party's support <paramref name="support"/>. 1 with no backing.
    /// </summary>
    public static float BackingFactor(Defines d, float b, float support)
    {
        if (!(b > 0f)) return 1f;
        var m = 1f + MathF.Max(0f, d.BackingAppeal) * Math.Clamp(b, 0f, 1f);
        var cap = ForeignCap(d, support);
        if (support > 0f && cap < support) m = MathF.Min(m, 1f / (1f - cap / support));
        else if (!(support > 0f)) m = 1f;
        return MathF.Max(1f, m);
    }

    /// <summary>The most of a party of this support that may come from abroad: min(ForeignSupportCap, ForeignSupportPartyShare · S).</summary>
    public static float ForeignCap(Defines d, float support) =>
        MathF.Max(0f, MathF.Min(d.ForeignSupportCap, M.Clamp01(d.ForeignSupportPartyShare) * MathF.Max(0f, support)));

    /// <summary>The part of a party of this support made by the factor <paramref name="m"/>, within the cap.</summary>
    public static float ForeignShare(Defines d, float support, float m) =>
        m > 1f ? MathF.Min(ForeignCap(d, support), MathF.Max(0f, support) * (m - 1f) / m) : 0f;

    // ---- choosing a party (the player's default and the computer's choice, II.5) ----------------------

    /// <summary>
    /// The parties of the target this power may back with this kind, in the list's order: legal ones
    /// only for a kind of <c>legal_party</c>; when the power already backs a party there, that party alone.
    /// </summary>
    public static void PartiesFor(Campaign c, Nation actor, Nation host, SwayProgramme p, List<Party> into)
    {
        into.Clear();
        if (p is null || !p.BacksParty || host?.Parties is not { Dormant: false, Parties: { } parties }) return;
        var held = StakeOf(host, actor?.Id ?? -1);
        var backed = held is not null && (held.Programmes & PartyMask()) != 0 ? held.BackedPartyId : "";
        for (var i = 0; i < parties.Count; i++)
        {
            var party = parties[i];
            if (p.LegalPartyOnly && party.Status != PartyStatus.Legal) continue;
            if (backed.Length > 0 && !string.Equals(party.Id, backed, StringComparison.Ordinal)) continue;
            into.Add(party);
        }
    }

    /// <summary>
    /// The party a power backs with this kind if it has to choose (the computer always, the player's
    /// first offer): the one it already backs there, else of the parties it may back the one with the
    /// most support times closeness to its own ideology, a party in opposition times
    /// <see cref="OppositionLean"/> (the earlier in the list among equals). Null when none stands
    /// within SwayIdeologyPullReach of its ideology.
    /// </summary>
    public static Party ChooseParty(Campaign c, Nation actor, Nation host, SwayProgramme p, out float closeness)
    {
        closeness = 0f;
        if (c is null || actor is null || host?.Parties is not { Dormant: false, Parties: { Count: > 0 } parties } ||
            p is null || !p.BacksParty) return null;
        var d = c.Defines;
        var creed = PoliticsCore.IdeologyOf(actor);
        var held = StakeOf(host, actor.Id);
        var backed = held is not null && (held.Programmes & PartyMask()) != 0 ? held.BackedPartyId : "";
        var lean = -1f;
        Party best = null;
        var bestScore = 0f;
        for (var i = 0; i < parties.Count; i++)
        {
            var party = parties[i];
            if (p.LegalPartyOnly && party.Status != PartyStatus.Legal) continue;
            if (backed.Length > 0 && !string.Equals(party.Id, backed, StringComparison.Ordinal)) continue;
            var near = Closeness(d, IdeologyCatalog.Of(party.Ideology), creed);
            var score = party.Support * near;
            if (party.Role == PartyRole.Opposition && score > 0f)
            {
                if (lean < 0f) lean = OppositionLean(d, host, actor);
                score *= lean;
            }
            if (!(score > bestScore)) continue;
            bestScore = score;
            best = party;
            closeness = near;
        }
        return best;
    }

    /// <summary>What backing the opposition is worth beside backing the government: 1 + SwayAiOpposition · the distance of the two countries' ideologies.</summary>
    internal static float OppositionLean(Defines d, Nation host, Nation actor) =>
        1f + MathF.Max(0f, d.SwayAiOpposition) * PoliticsCore.IdeologicalDistance(host, actor);

    // ---- the week: parties checked, programmes found out (II.3.6, II.3.7) ------------------------------

    /// <summary>
    /// The seam's part of a country's programme week, before anything grows (II.3.6, II.3.7): a backed
    /// party gone ends the programmes through it, one banned or underground ends the open ones; an
    /// open backing of a party in opposition keeps the government's grudge against the power; and
    /// every programme is found out with its weekly chance, a die of the pair, the day and the kind.
    /// </summary>
    private static void SeamWeek(Campaign c, Nation target, List<SwayStake> stakes, int count)
    {
        var d = c.Defines;
        var day = c.ElapsedDays;
        var partyMask = PartyMask();
        var ci = -1f;
        for (var i = 0; i < count && i < stakes.Count; i++)
        {
            var stake = stakes[i];
            if (stake.Programmes == 0) continue;
            var actor = c.NationById(stake.Actor);
            if (actor is null || !IsCountry(c, actor)) continue;

            Party party = null;
            if ((stake.Programmes & partyMask) != 0)
            {
                party = FindParty(target, stake.BackedPartyId);
                if (party is null)
                {
                    EndProgrammes(c, target, stake, partyMask, "sway_party_gone");
                    c.SwayCounters.PartyGone++;
                }
                else
                {
                    var open = 0;
                    for (var bits = stake.Programmes & partyMask; bits != 0; bits &= bits - 1)
                        if (ForeignSwayCatalog.ProgrammeAt(BitOperations.TrailingZeroCount(bits)) is { LegalPartyOnly: true } p)
                            open |= p.Bit;
                    if (open != 0 && party.Status != PartyStatus.Legal)
                    {
                        EndProgrammes(c, target, stake, open, "sway_party_banned");
                        c.SwayCounters.PartyBanned++;
                    }
                    if (party.Role == PartyRole.Opposition && stake.UnpaidWeeks == 0)
                        for (var bits = stake.Programmes & partyMask; bits != 0; bits &= bits - 1)
                            if (ForeignSwayCatalog.ProgrammeAt(BitOperations.TrailingZeroCount(bits)) is { OppositionOpinion.Length: > 0 } grudge &&
                                CampaignDiplomacy.Get(c, target.Id, actor.Id) is { } relation)
                                OpinionSystem.Remember(c, relation, grudge.OppositionOpinion);
                }
            }

            for (var bits = stake.Programmes; bits != 0; bits &= bits - 1)
            {
                var bit = BitOperations.TrailingZeroCount(bits);
                var p = ForeignSwayCatalog.ProgrammeAt(bit);
                if (p is null) continue;
                var rate = ExposureRate(c, p, actor, target, ref ci);
                if (!(rate > 0f) || Escalation.Roll(c.Seed, actor.Id, target.Id, day, ExposureSalt + bit) >= rate) continue;
                Expose(c, target, stake, actor, p, p.BacksParty ? FindParty(target, stake.BackedPartyId) : null);
            }
        }
    }

    /// <summary>
    /// The weekly chance a programme is found out (II.3.6): its <c>exposure</c>, plus for one riding a
    /// network <c>exposure_watch</c> · counter-intelligence · (1 − the power's network there).
    /// <paramref name="ci"/> is the target's counter-intelligence once worked out (-1 before).
    /// Domestic law scales the probability before the final clamp.
    /// </summary>
    public static float ExposureRate(Campaign c, SwayProgramme p, Nation actor, Nation target, ref float ci)
    {
        if (p is null) return 0f;
        var rate = MathF.Max(0f, p.Exposure);
        if (p.ExposureWatch > 0f && actor is not null && target is not null)
        {
            if (ci < 0f) ci = IntelNetworks.CounterIntelligence(c, target);
            var network = M.Clamp01(IntelNetworks.Strength(c, actor.Id, target.Id));
            rate += p.ExposureWatch * ci * (1f - network);
        }
        return M.Clamp01(rate * ExposureFactor(c, target, p));
    }

    /// <summary>
    /// A programme found out (II.3.6): it ends; the stake keeps SwayExposedCovertKeep of itself (a secret
    /// one) or SwayExposedOpenKeep; the country remembers it against the power (the kind's
    /// <c>exposed_opinion</c>); a public line of the chronicle lets witnesses and courses answer; a
    /// backed party loses SwayExposedPartyLoss of its support through its wave; for SwayBacklashWeeks the
    /// country turns from the power's ideology; a network the programme rode is cut down and lies low,
    /// as after an exposed covert operation.
    /// </summary>
    internal static void Expose(Campaign c, Nation target, SwayStake stake, Nation actor, SwayProgramme p, Party party)
    {
        var d = c.Defines;
        var day = c.ElapsedDays;
        EndProgrammes(c, target, stake, p.Bit, null);
        stake.Stake = Math.Clamp(stake.Stake * M.Clamp01(p.Covert ? d.SwayExposedCovertKeep : d.SwayExposedOpenKeep), 0f, 100f);
        stake.BacklashUntilDay = day + 7 * Math.Max(0, d.SwayBacklashWeeks);
        if (p.ExposedOpinion.Length > 0 && CampaignDiplomacy.Get(c, target.Id, actor.Id) is { } relation)
            OpinionSystem.Remember(c, relation, p.ExposedOpinion);
        if (party is not null)
            party.Momentum -= M.Clamp01(d.SwayExposedPartyLoss) * MathF.Max(0f, party.Support);
        if (p.CovertOperation.Length > 0)
        {
            var kept = IntelNetworks.Strength(c, actor.Id, target.Id) * M.Clamp01(d.CovertExposureNetworkKept);
            if (kept < 0.05f) actor.IntelNetworks.Remove(target.Id);
            else actor.IntelNetworks[target.Id] = kept;
            actor.CovertQuietUntil[target.Id] = day + Math.Max(0, d.CovertQuietAfterExposureDays);
        }
        c.Chronicle.Record(c, "sway_exposed", actor.Id, target.Id, ProgrammeKey(p), "", isPublic: true);
        var counters = c.SwayCounters;
        counters.Exposed++;
        if (p.Index < counters.ExposedByKind.Length) counters.ExposedByKind[p.Index]++;
        if (c.IsHumanControlled(actor) || c.IsHumanControlled(target)) c.MarkStrategicChange();
    }

    /// <summary>The kind's name as a key of translation when there is one, for a line of the chronicle.</summary>
    private static string ProgrammeKey(SwayProgramme p)
    {
        var key = "shell.sway.programme_" + p.Id;
        return Loc.Has(key) ? key : p.Name;
    }

    // ---- what the parties tell sway (II.3.7) --------------------------------------------------------

    /// <summary>A party merged into another: the powers backing it back the party that took it in (II.3.7).</summary>
    internal static void PartyMerged(Nation nation, string goneId, string intoId)
    {
        if (nation?.SwayStakes is not { Count: > 0 } stakes || string.IsNullOrEmpty(goneId)) return;
        for (var i = 0; i < stakes.Count; i++)
            if (string.Equals(stakes[i].BackedPartyId, goneId, StringComparison.Ordinal)) stakes[i].BackedPartyId = intoId ?? "";
    }

    // ---- the check of a party programme (II.3.3) -----------------------------------------------------

    /// <summary>
    /// What a party programme needs beyond the others' checks: the seam on, the power's stake there at
    /// least <c>min_stake</c>, a party of the target (legal for <c>legal_party</c>), the same party as the
    /// power already backs there, and for one riding a covert operation that operation's network:
    /// intelligence in this world, a network of at least the operation's strength, not lying low.
    /// </summary>
    private static SwayRefusal PartyCheck(Campaign c, Nation actor, Nation host, SwayProgramme p, SwayStake stake, string partyId)
    {
        if (!SeamOn(c)) return SwayRefusal.Off;
        if (p.MinStake > 0f && (stake?.Stake ?? 0f) < p.MinStake) return SwayRefusal.Stake;
        if (p.BacksParty)
        {
            var party = FindParty(host, partyId);
            if (party is null) return SwayRefusal.NoParty;
            if (p.LegalPartyOnly && party.Status != PartyStatus.Legal) return SwayRefusal.PartyNotLegal;
            if (stake is not null && (stake.Programmes & PartyMask()) != 0 && !string.IsNullOrEmpty(stake.BackedPartyId) &&
                !string.Equals(stake.BackedPartyId, partyId, StringComparison.Ordinal))
                return SwayRefusal.OtherParty;
        }
        if (p.CovertOperation.Length > 0)
        {
            var operation = CovertOperations.Find(p.CovertOperation);
            var network = IntelNetworks.Strength(c, actor.Id, host.Id);
            if (operation is null || !c.FeatureEnabled("intelligence") || network <= 0f || network < operation.MinimumStrength)
                return SwayRefusal.Network;
            if (actor.CovertQuietUntil.TryGetValue(host.Id, out var quiet) && quiet > c.ElapsedDays) return SwayRefusal.NetworkQuiet;
        }
        return SwayRefusal.None;
    }
}
