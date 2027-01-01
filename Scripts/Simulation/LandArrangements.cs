using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>A lease asked for in play runs this many years unless the asker names another term.</summary>
    public int LeaseDefaultYears { get; set; } = 25;

    /// <summary>The rent a lease asks a year: this share of what the region makes a year, and at least the floor, in billions.</summary>
    public float LeaseRentShare { get; set; } = 0.3f;
    public float LeaseRentFloor { get; set; } = 0.02f;

    /// <summary>What the owner must think of the asker before a computer government lets it have the land.</summary>
    public float LeaseOpinionNeeded { get; set; } = 25f;

    /// <summary>Weeks of unpaid rent after which a lease lapses.</summary>
    public int LeaseUnpaidWeeks { get; set; } = 8;

    /// <summary>Days a tenant has to leave once its lease has ended or been ended - and in which it may decide not to.</summary>
    public int LeaseGraceDays { get; set; } = 90;

    /// <summary>How long an offer of a lease waits on a player's desk.</summary>
    public int LeaseOfferDays { get; set; } = 60;

    /// <summary>
    /// Troops in without a war: the share of a region's people that must be the sender's own for
    /// "protecting compatriots" to be a reason it can give; the owner's stability below which the
    /// state is collapsing and nobody is there to stop it; and the divisions it must have.
    /// </summary>
    public float PresenceKinShare { get; set; } = 0.4f;
    public float PresenceCollapseStability { get; set; } = 0.3f;
    public float PresenceMinimumDivisions { get; set; } = 2f;

    /// <summary>What sending troops in without a war costs the sender in the world's eyes, and in the owner's and its friends' opinion.</summary>
    public float PresenceNotoriety { get; set; } = 12f;

    /// <summary>How long troops must have stood in a region before a vote there can be held, and the share of its people for whom the result is not wholly written in advance.</summary>
    public int PresenceReferendumDays { get; set; } = 30;
    public float PresenceReferendumKinShare { get; set; } = 0.5f;

    /// <summary>
    /// The computer: the monthly chance a government with a reason and an appetite sends troops
    /// in; the owner's strength, with its allies, against the sender's, at which a computer owner
    /// fights for the ground rather than protesting; and its monthly chance of doing so.
    /// </summary>
    public float AiPresenceChance { get; set; } = 0.1f;
    /// <summary>The share of a region's people that must be the sender's own for the computer to call it theirs, when it has no title to it.</summary>
    public float AiPresenceKinMajority { get; set; } = 0.55f;
    /// <summary>The highest war restraint (AiStatecraft.Restraint) at which a computer government sends troops in without a war.</summary>
    public float AiPresenceRestraintMax { get; set; } = 0.65f;
    /// <summary>The owner's strength with its allies, as a share of the sender's, that keeps a computer's troops at home.</summary>
    public float AiPresenceDeterrence { get; set; } = 0.7f;
    public float AiPresenceWarRatio { get; set; } = 0.8f;
    public float AiPresenceWarChance { get; set; } = 0.25f;
    public float AiPresenceReferendumChance { get; set; } = 0.15f;

    /// <summary>The computer's monthly chance, for a great power, of asking a friendly small coastal country for a base.</summary>
    public float AiLeaseRequestChance { get; set; } = 0.01f;

    /// <summary>What a lease between two countries adds to the price either pays, in the computer's reckoning, for a war on the other.</summary>
    public float AiLeaseWarCaution { get; set; } = 0.8f;
}

/// <summary>
/// Ground one state owns and another holds by arrangement rather than by war.
///
/// A lease: the owner keeps the land in law and the tenant runs it for a term at a rent -
/// Baikonur to 2050, Guantanamo since 1903, Hong Kong's New Territories for ninety-nine years,
/// Port Arthur, Sevastopol before 2014. A presence: troops in without a war - Crimea in February
/// 2014, Turkish soldiers in northern Cyprus, Russian ones on the Dniester - which the owner can
/// swallow, protest, or fight.
/// </summary>
public sealed class LandArrangement
{
    public int Id;
    /// <summary>"lease" or "presence".</summary>
    public string Kind = "lease";
    public int OwnerId;
    public int HolderId;
    /// <summary>The regions (state map indices) it covers.</summary>
    public List<int> Regions = new();
    public int StartDay;
    /// <summary>The day a lease ends; -1 for one with no end or for a presence.</summary>
    public int EndDay = -1;
    public float RentPerYear;
    public int UnpaidWeeks;
    /// <summary>What it is for, as a caption id: "spaceport", "naval_base", "military_base"; empty for a presence.</summary>
    public string Purpose = "";
    /// <summary>Why the troops are there: "history", "agreed", "stayed", "compatriots", "lease", "collapse".</summary>
    public string Origin = "agreed";
    /// <summary>The day a tenant whose lease has ended must be gone by; -1 while it has a right to be there.</summary>
    public int LeavingOnDay = -1;
}

/// <summary>A numbered land proposal on the recipient's desk. Existing leases have no entry claim.</summary>
public sealed class LeaseOffer
{
    public int Id, FromId, ToId, Region, Years, CreatedDay, ExpiresDay;
    public float RentPerYear;
    public bool Renewal;
    public int ArrangementId = -1;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string EntryClaim;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string EntryRegionId;
    public string Purpose = "";
    /// <summary>"pending", "accepted", "refused", "expired".</summary>
    public string State = "pending";
}

public sealed partial class Campaign
{
    public readonly List<LandArrangement> LandArrangements = new();
    public int NextLandArrangementId = 1;
    public readonly List<LeaseOffer> LeaseOffers = new();
    public int NextLeaseOfferId = 1;
}

public static partial class LandArrangementSystem
{
    public const string Lease = "lease";
    public const string Presence = "presence";

    /// <summary>This session's tallies, for the bench. Not campaign state.</summary>
    public static int Leased, Entered, Annexed, Fought, Stayed, Withdrew, Republics;
    /// <summary>Why the computer's candidates for troops in without a war were passed over, for the bench.</summary>
    public static readonly Dictionary<string, int> Passed = new();
    private static void Pass(string why) => Passed[why] = Passed.GetValueOrDefault(why) + 1;
    /// <summary>For the bench: each passed-over pair and the owner's strength against the sender's, or the refusal.</summary>
    public static readonly Dictionary<string, string> PassedPairs = new();
    /// <summary>For the bench: every arrangement that ended, how and when.</summary>
    public static readonly List<string> EndedLog = new();

    // ---- reading ------------------------------------------------------------------------

    /// <summary>The arrangement that puts this holder on this region, or null.</summary>
    public static LandArrangement Covering(Campaign c, int regionMapIndex, int holderId = -1)
    {
        foreach (var arrangement in c.LandArrangements)
            if ((holderId < 0 || arrangement.HolderId == holderId) && arrangement.Regions.Contains(regionMapIndex))
                return arrangement;
        return null;
    }

    /// <summary>Whether this holder stands on this province by arrangement, so the end of a war does not send it home.</summary>
    public static bool Covers(Campaign c, int province, int holderId)
    {
        if (c.LandArrangements.Count == 0 || c.ProvinceMap is null || province <= 0 || province > c.ProvinceMap.ProvinceCount) return false;
        return Covering(c, c.ProvinceMap.ProvinceToState[province], holderId) is not null;
    }

