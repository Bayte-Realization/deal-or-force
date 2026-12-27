using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public enum PeaceTerms
{
    Ceasefire,
    WhitePeace,
    WarReparations,
    TradeConcessions,
    DemilitarizedSettlement,
    EnforceWarGoal,
    EnforceDemands,
    Capitulate,
    // Keep saved numeric terms stable. New ones are appended.
    StatusQuo,
    FieldVictory
}


/// <summary>
/// What one standing settlement is worth and what it takes to get it.
///
/// Everything here is a number or a sentence; what the term actually does when it is signed
/// is <see cref="PeaceNegotiation.Resolve"/>, and that stays in code because restoring a
/// control map is an operation rather than a figure.
/// </summary>
public readonly record struct PeaceTermDefinition(
    string Description,
    float Cost,
    float AcceptanceBase,
    float ScoreWeight,
    int MinimumDays,
    float MinimumAcceptance);

/// <summary>
/// The standing terms, out of `common/peace_terms`.
///
/// The eight are fixed - each one is an operation the simulation knows how to carry out, and
/// a ninth invented in a file would have nothing to do - but every number and every sentence
/// about them is data. A balance mod that thinks a white peace should be free, or that
/// nobody should be able to propose anything in the first year of a war, writes a file.
/// </summary>
public static class PeaceTermCatalog
{
    private static readonly Dictionary<PeaceTerms, PeaceTermDefinition> Definitions = new();

    private static readonly Dictionary<PeaceTerms, PeaceTermDefinition> Defaults = new()
    {
        [PeaceTerms.Ceasefire] = new(
            "An armistice on the line: troops stay in the regions they hold, no border moves - a frozen conflict.",
            0f, 62f, 0.45f, 30, 50f),
        [PeaceTerms.WhitePeace] = new(
            "Pre-war borders and a four-year truce, with no victor or indemnity.",
            5f, 50f, 0.65f, 120, 50f),
        [PeaceTerms.WarReparations] = new(
            "Pre-war borders plus an immediate economy-scaled indemnity.",
            24f, 14f, 0.90f, 60, 50f),
        [PeaceTerms.TradeConcessions] = new(
            "Pre-war borders, an indemnity and a compelled bilateral trade agreement.",
            30f, 8f, 0.98f, 90, 50f),
        [PeaceTerms.DemilitarizedSettlement] = new(
            "Pre-war borders while the defeated armed forces surrender equipment and cohesion.",
            46f, 0f, 1.04f, 0, 50f),
        [PeaceTerms.EnforceWarGoal] = new(
            "Keep secured provinces inside the declared strategic objective.",
            55f, 6f, 1.08f, 0, 50f),
        [PeaceTerms.EnforceDemands] = new(
            "Keep every secured occupation, evacuating exposed advances.",
            78f, -4f, 1.22f, 0, 50f),
        [PeaceTerms.Capitulate] = new(
            "Unconditional surrender under the current occupation map.",
            100f, 100f, 0f, 0, 0f),
        [PeaceTerms.StatusQuo] = new(
            "Each side keeps the enemy ground it holds, drawn into a border, and a four-year truce: the peace of a war nobody is winning.",
            12f, 50f, 0.35f, 365, 50f),
        [PeaceTerms.FieldVictory] = new("field_victory.terms", 0f, 100f, 0f, 90, 100f)
    };

    static PeaceTermCatalog() => ResetCatalog();

    public static IEnumerable<PeaceTerms> All => Defaults.Keys;

    public static PeaceTermDefinition Of(PeaceTerms terms) =>
        Definitions.TryGetValue(terms, out var found) ? found : Defaults[terms];

    public static void ResetCatalog(List<string> errors = null)
    {
        Definitions.Clear();
        foreach (var entry in Defaults) Definitions[entry.Key] = entry.Value;
        foreach (var document in GameDataLoader.DataDocuments("common", "peace_terms"))
            using (document)
                Merge(document.RootElement, errors);
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        if (root.TryGetProperty("terms", out var terms) && terms.ValueKind == JsonValueKind.Object)
            root = terms;

        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object) continue;
            if (!Enum.TryParse<PeaceTerms>(entry.Name, true, out var kind))
            {
                errors?.Add($"common/peace_terms: '{entry.Name}' is not one of the standing terms. " +
                            $"They are: {string.Join(", ", Defaults.Keys)}.");
                continue;
            }

