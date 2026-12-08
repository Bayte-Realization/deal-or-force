using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>Days before a power puts another influence ask to the same country (II.3.5: 90).</summary>
    public int InfluenceAskCooldownDays { get; set; } = 90;

    /// <summary>How long the casus belli of a refused ask runs (II.12: 24 months).</summary>
    public int InfluenceRefusalCbDays { get; set; } = 730;

    /// <summary>
    /// The freedom of choice (II.12): a country owing no power more than FreeDebtBelow of its means,
    /// steadier than FreeStabilityAbove and in no civil war refuses every ask of submission or land.
    /// </summary>
    public float InfluenceFreeDebtBelow { get; set; } = 0.3f;
    public float InfluenceFreeStabilityAbove { get; set; } = 0.5f;

    /// <summary>
    /// What a refusal's price weighs in the asked country's readiness (II.12: "the lesser evil"): the
    /// debts called (times the debt leverage over 0.5), the coup the holder would back (times the share
    /// under the coup threshold) and the war it would justify (times the asker's strength 3 to 10 times).
    /// </summary>
    public float InfluencePainDebt { get; set; } = 0.4f;
    public float InfluencePainCoup { get; set; } = 0.5f;
    public float InfluencePainWar { get; set; } = 0.3f;

    /// <summary>The computer asks once its target's readiness is within this of the bar: some of its asks are refused, and the refusal has its price.</summary>
    public float InfluenceAiBluff { get; set; } = 0.15f;

    /// <summary>The computer weighs the notoriety of an ask by this per point (II.12: the holder's sum).</summary>
    public float InfluenceAiInfamyWeight { get; set; } = 0.05f;

    /// <summary>A country invites a counterweight (II.12) when a power holds at least this stake in it and its readiness for that power's protection is above the next.</summary>
    public float InfluenceAiCounterweightStake { get; set; } = 45f;
    public float InfluenceAiCounterweightReadiness { get; set; } = 0.6f;

    /// <summary>A country whose invitation of a counterweight was turned down does not invite again for so many days.</summary>
    public int InfluenceCounterweightWaitDays { get; set; } = 365;
}

/// <summary>One row of common/influence_asks (II.12, "Данные"): what a power may ask of a country through its influence, and what refusing it costs.</summary>
public sealed class InfluenceAsk
{
    public string Id = "";
    public string Name = "";
    /// <summary>What an accepted ask does: create_subject, lease_region, region_vote, join or counterweight (ResultDealTerm).</summary>
    public string Result = "create_subject";
    /// <summary>The kind of subject create_subject makes (a row of common/subjects).</summary>
    public string SubjectKind = "";
    /// <summary>The ladder: the country must already be the asker's subject of this kind (empty: an independent country).</summary>
    public string FromSubjectKind = "";
    public float MinSubjectYears;
    public float MinStake;
    public bool RequiresSphere;
    /// <summary>The sphere or the asker's subject will do.</summary>
    public bool SphereOrSubject;
    /// <summary>The readiness the asked country says yes at.</summary>
    public float MinReadiness = 1f;
    /// <summary>The asked country's reluctance for an ask that makes no subject (its land); for create_subject the kind's own.</summary>
    public float Reluctance = 0.5f;
    /// <summary>The points of stake an accepted ask spends: the informal lever turned into a treaty.</summary>
    public float StakeBurn;
    /// <summary>The years the ask is open in (MinEra, MaxEra: the eras are named by their first year).</summary>
    public int MinEra = -100000, MaxEra = 100000;
    /// <summary>The forms of government the asked country must have (empty: any).</summary>
    public readonly List<string> RequiredGovernments = new();
    /// <summary>Notoriety: BaseInfamy · the era's norm EraNorm · (VoluntaryInfamy when it was given freely, PressureInfamy under pressure).</summary>
    public float BaseInfamy;
    public string EraNorm = "";
    public float VoluntaryInfamy = 1f, PressureInfamy = 1f;
    /// <summary>A freely given yes needs this opinion of the asker and no debt or coup weighing on it; otherwise land changes hands unrecognised.</summary>
    public float VoluntaryOpinion = 40f;
    /// <summary>RefusalFlags: the asker calls its debts and stops its money and arms; rolls the coup it backs; gains its casus belli.</summary>
    public bool CallDebt, SponsoredCoup, DiscountCb;
    public float RefusalStakeLoss;
    /// <summary>Open only so many days after a coup the asker backed in the country (0: any time).</summary>
    public int AfterBackedCoupDays;
    /// <summary>How many times stronger than the country the asker must be (0: any).</summary>
    public float StrengthRatio;
    /// <summary>lease_region: a region with a port; region_vote: the share of the asker's own people a region must hold.</summary>
    public bool Coastal;
    public float KinShare = 0.5f;
    public int LeaseYears = 25;
    /// <summary>join: the country must be one born of a rising the asker backed, and the ask waits so many days after its birth.</summary>
    public int ClosedDays;
    /// <summary>counterweight: what the invited power's stake gains.</summary>
    public float StakeGain = 25f;
    public float AiWeight = 1f;

    public const string CreateSubject = "create_subject", LeaseRegion = "lease_region", RegionVote = "region_vote",
        Join = "join", Counterweight = "counterweight";
}

/// <summary>Why an influence ask cannot be put; one list for the player and the computer.</summary>
public enum InfluenceRefusal : byte
{
    None, Off, NoCountry, UnknownAsk, Era, Government, AtWar, Waiting, Stake, Sphere, AskerSubject, TargetSubject,
    NotSubject, Years, Coup, Region, Strength, Splinter, Closed, Culture, Player, Capacity, Paper, Inbox, Rival,
    /// <summary>The world's switch of the mechanic the ask is carried out by is off (deals; land_arrangements for a lease).</summary>
    Mechanic
}

/// <summary>How an ask ended, for the bench and the tests (Campaign.SwayCounters.Asks; not saved, read by nothing in the world).</summary>
public sealed class InfluenceAskRecord
{
    public int Day, AskerId, TargetId, HolderId = -1, ClosedDay = -1;
    public string Ask = "";
    public string Result = "";
    /// <summary>accepted, refused, paper (with a player), lapsed.</summary>
    public string Outcome = "";
    public bool Free, Voluntary, AfterCoup, ByComputer;
    public float Readiness;
}

/// <summary>Put an influence ask (II.12) to a country: the player's dossier and the computer's month issue it alike.</summary>
public sealed class InfluenceAskCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public string Ask { get; init; } = "";
    public InfluenceRefusal Refused { get; private set; }
    /// <summary>accepted, refused or paper (waiting for a player); empty when it was not put.</summary>
    public string Outcome { get; private set; } = "";

    public void Apply(Campaign c)
    {
        if (!MechanicFeatures.Allows(c, this)) { Refused = InfluenceRefusal.Off; return; }
        Outcome = InfluenceAsks.Put(c, IssuerId, TargetId, Ask, out var why);
        Refused = why;
    }
}