    public static IEnumerable<LandArrangement> Of(Campaign c, Nation nation) =>
        c.LandArrangements.Where(a => a.OwnerId == nation.Id || a.HolderId == nation.Id);

    /// <summary>What a region makes in a year, in billions, at its owner's scale.</summary>
    internal static float RegionYearlyValue(Campaign c, ScenarioState region)
    {
        var owner = c.NationByMapIndex(region.NationMapIndex);
        if (owner is null) return 0f;
        var value = region.RegionalOutputValue * 52f * MathF.Max(0f, owner.OutputScale);
        return float.IsFinite(value) ? MathF.Max(0f, value) : 0f;
    }

    /// <summary>The rent a lease of these regions asks a year.</summary>
    public static float FairRent(Campaign c, IEnumerable<ScenarioState> regions) =>
        MathF.Max(c.Defines.LeaseRentFloor, regions.Sum(r => RegionYearlyValue(c, r)) * c.Defines.LeaseRentShare);

    private static ReadOnlySpan<int> Provinces(Campaign c, LandArrangement arrangement)
    {
        var map = c.ProvinceMap;
        var regions = arrangement.Regions;
        if (map is null || regions.Count == 0) return default;

        // Most agreements cover one land region. Its index is already in province order.
        if (regions.Count == 1)
        {
            var row = map.ProvincesOfState(regions[0]);
            var i = 0;
            while (i < row.Length && !map.IsWater(row[i])) i++;
            if (i == row.Length) return row;
        }

        // Preserve the old map scan's ordering and uniqueness, including for annexations.
        var land = new List<int>();
        foreach (var region in regions.Distinct())
            foreach (var province in map.ProvincesOfState(region))
                if (!map.IsWater(province)) land.Add(province);
        land.Sort();
        return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(land);
    }

    internal static bool AtWar(Campaign c, int a, int b) =>
        CampaignDiplomacy.Peek(c, a, b)?.Stance == DiplomaticStance.AtWar ||
        CampaignDiplomacy.AtWar(c, a, b);

    /// <summary>
    /// The arrangements a campaign opens with, laid on the ground the moment the map is attached -
    /// before the first day, so a lease is on the map the moment the player looks at it, not a
    /// day later. No checks and no news: history says they stand.
    /// </summary>
    public static int LayOnGround(Campaign c, ProvinceTopology topology, ushort[] controllers)
    {
        if (c is null || topology is null || controllers is null) return 0;
        if (c.LandArrangements.Count == 0 || !c.FeatureEnabled("land_arrangements")) return 0;
        var holders = OpeningHolders(c);
        var laid = 0;
        var last = Math.Min(topology.ProvinceCount, controllers.Length - 1);
        for (var province = 1; province <= last; province++)
        {
            if (topology.IsWater(province)) continue;
            if (!holders.TryGetValue(topology.ProvinceToState[province], out var holderIndex)) continue;
            controllers[province] = holderIndex;
            laid++;
        }
        return laid;
    }

    private static Dictionary<int, ushort> OpeningHolders(Campaign c)
    {
        var holders = new Dictionary<int, ushort>();
        foreach (var arrangement in c.LandArrangements)
        {
            if (c.NationById(arrangement.HolderId) is not { } holder) continue;
            foreach (var region in arrangement.Regions) holders[region] = (ushort)holder.MapIndex;
        }
        return holders;
    }

    // ---- the daily hold -----------------------------------------------------------------

    /// <summary>
    /// Every day, before the occupations go home: the holder holds what it holds by arrangement,
    /// and an arrangement whose ground has changed hands, whose parties are at war or one of
    /// whom is gone, is over.
    /// </summary>
    public static void Enforce(Campaign c)
    {
        if (c.LandArrangements.Count == 0 || c.ProvinceController is null || c.ProvinceMap is null) return;
        var changed = false;
        // An agreement may be removed here. Visit every other one even after a change.
        for (var index = c.LandArrangements.Count - 1; index >= 0; index--)
            changed |= EnforceArrangement(c, index);
        if (changed) c.MarkMapChanged();
    }

    private static bool EnforceArrangement(Campaign c, int index)
    {
        var arrangement = c.LandArrangements[index];
        var owner = c.NationById(arrangement.OwnerId);
        var holder = c.NationById(arrangement.HolderId);
        if (!RetainGround(c, arrangement, owner, holder))
        {
            End(c, arrangement, "ended");
            return true;
        }
        if (AtWar(c, owner.Id, holder.Id))
        {
            VoidForWar(c, index, arrangement, owner, holder);
            return true;
        }
        if (DepartureDue(c, arrangement))
        {
            ResolveDeparture(c, arrangement, owner, holder);
            // A withdrawal already marked the map. A new presence still needs its ground.
            if (arrangement.Kind == Lease) return false;
        }
        return HoldGround(c, arrangement, owner, holder);
    }

    private static bool RetainGround(Campaign c, LandArrangement arrangement, Nation owner, Nation holder)
    {
        var lost = arrangement.Regions.RemoveAll(region => c.StateByMapIndex(region) is not { } state ||
            owner is null || state.NationMapIndex != owner.MapIndex);
        if (lost != 0) CloseRenewals(c, arrangement.Id);
        if (owner is null || holder is null || arrangement.Regions.Count == 0) return false;
        return c.StatesOf(holder).Length > 0 || holder.Movement is not null;
    }

    private static void VoidForWar(Campaign c, int index, LandArrangement arrangement, Nation owner, Nation holder)
    {
        // A war between them settles it the way wars do. The troops are an army now.
        CloseRenewals(c, arrangement.Id);
        c.LandArrangements.RemoveAt(index);
        EndedLog.Add($"day {c.ElapsedDays}: {arrangement.Kind} {holder.Tag} in {RegionNames(c, arrangement)} ({owner.Tag}) ended by war: " +
            string.Join(" | ", Warfare.OpenWars(c).Where(w => !w.Ended && w.Involves(owner.Id) && w.Involves(holder.Id)).Select(w => w.Name)));
        c.Chronicle.Record(c, arrangement.Kind == Lease ? "lease_voided_by_war" : "presence_became_war",
            holder.Id, owner.Id, place: RegionNames(c, arrangement));
    }

    private static bool DepartureDue(Campaign c, LandArrangement arrangement) =>
        arrangement.Kind == Lease && arrangement.LeavingOnDay >= 0 && c.ElapsedDays >= arrangement.LeavingOnDay;

    private static bool HoldGround(Campaign c, LandArrangement arrangement, Nation owner, Nation holder)
    {
        var changed = false;
        foreach (var province in Provinces(c, arrangement))
        {
            // An agreement between two governments cannot evict a third army.
            if (c.ProvinceMap.ProvinceToNation[province] != owner.MapIndex) continue;
            if (c.ProvinceController[province] != owner.MapIndex) continue;
            changed |= c.SetProvinceController(province, (ushort)holder.MapIndex);
        }
        return changed;
    }

    // ---- the weekly round ---------------------------------------------------------------

    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    private static readonly List<LandArrangement> TickScratch = new();