            var current = Of(kind);
            Definitions[kind] = current with
            {
                Description = Text(entry.Value, "description") ?? current.Description,
                Cost = Number(entry.Value, "cost") ?? current.Cost,
                AcceptanceBase = Number(entry.Value, "acceptance_base") ?? current.AcceptanceBase,
                ScoreWeight = Number(entry.Value, "war_score_weight") ?? current.ScoreWeight,
                MinimumDays = Whole(entry.Value, "minimum_days") ?? current.MinimumDays,
                MinimumAcceptance = Number(entry.Value, "minimum_acceptance") ?? current.MinimumAcceptance
            };
        }
    }

    private static string Text(JsonElement value, string key) =>
        value.TryGetProperty(key, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() : null;

    private static float? Number(JsonElement value, string key) =>
        value.TryGetProperty(key, out var element) && element.TryGetSingle(out var number) ? number : null;

    private static int? Whole(JsonElement value, string key) =>
        value.TryGetProperty(key, out var element) && element.TryGetInt32(out var number) ? number : null;
}

public static partial class PeaceNegotiation
{
    /// <summary>
    /// Checks whether all non-water provinces owned by <paramref name="nation"/> are controlled
    /// by nations opposing <paramref name="nation"/> in <paramref name="war"/>, with ownedLand > 0.
    /// Completely zero-alloc.
    /// </summary>
    public static bool IsTotallyOccupiedInWar(Campaign campaign, StrategicWar war, Nation nation)
    {
        if (campaign?.ProvinceMap is null || war is null || war.Ended || nation is null) return false;
        var map = campaign.ProvinceMap;
        var controls = campaign.ProvinceController;
        if (controls is null) return false;
        var provCount = map.ProvinceCount;
        var ownedLand = 0;
        var nationMapIndex = nation.MapIndex;

        for (var p = 1; p <= provCount; p++)
        {
            if (map.ProvinceToNation[p] != nationMapIndex) continue;
            if (map.IsWater(p)) continue;
            ownedLand++;
            var controllerMapIndex = controls[p];
            if (controllerMapIndex == nationMapIndex) return false;
            var controller = campaign.NationByMapIndex(controllerMapIndex);
            if (controller is null || !war.Opposes(nation.Id, controller.Id)) return false;
        }
        return ownedLand > 0;
    }

    public static float DemandCost(PeaceTerms terms) => PeaceTermCatalog.Of(terms).Cost;

    public static string Description(PeaceTerms terms) => Loc.Get(PeaceTermCatalog.Of(terms).Description);

    public static float Acceptance(Campaign campaign, StrategicWar war, int proposerId, PeaceTerms terms)
    {
        if (war is null || war.Ended || !war.Involves(proposerId)) return 0f;
        if (terms == PeaceTerms.FieldVictory)
            return FieldVictory.Read(campaign, war, proposerId).Ready ? 100f : 0f;
        if (terms == PeaceTerms.Capitulate) return 100f;
        if (terms == PeaceTerms.WhitePeace && WarWeariness.NoContactPeaceReady(campaign, war)) return 100f;
        if (campaign?.Defines is { ForcePeaceOnTotalOccupationOrFullScore: true })
        {
            var responderId = war.EnemyLeaderOf(proposerId);
            var responder = campaign.NationById(responderId);
            var responderScore = war.IsAttacking(responderId) ? war.WarScore : -war.WarScore;
            if ((responderScore <= -99.5f && (!war.CivilConflict || war.Stalled)) ||
                (responder is not null && IsTotallyOccupiedInWar(campaign, war, responder)))
                return 100f;
        }
        // The line as the border, offered to a side with a computer's member of the war of the weak
        // that would keep nothing by it and still fights on: it would be signed out of existence
        // (Factions.SideKeepsNothingByTheLine). Not past the five years at which the world ends any
        // war (WarWeariness.ExhaustionPeaceDue): that end is the guard against a
        // war that never ends, and it is drawn on the line like any deadlock.
        if (terms == PeaceTerms.StatusQuo && campaign.ElapsedDays - war.StartedDay < campaign.Defines.PeaceForcedEndDays &&
            Factions.SideKeepsNothingByTheLine(campaign, war, !war.IsAttacking(proposerId))) return 0f;

        // Which side is proposing, not which country started it: in a coalition war an ally
        // proposing terms is proposing them for its whole side.
        var attacking = war.IsAttacking(proposerId);
        var proposerScore = attacking ? war.WarScore : -war.WarScore;
        var responderSupport = attacking ? war.DefenderWarSupport : war.AttackerWarSupport;
        var duration = campaign.ElapsedDays - war.StartedDay;
        var defines = campaign.Defines;
        var exhaustion = (1f - responderSupport) * defines.PeaceExhaustionWeight;
        var timePressure = MathF.Min(defines.PeaceTimePressureCap,
            duration / MathF.Max(1f, defines.PeaceTimePressureDays));

        var definition = PeaceTermCatalog.Of(terms);
        // A civil war does not tire the way a war between states does, and the side that is
        // winning it does not settle for the line: every civil war of 2024 was ending in a white
        // peace around its nine-hundredth day, the junta at -40 included, because two years of
        // time pressure buy any compromise. The winner's resolve grows with its lead.
        var winnerResolve = 0f;
        if (war.CivilConflict)
        {
            timePressure *= defines.CivilWarTimePressureShare;
            // Only against terms that hand ground back: conceding the line is not.
            if (proposerScore < 0f && terms is not (PeaceTerms.Capitulate or PeaceTerms.StatusQuo))
                winnerResolve = -proposerScore * defines.CivilWarWinnerResolve;
        }
        // And the weariness of a long war, on both sides of it (WarWeariness) - less, for a state
        // winning back its own breakaway, whatever it is offered short of the ground (Reintegration).
        var score = M.Clamp(definition.AcceptanceBase + proposerScore * definition.ScoreWeight - winnerResolve +
                       exhaustion + timePressure + WarWeariness.Weariness(campaign, war) -
                       Reintegration.CompromisePenalty(campaign, war, proposerId, terms) -
                       Escalation.SunkCost(campaign, war) - WarAimResolve(campaign, war, proposerId, terms), 0f, 100f);
        // A government nobody plays answers through the agreeableness game option.
        return campaign.NationById(war.EnemyLeaderOf(proposerId)) is { IsHuman: false } ? AiTemper.Accepting(campaign, score) : score;
    }

