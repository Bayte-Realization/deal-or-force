using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>What a crackdown costs, how long until the next against the same movement, and what it leaves of the following in the country's regions.</summary>
    public float MovementCrackdownCost { get; set; } = 0.02f;
    public int MovementCrackdownDays { get; set; } = 90;
    public float MovementCrackdownSupportKept { get; set; } = 0.6f;
    /// <summary>What a crackdown costs the country doing it in stability.</summary>
    public float MovementCrackdownStability { get; set; } = 0.01f;

    /// <summary>
    /// The enemy of my enemy (item 98). A country the game runs that counts somebody a rival -
    /// its opinion of them at or below this - may back a movement that claims that rival's
    /// ground: fund it, at this chance on each of its monthly looks, or recognise it at the
    /// other. At most this many movements on its payroll at once, and only with this many
    /// years of the subsidy in the treasury. 0 for either chance turns that half off.
    /// </summary>
    public float AiIncitementRivalOpinion { get; set; } = -40f;
    public float AiIncitementFundChance { get; set; } = 0.06f;
    public float AiIncitementRecogniseChance { get; set; } = 0.02f;
    public int AiIncitementMaxFunded { get; set; } = 2;
    public float AiIncitementTreasuryYears { get; set; } = 4f;
}

/// <summary>One thing a country does about a movement, from its player or its AI (<see cref="MovementDealings"/>).</summary>
public sealed class MovementDealingCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int MovementId { get; init; }
    public string Action { get; init; } = "";

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var country = campaign.NationById(IssuerId);
        var movement = campaign.NationById(MovementId);
        if (country is null || movement?.Movement is null) return;
        if (MovementDealings.Refusal(campaign, country, movement, Action).Length > 0) return;
        MovementDealings.Do(campaign, country, movement, Action);
    }
}

/// <summary>
/// What the rest of the world does about a movement: recognise it or stop, fund it or stop,
/// list it as a terrorist organisation or take it off the list, crack down on its following in
/// the country's own regions, throw its headquarters out, or offer it a home. The movement's
/// own actions are <see cref="MovementActions"/>; these are the country's side of the same
/// relationship, and every country's AI uses them as well as the player.
/// </summary>
public static class MovementDealings
{
    public sealed record Kind(string Id, string Name, string Help, string Icon);

    public static readonly IReadOnlyList<Kind> Kinds = new Kind[]
    {
        new("authorise_restoration", "Authorise a return", "Permit this exiled government to recover one homeland region you hold. This can transfer an entire region. Friendship alone grants no permission; it expires after one year or one return.", "treaty"),
        new("revoke_restoration", "Revoke return permission", "Withdraw permission for a future return. Existing borders are not reversed.", "treaty"),
        new("authorise_referendum", "Authorise referendum", "Permit peaceful votes in this movement's claimed regions for one year. Independence still requires a majority of residents and public standing.", "movement_legitimacy"),
        new("revoke_referendum", "Revoke referendum consent", "Withdraw permission for future votes; already agreed borders are not reversed.", "movement_legitimacy"),
        new("recognise", "Recognise", "Recognise it as the rightful voice of its people. Its standing rises; the country whose ground it claims will not forgive it.", "movement_legitimacy"),
        new("withdraw_recognition", "Withdraw recognition", "Stop recognising it. It will remember.", "movement_legitimacy"),
        new("sponsor", "Fund it", "Pay it every week out of the treasury. It thinks the world of whoever pays.", "movement_fundraise"),
        new("stop_sponsoring", "Stop funding it", "No more money from the treasury.", "movement_fundraise"),
        new("designate", "List as terrorist", "List it as a terrorist organisation: recognition and money from here are over, its donations shrink everywhere and it will hate the country for it.", "war"),
        new("lift_designation", "Take off the list", "Stop listing it as a terrorist organisation.", "treaty"),
        new("crack_down", "Crack down", "Police, arrests and raids against its following in the country's own regions - and its headquarters, if it is here. It costs stability and it is never forgotten.", "unrest"),
        new("expel", "Expel the headquarters", "Throw its headquarters out of the country.", "movement_move"),
        new("offer_asylum", "Offer a home", "Offer its headquarters a place in the country: a movement run by the game comes at once, and a player's may move here whatever anyone else thinks of it.", "movement_headquarters"),
    };