/// <summary>
/// The influence asks of step 12 (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, II.12): subjugation and land
/// without a war are never a switch thrown by one side. A power that holds weight or the sphere in a
/// country puts an ask - take us under your protection, tighten it into a satellite, lease a port,
/// hold a plebiscite in a kin region, join - as an ultimatum through a deal: the asked country may
/// always refuse, the player through DealOffers like any paper, the computer at once, and the price
/// of the refusal is known beforehand (the debts called, a coup the holder backs, a casus belli for
/// two years, the stake cut). A solvent, steady country refuses for next to nothing; a bankrupt one on
/// the edge of a coup may find the yes the lesser evil. Any country may also invite a counterweight.
///
/// The asks are rows of common/influence_asks; one check, one price for the player and the computer.
/// </summary>
public static class InfluenceAsks
{
    private static readonly List<InfluenceAsk> AskList = new();

    public static IReadOnlyList<InfluenceAsk> All => AskList;

    public static InfluenceAsk Find(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        for (var i = 0; i < AskList.Count; i++)
            if (string.Equals(AskList[i].Id, id, StringComparison.Ordinal)) return AskList[i];
        return null;
    }

    static InfluenceAsks() => ResetCatalog();

    public static void ResetCatalog(List<string> errors = null)
    {
        AskList.Clear();
        DataCatalogLoader.LoadCommon("influence_asks", root => Merge(root, errors));
    }

    public static void Merge(string json, List<string> errors = null) =>
        DataCatalogLoader.ParseAndMerge(json, root => Merge(root, errors));