    /// <summary>The same weekly arrangements pass, yielded between leases and offers.</summary>
    public static IEnumerable<int> TickStages(Campaign c)
    {
        ExpireEntryRequests(c);
        if (c.ElapsedDays % 7 != 5 || !c.FeatureEnabled("land_arrangements")) yield break;
        // A departure can remove a lease while we settle the week's bills.
        TickScratch.Clear();
        TickScratch.AddRange(c.LandArrangements);
        for (var i = 0; i < TickScratch.Count; i++)
        {
            if (i > 0 && (i % 16 == 0 || Campaign.StageOverdue())) yield return 0;
            var arrangement = TickScratch[i];
            if (!WeeklyParties(c, arrangement, out var owner, out var holder)) continue;
            // Last week's expensive item starts a frame of its own.
            if (StageCosts.Heavy("land arrangement", arrangement.Id))
            {
                Campaign.HeavyNext();
                yield return 0;
            }
            var started = StageCosts.Start();
            if (arrangement.Kind == Lease) LeaseWeek(c, arrangement, owner, holder);
            else PresenceWeek(c, arrangement, owner, holder);
            StageCosts.Stop("land arrangement", arrangement.Id, started);
        }
        TickScratch.Clear();
        ExpireOffers(c);
        yield return 0;
        if (c.ElapsedDays % 28 == 5)
            foreach (var _ in AiMonthStages(c))
                yield return 0;
    }

    private static bool WeeklyParties(Campaign c, LandArrangement arrangement, out Nation owner, out Nation holder)
    {
        owner = c.NationById(arrangement.OwnerId);
        holder = c.NationById(arrangement.HolderId);
        if (owner is null || holder is null || AtWar(c, owner.Id, holder.Id)) return false;
        foreach (var region in arrangement.Regions)
            if (c.StateByMapIndex(region)?.NationMapIndex == owner.MapIndex) return true;
        return false;
    }

    private static void ExpireOffers(Campaign c)
    {
        for (var i = 0; i < c.LeaseOffers.Count; i++)
        {
            var offer = c.LeaseOffers[i];
            if (offer is not { EntryClaim: null, State: "pending" }) continue;
            var renewal = offer.Renewal ? Renewable(c, offer) : null;
            if (offer.ExpiresDay > c.ElapsedDays && (!offer.Renewal || renewal is not null)) continue;
            ClosePaper(c, offer, "expired");
            if (renewal is not null) Refuse(c, renewal);
        }
        var cutoff = c.ElapsedDays - 365;
        for (var i = c.LeaseOffers.Count - 1; i >= 0; i--)
        {
            var offer = c.LeaseOffers[i];
            if (offer.State != "pending" && offer.ExpiresDay < cutoff)
                c.LeaseOffers.RemoveAt(i);
        }
    }

    private static void LeaseWeek(Campaign c, LandArrangement lease, Nation owner, Nation holder)
    {
        var rentDue = lease.LeavingOnDay < 0 && lease.RentPerYear > 0f;
        if (rentDue && !CollectRent(c, lease, owner, holder)) return;
        if (lease.EndDay >= 0 && lease.LeavingOnDay < 0 && c.ElapsedDays >= lease.EndDay)
            ReviewTerm(c, lease, owner, holder);
        // The daily pass enforces the same deadline between rent days.
        if (DepartureDue(c, lease)) ResolveDeparture(c, lease, owner, holder);
        else if (lease.LeavingOnDay < 0 && c.HistoricalEra is not null)
            PortCourt.Consider(c, lease, owner, holder);
    }

    // True while the term can still be renewed, including during tolerable arrears.
    private static bool CollectRent(Campaign c, LandArrangement lease, Nation owner, Nation holder)
    {
        var due = lease.RentPerYear / 52f;
        if (holder.Treasury >= due)
        {
            var balance = holder.Treasury;
            holder.Treasury -= due;
            MoneyLedger.Book(holder, MoneyFlow.LandLeases, holder.Treasury - balance);
            balance = owner.Treasury;
            owner.Treasury += due;
            MoneyLedger.Book(owner, MoneyFlow.LandLeases, owner.Treasury - balance);
            lease.UnpaidWeeks = 0;
            return true;
        }
        if (++lease.UnpaidWeeks < Math.Max(1, c.Defines.LeaseUnpaidWeeks)) return true;
        c.Chronicle.Record(c, "lease_unpaid", holder.Id, owner.Id, place: RegionNames(c, lease));
        Refuse(c, lease);
        return false;
    }

    private static void ReviewTerm(Campaign c, LandArrangement lease, Nation owner, Nation holder)
    {
        if (c.IsHumanControlled(owner))
        {
            if (!c.LeaseOffers.Any(o => o is { State: "pending", EntryClaim: null } && o.ArrangementId == lease.Id))
                Offer(c, holder, owner, lease.Regions[0], Math.Max(1, c.Defines.LeaseDefaultYears),
                    lease.RentPerYear, lease.Purpose, lease.Id);
        }
        else if (WouldLease(c, owner, holder, lease.RentPerYear))
        {
            lease.EndDay = c.ElapsedDays + 365 * Math.Max(1, c.Defines.LeaseDefaultYears);
            c.Chronicle.Record(c, "lease_renewed", holder.Id, owner.Id, place: RegionNames(c, lease));
        }
        else Refuse(c, lease);
    }

    private static void PresenceWeek(Campaign c, LandArrangement presence, Nation owner, Nation holder)
    {
        if (DisputedEntry(c, presence, holder))
        {
            Withdraw(c, presence);
            return;
        }
        // The owner's people in the region do not take it quietly, and its government loses face.
        foreach (var region in presence.Regions)
            if (c.States.Find(s => s.MapIndex == region) is { } state)
                state.Radicalism = M.Clamp01(state.Radicalism + 0.002f);
        if (c.ElapsedDays - presence.StartDay < 120) owner.Stability = M.Clamp01(owner.Stability - 0.001f);
    }

    // ---- what the parties can do --------------------------------------------------------

    /// <summary>Why a holder may not ask for a lease of this region, or empty.</summary>
    public static string LeaseRefusal(Campaign c, Nation holder, ScenarioState region)
    {
        if (!c.FeatureEnabled("land_arrangements")) return Loc.Get("Leases are switched off.");
        if (holder is null || region is null) return Loc.Get("Nothing to lease.");
        var owner = c.NationByMapIndex(region.NationMapIndex);
        if (owner is null || owner.Id == holder.Id) return Loc.Get("This is our own ground.");
        if (owner.Movement is not null) return Loc.Get("A movement has no land to let.");
        if (Covering(c, region.MapIndex) is not null) return Loc.Get("Someone already holds this region by arrangement.");
        if (owner.CapitalStateMapIndex == region.MapIndex) return Loc.Get("No government lets its capital.");
        if (AtWar(c, owner.Id, holder.Id)) return Loc.Get("Not while we are at war with them.");
        if (c.LeaseOffers.Any(o => o is { State: "pending", EntryClaim: null } && o.FromId == holder.Id && o.ToId == owner.Id))
            return Loc.Get("They have our offer already.");
        var rent = FairRent(c, new[] { region });
        if (holder.Treasury < rent) return Loc.Format("A year's rent, {0:0.00} bn, is more than we have.", rent);
        return "";
    }