    public static Kind Of(string id) => Kinds.FirstOrDefault(kind => kind.Id == id);

    /// <summary>The actions that make sense for this country and this movement now - one of each pair.</summary>
    public static IEnumerable<Kind> For(Campaign campaign, Nation country, Nation movement)
    {
        var state = movement?.Movement;
        if (state is null || country is null || country.Movement is not null) yield break;
        yield return Of(state.RecognisedBy.Contains(country.Id) ? "withdraw_recognition" : "recognise");
        yield return Of(state.SponsoredBy.ContainsKey(country.Id) ? "stop_sponsoring" : "sponsor");
        if (!EstateCouncil.BeforeMassPolitics(campaign))
            yield return Of(state.DesignatedBy.Contains(country.Id) ? "lift_designation" : "designate");
        yield return Of("crack_down");
        if (CivilIndependence.HasClaim(campaign, movement, country))
            yield return Of(state.ReadyOnDay.GetValueOrDefault(CivilIndependence.ConsentKey(country.Id), -1) >= campaign.ElapsedDays
                ? "revoke_referendum" : "authorise_referendum");
        if (Restoration.HoldsHomeland(campaign, movement, country))
            yield return Of(Restoration.Consents(campaign, movement, country) ? "revoke_restoration" : "authorise_restoration");
        if (state.Landless) yield return Of(Movements.HostOf(campaign, movement) == country ? "expel" : "offer_asylum");
    }

    public static float Cost(Campaign campaign, string action) => action == "crack_down" ? campaign.Defines.MovementCrackdownCost : 0f;

    /// <summary>What one thinks of the other without making a relation that is not there yet.</summary>
    private static float Opinion(Campaign campaign, int a, int b)
    {
        if (a == b || a < 0 || b < 0) return 0f;
        var key = ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
        return campaign.Relations.TryGetValue(key, out var relation) ? relation.Opinion : 0f;
    }

    /// <summary>Whether this country holds any region where the movement has a following worth the name.</summary>
    private static bool HasFollowingIn(Campaign campaign, Nation country, MovementState state)
    {
        if (state.Support.Count == 0 && state.Infiltrated.Count == 0) return false;
        var states = campaign.StatesOf(country);
        for (var i = 0; i < states.Length; i++)
        {
            var mapIndex = states[i].MapIndex;
            if (state.Support.GetValueOrDefault(mapIndex) >= 0.05f || state.Infiltrated.ContainsKey(mapIndex))
                return true;
        }
        return false;
    }

    private static List<ScenarioState> FollowingIn(Campaign campaign, Nation country, MovementState state)
    {
        var list = _followingInScratch ??= new List<ScenarioState>();
        list.Clear();
        if (state.Support.Count == 0 && state.Infiltrated.Count == 0) return list;
        var states = campaign.StatesOf(country);
        for (var i = 0; i < states.Length; i++)
        {
            var region = states[i];
            var mapIndex = region.MapIndex;
            if (state.Support.GetValueOrDefault(mapIndex) >= 0.05f || state.Infiltrated.ContainsKey(mapIndex))
                list.Add(region);
        }
        return list;
    }

    [ThreadStatic] private static List<ScenarioState> _followingInScratch;

    /// <summary>Whether this country holds ground the movement claims, or is allied to one that does.</summary>
    public static bool HoldsItsClaim(Campaign campaign, Nation country, Nation movement)
    {
        var holders = HomelandHolders(campaign, movement);
        for (var i = 0; i < holders.Length; i++)
        {
            var holder = holders[i];
            if (holder < 0) continue;
            if (holder == country.Id || CampaignDiplomacy.Peek(campaign, country.Id, holder)?.Stance == DiplomaticStance.Allied) return true;
        }
        return false;
    }

    /// <summary>
    /// A country this one counts a rival - or is fighting - that holds ground the movement
    /// claims, if there is one: the reason a government with no love for a movement may pay
    /// it all the same. Never the country itself or one of its allies.
    /// </summary>
    public static Nation RivalHolding(Campaign campaign, Nation country, Nation movement)
    {
        if (country is null || movement is null) return null;
        var holders = HomelandHolders(campaign, movement);
        Nation found = null;
        for (var i = 0; i < holders.Length; i++)
        {
            var holderId = holders[i];
            if (holderId < 0) continue;
            // Somebody that close is not a rival to be weakened but a side to be on.
            if (holderId == country.Id || CampaignDiplomacy.Peek(campaign, country.Id, holderId)?.Stance == DiplomaticStance.Allied)
                return null;
            if (found is not null) continue;
            if (Opinion(campaign, country.Id, holderId) <= campaign.Defines.AiIncitementRivalOpinion ||
                CampaignDiplomacy.AtWar(campaign, country.Id, holderId))
                found = campaign.NationById(holderId);
        }
        return found;
    }