    /// <summary>The files hold <c>{"asks": {id: {...}}}</c>; a known id changes the fields it names, a new id is a new ask.</summary>
    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (entry.Name != "asks" || entry.Value.ValueKind != JsonValueKind.Object)
            {
                errors?.Add($"common/influence_asks: `{entry.Name}` is not known here; the files hold `asks`, an object of id -> ask.");
                continue;
            }
            foreach (var row in entry.Value.EnumerateObject())
            {
                if (row.Name.StartsWith("//", StringComparison.Ordinal)) continue;
                if (!MechanicFeatures.ValidId(row.Name) || row.Value.ValueKind != JsonValueKind.Object)
                {
                    errors?.Add($"common/influence_asks: ask `{row.Name}` needs a plain id and an object.");
                    continue;
                }
                var ask = Find(row.Name);
                if (ask is null)
                {
                    ask = new InfluenceAsk { Id = row.Name, Name = row.Name };
                    AskList.Add(ask);
                }
                MergeAsk(ask, row.Value, errors);
            }
        }
    }

    private static void MergeAsk(InfluenceAsk ask, JsonElement value, List<string> errors)
    {
        foreach (var field in value.EnumerateObject())
        {
            if (field.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            var where = $"common/influence_asks: ask `{ask.Id}`.{field.Name}";
            switch (field.Name)
            {
                case "name": ask.Name = Text(field.Value, where, ask.Name, errors); break;
                case "result":
                {
                    var result = Text(field.Value, where, ask.Result, errors);
                    if (result is InfluenceAsk.CreateSubject or InfluenceAsk.LeaseRegion or InfluenceAsk.RegionVote or InfluenceAsk.Join or InfluenceAsk.Counterweight)
                        ask.Result = result;
                    else errors?.Add(where + " is create_subject, lease_region, region_vote, join or counterweight.");
                    break;
                }
                case "subject_kind": ask.SubjectKind = Text(field.Value, where, ask.SubjectKind, errors); break;
                case "from_subject_kind": ask.FromSubjectKind = Text(field.Value, where, ask.FromSubjectKind, errors); break;
                case "min_subject_years": ask.MinSubjectYears = Number(field.Value, where, 0f, 100f, ask.MinSubjectYears, errors); break;
                case "min_stake": ask.MinStake = Number(field.Value, where, 0f, 100f, ask.MinStake, errors); break;
                case "requires_sphere": ask.RequiresSphere = Flag(field.Value, where, ask.RequiresSphere, errors); break;
                case "sphere_or_subject": ask.SphereOrSubject = Flag(field.Value, where, ask.SphereOrSubject, errors); break;
                case "min_readiness": ask.MinReadiness = Number(field.Value, where, -10f, 10f, ask.MinReadiness, errors); break;
                case "reluctance": ask.Reluctance = Number(field.Value, where, 0f, 5f, ask.Reluctance, errors); break;
                case "stake_burn": ask.StakeBurn = Number(field.Value, where, 0f, 100f, ask.StakeBurn, errors); break;
                case "min_era": ask.MinEra = (int)Number(field.Value, where, -100000f, 100000f, ask.MinEra, errors); break;
                case "max_era": ask.MaxEra = (int)Number(field.Value, where, -100000f, 100000f, ask.MaxEra, errors); break;
                case "required_governments":
                    if (field.Value.ValueKind != JsonValueKind.Array) { errors?.Add(where + " is a list of forms of government."); break; }
                    ask.RequiredGovernments.Clear();
                    foreach (var item in field.Value.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } id) ask.RequiredGovernments.Add(id);
                        else errors?.Add(where + " holds the ids of forms of government.");
                    break;
                case "base_infamy": ask.BaseInfamy = Number(field.Value, where, 0f, 100f, ask.BaseInfamy, errors); break;
                case "era_norm": ask.EraNorm = Text(field.Value, where, ask.EraNorm, errors); break;
                case "voluntary_infamy": ask.VoluntaryInfamy = Number(field.Value, where, 0f, 10f, ask.VoluntaryInfamy, errors); break;
                case "pressure_infamy": ask.PressureInfamy = Number(field.Value, where, 0f, 10f, ask.PressureInfamy, errors); break;
                case "voluntary_opinion": ask.VoluntaryOpinion = Number(field.Value, where, -200f, 200f, ask.VoluntaryOpinion, errors); break;
                case "refusal":
                    if (field.Value.ValueKind != JsonValueKind.Array) { errors?.Add(where + " is a list of call_debt, sponsored_coup, discount_cb."); break; }
                    ask.CallDebt = ask.SponsoredCoup = ask.DiscountCb = false;
                    foreach (var item in field.Value.EnumerateArray())
                        switch (item.ValueKind == JsonValueKind.String ? item.GetString() : "")
                        {
                            case "call_debt": ask.CallDebt = true; break;
                            case "sponsored_coup": ask.SponsoredCoup = true; break;
                            case "discount_cb": ask.DiscountCb = true; break;
                            default: errors?.Add(where + " holds call_debt, sponsored_coup and discount_cb."); break;
                        }
                    break;
                case "refusal_stake_loss": ask.RefusalStakeLoss = Number(field.Value, where, 0f, 100f, ask.RefusalStakeLoss, errors); break;
                case "after_backed_coup_days": ask.AfterBackedCoupDays = (int)Number(field.Value, where, 0f, 36500f, ask.AfterBackedCoupDays, errors); break;
                case "strength_ratio": ask.StrengthRatio = Number(field.Value, where, 0f, 1000f, ask.StrengthRatio, errors); break;
                case "coastal": ask.Coastal = Flag(field.Value, where, ask.Coastal, errors); break;
                case "kin_share": ask.KinShare = Number(field.Value, where, 0f, 1f, ask.KinShare, errors); break;
                case "lease_years": ask.LeaseYears = (int)Number(field.Value, where, 1f, 999f, ask.LeaseYears, errors); break;
                case "closed_days": ask.ClosedDays = (int)Number(field.Value, where, 0f, 36500f, ask.ClosedDays, errors); break;
                case "stake_gain": ask.StakeGain = Number(field.Value, where, 0f, 100f, ask.StakeGain, errors); break;
                case "ai_weight": ask.AiWeight = Number(field.Value, where, 0f, 10f, ask.AiWeight, errors); break;
                default: errors?.Add(where + " is not something this game reads."); break;
            }
        }
    }

    private static bool Flag(JsonElement value, string where, bool current, List<string> errors)
    {
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
        errors?.Add(where + " is true or false.");
        return current;
    }

    private static string Text(JsonElement value, string where, string current, List<string> errors)
    {
        if (value.ValueKind == JsonValueKind.String) return value.GetString() ?? "";
        errors?.Add(where + " is text.");
        return current;
    }

    private static float Number(JsonElement value, string where, float min, float max, float current, List<string> errors)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out var number) && float.IsFinite(number) &&
            number >= min && number <= max) return number;
        errors?.Add($"{where} is a number from {min} to {max}.");
        return current;
    }

    // ---- the era's norms ---------------------------------------------------------------------------------

    /// <summary>The era's norm of this key, 1 when the key is unknown or empty (the eras line brings the norms; until then the defines hold them).</summary>
    public static float EraNorm(Campaign c, string key) => key switch
    {
        "annex_infamy_mult" => MathF.Max(0f, c.Defines.AnnexInfamyMult),
        "sponsorship_mult" => ForeignSway.SponsorshipNorm(c),
        "subject_creation_infamy" => MathF.Max(0f, c.Defines.SubjectCreationInfamy),
        "nationalism_backlash" => MathF.Max(0f, c.Defines.NationalismBacklash),
        "unrecognized_transfer_sanction" => MathF.Max(0f, c.Defines.UnrecognizedTransferSanction),
        _ => 1f
    };

    // ---- the check ----------------------------------------------------------------------------------------

    /// <summary>The one check of an ask for the player and the computer; <paramref name="region"/> is the region a land ask names.</summary>
    public static InfluenceRefusal Check(Campaign c, Nation asker, Nation target, InfluenceAsk ask, out int region)
    {
        region = -1;
        if (!ForeignSway.ThresholdsOn(c)) return InfluenceRefusal.Off;
        if (ask is null) return InfluenceRefusal.UnknownAsk;
        // Every ask is a deal (II.12: an ultimatum through DealOffers), the player's paper is voided with the
        // deals switched off (DealNegotiations.Tick), and the computer is held to the same.
        if (!c.FeatureEnabled("deals")) return InfluenceRefusal.Mechanic;
        if (asker is null || target is null || asker.Id == target.Id || !ForeignSway.IsCountry(c, asker) || !ForeignSway.IsCountry(c, target) ||
            target.FactionId.Length > 0 || asker.FactionId.Length > 0)
            return InfluenceRefusal.NoCountry;
        var year = c.Date.Year;
        if (year < ask.MinEra || year > ask.MaxEra) return InfluenceRefusal.Era;
        if (ask.RequiredGovernments.Count > 0 && !ask.RequiredGovernments.Contains(target.Government ?? "")) return InfluenceRefusal.Government;
        if (CampaignDiplomacy.AtWar(c, asker.Id, target.Id)) return InfluenceRefusal.AtWar;
        if (ask.Result == InfluenceAsk.Counterweight) return CheckCounterweight(c, asker, target);
        var stake = ForeignSway.StakeOf(target, asker.Id);
        // The ultimatum after a backed coup (II.12, the second way to the second rung) is put to the new regime
        // once per coup, whatever the asker asked the old one: the refusal whose roll brought the coup set the
        // pause the same day, and the pause (90 days) outlasts the ask's own window (60).
        var afterCoup = ask.AfterBackedCoupDays > 0 && AfterCoupOpen(target, asker.Id, c.ElapsedDays, ask.AfterBackedCoupDays);
        if (!afterCoup && stake is { LastAskDay: >= 0 } && c.ElapsedDays - stake.LastAskDay < Math.Max(0, c.Defines.InfluenceAskCooldownDays))
            return InfluenceRefusal.Waiting;
        if (stake is null || stake.Stake < ask.MinStake) return InfluenceRefusal.Stake;
        var subjectOfAsker = target.IsSubject && target.OverlordId == asker.Id;
        if (ask.RequiresSphere && stake.Tier < 3 && !(ask.SphereOrSubject && subjectOfAsker)) return InfluenceRefusal.Sphere;
        if (ask.StrengthRatio > 0f && SubmissionSystem.StrengthRatio(c, asker, target, refreshAssessment: false) < ask.StrengthRatio)
            return InfluenceRefusal.Strength;
        switch (ask.Result)
        {
            case InfluenceAsk.CreateSubject:
            {
                if (!SubjectCatalog.Knows(ask.SubjectKind) || !c.FeatureEnabled("subjects")) return InfluenceRefusal.UnknownAsk;
                if (asker.IsSubject) return InfluenceRefusal.AskerSubject;
                if (ask.FromSubjectKind.Length > 0)
                {
                    if (!subjectOfAsker || !string.Equals(target.SubjectType, ask.FromSubjectKind, StringComparison.Ordinal))
                        return InfluenceRefusal.NotSubject;
                    if (c.ElapsedDays - target.SubjectSinceDay < ask.MinSubjectYears * 365f) return InfluenceRefusal.Years;
                }
                else
                {
                    if (target.IsSubject) return InfluenceRefusal.TargetSubject;
                    if (SubjectSystem.SubjectCount(c, target) > 0) return InfluenceRefusal.TargetSubject;
                }
                if (ask.AfterBackedCoupDays > 0 && !BackedCoupWithin(target, asker.Id, c.ElapsedDays, ask.AfterBackedCoupDays))
                    return InfluenceRefusal.Coup;
                var more = ForeignSway.UpkeepOf(c, target, asker.Id) > 0f && subjectOfAsker
                    ? 0f : MathF.Sqrt(MathF.Max(0f, target.Gdp) / ForeignSway.MedianGdp(c)) * MathF.Max(0f, SubjectCatalog.Of(ask.SubjectKind)?.CapacityUpkeepMult ?? 1f);
                if (!subjectOfAsker && !ForeignSway.CapacityRoom(c, asker, more - ForeignSway.UpkeepOf(c, target, asker.Id))) return InfluenceRefusal.Capacity;
                break;
            }
            case InfluenceAsk.LeaseRegion:
                // A lease made with its switch off would never be charged, ended or cleared (LandArrangementSystem's
                // week stops), and would still count as an arms leverage.
                if (!c.FeatureEnabled("land_arrangements")) return InfluenceRefusal.Mechanic;
                region = PortRegion(c, asker, target);
                if (region < 0) return InfluenceRefusal.Region;
                break;
            case InfluenceAsk.RegionVote:
                region = KinRegion(c, asker, target, ask.KinShare);
                if (region < 0) return InfluenceRefusal.Region;
                break;
            case InfluenceAsk.Join:
                if (!stake.SplinterBacked || target.SecededFromId < 0) return InfluenceRefusal.Splinter;
                if (c.ElapsedDays - stake.SinceDay < ask.ClosedDays) return InfluenceRefusal.Closed;
                if (!SharesPeople(asker, target)) return InfluenceRefusal.Culture;
                if (target.IsSubject && !subjectOfAsker) return InfluenceRefusal.TargetSubject;
                if (target.IsHuman || SubjectSystem.SubjectCount(c, target) > 0) return InfluenceRefusal.Player;
                break;
        }
        if (target.IsHuman && !c.Defines.PoliticsStrikesPlayers) return InfluenceRefusal.Player;
        if (target.IsHuman && PaperWaiting(c, asker.Id, target.Id)) return InfluenceRefusal.Paper;
        if (target.IsHuman && DealNegotiations.Incoming(c, target.Id) >= Math.Clamp(c.Defines.DealInboxLimit, 1, 32)) return InfluenceRefusal.Inbox;
        return InfluenceRefusal.None;
    }

    /// <summary>A counterweight (II.12): the asker independent and no power itself, the invited power no subject, a rival of the power that weighs on the asker.</summary>
    private static InfluenceRefusal CheckCounterweight(Campaign c, Nation asker, Nation power)
    {
        if (asker.IsSubject) return InfluenceRefusal.AskerSubject;
        if (power.IsSubject) return InfluenceRefusal.TargetSubject;
        var holder = ForeignSway.Largest(asker);
        if (holder is null || holder.Actor == power.Id || holder.Stake < c.Defines.SwayWeightAt) return InfluenceRefusal.Stake;
        if (CampaignDiplomacy.Peek(c, holder.Actor, power.Id) is not { Stance: DiplomaticStance.Rival }) return InfluenceRefusal.Rival;
        if (asker.DecisionAvailableDay.TryGetValue(CounterweightKey, out var until) && until > c.ElapsedDays) return InfluenceRefusal.Waiting;
        if (power.IsHuman && !c.Defines.PoliticsStrikesPlayers) return InfluenceRefusal.Player;
        if (power.IsHuman && PaperWaiting(c, asker.Id, power.Id)) return InfluenceRefusal.Paper;
        if (power.IsHuman && DealNegotiations.Incoming(c, power.Id) >= Math.Clamp(c.Defines.DealInboxLimit, 1, 32)) return InfluenceRefusal.Inbox;
        return InfluenceRefusal.None;
    }

    private const string CounterweightKey = "influence_counterweight";
    private const string BackedCoupDayKey = "sway_backed_coup_day", BackedCoupByKey = "sway_backed_coup_by",
        AfterCoupAskedKey = "sway_after_coup_asked";

    private static bool BackedCoupWithin(Nation target, int actorId, int day, int days) =>
        target.DecisionAvailableDay.TryGetValue(BackedCoupByKey, out var by) && by == actorId &&
        target.DecisionAvailableDay.TryGetValue(BackedCoupDayKey, out var on) && day - on <= days;

    /// <summary>The backer's coup is within the window and no ask after it has been put since (the day it was put is kept on the country).</summary>
    private static bool AfterCoupOpen(Nation target, int actorId, int day, int days) =>
        BackedCoupWithin(target, actorId, day, days) &&
        !(target.DecisionAvailableDay.TryGetValue(AfterCoupAskedKey, out var asked) &&
          asked >= target.DecisionAvailableDay.GetValueOrDefault(BackedCoupDayKey, int.MaxValue));

    private static bool PaperWaiting(Campaign c, int fromId, int toId)
    {
        var offers = c.DealOffers;
        for (var i = 0; i < offers.Count; i++)
        {
            var o = offers[i];
            if (o.Pending && o.ExpiresDay > c.ElapsedDays &&
                ((o.FromId == fromId && o.ToId == toId) || (o.FromId == toId && o.ToId == fromId))) return true;
        }
        return false;
    }

    private static bool SharesPeople(Nation a, Nation b)
    {
        var theirs = DemographyCatalog.PrimaryCulture(b.Tag);
        return !string.IsNullOrWhiteSpace(theirs) && DemographyCatalog.IsPrimary(a.Tag, theirs);
    }

    /// <summary>The region a lease of influence takes: the target's region with the largest port, not its capital, held by no other arrangement and leasable; -1 for none.</summary>
    public static int PortRegion(Campaign c, Nation asker, Nation target)
    {
        var best = -1;
        var bestPort = 0;
        foreach (var state in c.StatesOf(target))
        {
            var port = state.Buildings.GetValueOrDefault(BuildingKind.Port);
            if (port <= 0 || state.MapIndex == target.CapitalStateMapIndex || port <= bestPort) continue;
            if (LandArrangementSystem.Covering(c, state.MapIndex) is not null) continue;
            best = state.MapIndex;
            bestPort = port;
        }
        return best;
    }

    /// <summary>The region of the target where the asker's own people are the largest share, at least <paramref name="share"/>, not its capital; -1 for none.</summary>
    public static int KinRegion(Campaign c, Nation asker, Nation target, float share)
    {
        var best = -1;
        var bestShare = share;
        HashSet<string> cultures = null;
        foreach (var state in c.StatesOf(target))
        {
            if (state.MapIndex == target.CapitalStateMapIndex || state.Population <= 0) continue;
            cultures ??= WarAims.Cultures(asker);
            var kin = WarAims.CultureShare(state, cultures);
            if (kin < bestShare) continue;
            best = state.MapIndex;
            bestShare = kin;
        }
        return best;
    }

    /// <summary>Why the ask cannot be put now, in the player's words; empty when it can.</summary>
    public static string Refusal(Campaign c, int askerId, int targetId, string askId)
    {
        var asker = c?.NationById(askerId);
        var target = c?.NationById(targetId);
        var ask = Find(askId);
        var why = Check(c, asker, target, ask, out _);
        if (why == InfluenceRefusal.None) return "";
        return why switch
        {
            InfluenceRefusal.Stake when ask is not null && ask.Result == InfluenceAsk.Counterweight =>
                Loc.Get("influence.refuse.counterweight_stake"),
            InfluenceRefusal.Stake => Loc.Format("influence.refuse.stake_fmt", Fmt.Number(ask?.MinStake ?? 0f, "0")),
            InfluenceRefusal.Era => Loc.Format("influence.refuse.era_fmt", ask?.MinEra ?? 0, ask?.MaxEra ?? 0),
            InfluenceRefusal.Waiting => Loc.Format("influence.refuse.waiting_fmt", Math.Max(0, c.Defines.InfluenceAskCooldownDays)),
            _ => Loc.Get("influence.refuse." + why.ToString().ToLowerInvariant())
        };
    }

    // ---- the asked country's view -----------------------------------------------------------------------

    /// <summary>Whether a country is free to refuse anything (II.12): it owes no power much, it is steady and in no civil war.</summary>
    public static bool Free(Campaign c, Nation target)
    {
        var d = c.Defines;
        if (!(target.Stability > d.InfluenceFreeStabilityAbove)) return false;
        if (target.SwayStakes is { } stakes)
            for (var i = 0; i < stakes.Count; i++)
                if (stakes[i].DebtLeverage >= d.InfluenceFreeDebtBelow) return false;
        var wars = Warfare.LiveWars(c);
        for (var i = 0; i < wars.Count; i++)
            if (!wars[i].Ended && wars[i].CivilConflict && wars[i].Involves(target.Id)) return false;
        return true;
    }

    /// <summary>
    /// What refusing would cost the asked country, as readiness (II.12, the refusal's price seen from
    /// its side): the debts called, the coup the holder would roll, the war its casus belli would allow.
    /// </summary>
    public static float RefusalPain(Campaign c, Nation target, Nation asker, InfluenceAsk ask, Breakdown why = null,
        bool coupAndDebtOnly = false)
    {
        if (ask is null || asker is null || target is null) return 0f;
        var d = c.Defines;
        var stake = ForeignSway.StakeOf(target, asker.Id);
        var pain = 0f;
        if (ask.CallDebt && stake is { Lent: > 0f })
        {
            var debt = MathF.Max(0f, d.InfluencePainDebt) * Math.Clamp(stake.DebtLeverage / 0.5f, 0f, 1f);
            if (debt > 0f) { pain += debt; why?.Add("If we refuse, they call their loans", debt); }
        }
        if (ask.SponsoredCoup && stake is { Tier: 3 } && stake.BackedPartyId.Length > 0)
        {
            var threshold = MathF.Max(0.01f, d.CoupStabilityThreshold);
            var coup = MathF.Max(0f, d.InfluencePainCoup) * Math.Clamp((threshold - target.Stability) / threshold, 0f, 1f);
            if (coup > 0f) { pain += coup; why?.Add("If we refuse, they back a coup", coup); }
        }
        if (coupAndDebtOnly) return pain;
        if (ask.DiscountCb)
        {
            var ratio = SubmissionSystem.StrengthRatio(c, asker, target, refreshAssessment: false);
            var war = MathF.Max(0f, d.InfluencePainWar) * Math.Clamp((ratio - 3f) / 7f, 0f, 1f);
            if (war > 0f) { pain += war; why?.Add("If we refuse, they have a reason for war", war); }
        }
        return pain;
    }

    /// <summary>
    /// How ready the asked country is to say yes (II.12): the political branch of submission - its
    /// opinion, the asker's strength, the kind's reluctance (the ask's own for land), the distance, the
    /// asker's reputation, politics alike, its own government's security, and the influence terms (the
    /// stake, the leverages, a client government, the alarm) - plus the price of refusing.
    /// </summary>
    public static float Readiness(Campaign c, Nation target, Nation asker, InfluenceAsk ask, Breakdown why = null)
    {
        if (c is null || target is null || asker is null || ask is null) return 0f;
        var kind = ask.Result == InfluenceAsk.CreateSubject ? ask.SubjectKind : "";
        var reluctance = ask.Result == InfluenceAsk.CreateSubject ? float.NaN : ask.Reluctance;
        var readiness = SubmissionSystem.Willingness(c, target, asker, SubmissionRoute.Political, why, refreshAssessment: false,
            kindOverride: kind, reluctanceOverride: reluctance);
        return readiness + RefusalPain(c, target, asker, ask, why);
    }

    // ---- putting it ---------------------------------------------------------------------------------------

    /// <summary>
    /// Put an ask. A computer answers at once - yes when its readiness reaches the ask's bar and it is
    /// not free to refuse - and pays the refusal's price at once; a player finds a paper in the deal
    /// inbox and pays it on declining or letting it lapse. Returns accepted, refused or paper; empty
    /// with <paramref name="why"/> when it could not be put.
    /// </summary>
    public static string Put(Campaign c, int askerId, int targetId, string askId, out InfluenceRefusal why)
    {
        var asker = c?.NationById(askerId);
        var target = c?.NationById(targetId);
        var ask = Find(askId);
        why = Check(c, asker, target, ask, out var region);
        if (why != InfluenceRefusal.None) return "";
        var record = new InfluenceAskRecord
        {
            Day = c.ElapsedDays, AskerId = asker.Id, TargetId = target.Id, Ask = ask.Id, Result = ask.Result,
            ByComputer = !c.IsHumanControlled(asker), Free = Free(c, target),
            AfterCoup = ask.AfterBackedCoupDays > 0
        };
        if (ask.Result == InfluenceAsk.Counterweight) record.HolderId = ForeignSway.Largest(asker)?.Actor ?? -1;
        c.SwayCounters.Asks.Add(record);
        if (ForeignSway.StakeOf(target, asker.Id) is { } stake) stake.LastAskDay = c.ElapsedDays;
        // The coup's ultimatum is put once; the usual pause holds after it.
        if (ask.AfterBackedCoupDays > 0) target.DecisionAvailableDay[AfterCoupAskedKey] = c.ElapsedDays;
        if (ask.Result == InfluenceAsk.Counterweight)
            asker.DecisionAvailableDay[CounterweightKey] = c.ElapsedDays + Math.Max(0, c.Defines.InfluenceAskCooldownDays);
        c.MarkStrategicChange();
        if (c.IsHumanControlled(target))
        {
            var paper = new DealOffer
            {
                Id = c.NextDealOfferId++, FromId = asker.Id, ToId = target.Id, From = new(), To = new(),
                CreatedDay = c.ElapsedDays,
                ExpiresDay = (int)Math.Min(int.MaxValue, (long)c.ElapsedDays + Math.Clamp(c.Defines.DealOfferDays, 1, 365)),
                SwayAsk = ask.Id, SwayRegion = region
            };
            c.DealOffers.Add(paper);
            c.DealInboxRevision++;
            record.Outcome = "paper";
            c.Chronicle.Record(c, "influence_ask_put", asker.Id, target.Id, isPublic: false);
            return "paper";
        }
        bool yes;
        if (ask.Result == InfluenceAsk.Counterweight) yes = CounterweightWelcome(c, target, asker);
        else
        {
            record.Readiness = Readiness(c, target, asker, ask);
            yes = !record.Free && record.Readiness >= ask.MinReadiness;
        }
        if (yes)
        {
            Accept(c, asker, target, ask, region, record);
            return "accepted";
        }
        Refuse(c, asker, target, ask, record);
        return "refused";
    }

    /// <summary>The invited power's yes (a computer): it is the rival of the power weighing on the asker and has a place to spare for it.</summary>
    private static bool CounterweightWelcome(Campaign c, Nation power, Nation asker) =>
        ForeignSway.Places(power) >= 2 && !CampaignDiplomacy.AtWar(c, power.Id, asker.Id) &&
        (CampaignDiplomacy.Peek(c, power.Id, asker.Id)?.Opinion ?? 0f) > -25f;

    /// <summary>A player answers the paper of an ask (DealNegotiations.Respond): yes carries it out after the check is asked again; no pays the refusal's price.</summary>
    internal static Ultimatum.DealOutcome Answer(Campaign c, DealOffer paper, DealReply reply)
    {
        var asker = c.NationById(paper.FromId);
        var target = c.NationById(paper.ToId);
        var ask = Find(paper.SwayAsk);
        var record = RecordOf(c, paper);
        if (reply == DealReply.Withdraw)
        {
            DealNegotiations.Close(c, paper, DealOfferState.Withdrawn, "The offer was withdrawn. Nothing was transferred.");
            if (record is not null) { record.Outcome = "withdrawn"; record.ClosedDay = c.ElapsedDays; }
            return new(false, Loc.Get(paper.Reason));
        }
        if (CloseIfGone(c, paper)) return new(false, Loc.Get(paper.Reason));
        if (reply == DealReply.Decline || asker is null || target is null || ask is null)
        {
            // Closed first: a coup the refusal rolls puts the backer's ultimatum at once, and this paper, still
            // waiting, would stand in its way (PaperWaiting).
            DealNegotiations.Close(c, paper, DealOfferState.Declined, "influence.paper.refused");
            if (asker is not null && target is not null && ask is not null) Refuse(c, asker, target, ask, record);
            return new(false, Loc.Get(paper.Reason));
        }
        // The check once more, but not the pause the paper itself started.
        var stake = ForeignSway.StakeOf(target, asker.Id);
        var lastAsk = stake?.LastAskDay ?? -1;
        if (stake is not null) stake.LastAskDay = -1;
        var held = PaperHeld(c, paper);
        var why = Check(c, asker, target, ask, out var region);
        if (held is not null) held.State = DealOfferState.Pending;
        if (stake is not null) stake.LastAskDay = lastAsk;
        if (why != InfluenceRefusal.None)
        {
            DealNegotiations.Close(c, paper, DealOfferState.Invalidated, Refusal(c, asker.Id, target.Id, ask.Id));
            return new(false, Loc.Get(paper.Reason));
        }
        Accept(c, asker, target, ask, paper.SwayRegion >= 0 ? paper.SwayRegion : region, record);
        DealNegotiations.Close(c, paper, DealOfferState.Accepted, "influence.paper.accepted");
        return new(true, Loc.Get(paper.Reason));
    }

    /// <summary>The paper itself counts as one waiting between the pair; it is set aside while its own check is asked again.</summary>
    private static DealOffer PaperHeld(Campaign c, DealOffer paper)
    {
        if (!paper.Pending) return null;
        paper.State = DealOfferState.Superseded;
        return paper;
    }

    /// <summary>
    /// A paper of an ask that ran out of days (DealNegotiations.Tick, Respond): a lapse is a refusal (II.12: refusing
    /// is always possible, and has its price). True when the paper was closed here instead - its asker or its
    /// addressee is no longer a country, and nobody is left to pay or be paid - so the caller does not close it again.
    /// </summary>
    internal static bool Lapse(Campaign c, DealOffer paper)
    {
        if (CloseIfGone(c, paper)) return true;
        var asker = c.NationById(paper.FromId);
        var target = c.NationById(paper.ToId);
        var ask = Find(paper.SwayAsk);
        if (asker is null || target is null || ask is null) return false;
        var record = RecordOf(c, paper);
        Refuse(c, asker, target, ask, record);
        if (record is not null) record.Outcome = "lapsed";
        return false;
    }

    /// <summary>
    /// A paper whose asker or addressee is no longer a country (dead, retired, a movement again) is closed as
    /// invalid with no price: a refusal would pay the dead country's treasury its debts, roll a coup in the
    /// player's country for a backer that is gone and remember being pressed by nobody. True when closed.
    /// </summary>
    internal static bool CloseIfGone(Campaign c, DealOffer paper)
    {
        if (c is null || paper is null || !paper.Pending) return false;
        if (ForeignSway.IsCountry(c, c.NationById(paper.FromId)) && ForeignSway.IsCountry(c, c.NationById(paper.ToId))) return false;
        var record = RecordOf(c, paper);
        if (record is not null) { record.Outcome = "invalidated"; record.ClosedDay = c.ElapsedDays; }
        DealNegotiations.Close(c, paper, DealOfferState.Invalidated, "influence.paper.gone");
        return true;
    }

    private static InfluenceAskRecord RecordOf(Campaign c, DealOffer paper)
    {
        var asks = c.SwayCounters.Asks;
        for (var i = asks.Count - 1; i >= 0; i--)
            if (asks[i].AskerId == paper.FromId && asks[i].TargetId == paper.ToId && asks[i].Ask == paper.SwayAsk && asks[i].Outcome == "paper")
                return asks[i];
        return null;
    }

    // ---- what a yes does ----------------------------------------------------------------------------------

    private static void Accept(Campaign c, Nation asker, Nation target, InfluenceAsk ask, int region, InfluenceAskRecord record)
    {
        var d = c.Defines;
        var stake = ForeignSway.StakeOf(target, asker.Id);
        var opinion = CampaignDiplomacy.Peek(c, target.Id, asker.Id)?.Opinion ?? 0f;
        var voluntary = opinion >= ask.VoluntaryOpinion && RefusalPain(c, target, asker, ask, coupAndDebtOnly: true) <= 0f;
        if (record is not null)
        {
            record.Outcome = "accepted";
            record.Voluntary = voluntary;
            record.ClosedDay = c.ElapsedDays;
        }
        var infamy = MathF.Max(0f, ask.BaseInfamy) * EraNorm(c, ask.EraNorm) * (voluntary ? ask.VoluntaryInfamy : ask.PressureInfamy);
        var done = false;
        switch (ask.Result)
        {
            case InfluenceAsk.CreateSubject:
                if (ask.FromSubjectKind.Length > 0)
                {
                    // The ladder's next rung: the same subject bound tighter; the kind's wish to be free is its own.
                    var before = SubjectCatalog.Of(target.SubjectType)?.LibertyDesire ?? 0f;
                    target.SubjectType = ask.SubjectKind;
                    target.LibertyDesire = M.Clamp01(target.LibertyDesire + MathF.Max(0f, (SubjectCatalog.Of(ask.SubjectKind)?.LibertyDesire ?? before) - before));
                    done = true;
                }
                else done = SubjectSystem.Subjugate(c, asker, target, ask.SubjectKind, out _);
                if (done)
                {
                    OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, asker.Id, target.Id), "chose_to_answer_to_us");
                    ForeignSway.RaiseAlarm(c, asker, target);
                    c.Chronicle.Record(c, "influence_subject", asker.Id, target.Id, isPublic: true);
                }
                break;
            case InfluenceAsk.LeaseRegion:
            {
                var state = c.StateByMapIndex(region);
                if (state is null || state.NationMapIndex != target.MapIndex || LandArrangementSystem.Covering(c, region) is not null ||
                    !c.FeatureEnabled("land_arrangements")) break;
                var rent = LandArrangementSystem.FairRent(c, new[] { state });
                LandArrangementSystem.Grant(c, target, asker, new[] { region }, ask.LeaseYears, rent, "naval_base", "influence");
                done = true;
                break;
            }
            case InfluenceAsk.RegionVote:
            {
                var state = c.StateByMapIndex(region);
                var map = c.ProvinceMap;
                if (state is null || map is null || state.NationMapIndex != target.MapIndex) break;
                var provinces = new List<int>();
                for (var p = 1; p <= map.ProvinceCount; p++)
                    if (!map.IsWater(p) && map.ProvinceToState[p] == region && map.ProvinceToNation[p] == target.MapIndex) provinces.Add(p);
                if (provinces.Count == 0) break;
                StatePartition.Annex(c, provinces, asker, asConquest: false, byConsent: true);
                // Under pressure the land changes hands unrecognised: the loser keeps the grievance, and its reason for war.
                if (!voluntary) OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, target.Id, asker.Id), "took_our_land");
                c.Chronicle.Record(c, voluntary ? "influence_plebiscite" : "influence_plebiscite_unrecognised", asker.Id, target.Id,
                    place: state.DisplayName, isPublic: true);
                c.MarkMapChanged();
                done = true;
                break;
            }
            case InfluenceAsk.Join:
            {
                // Unrecognised unless given freely: the country it broke from keeps its grievance and its reason for war.
                var mother = c.NationById(target.SecededFromId);
                if (target.IsSubject) SubjectSystem.Release(c, target);
                PeacefulFormation.IntegratePartner(c, asker, target, combineCultures: false);
                if (!voluntary && mother is not null && mother.Id != asker.Id && ForeignSway.IsCountry(c, mother))
                    OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, mother.Id, asker.Id), "took_our_land");
                ForeignSway.RaiseAlarm(c, asker, target);
                c.Chronicle.Record(c, "influence_join", asker.Id, target.Id, isPublic: true);
                c.MarkMapChanged();
                done = true;
                break;
            }
            case InfluenceAsk.Counterweight:
                ForeignSway.Counterweigh(c, asker, target, ask.StakeGain);
                c.Chronicle.Record(c, "influence_counterweight", asker.Id, target.Id, isPublic: true);
                done = true;
                break;
        }
        if (!done)
        {
            if (record is not null) record.Outcome = "failed";
            return;
        }
        if (stake is not null && ask.StakeBurn > 0f) stake.Stake = MathF.Max(0f, stake.Stake - ask.StakeBurn);
        if (infamy > 0f) asker.Notoriety = MathF.Min(100f, asker.Notoriety + infamy);
        c.MarkStrategicChange();
        DiagnosticLogs.Write("simulation",
            $"INFLUENCE_ASK_ACCEPTED ask={ask.Id} by={asker.Tag} of={target.Tag} voluntary={voluntary} infamy={infamy:0.0} day={c.ElapsedDays}");
    }

    // ---- what a no costs ------------------------------------------------------------------------------------

    /// <summary>
    /// The refusal's price (II.12): the asker calls the debts and stops its money and arms there, rolls
    /// the coup it backs, gains its casus belli for InfluenceRefusalCbDays, and its stake falls; the asked
    /// country remembers being pressed.
    /// </summary>
    private static void Refuse(Campaign c, Nation asker, Nation target, InfluenceAsk ask, InfluenceAskRecord record)
    {
        // Nobody left to pay or to be paid (a paper outliving its asker is closed before this; CloseIfGone).
        if (!ForeignSway.IsCountry(c, asker) || !ForeignSway.IsCountry(c, target))
        {
            if (record is not null) { record.Outcome = "invalidated"; record.ClosedDay = c.ElapsedDays; }
            return;
        }
        if (record is not null) { record.Outcome = "refused"; record.ClosedDay = c.ElapsedDays; }
        var stake = ForeignSway.StakeOf(target, asker.Id);
        if (stake is not null)
        {
            if (ask.CallDebt) ForeignSway.CallDebt(c, target, asker, stake);
            if (ask.SponsoredCoup && stake.Tier == 3 && stake.BackedPartyId.Length > 0 &&
                ForeignSway.FindParty(target, stake.BackedPartyId) is { Role: not PartyRole.Ruling } party)
            {
                var d = c.Defines;
                var chance = Math.Clamp(MathF.Max(0f, d.CoupForeignBacking) * stake.Stake / 100f +
                                        MathF.Max(0f, d.CoupStabilityThreshold - target.Stability), 0f, 1f);
                if (!target.IsSubject && (!target.IsHuman || d.PoliticsStrikesPlayers) &&
                    Escalation.Roll(c.Seed, asker.Id, target.Id, c.ElapsedDays, 0x5B20) < chance)
                    BackedCoup(c, target, asker.Id, party, seized: false);
            }
            if (ask.DiscountCb) stake.RefusedDay = c.ElapsedDays;
            if (ask.RefusalStakeLoss > 0f) stake.Stake = MathF.Max(0f, stake.Stake - ask.RefusalStakeLoss);
        }
        if (ask.Result != InfluenceAsk.Counterweight)
            OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, target.Id, asker.Id), "sought_our_submission");
        else asker.DecisionAvailableDay[CounterweightKey] = c.ElapsedDays + Math.Max(0, c.Defines.InfluenceCounterweightWaitDays);
        c.Chronicle.Record(c, "influence_ask_refused", target.Id, asker.Id, isPublic: target.IsHuman || asker.IsHuman);
        c.MarkStrategicChange();
        DiagnosticLogs.Write("simulation", $"INFLUENCE_ASK_REFUSED ask={ask.Id} by={target.Tag} to={asker.Tag} day={c.ElapsedDays}");
    }

    /// <summary>Whether a power may make war on a country that refused its ask, by that refusal (II.12: 24 months).</summary>
    public static bool RefusalCasusBelli(Campaign c, Nation attacker, Nation defender) =>
        c is not null && ForeignSway.ThresholdsOn(c) && ForeignSway.StakeOf(defender, attacker?.Id ?? -1) is { RefusedDay: >= 0 } stake &&
        c.ElapsedDays - stake.RefusedDay < Math.Max(0, c.Defines.InfluenceRefusalCbDays);

    // ---- the backed coup and the satellite after it (II.12, the second way to the second rung) ------------

    /// <summary>
    /// A coup a power backed has succeeded (the officers' plot or a refusal's roll): the backed party's
    /// platform and creed are put in through SetRegime (the change of power pays the backers), the coup is
    /// remembered on the country, and a power holding the sphere puts its ultimatum of a satellite at once.
    /// <paramref name="seized"/>: the officers have already taken power (Coups.Seize); otherwise this is the coup.
    /// </summary>
    public static void BackedCoup(Campaign c, Nation target, int backerId, Party party, bool seized)
    {
        if (c is null || target is null || party is null) return;
        if (!seized) Coups.Seize(c, target, RegimeCause.CovertCoup, backerId);
        var government = GovernmentCatalog.Knows(party.Platform) ? party.Platform : null;
        PoliticsCore.SetRegime(c, target, government, party.Ideology, RegimeCause.CovertCoup, backerId, party.Id);
        target.DecisionAvailableDay[BackedCoupDayKey] = c.ElapsedDays;
        target.DecisionAvailableDay[BackedCoupByKey] = backerId;
        c.SwayCounters.CoupsBacked++;
        var backer = c.NationById(backerId);
        if (backer is null || c.IsHumanControlled(backer)) return;
        foreach (var ask in AskList)
            if (ask.AfterBackedCoupDays > 0 && Check(c, backer, target, ask, out _) == InfluenceRefusal.None)
            {
                Put(c, backerId, target.Id, ask.Id, out _);
                break;
            }
    }

    // ---- the computer ---------------------------------------------------------------------------------

    /// <summary>
    /// The computer's month (II.12), on its own day after its programmes: among the countries where it
    /// holds weight or the sphere (its own list, no walk of the world) it weighs every ask its check
    /// allows - the readiness against the bar, less the notoriety the ask would cost by the era's norm -
    /// and puts the best whose readiness is within InfluenceAiBluff of the bar. Then, as an asked
    /// country, it invites a counterweight when a power presses on it.
    /// </summary>
    internal static void AiMonth(Campaign c, Nation actor)
    {
        if (AskList.Count == 0 || actor.IsSubject) return;
        var d = c.Defines;
        if (ForeignSway.Held(c).Of(actor.Id) is { Count: > 0 } held)
        {
            InfluenceAsk bestAsk = null;
            var bestTarget = -1;
            var bestScore = 0f;
            for (var i = 0; i < held.Count; i++)
            {
                var target = c.NationById(held[i]);
                if (ForeignSway.StakeOf(target, actor.Id) is not { Tier: >= 2 }) continue;
                for (var k = 0; k < AskList.Count; k++)
                {
                    var ask = AskList[k];
                    if (ask.Result == InfluenceAsk.Counterweight || ask.AfterBackedCoupDays > 0 || !(ask.AiWeight > 0f)) continue;
                    if (Check(c, actor, target, ask, out _) != InfluenceRefusal.None) continue;
                    // A solvent, steady country refuses for next to nothing (Free, public knowledge): the computer
                    // does not ask it, so a refusal is never sought for its casus belli alone.
                    if (Free(c, target)) continue;
                    var readiness = Readiness(c, target, actor, ask);
                    if (readiness < ask.MinReadiness - MathF.Max(0f, d.InfluenceAiBluff)) continue;
                    var infamy = MathF.Max(0f, ask.BaseInfamy) * EraNorm(c, ask.EraNorm) * ask.PressureInfamy;
                    var score = ask.AiWeight * (1f + readiness - ask.MinReadiness) - infamy * MathF.Max(0f, d.InfluenceAiInfamyWeight) -
                                MathF.Max(0f, actor.Notoriety) / 100f;
                    if (score <= bestScore) continue;
                    bestScore = score;
                    bestAsk = ask;
                    bestTarget = target.Id;
                }
            }
            if (bestAsk is not null) Put(c, actor.Id, bestTarget, bestAsk.Id, out _);
        }
        AiCounterweight(c, actor);
    }

    /// <summary>
    /// The computer invites a counterweight (II.12) when a power holds at least InfluenceAiCounterweightStake
    /// in it and its readiness for that power's protection is above InfluenceAiCounterweightReadiness: a
    /// rival of that power among those present in it or its land neighbours, the strongest by places.
    /// </summary>
    /// <summary>
    /// The candidate if it may be invited and ranks above the best so far - more places, then the lower id,
    /// so the order the neighbours are read in (a set) never decides - else the best. No closure: no garbage a month.
    /// </summary>
    private static Nation Better(Campaign c, Nation actor, Nation power, InfluenceAsk counter, Nation other, Nation best)
    {
        if (other is null || other.Id == actor.Id || other.Id == power.Id) return best;
        if (best is not null)
        {
            var mine = ForeignSway.Places(other);
            var theirs = ForeignSway.Places(best);
            if (mine < theirs || (mine == theirs && other.Id >= best.Id)) return best;
        }
        return Check(c, actor, other, counter, out _) == InfluenceRefusal.None ? other : best;
    }

    private static void AiCounterweight(Campaign c, Nation actor)
    {
        var d = c.Defines;
        if (actor.IsSubject || ForeignSway.Largest(actor) is not { } holder || holder.Stake < d.InfluenceAiCounterweightStake) return;
        var power = c.NationById(holder.Actor);
        // II.12: a neighbour pressing on it (S >= 45), and not while an invitation is still answered or refused lately.
        if (power is null || !CampaignDiplomacy.SharesLandBorder(c, actor.MapIndex, power.MapIndex)) return;
        if (actor.DecisionAvailableDay.TryGetValue(CounterweightKey, out var until) && until > c.ElapsedDays) return;
        InfluenceAsk counter = null, protection = null;
        for (var k = 0; k < AskList.Count; k++)
        {
            if (counter is null && AskList[k].Result == InfluenceAsk.Counterweight) counter = AskList[k];
            if (protection is null && AskList[k].Result == InfluenceAsk.CreateSubject && AskList[k].FromSubjectKind.Length == 0) protection = AskList[k];
        }
        if (counter is null || protection is null) return;
        Nation best = null;
        if (actor.SwayStakes is { } stakes)
            for (var i = 0; i < stakes.Count; i++) best = Better(c, actor, power, counter, c.NationById(stakes[i].Actor), best);
        // The set itself, so its enumerator is a struct and nothing is boxed; Better ranks without its order.
        if (CampaignDiplomacy.Neighbours(c, actor.MapIndex) is HashSet<int> neighbours)
            foreach (var mapIndex in neighbours)
                best = Better(c, actor, power, counter, c.NationByMapIndex(mapIndex), best);
        // The readiness last, where it costs most: only a country with somebody to invite weighs it.
        if (best is not null && Readiness(c, actor, power, protection) > d.InfluenceAiCounterweightReadiness)
            Put(c, actor.Id, best.Id, counter.Id, out _);
    }
}