    private static float WarAimResolve(Campaign campaign, StrategicWar war, int proposerId, PeaceTerms terms)
    {
        // Only a compromise proposed by the LOSING side asks the winning AI to give up
        // an achievable aim. A human still decides explicitly; capitulation is never blocked.
        if (terms is not (PeaceTerms.Ceasefire or PeaceTerms.WhitePeace or PeaceTerms.StatusQuo)) return 0;
        var score = war.IsAttacking(proposerId) ? war.WarScore : -war.WarScore;
        var responder = campaign.NationById(war.EnemyLeaderOf(proposerId));
        if (score >= 0 || responder is null || campaign.IsHumanControlled(responder) ||
            !AiStatecraft.ShouldPressWarAim(campaign, responder, war)) return 0;
        var penalty = campaign.Defines.AiWarAimResolvePenalty;
        if (!float.IsFinite(penalty)) penalty = 70f;
        penalty = Math.Clamp(penalty, 0f, 100f);

        var duration = campaign.ElapsedDays - war.StartedDay;
        // How much the war's own length and exhaustion discount the resolve - pure arithmetic,
        // now in Scripts/Rules/PeaceRules.fs and called through the same hook as the peace graph
        // rules. The managed form stays here as the fallback the differential harness compares
        // against, so the two can never drift apart unnoticed.
        var weariness = WarWeariness.Weariness(campaign, war);
        var statusQuo = terms == PeaceTerms.StatusQuo;
        var responderOccupied = 0f;
        if (statusQuo)
        {
            var other = war.IsAttacking(responder.Id) ? war.DefenderOccupiedValue : war.AttackerOccupiedValue;
            responderOccupied = other;
        }
        var stalemateDiscount = PeaceRulesHook.TryStalemate(duration, statusQuo, war.Stalled,
            weariness, responderOccupied, out var fromRules)
            ? fromRules
            : ManagedStalemateDiscount(duration, statusQuo, war.Stalled, weariness, responderOccupied);

        return MathF.Max(0f, penalty * (1f - stalemateDiscount));
    }

    /// <summary>
    /// The managed form of the stalemate discount: what the game runs when the F# rules library
    /// did not load, and the oracle the differential test compares the F# against.
    /// </summary>
    internal static float ManagedStalemateDiscount(int durationDays, bool statusQuo, bool stalled,
        float weariness, float responderOccupied)
    {
        var stalemateDiscount = 0f;
        if (durationDays > 365)
        {
            var years = (durationDays - 365f) / 365f;
            stalemateDiscount = statusQuo ? MathF.Min(0.85f, years * 0.35f) : MathF.Min(0.60f, years * 0.20f);
        }
        if (stalled)
            stalemateDiscount = MathF.Max(stalemateDiscount, statusQuo ? 0.65f : 0.40f);
        var wearinessDiscount = weariness / 100f * 0.5f;
        stalemateDiscount = MathF.Min(0.90f, stalemateDiscount + wearinessDiscount);
        if (statusQuo && responderOccupied > 0.02f)
            stalemateDiscount = MathF.Max(stalemateDiscount, 0.50f + MathF.Min(0.40f, responderOccupied));
        return MathF.Max(0f, stalemateDiscount);
    }