    sealed class HolderMemory
    {
        public int Revision = int.MinValue;
        public readonly Dictionary<int, int[]> ByMovement = new();
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, HolderMemory> HolderMemories = new();

    [ThreadStatic] private static HashSet<int> _uniqueHoldersScratch;
    [ThreadStatic] private static List<int> _uniqueHoldersListScratch;

    /// <summary>
    /// Who holds each homeland piece, deduplicated in first-seen order.
    /// </summary>
    static int[] HomelandHolders(Campaign campaign, Nation movement)
    {
        if (campaign is null || movement is null) return Array.Empty<int>();
        var memory = HolderMemories.GetValue(campaign, static _ => new HolderMemory());
        if (memory.Revision != campaign.OwnershipRevision)
        {
            memory.Revision = campaign.OwnershipRevision;
            memory.ByMovement.Clear();
        }
        if (memory.ByMovement.TryGetValue(movement.Id, out var cached)) return cached;
        var homeland = Movements.DefinitionOf(movement)?.Homeland;
        var count = homeland?.Count ?? 0;
        if (count == 0)
        {
            memory.ByMovement[movement.Id] = Array.Empty<int>();
            return Array.Empty<int>();
        }
        var seen = _uniqueHoldersScratch ??= new HashSet<int>();
        var list = _uniqueHoldersListScratch ??= new List<int>();
        seen.Clear();
        list.Clear();
        for (var i = 0; i < count; i++)
        {
            var region = Movements.StateById(campaign, homeland[i]);
            var holder = region is null ? null : campaign.NationByMapIndex(region.NationMapIndex);
            var id = holder is null || holder.Id == movement.Id ? -1 : holder.Id;
            if (id >= 0 && seen.Add(id)) list.Add(id);
        }
        seen.Clear();
        var ids = list.Count == 0 ? Array.Empty<int>() : list.ToArray();
        list.Clear();
        memory.ByMovement[movement.Id] = ids;
        return ids;
    }

    /// <summary>How many movements this country pays.</summary>
    private static int Funded(Campaign campaign, Nation country)
    {
        var count = 0;
        foreach (var nation in campaign.Nations)
            if (nation.Movement is { Dissolved: false } state && state.SponsoredBy.ContainsKey(country.Id)) count++;
        return count;
    }