public static partial class ForeignSway
{
    /// <summary>
    /// The refusal calls the debts (II.12): the country pays back all it owes the power at once, whatever
    /// its treasury holds, and the power's programmes there other than its party's end - its money and its arms.
    /// </summary>
    internal static void CallDebt(Campaign c, Nation target, Nation asker, SwayStake stake)
    {
        if (stake.Lent > 0f)
        {
            Pay(target, asker, stake.Lent);
            stake.Lent = 0f;
            stake.DebtLeverage = 0f;
        }
        var keep = PartyMask();
        if ((stake.Programmes & ~keep) != 0) EndProgrammes(c, target, stake, ~keep, "influence_debts_called");
        stake.MilLeverage = false;
    }

    /// <summary>
    /// A counterweight invited (II.12): the invited power's stake in the asker rises by <paramref name="gain"/>
    /// (made if there is room), it guarantees the asker's independence, and it buys out what the asker owes
    /// the power that pressed on it, when its treasury holds it. The sphere's lead of 20 breaks at once.
    /// </summary>
    internal static void Counterweigh(Campaign c, Nation asker, Nation power, float gain)
    {
        var scratch = Scratch;
        var removedBefore = scratch.Removed.Count;
        var pressing = Largest(asker);
        var stake = StakeOf(asker, power.Id) ?? Admit(c, asker, power.Id, float.PositiveInfinity);
        if (stake is not null)
        {
            stake.Stake = MathF.Min(100f, stake.Stake + MathF.Max(0f, gain));
            if (pressing is not null && pressing.Actor != power.Id && pressing.Lent > 0f && power.Treasury >= pressing.Lent &&
                c.NationById(pressing.Actor) is { } creditor)
            {
                Pay(power, creditor, pressing.Lent);
                stake.Lent += pressing.Lent;
                pressing.Lent = 0f;
                pressing.DebtLeverage = 0f;
            }
        }
        new GuaranteeCommand { IssuerId = power.Id, TargetId = asker.Id }.Apply(c);
        Tiers(c.Defines, asker.SwayStakes);
        for (var i = scratch.Removed.Count - 1; i >= removedBefore; i--)
        {
            WritePairTerm(c, asker, scratch.Removed[i]);
            scratch.Removed.RemoveAt(i);
        }
    }
}