    /// <summary>
    /// Ask for a lease. A computer government answers now; a player finds it on the desk.
    /// Returns whether a lease exists afterwards.
    /// </summary>
    public static bool RequestLease(Campaign c, Nation holder, ScenarioState region, int years, string purpose, out string result)
    {
        result = LeaseRefusal(c, holder, region);
        if (result.Length > 0) return false;
        var owner = c.NationByMapIndex(region.NationMapIndex);
        var rent = FairRent(c, new[] { region });
        years = Math.Clamp(years <= 0 ? c.Defines.LeaseDefaultYears : years, 1, 99);
        purpose = string.IsNullOrWhiteSpace(purpose) ? PurposeFor(c, region) : purpose;
        if (c.IsHumanControlled(owner))
        {
            Offer(c, holder, owner, region.MapIndex, years, rent, purpose, -1);
            result = Loc.Format("The offer is with {0}.", owner.DisplayName);
            return false;
        }
        if (!WouldLease(c, owner, holder, rent))
        {
            result = Loc.Format("{0} will not let the land to us.", owner.DisplayName);
            OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, holder.Id, owner.Id), "refused_our_lease");
            return false;
        }
        Grant(c, owner, holder, new[] { region.MapIndex }, years, rent, purpose, "agreed");
        result = Loc.Format("{0} lets us {1} for {2} years at {3:0.00} bn a year.", owner.DisplayName, region.DisplayName, years, rent);
        return true;
    }

    private static string PurposeFor(Campaign c, ScenarioState region) =>
        region.Buildings.GetValueOrDefault(BuildingKind.Port) > 0 || region.Buildings.GetValueOrDefault(BuildingKind.Shipyard) > 0
            ? "naval_base" : "military_base";

    private static void Offer(Campaign c, Nation from, Nation to, int region, int years, float rent, string purpose, int arrangementId)
    {
        c.LeaseOffers.Add(new LeaseOffer
        {
            Id = c.NextLeaseOfferId++, FromId = from.Id, ToId = to.Id, Region = region, Years = years,
            RentPerYear = rent, Purpose = purpose, Renewal = arrangementId >= 0, ArrangementId = arrangementId,
            CreatedDay = c.ElapsedDays, ExpiresDay = c.ElapsedDays + Math.Max(7, c.Defines.LeaseOfferDays)
        });
        c.MarkStrategicChange();
    }

    /// <summary>A player answers an offer on the desk.</summary>
    public static bool Answer(Campaign c, Nation owner, int offerId, bool accept, out string result)
    {
        result = "";
        var offer = c.LeaseOffers.Find(o => o.Id == offerId && o.ToId == owner.Id &&
            o is { State: "pending", EntryClaim: null });
        if (offer is null || offer.ExpiresDay <= c.ElapsedDays ||
            c.NationById(offer.FromId) is not { } holder || AtWar(c, holder.Id, owner.Id))
        { result = Loc.Get("The offer is no longer open."); return false; }
        if (offer.Renewal)
        {
            var lease = Renewable(c, offer);
            if (lease is null) { result = Loc.Get("The offer is no longer open."); return false; }
            offer.State = accept ? "accepted" : "refused";
            if (accept)
            {
                lease.EndDay = c.ElapsedDays + 365 * Math.Max(1, offer.Years);
                CloseRenewals(c, lease.Id);
                c.Chronicle.Record(c, "lease_renewed", holder.Id, owner.Id, place: RegionNames(c, lease));
            }
            else Refuse(c, lease);
            return true;
        }
        if (!accept)
        {
            offer.State = "refused";
            OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, holder.Id, owner.Id), "refused_our_lease");
            return true;
        }
        var region = c.States.Find(s => s.MapIndex == offer.Region);
        if (region is null || region.NationMapIndex != owner.MapIndex || Covering(c, region.MapIndex) is not null)
        { result = Loc.Get("The region is no longer ours to let."); return false; }
        offer.State = "accepted";
        Grant(c, owner, holder, new[] { region.MapIndex }, offer.Years, offer.RentPerYear, offer.Purpose, "agreed");
        return true;
    }

    /// <summary>Whether a computer owner lets the land: it must think well enough of the tenant, not be its rival, and the rent must be fair.</summary>
    internal static bool WouldLease(Campaign c, Nation owner, Nation holder, float rent)
    {
        var relation = CampaignDiplomacy.Get(c, owner.Id, holder.Id);
        if (relation is null || relation.Stance is DiplomaticStance.Rival or DiplomaticStance.AtWar) return false;
        var opinion = relation.Opinion;
        // A poor owner is readier to rent: the money matters more to it.
        var need = owner.Gdp <= 0f ? 0f : M.Clamp01(rent / MathF.Max(0.01f, owner.Gdp) * 200f) * 15f;
        // II.12: the sphere, or a subject of a kind that opens its land, waives the opinion a lease needs.
        return opinion + need >= c.Defines.LeaseOpinionNeeded || owner.AnswersTo(holder.Id) || ForeignSway.WaivesLeaseOpinion(c, owner, holder);
    }

    internal static LandArrangement Grant(Campaign c, Nation owner, Nation holder, IEnumerable<int> regions, int years, float rent, string purpose, string origin)
    {
        var lease = new LandArrangement
        {
            Id = c.NextLandArrangementId++, Kind = Lease, OwnerId = owner.Id, HolderId = holder.Id,
            StartDay = c.ElapsedDays, EndDay = years <= 0 ? -1 : c.ElapsedDays + 365 * years,
            RentPerYear = rent, Purpose = purpose ?? "", Origin = origin
        };
        lease.Regions.AddRange(regions.Distinct());
        foreach (var ground in lease.Regions) CancelEntry(c, ground);
        c.LandArrangements.Add(lease);
        var relation = CampaignDiplomacy.Get(c, owner.Id, holder.Id);
        OpinionSystem.Remember(c, relation, "leased_land");
        Leased++;
        c.Chronicle.Record(c, "lease_granted", holder.Id, owner.Id, place: RegionNames(c, lease),
            subject: years <= 0 ? Loc.Get("without a term") : Loc.Format("for {0} years", years));
        Enforce(c);
        return lease;
    }

    /// <summary>The owner will not go on: the tenant has LeaseGraceDays to leave - or to decide not to.</summary>
    private static void Refuse(Campaign c, LandArrangement lease)
    {
        if (lease.Kind != Lease || lease.LeavingOnDay >= 0) return;
        CloseRenewals(c, lease.Id);
        lease.LeavingOnDay = c.ElapsedDays + NoticeDays(c);
        c.Chronicle.Record(c, "lease_not_renewed", lease.HolderId, lease.OwnerId, place: RegionNames(c, lease));
        c.MarkStrategicChange();
    }

    private static bool InForce(Campaign c, LandArrangement agreement) =>
        c.LandArrangements.Contains(agreement) && !AtWar(c, agreement.OwnerId, agreement.HolderId);

    /// <summary>The owner ends a lease before its term.</summary>
    public static bool EndLease(Campaign c, Nation owner, LandArrangement lease, out string result)
    {
        result = "";
        if (lease is not { Kind: Lease } || owner?.Id != lease.OwnerId || !InForce(c, lease))
        {
            result = Loc.Get("No lease of ours to end.");
            return false;
        }
        if (lease.LeavingOnDay >= 0) { result = Loc.Get("They are already leaving."); return false; }
        OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, owner.Id, lease.HolderId), "ended_our_lease");
        Refuse(c, lease);
        return true;
    }

    /// <summary>Whether a computer tenant refused its lease stays anyway: a strong one with its people there, an appetite and little to fear.</summary>
    internal static bool WouldStay(Campaign c, Nation holder, Nation owner, LandArrangement lease)
    {
        var defines = c.Defines;
        if (!lease.Regions.Any(id => c.StateByMapIndex(id) is { } state &&
                CanProtect(c, state, ProtectedShare(state, holder, owner)))) return false;
        return OwnerSide(c, owner, holder) < AiStatecraft.StrengthOf(c, holder) * defines.AiPresenceDeterrence &&
               AiStatecraft.Restraint(c, holder) <= defines.AiPresenceRestraintMax;
    }

    /// <summary>A tenant whose lease has ended keeps its troops where they are: the lease becomes a presence.</summary>
    public static bool Stay(Campaign c, LandArrangement lease, out string result)
    {
        result = "";
        if (lease is null || lease.Kind != Lease || lease.LeavingOnDay < 0) { result = Loc.Get("We have every right to be there."); return false; }
        var owner = c.NationById(lease.OwnerId);
        var holder = c.NationById(lease.HolderId);
        if (owner is null || holder is null || !InForce(c, lease)) return false;
        CloseRenewals(c, lease.Id);
        lease.Id = c.NextLandArrangementId++;
        lease.UnpaidWeeks = 0;
        lease.Kind = Presence;
        lease.Origin = "stayed";
        lease.LeavingOnDay = -1;
        lease.EndDay = -1;
        lease.RentPerYear = 0f;
        lease.StartDay = c.ElapsedDays;
        Condemn(c, holder, owner);
        Stayed++;
        c.Chronicle.Record(c, "lease_overstayed", holder.Id, owner.Id, place: RegionNames(c, lease));
        c.MarkStrategicChange();
        return true;
    }

    /// <summary>The holder goes home: a lease or a presence, at the holder's own choice or at the end of its time.</summary>
    public static void Withdraw(Campaign c, LandArrangement arrangement, string kind = "withdrew")
    {
        if (arrangement is null || AtWar(c, arrangement.OwnerId, arrangement.HolderId) ||
            !c.LandArrangements.Remove(arrangement)) return;
        CloseRenewals(c, arrangement.Id);
        ReleaseGround(c, arrangement, c.NationById(arrangement.OwnerId), c.NationById(arrangement.HolderId));
        Withdrew++;
        c.Chronicle.Record(c, arrangement.Kind == Lease && kind == "withdrew" ? "lease_given_up" : kind,
            arrangement.HolderId, arrangement.OwnerId, place: RegionNames(c, arrangement));
        c.MarkMapChanged();
    }

    private static void End(Campaign c, LandArrangement arrangement, string why)
    {
        CloseRenewals(c, arrangement.Id);
        c.LandArrangements.Remove(arrangement);
        EndedLog.Add($"day {c.ElapsedDays}: {arrangement.Kind} {arrangement.HolderId}>{arrangement.OwnerId} ended: {why}");
        DiagnosticLogs.Write("simulation", $"ARRANGEMENT_ENDED id={arrangement.Id} kind={arrangement.Kind} why={why} day={c.ElapsedDays}");
    }

    // ---- troops in without a war ---------------------------------------------------------

    /// <summary>The reason a country may give for sending troops into this region without a war, or empty when it has none.</summary>
    public static string PresenceClaim(Campaign c, Nation holder, ScenarioState region)
    {
        var owner = c.NationByMapIndex(region.NationMapIndex);
        if (owner is null || owner.Id == holder.Id) return "";
        if (ActiveLease(c, holder, region)) return "lease";
        var touches = TerritorialCoherence.TouchesOwnedGround(c, holder, region.MapIndex);
        if (!touches) return "";
        var title = EntryTitle(c, holder, region);
        if (title == TerritorialTitle.Homeland) return "homeland";
        if (title == TerritorialTitle.Claim) return "claim";
        if (CanProtect(c, region, ProtectedShare(region, holder, owner))) return "compatriots";
        if (owner.Stability < c.Defines.PresenceCollapseStability) return "collapse";
        return "";
    }

    /// <summary>Why a country may not send troops in, or empty.</summary>
    public static string PresenceRefusal(Campaign c, Nation holder, ScenarioState region) =>
        EntryRefusal(c, holder, region, replying: false);

    private static string EntryRefusal(Campaign c, Nation holder, ScenarioState region, bool replying)
    {
        if (!c.FeatureEnabled("land_arrangements")) return Loc.Get("Arrangements over land are switched off.");
        if (holder is not { Population: > 0 } || region is null) return Loc.Get("Nowhere to send them.");
        if (c.StatesOf(holder).Length == 0) return Loc.Get("Nowhere to send them.");
        var owner = c.NationByMapIndex(region.NationMapIndex);
        if (owner is not { Population: > 0 } || owner.Id == holder.Id) return Loc.Get("This is our own ground.");
        if (AtWar(c, owner.Id, holder.Id)) return Loc.Get("We are at war with them: this is a matter for the army.");
        if (Covering(c, region.MapIndex) is { } held && (held.Kind == Presence || held.HolderId != holder.Id))
            return Loc.Get("Foreign troops already stand there.");
        if (owner.CapitalStateMapIndex == region.MapIndex) return Loc.Get("A capital is not taken without a war.");
        if (!replying && new EntryTarget(owner.Id, region.MapIndex).Wait(c, holder) is { Length: > 0 } wait) return wait;
        return DeploymentRefusal(c, holder, owner, region);
    }

    private static string DeploymentRefusal(Campaign c, Nation holder, Nation owner, ScenarioState region)
    {
        if (CampaignDiplomacy.Peek(c, holder.Id, owner.Id)?.Stance == DiplomaticStance.Allied) return Loc.Get("Not against an ally.");
        if (owner.AnswersTo(holder.Id) || holder.AnswersTo(owner.Id)) return Loc.Get("Not between an overlord and its subject.");
        var claim = PresenceClaim(c, holder, region);
        if (claim.Length == 0) return Loc.Format("presence.entry_basis", c.Defines.PresenceKinShare);
        return new EntryForce(c, holder, region).Refusal(claim == "lease");
    }

    /// <summary>Returns true only after the owner has agreed and entry has taken place.</summary>
    public static bool SendTroops(Campaign c, Nation holder, ScenarioState region, out string result)
    {
        result = PresenceRefusal(c, holder, region);
        if (result.Length > 0) return false;
        var owner = c.NationByMapIndex(region.NationMapIndex);
        if (c.IsHumanControlled(owner))
        {
            result = RequestEntry(c, holder, owner, region);
            return false;
        }
        if (!WouldPermitEntry(c, holder, owner, region))
        {
            new EntryTarget(owner.Id, region.MapIndex).Delay(c, holder, EntryRetryDays);
            result = Loc.Format("presence.request.denied", owner.DisplayName, region.DisplayName);
            return false;
        }
        EnterRegion(c, holder, owner, region);
        result = Loc.Format("Our troops are in {0}. {1} has not declared war - yet.", region.DisplayName, owner.DisplayName);
        return true;
    }

    private static void EnterRegion(Campaign c, Nation holder, Nation owner, ScenarioState region)
    {
        new EntryTarget(owner.Id, region.MapIndex).Delay(c, holder, 1);
        var claim = PresenceClaim(c, holder, region);
        // A lease of the region becomes the bridgehead: the base's soldiers walk out of the gate.
        var lease = Covering(c, region.MapIndex, holder.Id);
        if (lease is not null)
        {
            // Deploying in one leased region does not also seize the rest of the package.
            CloseRenewals(c, lease.Id);
            lease.Regions.RemoveAll(id => id == region.MapIndex);
            if (lease.Regions.Count == 0) c.LandArrangements.Remove(lease);
        }
        var presence = new LandArrangement
        {
            Id = c.NextLandArrangementId++, Kind = Presence, OwnerId = owner.Id, HolderId = holder.Id,
            StartDay = c.ElapsedDays, Origin = claim
        };
        presence.Regions.Add(region.MapIndex);
        c.LandArrangements.Add(presence);
        // The owner's garrison is shown the road out.
        EvictArmies(c, owner, presence);
        Condemn(c, holder, owner);
        Entered++;
        c.Chronicle.Record(c, "troops_without_war", holder.Id, owner.Id, place: region.DisplayName,
            subject: Loc.Get("presence.claim." + claim));
        Enforce(c);
    }

    /// <summary>What the world thinks of it: notoriety, the owner's grievance, the owner's friends' displeasure.</summary>
    private static void Condemn(Campaign c, Nation holder, Nation owner)
    {
        holder.Notoriety += c.Defines.PresenceNotoriety;
        OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, holder.Id, owner.Id), "troops_on_our_land");
        foreach (var other in c.Nations)
        {
            if (other.Id == holder.Id || other.Id == owner.Id || other.Movement is not null || c.StatesOf(other).Length == 0) continue;
            var tie = CampaignDiplomacy.Get(c, other.Id, owner.Id);
            if (tie is null || (tie.Stance != DiplomaticStance.Allied && tie.Opinion < 50f && !tie.GuaranteedBy(other.Id))) continue;
            // A friend of the owner's, so a witness rather than the victim: as much as it
            // concerns it, which for an ally next door is all of it (OpinionWitnesses).
            OpinionWitnesses.Witness(c, other, holder, owner, "troops_on_friends_land");
        }
    }

    private static void EvictArmies(Campaign c, Nation owner, LandArrangement arrangement)
    {
        var map = c.ProvinceMap;
        if (map is null) return;
        var provinces = Provinces(c, arrangement);
        var inside = new HashSet<int>(provinces.Length);
        foreach (var province in provinces) inside.Add(province);
        foreach (var army in c.Armies)
        {
            if (army.NationId != owner.Id || !inside.Contains(army.ProvinceId)) continue;
            var refuge = NearestOwn(c, owner, army.ProvinceId, inside);
            if (refuge <= 0) continue;
            army.ProvinceId = refuge;
            army.StateMapIndex = map.ProvinceToState[refuge];
            (army.Latitude, army.Longitude) = map.CenterOf(refuge);
            army.Route.Clear();
            army.PlannedRoute.Clear();
            army.MoveProgress = 0;
        }
    }

    private static int NearestOwn(Campaign c, Nation owner, int start, HashSet<int> excluded)
    {
        var map = c.ProvinceMap;
        var seen = new HashSet<int> { start };
        var queue = new Queue<int>();
        queue.Enqueue(start);
        while (queue.Count > 0 && seen.Count < 4000)
        {
            var province = queue.Dequeue();
            foreach (var next in map.Neighbors[province])
            {
                if (next <= 0 || next > map.ProvinceCount || map.IsWater(next) || !seen.Add(next)) continue;
                if (!excluded.Contains(next) && c.ProvinceController[next] == owner.MapIndex) return next;
                queue.Enqueue(next);
            }
        }
        return owner.CapitalProvinceId;
    }

    /// <summary>Whether the region has lost every basis for a unilateral entry.</summary>
    private static bool DisputedEntry(Campaign c, LandArrangement presence, Nation holder)
    {
        // Only a unilateral entry made on these grounds must keep a live basis.
        // Authored presences, armistices and expiring leases have separate rules.
        if (presence.Origin is not ("compatriots" or "homeland" or "claim")) return false;
        foreach (var id in presence.Regions)
            if (c.StateByMapIndex(id) is not { } region || PresenceClaim(c, holder, region).Length == 0)
                return true;
        return false;
    }

    /// <summary>Why the holder may not annex or release the whole agreement.</summary>
    public static string ReferendumRefusal(Campaign c, Nation holder, LandArrangement presence)
    {
        if (presence is not { Kind: Presence } || holder?.Id != presence.HolderId)
            return Loc.Get("Our troops are not there.");
        var days = c.ElapsedDays - presence.StartDay;
        if (days < c.Defines.PresenceReferendumDays)
            return Loc.Format("Too soon: a vote can be held in {0} days.", c.Defines.PresenceReferendumDays - days);
        if (c.NationById(presence.OwnerId) is not { } owner || !InForce(c, presence))
            return Loc.Get("Our troops are not there.");
        if (presence.Regions.Contains(owner.CapitalStateMapIndex))
            return Loc.Get("A capital is not annexed by a vote.");
        if (DisputedEntry(c, presence, holder)) return Loc.Get("presence.entry_lapsed");
        return CheckGround(c, presence, owner, holder);
    }

    // Neither a vote nor a new republic may take a province controlled by a third army.
    private static string CheckGround(Campaign c, LandArrangement presence, Nation owner, Nation holder)
    {
        if (c.ProvinceMap is not { } map || c.ProvinceController is not { } controls)
            return Loc.Get("Our troops are not there.");
        var ground = Provinces(c, presence);
        if (ground.IsEmpty) return Loc.Get("Our troops are not there.");
        foreach (var province in ground)
            if (map.ProvinceToNation[province] != owner.MapIndex || controls[province] != holder.MapIndex)
                return Loc.Get("lease.full_control_required");
        return "";
    }

    /// <summary>
    /// The vote, and the annexation it was held for. Crimea, 16 March 2014: 96.77 % in favour, by
    /// the count of those who held it. The result is written by the troops; how far the world
    /// believes it is written by who lives there.
    /// </summary>
    public static bool HoldReferendum(Campaign c, Nation holder, LandArrangement presence, out string result)
    {
        result = ReferendumRefusal(c, holder, presence);
        if (result.Length > 0) return false;
        var ballot = OccupationBallot.For(c, presence);
        var place = RegionNames(c, presence);
        var provinces = Provinces(c, presence).ToArray();
        c.LandArrangements.Remove(presence);
        result = ballot.Annex(c, provinces, place);
        if (ballot.Support < c.Defines.PresenceReferendumKinShare)
            holder.Notoriety += c.Defines.PresenceNotoriety;
        Annexed++;
        return true;
    }

    /// <summary>
    /// A people's republic: the region declared a state of its own, under the holder's protection -
    /// Abkhazia and South Ossetia in 2008, Donetsk and Luhansk in 2014, Transnistria in 1992. In the
    /// owner's eyes a breakaway (it seceded from it, so the owner keeps its claim and its road back);
    /// in the holder's, a subject that answers to it.
    /// </summary>
    public static bool ProclaimRepublic(Campaign c, Nation holder, LandArrangement presence, out string result)
    {
        result = ReferendumRefusal(c, holder, presence);
        if (result.Length > 0) return false;
        var owner = c.NationById(presence.OwnerId);
        var map = c.ProvinceMap;
        if (owner is null || map is null) return false;
        var regions = presence.Regions.Select(r => c.States.Find(s => s.MapIndex == r)).Where(r => r is not null).ToList();
        if (regions.Count == 0 || c.StatesOf(owner).Length <= regions.Count) { result = Loc.Get("Nothing would be left of the country it leaves."); return false; }
        // Named for the region's own largest people, not for the soldiers' - it is their republic, on paper.
        var culture = regions.SelectMany(r => r.PopulationGroups).GroupBy(g => g.Culture, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Culture: g.Key, Size: g.Sum(each => each.Size))).OrderByDescending(g => g.Size)
            .ThenBy(g => g.Culture, StringComparer.Ordinal).Select(g => g.Culture).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? owner.Tag;
        var people = regions.Sum(r => r.Population);
        var ownerPeople = Math.Max(1L, c.StatesOf(owner).Sum(s => s.Population));
        var born = SecessionEvents.FoundReleased(c, owner, regions.Select(r => new SecessionPiece
        {
            MapIndex = r.MapIndex, Name = r.Name, Population = r.Population, Cause = SecessionCause.Nationality
        }).ToList(), culture, people);
        if (born is null) { result = Loc.Get("No new country can be founded now."); return false; }
        var ids = presence.Regions.ToHashSet();
        var provinces = Enumerable.Range(1, map.ProvinceCount)
            .Where(p => !map.IsWater(p) && ids.Contains(map.ProvinceToState[p]) && map.ProvinceToNation[p] == owner.MapIndex).ToList();
        c.LandArrangements.Remove(presence);
        PoliticsCore.SetRegime(c, born, holder.Government, holder.Ideology, RegimeCause.Secession, holder.Id);
        born.StartGovernment = born.Government;
        born.StartIdeology = born.Ideology;
        born.SecededFromId = owner.Id;
        // Recorded at birth, as every other founding path does, so a save/load does not add it later.
        if (born.RevoltParentId < 0) born.RevoltParentId = owner.Id;
        born.IdentityChangedDay = c.ElapsedDays;
        RegionalResourcePartition.Transfer(owner, born, RegionalResourcePartition.ReleasedShare(people, ownerPeople));
        StatePartition.Annex(c, provinces, born, asConquest: false);
        RegionalResourcePartition.RecountResidents(c, owner, born);
        CampaignDiplomacy.ForgetBorders();
        SecessionResearch.Inherit(c, owner, born, c.StatesOf(born), ownerPeople);
        c.Homelands[born.Id] = c.StatesOf(born).Select(s => s.MapIndex).ToList();
        c.LocateCapitals(preserveExisting: true);
        born.Stability = 0.5f;
        born.WarSupport = 0.6f;
        born.StabilityBias = born.Stability - StabilityCore.Target(c, born);
        SubjectSystem.Subjugate(c, holder, born, "puppet", out _);
        holder.Notoriety += c.Defines.PresenceNotoriety * 0.5f;
        OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, holder.Id, owner.Id), "annexed_by_referendum");
        Republics++;
        c.Chronicle.Record(c, "republic_proclaimed", born.Id, owner.Id, subject: holder.DisplayName,
            place: string.Join(", ", regions.Select(r => r.DisplayName)));
        c.MarkMapChanged();
        result = Loc.Format("{0} is proclaimed under our protection.", born.DisplayName);
        return true;
    }

    /// <summary>
    /// An armistice on the line (a ceasefire): every region a belligerent holds most of on the
    /// other side's ground becomes a presence - held without a war, owned by the other - with no
    /// notoriety, for nobody sent troops in today; they were already there. Returns the regions
    /// frozen, so the peace can leave their provinces where they stand.
    /// </summary>
    public static HashSet<int> FreezeLine(Campaign c, StrategicWar war)
    {
        var frozen = new HashSet<int>();
        foreach (var (region, owner, holder) in ArmisticeLine.Read(c, war))
        {
            var presence = new LandArrangement
            {
                Id = c.NextLandArrangementId++, Kind = Presence, OwnerId = owner, HolderId = holder,
                StartDay = c.ElapsedDays, Origin = "armistice"
            };
            presence.Regions.Add(region);
            c.LandArrangements.Add(presence);
            frozen.Add(region);
        }
        if (frozen.Count > 0)
            c.Chronicle.Record(c, "armistice_line", war.AttackerId, war.DefenderId, subject: frozen.Count.ToString());
        return frozen;
    }

    // ---- history ----------------------------------------------------------------------------

    /// <summary>
    /// A standing arrangement the bookmark opens with (history/diplomacy "arrangements"):
    /// `{"kind": "lease", "owner": "KAZ", "holder": "RUS", "region": "99_x05", "until": 2050,
    /// "rent": 0.115, "purpose": "spaceport"}`.
    /// </summary>
    public static void FromHistory(Campaign c, JsonElement entry, List<string> errors)
    {
        var owner = c.NationByTag(HistoryText(entry, "owner"));
        var holder = c.NationByTag(HistoryText(entry, "holder"));
        var ids = HistoryRegionIds(entry);
        if (owner is null || holder is null || owner.Id == holder.Id)
        {
            errors?.Add($"Unknown or identical countries '{HistoryText(entry, "owner")}' and '{HistoryText(entry, "holder")}' in an arrangement.");
            return;
        }

        var regions = new List<int>();
        foreach (var id in ids)
        {
            var region = c.States.Find(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
            if (region is null) errors?.Add($"No region '{id}' for the arrangement between {owner.Tag} and {holder.Tag}.");
            else regions.Add(region.MapIndex);
        }
        if (regions.Count == 0) return;
        var kind = HistoryText(entry, "kind") is Presence ? Presence : Lease;
        if (!TryHistoryEnd(c, entry, out var endDay))
        {
            errors?.Add("An arrangement's until_date must be a valid calendar date.");
            return;
        }

        var arrangement = new LandArrangement
        {
            Id = c.NextLandArrangementId++, Kind = kind, OwnerId = owner.Id, HolderId = holder.Id,
            StartDay = c.ElapsedDays - 3650, EndDay = endDay,
            RentPerYear = entry.TryGetProperty("rent", out var rent) && rent.TryGetSingle(out var r) ? MathF.Max(0f, r) : 0f,
            Purpose = HistoryText(entry, "purpose"), Origin = "history"
        };
        arrangement.Regions.AddRange(regions);
        c.LandArrangements.Add(arrangement);
    }

    private static string HistoryText(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    // A mod can supply both fields. Keep the single region first and preserve repeated entries.
    private static List<string> HistoryRegionIds(JsonElement entry)
    {
        var ids = new List<string>();
        var first = HistoryText(entry, "region");
        if (first.Length > 0) ids.Add(first);
        if (entry.TryGetProperty("regions", out var many) && many.ValueKind == JsonValueKind.Array)
            foreach (var each in many.EnumerateArray())
                if (each.GetString() is { Length: > 0 } id) ids.Add(id);
        return ids;
    }

    private static bool TryHistoryEnd(Campaign c, JsonElement entry, out int endDay)
    {
        var until = entry.TryGetProperty("until", out var year) && year.TryGetInt32(out var y) ? y : -1;
        var origin = new HistoricalDate(c.Date.Year, c.Date.Month, c.Date.Day).AddDays(-c.ElapsedDays);
        endDay = until <= 0 ? -1 : new HistoricalDate(until, 1, 1).DayNumber - origin.DayNumber;
        var date = HistoryText(entry, "until_date");
        if (date.Length == 0) return true;
        if (!HistoricalDate.TryParse(date, out var end)) return false;
        endDay = end.DayNumber - origin.DayNumber;
        return true;
    }

    /// <summary>The calendar date of a campaign day.</summary>
    internal static string DateOfDay(Campaign c, int day)
    {
        var today = new HistoricalDate(c.Date.Year, c.Date.Month, c.Date.Day);
        var date = today.AddDays((int)Math.Clamp((long)day - c.ElapsedDays, -3650000, 3650000));
        return new GameDate(date.Year, date.Month, date.Day).Display();
    }

    /// <summary>The caption of the regions it covers.</summary>
    public static string RegionNames(Campaign c, LandArrangement arrangement) =>
        string.Join(", ", arrangement.Regions.Distinct().Select(r => c.StateByMapIndex(r)?.DisplayName).Where(n => !string.IsNullOrEmpty(n)));

    /// <summary>One line for the region's tooltip and panel: who holds it and on what terms.</summary>
    public static string Describe(Campaign c, ScenarioState region)
    {
        var arrangement = Covering(c, region.MapIndex);
        if (arrangement is null) return "";
        var holder = c.NationById(arrangement.HolderId)?.DisplayName ?? "?";
        var owner = c.NationById(arrangement.OwnerId)?.DisplayName ?? "?";
        if (arrangement.Kind == Presence)
            return Loc.Format("{0} troops stand here without a war since {1}; the land is {2}'s in law.", holder,
                DateOfDay(c, arrangement.StartDay), owner);
        var scope = AgreementScope(c, arrangement);
        if (scope.Length > 0) scope = "\n" + scope;
        if (arrangement.LeavingOnDay >= 0)
            return Loc.Format("lease.exit_status", holder, owner, DateOfDay(c, arrangement.LeavingOnDay),
                Math.Max(0, arrangement.LeavingOnDay - c.ElapsedDays)) + scope;
        var purpose = Loc.Get("lease.purpose." + (string.IsNullOrEmpty(arrangement.Purpose) ? "military_base" : arrangement.Purpose));
        var term = arrangement.EndDay < 0 ? Loc.Get("without a term") : Loc.Format("until {0}", DateOfDay(c, arrangement.EndDay));
        return Loc.Format("Leased by {0} from {1} ({2}), {3}; rent {4:0.000} bn a year.", holder, owner, purpose, term, arrangement.RentPerYear) + scope;
    }
}

/// <summary>Every land arrangement order, for the player and the computer alike.</summary>
public sealed class LandArrangementCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    /// <summary>"request_lease", "end_lease", "stay", "withdraw", "send_troops", "referendum", "republic", "accept_offer", "refuse_offer".</summary>
    public string Action { get; init; } = "";
    public int RegionMapIndex { get; init; } = -1;
    public int OfferId { get; init; } = -1;
    public int ArrangementId { get; init; } = -1;
    public int ReviewedRegions { get; init; }
    // Only the validated, serialized ReplyToLetterCommand supplies an envelope.
    internal PlayerLetter? EntryLetter { get; init; }
    public int Years { get; init; }
    public bool Done { get; private set; }
    public string Result { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        Done = false;
        Result = "";
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var issuer = campaign.NationById(IssuerId);
        if (issuer is null) return;
        var region = campaign.States.Find(s => s.MapIndex == RegionMapIndex);
        var arrangement = region is null ? null : LandArrangementSystem.Covering(campaign, region.MapIndex);
        if (ReviewedRegions > 0 && arrangement?.Regions.Count != ReviewedRegions)
        {
            Result = Loc.Get("lease.changed");
            return;
        }
        if (!LandArrangementSystem.MatchesOrder(campaign, arrangement, region, this))
        {
            Result = Action == "end_lease" ? Loc.Get("No lease of ours to end.") : Loc.Get("Our troops are not there.");
            return;
        }
        Execute(campaign, issuer, region, arrangement);
    }

    private void Execute(Campaign campaign, Nation issuer, ScenarioState region, LandArrangement arrangement)
    {
        var result = "";
        Done = Action switch
        {
            "request_lease" => LandArrangementSystem.RequestLease(campaign, issuer, region, Years, "", out result),
            "end_lease" => LandArrangementSystem.EndLease(campaign, issuer, arrangement, out result),
            "stay" or "withdraw" => DecideDeparture(campaign, issuer, arrangement, out result),
            "send_troops" => LandArrangementSystem.SendTroops(campaign, issuer, region, out result),
            "permit_entry" or "deny_entry" => LandArrangementSystem.ReplyToEntry(campaign, issuer, this, out result),
            "referendum" => LandArrangementSystem.HoldReferendum(campaign, issuer, arrangement, out result),
            "republic" => LandArrangementSystem.ProclaimRepublic(campaign, issuer, arrangement, out result),
            "held_referendum" => HeldRegions.HoldReferendum(campaign, issuer, region, out result),
            "accept_offer" or "refuse_offer" => LandArrangementSystem.Answer(campaign, issuer, OfferId, Action == "accept_offer", out result),
            _ => false
        };
        Result = result;
        if (Done) campaign.MarkStrategicChange();
    }

    private bool DecideDeparture(Campaign c, Nation issuer, LandArrangement arrangement, out string result)
    {
        if (Action == "stay")
        {
            if (arrangement is { LeavingOnDay: >= 0 } && c.ElapsedDays >= arrangement.LeavingOnDay)
            {
                result = Loc.Get("lease.changed");
                return false;
            }
            var stayed = arrangement?.HolderId == issuer.Id && LandArrangementSystem.Stay(c, arrangement, out _);
            result = stayed ? "" : Loc.Get("We have every right to be there.");
            return stayed;
        }
        if (arrangement?.HolderId != issuer.Id)
        {
            result = Loc.Get("Our troops are not there.");
            return false;
        }
        LandArrangementSystem.Withdraw(c, arrangement);
        result = "";
        return true;
    }
}