    /// <summary>Why this cannot be done now; empty when it can.</summary>
    public static string Refusal(Campaign campaign, Nation country, Nation movement, string action)
    {
        var state = movement?.Movement;
        if (EstateCouncil.BeforeMassPolitics(campaign) && action is ("designate" or "lift_designation"))
            return Loc.Get("That is not something a country does to a movement.");
        if (state is null || Of(action) is null) return Loc.Get("That is not something a country does to a movement.");
        if (country is null || country.Movement is not null || campaign.StatesOf(country).Length == 0)
            return Loc.Get("Only a country with ground of its own can do this.");
        if (state.Dissolved) return Loc.Get("The movement is no more.");
        if (country.Id == movement.Id) return Loc.Get("Not to itself.");
        var at = campaign.ElapsedDays;
        switch (action)
        {
            case "authorise_restoration":
            case "revoke_restoration":
                return Restoration.HoldsHomeland(campaign, movement, country) && !country.IsSubject &&
                    !CampaignDiplomacy.AtWar(campaign, country.Id, movement.Id) && !state.DesignatedBy.Contains(country.Id)
                    ? "" : Loc.Get("There is no peaceful homeland claim to negotiate.");
            case "authorise_referendum":
            case "revoke_referendum":
                return CivilIndependence.HasClaim(campaign, movement, country) && !country.IsSubject &&
                    !CampaignDiplomacy.AtWar(campaign, country.Id, movement.Id) ? "" : Loc.Get("There is no peaceful homeland claim to negotiate.");
            case "recognise":
                if (state.RecognisedBy.Contains(country.Id)) return Loc.Get("Already recognised.");
                if (state.DesignatedBy.Contains(country.Id)) return Loc.Get("Take it off the terrorist list first.");
                if (HoldsItsClaim(campaign, country, movement)) return Loc.Get("It claims this country's ground, or an ally's.");
                return "";
            case "withdraw_recognition":
                return state.RecognisedBy.Contains(country.Id) ? "" : Loc.Get("It is not recognised here.");
            case "sponsor":
                if (state.SponsoredBy.ContainsKey(country.Id)) return Loc.Get("Already funded.");
                if (state.DesignatedBy.Contains(country.Id)) return Loc.Get("Take it off the terrorist list first.");
                if (CampaignDiplomacy.AtWar(campaign, country.Id, movement.Id)) return Loc.Get("Not while at war with it.");
                if (country.Treasury < campaign.Defines.MovementSponsorPerYear) return Loc.Get("The treasury cannot afford it.");
                return "";
            case "stop_sponsoring":
                return state.SponsoredBy.ContainsKey(country.Id) ? "" : Loc.Get("It is not funded from here.");
            case "designate":
                return state.DesignatedBy.Contains(country.Id) ? Loc.Get("Already listed.") : "";
            case "lift_designation":
                return state.DesignatedBy.Contains(country.Id) ? "" : Loc.Get("It is not listed here.");
            case "crack_down":
            {
                var ready = state.ReadyOnDay.GetValueOrDefault($"crackdown:{country.Id}", 0);
                if (at < ready) return Loc.Format("Not again for {0} days.", ready - at);
                if (country.Treasury < Cost(campaign, action)) return Loc.Get("The treasury cannot afford it.");
                var hostsIt = state.Landless && Movements.HostOf(campaign, movement) == country;
                if (!hostsIt && !HasFollowingIn(campaign, country, state)) return Loc.Get("It has no following here to crack down on.");
                return "";
            }
            case "expel":
                if (!state.Landless || Movements.HostOf(campaign, movement) != country) return Loc.Get("Its headquarters is not here.");
                return "";
            case "offer_asylum":
                if (!state.Landless) return Loc.Get("It has a country of its own.");
                if (Movements.HostOf(campaign, movement) == country) return Loc.Get("Its headquarters is already here.");
                if (state.InvitedBy.Contains(country.Id)) return Loc.Get("The offer stands.");
                if (state.DesignatedBy.Contains(country.Id)) return Loc.Get("Take it off the terrorist list first.");
                if (CampaignDiplomacy.AtWar(campaign, country.Id, movement.Id)) return Loc.Get("Not while at war with it.");
                return "";
        }
        return "";
    }