    public static string HardBlockReason(Campaign campaign, StrategicWar war, int nationId, PeaceTerms terms)
    {
        if (campaign is null || war is null || war.Ended || !war.Involves(nationId)) return Loc.Get("No active war");

        // The same hard gates for every term (objective and minimum duration), shared by
        // proposing a settlement and signing a menu offer the other side already proposed.
        var definition = PeaceTermCatalog.Of(terms);
        if (terms == PeaceTerms.EnforceWarGoal && war.ClaimedStateMapIndex < 0)
            return Loc.Get("This war has no territorial objective");

        var fought = campaign.ElapsedDays - war.StartedDay;
        if (definition.MinimumDays > 0 && fought < definition.MinimumDays)
            return Loc.Format("The war has not lasted {0} days", definition.MinimumDays);
        if (terms == PeaceTerms.FieldVictory)
        {
            var report = FieldVictory.Read(campaign, war, nationId);
            if (!report.Ready) return FieldVictory.Requirement(campaign, report);
        }
        return "";
    }

    public static string BlockReason(Campaign campaign, StrategicWar war, int nationId, PeaceTerms terms)
    {
        var hard = HardBlockReason(campaign, war, nationId, terms);
        if (hard.Length > 0) return hard;

        var definition = PeaceTermCatalog.Of(terms);
        var acceptance = Acceptance(campaign, war, nationId, terms);
        if (definition.MinimumAcceptance > 0f && acceptance < definition.MinimumAcceptance)
            return Loc.Format("Opponent acceptance {0}% (requires {1}%)",
                acceptance.ToString("0"), definition.MinimumAcceptance.ToString("0"));
        return "";
    }

    /// <summary>
    /// Whether a province belongs to somebody this country fought in this war - the only
    /// ground a peace can hand it.
    ///
    /// A treaty that lets each side keep what it holds let it keep whatever it held,
    /// including its own allies' land: a province retaken from the enemy by a friend's army
    /// was that friend's to keep. That is how Brazil came out of a war fought beside Austria
    /// owning Lower Austria. What a country holds of a friend's goes back to the friend.
    /// </summary>
    internal static bool EnemyGround(Campaign campaign, StrategicWar war, int province, int nationId)
    {
        var owner = NavalOperations.NationAt(campaign, campaign.ProvinceMap.ProvinceToNation[province]);
        return owner is not null && war.Opposes(nationId, owner.Id);
    }

    /// <summary>
    /// Whether the peace of a deadlock (<see cref="PeaceTerms.StatusQuo"/>) signed today would
    /// leave this side owning no province at all: every holder's enemy ground drawn into a
    /// border exactly as <see cref="Resolve"/> draws it - tidied, then rounded to whole regions
    /// (PeaceShape.SettleProvinces) - and nothing of its own either kept or gained. A read.
    ///
    /// Holding a province is not the same as keeping one. The rounding hands a region to whoever
    /// holds most of it, so the Arakan Army, with eight formations and four provinces held inside
    /// Myanmar's regions, signed "each side keeps the ground it held" and owned nothing the next
    /// morning (SimBench 730 --pockets, seed 20260830, 17 November 2026).
    /// </summary>
    internal static bool StatusQuoLeavesNothing(Campaign campaign, StrategicWar war, Nation side)
    {
        if (campaign?.ProvinceMap is null || campaign.ProvinceController is null || war is null || side is null) return false;
        return new StatusQuoSettlement(campaign, war).LeavesNothing(side);
    }

    internal static List<int> SettleOccupation(Campaign campaign, StrategicWar war, List<int> held, Nation holder,
        out bool reserved)
    {
        var regions = PeaceConference.Tidy(campaign, war, held, holder.MapIndex);
        var settled = PeaceShape.SettleProvinces(campaign, war, regions, holder);
        settled.RemoveAll(p => !PeaceOccupation.MaySettle(campaign, war, p));
        reserved = false;
        if (settled.Count > 0 && PeaceAnnexation.LimitedFrontier(campaign, war))
        {
            var allowed = settled.ToHashSet();
            reserved = PeaceAnnexation.KeepLastRegion(campaign, war, allowed);
            if (reserved) settled.RemoveAll(p => !allowed.Contains(p));
        }
        return settled;
    }
}

public sealed class ProposePeaceCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int WarId { get; init; }
    public PeaceTerms Terms { get; init; }
    public ulong? ReviewedBorder { get; init; }
    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var war = campaign.Wars.FirstOrDefault(candidate => candidate.Id == WarId);
        if (war is not { Ended: false } || !war.Involves(IssuerId) || !Enum.IsDefined(Terms)) return;
        if (ReviewedBorder is { } revision &&
            !PeaceReview.StillCurrent(campaign, war, IssuerId, Terms, revision)) return;
        var proposer = campaign.NationById(IssuerId);
        var opponent = campaign.NationById(war.EnemyLeaderOf(IssuerId));
        PeaceOffers.Put(campaign, war, proposer, opponent, Terms);
    }
}