    /// <summary>Do it. The command has already asked Refusal.</summary>
    internal static void Do(Campaign campaign, Nation country, Nation movement, string action)
    {
        var state = movement.Movement;
        var defines = campaign.Defines;
        var towards = CampaignDiplomacy.Get(campaign, movement.Id, country.Id);
        void Resent(string reason)
        {
            // The country whose ground it claims takes a side being taken as taking a side.
            foreach (var id in Movements.DefinitionOf(movement)?.Homeland ?? new List<string>())
            {
                var region = Movements.StateById(campaign, id);
                var holder = region is null ? null : campaign.NationByMapIndex(region.NationMapIndex);
                if (holder is null || holder.Id == movement.Id || holder.Id == country.Id) continue;
                OpinionSystem.Remember(campaign, CampaignDiplomacy.Get(campaign, holder.Id, country.Id), reason);
            }
        }
        { var ledgerBefore = country.Treasury; country.Treasury -= Cost(campaign, action); MoneyLedger.Book(country, MoneyFlow.Movements, country.Treasury - ledgerBefore); }

        switch (action)
        {
            case "authorise_restoration":
                state.ReadyOnDay[Restoration.ConsentKey(country.Id)] = campaign.ElapsedDays + 365;
                state.LastReport = Loc.Format("{0} authorises one return to a homeland region it holds.", country.DisplayName);
                break;
            case "revoke_restoration":
                state.ReadyOnDay.Remove(Restoration.ConsentKey(country.Id));
                state.LastReport = Loc.Format("{0} withdraws permission for a future return.", country.DisplayName);
                break;
            case "authorise_referendum":
                state.ReadyOnDay[CivilIndependence.ConsentKey(country.Id)] = campaign.ElapsedDays +
                    Math.Max(1, defines.CivilReferendumConsentDays);
                state.LastReport = Loc.Format("{0} authorises negotiated independence votes for one year.", country.DisplayName);
                break;
            case "revoke_referendum":
                state.ReadyOnDay.Remove(CivilIndependence.ConsentKey(country.Id));
                state.LastReport = Loc.Format("{0} withdraws permission for future independence votes.", country.DisplayName);
                break;
            case "recognise":
                state.RecognisedBy.Add(country.Id);
                state.Legitimacy = M.Clamp01(state.Legitimacy + 0.015f);
                OpinionSystem.Remember(campaign, towards, "recognised_us");
                Resent("recognised_our_rebels");
                state.LastReport = Loc.Format("{0} recognises it.", country.DisplayName);
                break;
            case "withdraw_recognition":
                state.RecognisedBy.Remove(country.Id);
                OpinionSystem.Remember(campaign, towards, "withdrew_recognition");
                state.LastReport = Loc.Format("{0} no longer recognises it.", country.DisplayName);
                break;
            case "sponsor":
                state.SponsoredBy[country.Id] = defines.MovementSponsorPerYear;
                OpinionSystem.Remember(campaign, towards, "funds_us");
                Resent("funds_our_rebels");
                state.LastReport = Loc.Format("{0} has begun to fund it.", country.DisplayName);
                break;
            case "stop_sponsoring":
                state.SponsoredBy.Remove(country.Id);
                state.LastReport = Loc.Format("{0} has stopped funding it.", country.DisplayName);
                break;
            case "designate":
                state.DesignatedBy.Add(country.Id);
                state.RecognisedBy.Remove(country.Id);
                state.SponsoredBy.Remove(country.Id);
                state.InvitedBy.Remove(country.Id);
                state.Legitimacy = M.Clamp01(state.Legitimacy - 0.02f);
                OpinionSystem.Remember(campaign, towards, "listed_us_as_terrorists");
                campaign.Chronicle.Record(campaign, "movement_designated", country.Id, movement.Id);
                state.LastReport = Loc.Format("{0} lists it as a terrorist organisation.", country.DisplayName);
                // Listing a movement whose headquarters is here is throwing it out.
                if (state.Landless && Movements.HostOf(campaign, movement) == country) MovementRules.Expel(campaign, movement);
                break;
            case "lift_designation":
                state.DesignatedBy.Remove(country.Id);
                state.LastReport = Loc.Format("{0} no longer lists it as a terrorist organisation.", country.DisplayName);
                break;
            case "crack_down":
            {
                state.ReadyOnDay[$"crackdown:{country.Id}"] = campaign.ElapsedDays + defines.MovementCrackdownDays;
                var regions = FollowingIn(campaign, country, state).ToList();
                foreach (var region in regions)
                {
                    state.Support[region.MapIndex] = state.Support.GetValueOrDefault(region.MapIndex) * defines.MovementCrackdownSupportKept;
                    if (state.Infiltrated.TryGetValue(region.MapIndex, out var hidden)) state.Infiltrated[region.MapIndex] = hidden * 0.3f;
                    region.Radicalism = M.Clamp01(region.Radicalism + 0.01f);
                }
                var hostsIt = state.Landless && Movements.HostOf(campaign, movement) == country;
                state.Cadres *= hostsIt ? 0.75f : 0.93f;
                if (hostsIt) state.Heat = M.Clamp01(state.Heat + 0.3f);
                country.Stability = M.Clamp(country.Stability - defines.MovementCrackdownStability, EstateCouncil.Floor(campaign), 0.98f);
                OpinionSystem.Remember(campaign, towards, "cracked_down_on_us");
                MovementMethods.RememberCrackdown(campaign, state);
                campaign.Chronicle.Record(campaign, "movement_crackdown", country.Id, movement.Id);
                state.LastReport = Loc.Format("{0} has cracked down on it in {1} region(s).", country.DisplayName, regions.Count + (hostsIt ? 1 : 0));
                break;
            }
            case "expel":
                MovementRules.Expel(campaign, movement);
                break;
            case "offer_asylum":
            {
                state.InvitedBy.Add(country.Id);
                OpinionSystem.Remember(campaign, towards, "offered_us_a_home");
                state.LastReport = Loc.Format("{0} offers its headquarters a home.", country.DisplayName);
                // A movement the game runs answers at once; a player's decides for itself.
                if (!movement.IsHuman)
                {
                    var seat = MovementFall.SeatRegion(campaign, country, movement);
                    if (seat is not null && state.MovingToStateMapIndex < 0)
                    {
                        state.MovingToStateMapIndex = seat.MapIndex;
                        state.ArrivesOnDay = campaign.ElapsedDays + Math.Max(1, defines.MovementRelocationDays / 3);
                        state.HomelessWeeks = 0;
                    }
                }
                break;
            }
        }
        campaign.MovementRevision++;
    }

    // ------------------------------------------------------------------ the AI --------

    /// <summary>
    /// What every country the game runs does about the movements, once a week: few things, and
    /// the obvious ones. The country a movement rose against lists it and cracks down; its
    /// friends recognise it; anybody gives a home to one that has nowhere to go and that it
    /// thinks well of; and a country with a rival backs the movements that claim the rival's
    /// ground - funds them, or recognises them - whatever it thinks of them otherwise, which is
    /// how most of the last century's insurgencies were paid for.
    /// </summary>
    // The list of living movements changes only when an uprising founds one, so it is kept
    // for the day: a newborn movement joins its countries' deliberations tomorrow.
    internal static void Ai(Campaign campaign)
    {
        foreach (var _ in AiStages(campaign)) { }
    }

    private static float SumFollowingSupport(Campaign campaign, Nation country, MovementState state)
    {
        if (state.Support.Count == 0 && state.Infiltrated.Count == 0) return 0f;
        var states = campaign.StatesOf(country);
        var total = 0f;
        for (var i = 0; i < states.Length; i++)
        {
            var mapIndex = states[i].MapIndex;
            var support = state.Support.GetValueOrDefault(mapIndex);
            if (support >= 0.05f || state.Infiltrated.ContainsKey(mapIndex))
                total += support;
        }
        return total;
    }

    private static bool TryDealingAction(Campaign campaign, Nation country, Nation movement, string action, ref bool acted)
    {
        if (Refusal(campaign, country, movement, action).Length > 0) return false;
        new MovementDealingCommand { IssuerId = country.Id, MovementId = movement.Id, Action = action }.Apply(campaign);
        acted = true;
        return true;
    }

    [ThreadStatic] private static Dictionary<int, sbyte> _holderStatusScratch;
    [ThreadStatic] private static List<Nation> _dealMovementsScratch;
    [ThreadStatic] private static int[] _fundedCountsScratch;
    [ThreadStatic] private static HashSet<long> _warPairSetScratch;

    private static void RebuildWarPairs(Campaign campaign, HashSet<long> set)
    {
        set.Clear();
        var wars = Warfare.LiveWars(campaign);
        for (var wi = 0; wi < wars.Count; wi++)
        {
            var war = wars[wi];
            if (war.Ended) continue;
            AddSidePairs(set, war.AttackerId, war.AttackerAllies, war.DefenderId, war.DefenderAllies);
        }
    }

    private static void AddSidePairs(HashSet<long> set, int aLeader, HashSet<int> aAllies, int dLeader, HashSet<int> dAllies)
    {
        AddOpposePair(set, aLeader, dLeader);
        foreach (var da in dAllies) AddOpposePair(set, aLeader, da);
        foreach (var aa in aAllies)
        {
            AddOpposePair(set, aa, dLeader);
            foreach (var da in dAllies) AddOpposePair(set, aa, da);
        }
    }

    private static void AddOpposePair(HashSet<long> set, int a, int b)
    {
        if (a == b || a < 0 || b < 0) return;
        var low = a < b ? a : b;
        var high = a < b ? b : a;
        set.Add(((long)low << 32) | (uint)high);
    }

    private static bool IsAtWarCached(Campaign campaign, int a, int b, HashSet<long> warPairs)
    {
        if (warPairs is null) return CampaignDiplomacy.AtWar(campaign, a, b);
        if (warPairs.Count == 0 || a == b || a < 0 || b < 0) return false;
        var low = a < b ? a : b;
        var high = a < b ? b : a;
        return warPairs.Contains(((long)low << 32) | (uint)high);
    }

    private static sbyte GetHolderStatus(Campaign campaign, Nation country, int holderId, Dictionary<int, sbyte> cache,
        HashSet<long> warPairs)
    {
        if (cache.TryGetValue(holderId, out var cached)) return cached;
        sbyte status;
        if (holderId == country.Id || CampaignDiplomacy.Peek(campaign, country.Id, holderId)?.Stance == DiplomaticStance.Allied)
            status = 1;
        else if (Opinion(campaign, country.Id, holderId) <= campaign.Defines.AiIncitementRivalOpinion ||
                 IsAtWarCached(campaign, country.Id, holderId, warPairs))
            status = 2;
        else
            status = 0;
        cache[holderId] = status;
        return status;
    }

    private static bool CheckHoldsClaimFast(Campaign campaign, Nation country, Nation movement,
        Dictionary<int, sbyte> holderCache, HashSet<long> warPairs, ref bool known, ref bool cached, out Nation firstRival)
    {
        firstRival = null;
        if (!known)
        {
            var holders = HomelandHolders(campaign, movement);
            cached = false;
            var rivalId = -1;
            for (var i = 0; i < holders.Length; i++)
            {
                var status = GetHolderStatus(campaign, country, holders[i], holderCache, warPairs);
                if (status == 1) { cached = true; rivalId = -1; break; }
                if (status == 2 && rivalId < 0) rivalId = holders[i];
            }
            if (!cached && rivalId >= 0) firstRival = campaign.NationById(rivalId);
            known = true;
        }
        return cached;
    }

    internal static IEnumerable<int> AiStages(Campaign campaign)
    {
        var movements = _dealMovementsScratch ??= new List<Nation>(64);
        movements.Clear();
        var maxCountryId = campaign.Nations.Count;
        for (var i = 0; i < campaign.Nations.Count; i++)
        {
            var candidate = campaign.Nations[i];
            if (candidate.Id >= maxCountryId) maxCountryId = candidate.Id + 1;
            if (candidate.Movement is { Dissolved: false }) movements.Add(candidate);
        }
        if (movements.Count == 0) yield break;
        if (_fundedCountsScratch is null || _fundedCountsScratch.Length < maxCountryId)
            _fundedCountsScratch = new int[Math.Max(maxCountryId, 256)];
        else
            Array.Clear(_fundedCountsScratch, 0, maxCountryId);
        var fundedCounts = _fundedCountsScratch;
        for (var mi = 0; mi < movements.Count; mi++)
        {
            var sponsoredBy = movements[mi].Movement.SponsoredBy;
            if (sponsoredBy.Count == 0) continue;
            foreach (var sponsorId in sponsoredBy.Keys)
                if ((uint)sponsorId < (uint)maxCountryId) fundedCounts[sponsorId]++;
        }
        var warPairs = _warPairSetScratch ??= new HashSet<long>(64, PairKeyComparer.Instance);
        var warPairRev = campaign.WarRevision;
        RebuildWarPairs(campaign, warPairs);
        // Each country once every four weeks - no country's policy towards a movement is a
        // weekly matter - and on a day of its own, so a twenty-eighth of the world each day
        // rather than a quarter of it on one day in seven.
        var cycle = 4 * Math.Max(1, campaign.Defines.EconomyTickDays);
        var holderCache = _holderStatusScratch ??= new Dictionary<int, sbyte>();
        for (var ci = 0; ci < campaign.Nations.Count; ci++)
        {
            var country = campaign.Nations[ci];
            if (!MovementRules.OnItsDay(campaign, country.Id, cycle)) continue;
            if (!Delegation.ComputerRuns(country, Delegation.Cabinet) || country.Movement is not null || campaign.StatesOf(country).Length == 0) continue;
            if (warPairRev != campaign.WarRevision)
            {
                warPairRev = campaign.WarRevision;
                RebuildWarPairs(campaign, warPairs);
            }
            holderCache.Clear();
            var fundedCount = -1;
            var acted = false;
            for (var mi = 0; mi < movements.Count; mi++)
            {
                if (acted) break;
                var movement = movements[mi];
                var state = movement.Movement;
                // The list is the day's; a movement can win its country or break up within the
                // day (a carried vote, a rising, a fall), and is not a movement any more.
                if (state is null || state.Dissolved) continue;
                // Relations nobody has yet are not made here just to be read: they are neutral.
                var opinion = Opinion(campaign, country.Id, movement.Id);
                var holdsClaim = false;
                var holdsClaimKnown = false;
                Nation cachedRival = null;
                var claimant = opinion <= -30f || CheckHoldsClaimFast(campaign, country, movement, holderCache, warPairs, ref holdsClaimKnown, ref holdsClaim, out cachedRival);
                var hosting = state.Landless && state.HeadquartersStateMapIndex >= 0 && MovementRules.OwnerOf(campaign,
                    campaign.StateByMapIndex(state.HeadquartersStateMapIndex)) == country;
                // The enemy of my enemy: backed for whose ground it claims, not for what it is -
                // short of a movement that hates this country as much as the rival does.
                Nation rival = null;
                if (!claimant && opinion > -20f && !state.DesignatedBy.Contains(country.Id))
                {
                    if (!holdsClaimKnown)
                        CheckHoldsClaimFast(campaign, country, movement, holderCache, warPairs, ref holdsClaimKnown, ref holdsClaim, out cachedRival);
                    rival = holdsClaim ? null : cachedRival;
                    // Paying somebody else's rebels is the secret service's business, not the cabinet's.
                    if (country.IsHuman && !Delegation.Holds(country, Delegation.Intelligence)) rival = null;
                }
                // Nothing to decide: neither side of the argument, not its host, no stranger in
                // need and no rival's rebels.
                if (!claimant && !hosting && rival is null && opinion < 20f &&
                    !(state.Landless && state.HeadquartersStateMapIndex < 0)) continue;
                var roll = MovementRules.Roll(campaign.Seed, country.Id, campaign.ElapsedDays, movement.Id);

                if (rival is not null)
                {
                    var defines = campaign.Defines;
                    if (!state.SponsoredBy.ContainsKey(country.Id) && roll < defines.AiIncitementFundChance &&
                        country.Treasury >= defines.MovementSponsorPerYear * defines.AiIncitementTreasuryYears)
                    {
                        if (fundedCount < 0)
                            fundedCount = (uint)country.Id < (uint)maxCountryId ? fundedCounts[country.Id] : Funded(campaign, country);
                        if (fundedCount < defines.AiIncitementMaxFunded && TryDealingAction(campaign, country, movement, "sponsor", ref acted))
                        {
                            DiagnosticLogs.Write("simulation",
                                $"MOVEMENT_INCITED by={country.Tag} movement={movement.Tag} against={rival.Tag} day={campaign.ElapsedDays}");
                            continue;
                        }
                    }
                    if (!state.RecognisedBy.Contains(country.Id) &&
                        roll >= 1f - defines.AiIncitementRecogniseChance && TryDealingAction(campaign, country, movement, "recognise", ref acted)) continue;
                }

                var threatened = opinion <= -40f || CheckHoldsClaimFast(campaign, country, movement, holderCache, warPairs, ref holdsClaimKnown, ref holdsClaim, out _);
                if (threatened)
                {
                    if (opinion <= -30f && roll < 0.08f && !EstateCouncil.BeforeMassPolitics(campaign) && TryDealingAction(campaign, country, movement, "designate", ref acted)) continue;
                    var following = SumFollowingSupport(campaign, country, state);
                    if (following >= 0.3f && roll < 0.35f && TryDealingAction(campaign, country, movement, "crack_down", ref acted)) continue;
                    continue;
                }
                if (state.DesignatedBy.Contains(country.Id)) continue;
                if (opinion >= MovementActions.RecognitionNeeds(campaign.Defines, state) + 25f && roll < 0.03f && TryDealingAction(campaign, country, movement, "recognise", ref acted)) continue;
                if (state.Landless && state.HeadquartersStateMapIndex < 0 && opinion >= 20f && roll < 0.25f && TryDealingAction(campaign, country, movement, "offer_asylum", ref acted)) continue;
                if (opinion >= 60f && roll < 0.02f && country.Treasury > 5f && TryDealingAction(campaign, country, movement, "sponsor", ref acted)) continue;
            }
            // One country a stage. The work is per country - every movement the country has an
            // opinion about - and a country that holds views on many of them was measured
            // carrying a whole stage of two alone: one stage of two countries reached 23 ms
            // against a nine millisecond frame. Halving the stage halves the longest one, and
            // the world does not move: an A/B of this line alone left the fingerprint at
            // EEABD8D70B342988 both ways.
            yield return 0;
        }
        movements.Clear();
    }
}
