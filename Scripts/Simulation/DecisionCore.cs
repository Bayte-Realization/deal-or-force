using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public enum DecisionKind
{
    EconomicStimulus,
    EducationReform,
    PublicHealthCampaign,
    AntiCorruptionDrive,
    EmergencyMobilisation,

    /// <summary>
    /// A decision whose whole consequence is written in `effects`. The five above are the
    /// ones the game shipped before decisions could be scripted at all; this is the one a
    /// mod uses, and the one the newer shipped decisions use, because a decision that
    /// needs a C# case is a decision only the base game can write.
    /// </summary>
    Scripted
}

public readonly record struct DecisionDefinition(
    string Id, string Name, string Description, int CooldownDays, float GdpCostShare, DecisionKind Kind)
{
    /// <summary>What has to be true of the country. Empty means "whenever it can be paid for".</summary>
    public ScriptedTrigger Trigger { get; init; }

    /// <summary>What it does, on top of whatever its <see cref="Kind"/> does.</summary>
    public ScriptedEffects.Effect Effect { get; init; }

    /// <summary>Told to the player when the trigger refuses.</summary>
    public string Unavailable { get; init; }

    /// <summary>The scripted score an AI weighs this with. Nothing declared means never.</summary>
    public string AiWillDo { get; init; }
    public IReadOnlyList<DecisionResourceCost> ResourceCosts { get; init; }
    /// <summary>Extra balances the AI retains after this optional purchase, not a player tax.</summary>
    public IReadOnlyList<DecisionResourceCost> AiResourceReserve { get; init; }
    public float? MinimumCost { get; init; }
    public DecisionChapter Chapter { get; init; }
}

public static class DecisionCatalog
{
    private static readonly DecisionDefinition[] Defaults =
    {
        new("economic_stimulus", "Economic stimulus",
            "Fund domestic demand and industrial orders. Immediate GDP and stability, paid from the treasury.",
            365, 0.0040f, DecisionKind.EconomicStimulus),
        new("education_reform", "National education reform",
            "Raise literacy and productivity; universities amplify the result over time.",
            730, 0.0025f, DecisionKind.EducationReform),
        new("public_health", "Public health campaign",
            "Improve living standards and population growth throughout the country.",
            540, 0.0018f, DecisionKind.PublicHealthCampaign),
        new("anti_corruption", "Anti-corruption drive",
            "Improve tax collection and state stability at a short-term administrative cost.",
            600, 0.0012f, DecisionKind.AntiCorruptionDrive),
        new("emergency_mobilisation", "Emergency mobilisation",
            "Restore frontline readiness during an active war, at a cost to stability and the economy.",
            180, 0.0020f, DecisionKind.EmergencyMobilisation)
    };
    private static readonly List<DecisionDefinition> Definitions = new();

    static DecisionCatalog() => ResetCatalog();

    public static void ResetCatalog()
    {
        // Decisions name triggers and effects out of the libraries as they are read.
        ScriptLibrary.EnsureLoaded();
        Definitions.Clear();
        if (!ModOverlayPolicy.IsActive || !ModOverlayPolicy.IsBasePathReplaced("common", "decisions"))
            Definitions.AddRange(Defaults);
        foreach (var document in GameDataLoader.DataDocuments("common", "decisions"))
            using (document)
            foreach (var entry in document.RootElement.EnumerateObject())
                Apply(entry.Name, entry.Value, null);
    }

    /// <summary>
    /// One decision, from the base game's folder or a mod's - they are read the same way,
    /// because they are the same thing.
    ///
    /// `kind` used to be required, and a decision without one was skipped in silence: a
    /// mod could rename the five decisions the game compiled and could not write a sixth.
    /// A decision with an `effects` block needs no kind at all now, which is the whole
    /// point of having the block.
    /// </summary>
    public static bool Apply(string id, JsonElement value, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(id) || value.ValueKind != JsonValueKind.Object)
        {
            errors?.Add($"decision '{id}': expected an object.");
            return false;
        }
        if (GameDataLoader.IsRemoved(value, $"common/decisions:{id}"))
        {
            Definitions.RemoveAll(definition => string.Equals(definition.Id, id, StringComparison.OrdinalIgnoreCase));
            return true;
        }

        string Text(string key) =>
            value.TryGetProperty(key, out var found) && found.ValueKind == JsonValueKind.String
                ? found.GetString()
                : null;

        var declared = Text("kind");
        var previousIndex = Definitions.FindIndex(definition => string.Equals(definition.Id, id, StringComparison.OrdinalIgnoreCase));
        var previous = previousIndex >= 0 ? Definitions[previousIndex] : default;
        var floor = previous.MinimumCost;
        if (value.TryGetProperty("minimum_cost", out var minimum))
        {
            if (minimum.ValueKind == JsonValueKind.Null) floor = null;
            else if (minimum.ValueKind == JsonValueKind.Number && minimum.TryGetSingle(out var money) &&
                     float.IsFinite(money) && money >= 0f) floor = money;
            else { errors?.Add($"decision '{id}': minimum_cost must be a nonnegative amount."); return false; }
        }
        var chapter = previous.Chapter;
        if (value.TryGetProperty("chapter", out var stage) &&
            !DecisionChapter.TryRead(id, stage, errors, out chapter)) return false;
        int? cooldown = null;
        if (value.TryGetProperty("cooldown_days", out var duration))
        {
            if (duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt32(out var days))
            { errors?.Add($"decision '{id}': cooldown_days must be an integer."); return false; }
            cooldown = days;
        }
        if (chapter is not null && !chapter.CoversWindow(cooldown ?? (previousIndex >= 0 ? previous.CooldownDays : 365)))
        {
            errors?.Add($"decision '{id}': cooldown_days must cover the entire chapter date range.");
            return false;
        }
        IReadOnlyList<DecisionResourceCost> resources = null, reserve = null;
        if (value.TryGetProperty("resource_costs", out var resourceBody) &&
            !DecisionResources.Parse(resourceBody, "decision '" + id + "' resource_costs", errors, out resources)) return false;
        if (value.TryGetProperty("ai_resource_reserve", out var reserveBody) &&
            !DecisionResources.Parse(reserveBody, "decision '" + id + "' ai_resource_reserve", errors, out reserve)) return false;
        DecisionKind kind;
        if (string.IsNullOrWhiteSpace(declared)) kind = previousIndex >= 0 ? Definitions[previousIndex].Kind : DecisionKind.Scripted;
        else if (!Enum.TryParse(declared, true, out kind))
        {
            errors?.Add($"decision '{id}': unknown kind '{declared}'.");
            return false;
        }

        if (!Override(id, Text("name"), Text("description"), cooldown,
                value.TryGetProperty("gdp_cost_share", out var cost) && cost.TryGetSingle(out var share)
                    ? share
                    : null,
                kind))
        {
            errors?.Add($"decision '{id}': invalid values.");
            return false;
        }

        var index = Definitions.FindIndex(definition =>
            string.Equals(definition.Id, id, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;

        var trigger = value.TryGetProperty("trigger", out var condition)
            ? ScriptedTrigger.Parse(condition, $"decision '{id}'", errors)
            : null;
        var effect = value.TryGetProperty("effects", out var effects)
            ? ScriptedEffects.Parse(effects, $"decision '{id}'", errors)
            : null;

        Definitions[index] = Definitions[index] with
        {
            Trigger = trigger ?? Definitions[index].Trigger,
            Effect = effect ?? Definitions[index].Effect,
            Unavailable = Text("unavailable") ?? Definitions[index].Unavailable,
            AiWillDo = Text("ai_will_do") ?? Definitions[index].AiWillDo,
            MinimumCost = floor,
            Chapter = chapter,
            ResourceCosts = resources ?? Definitions[index].ResourceCosts,
            AiResourceReserve = reserve ?? Definitions[index].AiResourceReserve
        };
        return true;
    }

    public static IReadOnlyList<DecisionDefinition> All => Definitions;
    public static DecisionDefinition? Find(string id)
    {
        foreach (var definition in Definitions)
            if (string.Equals(definition.Id, id, StringComparison.Ordinal)) return definition;
        return null;
    }

    public static bool Override(string id, string name, string description, int? cooldownDays,
        float? gdpCostShare, DecisionKind kind)
    {
        if (string.IsNullOrWhiteSpace(id) || cooldownDays is <= 0 || gdpCostShare is < 0f) return false;
        var index = Definitions.FindIndex(definition => string.Equals(definition.Id, id, StringComparison.OrdinalIgnoreCase));
        var current = index >= 0 ? Definitions[index] : new DecisionDefinition(id, id, "", 365, 0.001f, kind);
        var updated = current with
        {
            Name = string.IsNullOrWhiteSpace(name) ? current.Name : name,
            Description = string.IsNullOrWhiteSpace(description) ? current.Description : description,
            CooldownDays = cooldownDays ?? current.CooldownDays,
            GdpCostShare = gdpCostShare ?? current.GdpCostShare,
            Kind = kind
        };
        if (index >= 0) Definitions[index] = updated;
        else Definitions.Add(updated);
        return true;
    }

    public static float Cost(Nation nation, DecisionDefinition definition) =>
        Math.Max(definition.MinimumCost ?? 0.05f, nation.Gdp * definition.GdpCostShare);

    // A programme paid for in kind has no cash requirement, including during a deficit.
    internal static bool CanPay(Nation nation, DecisionDefinition definition)
    {
        var amount = Cost(nation, definition);
        return float.IsFinite(amount) && float.IsFinite(nation.Treasury) &&
            (amount == 0 || amount > 0 && nation.Treasury >= amount);
    }

    public static bool Visible(Campaign campaign, Nation nation, DecisionDefinition d) =>
        d.Chapter is null || d.Chapter.Visible(campaign, nation);

    public static string BlockReason(Campaign campaign, Nation nation, DecisionDefinition definition)
    {
        if (!campaign.FeatureEnabled("decisions")) return Loc.Get("This mechanic is disabled in this scenario.");
        if (definition.Chapter is { } stage)
        {
            if (!stage.Visible(campaign, nation)) return Loc.Get("early.closed");
            if (nation.DecisionAvailableDay.ContainsKey(definition.Id)) return Loc.Get("early.done");
            int days = stage.Wait(campaign, nation);
            if (days > 0) return Loc.Format("early.wait", days);
            if (!stage.HasConsent(campaign, nation)) return Loc.Get("estates.refused");
        }
        if (nation.DecisionAvailableDay.GetValueOrDefault(definition.Id) > campaign.ElapsedDays)
            return $"Available in {nation.DecisionAvailableDay[definition.Id] - campaign.ElapsedDays} days";
        if (!CanPay(nation, definition)) return "Insufficient treasury";
        var resourceRefusal = DecisionResources.Refusal(nation, definition);
        if (resourceRefusal.Length > 0) return resourceRefusal;
        if (definition.Kind == DecisionKind.EmergencyMobilisation && !AtWar(campaign, nation))
            return "Requires an active war";
        if (definition.Trigger is { IsEmpty: false } && !definition.Trigger.Matches(campaign, nation))
            return string.IsNullOrWhiteSpace(definition.Unavailable)
                ? "The country is not in a position to do this"
                : definition.Unavailable;
        if (NoDraftRoom(campaign, nation, definition)) return Loc.Get("service_pool.full");
        return "";
    }

    /// <summary>
    /// Whether a decision may be taken, without saying why not.
    ///
    /// The same tests as the reason above, and it is separate because of who asks. A player
    /// asks once, of one decision, and wants the sentence. Two hundred and sixty cabinets
    /// ask it of every decision they have, every month, and throw the sentence away - and
    /// the first test writes a fresh "available in 214 days" for every decision on cooldown,
    /// which is most of them, most of the time. That was fourteen megabytes of prose a
    /// simulated year, composed for nobody.
    /// </summary>
    public static bool IsBlocked(Campaign campaign, Nation nation, DecisionDefinition definition) =>
        !campaign.FeatureEnabled("decisions") || nation.DecisionAvailableDay.GetValueOrDefault(definition.Id) > campaign.ElapsedDays ||
        !CanPay(nation, definition) ||
        !DecisionResources.CanAfford(nation, definition) ||
        IsBlockedAfterCost(campaign, nation, definition, nationInWar: null);

    /// <summary>Remaining checks after the cabinet already verified feature, cooldown, cash and resources.</summary>
    internal static bool IsBlockedAfterCost(Campaign campaign, Nation nation, DecisionDefinition definition, bool? nationInWar) =>
        (definition.Chapter is { } stage && (!stage.Visible(campaign, nation) ||
            nation.DecisionAvailableDay.ContainsKey(definition.Id) || stage.Wait(campaign, nation) > 0 ||
            !stage.HasConsent(campaign, nation))) ||
        (definition.Kind == DecisionKind.EmergencyMobilisation && !(nationInWar ?? AtWar(campaign, nation))) ||
        (definition.Trigger is { IsEmpty: false } && !definition.Trigger.Matches(campaign, nation)) ||
        NoDraftRoom(campaign, nation, definition);

    // The trigger checks for an empty reserve. It cannot see that everyone else may
    // already be serving. Do not spend money, points or cooldown on an impossible draft.
    private static bool NoDraftRoom(Campaign campaign, Nation nation, DecisionDefinition definition)
    {
        if (definition.Id != "conscription_drive" || !ServicePool.Enabled(campaign) ||
            nation.Movement is not null || definition.Effect is null)
            return false;
        var entries = definition.Effect.Entries;
        for (var i = 0; i < entries.Count; i++)
            if (entries[i].Value > 0f && string.Equals(entries[i].Key, "manpower", StringComparison.OrdinalIgnoreCase))
                return ServicePool.Room(campaign, nation) < 1;
        return false;
    }

    /// <summary>By hand: Wars.Any(lambda) captures the nation and allocates to say so.</summary>
    private static bool AtWar(Campaign campaign, Nation nation)
    {
        foreach (var war in Warfare.OpenWars(campaign))
        {
            if (!war.Ended && war.Involves(nation.Id)) return true;
        }
        return false;
    }
}

public sealed class TakeDecisionCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public string DecisionId { get; init; } = "";

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var nation = campaign.NationById(IssuerId);
        var definition = DecisionCatalog.Find(DecisionId);
        if (nation is null || definition is null ||
            DecisionCatalog.BlockReason(campaign, nation, definition.Value).Length > 0) return;

        var item = definition.Value;
        DecisionResources.Spend(nation, item);
        { var ledgerBefore = nation.Treasury; nation.Treasury -= DecisionCatalog.Cost(nation, item); MoneyLedger.Book(nation, MoneyFlow.EventsAndDecisions, nation.Treasury - ledgerBefore); }
        nation.DecisionAvailableDay[item.Id] = campaign.ElapsedDays + item.CooldownDays;
        campaign.Chronicle.Record(campaign, "decision_taken", nation.Id, subject: item.Name, isPublic: false);
        switch (item.Kind)
        {
            case DecisionKind.EconomicStimulus:
                nation.Gdp *= 1.006f;
                nation.Stability = M.Clamp01(nation.Stability + 0.015f);
                nation.ConstructionCapacity += 0.12f;
                break;
            case DecisionKind.EducationReform:
                nation.Literacy = M.Clamp01(nation.Literacy + 0.018f);
                nation.Productivity += 0.014f;
                foreach (var state in campaign.StatesOf(nation))
                    state.Literacy = M.Clamp01(state.Literacy + 0.012f);
                break;
            case DecisionKind.PublicHealthCampaign:
                nation.StandardOfLiving = M.Clamp01(nation.StandardOfLiving + 0.018f);
                foreach (var state in campaign.StatesOf(nation))
                    state.StandardOfLiving = M.Clamp01(state.StandardOfLiving + 0.014f);
                break;
            case DecisionKind.AntiCorruptionDrive:
                nation.Stability = M.Clamp01(nation.Stability + 0.025f);
                break;
            case DecisionKind.EmergencyMobilisation:
                nation.Stability = M.Clamp01(nation.Stability - 0.025f);
                nation.WarSupport = M.Clamp01(nation.WarSupport + 0.08f);
                nation.Gdp *= 0.998f;
                var servicePool = ServicePool.Enabled(campaign);
                var available = servicePool ? ServicePool.AvailableNow(campaign, nation) : 0f;
                var armies = campaign.Armies;
                for (var ai = 0; ai < armies.Count; ai++)
                {
                    var army = armies[ai];
                    if (army.NationId != nation.Id) continue;
                    // A formation under fire can reorganise only if the
                    // mobilisation can reach it. Keep the existing readiness
                    // benefit between battles, including for isolated troops.
                    if (army.InBattle && !MobilisationCanReach(army)) continue;
                    army.Organisation = M.Clamp01(army.Organisation + 0.22f);
                    if (!servicePool && army.SowingLeave > 0) continue;
                    if (!servicePool) army.Strength = M.Clamp01(army.Strength + 0.08f);
                    else if (available >= 1f) available -= ReinforceFromReserve(army, nation, available);
                }
                break;
        }

        // Whatever the decision says in data, on top of whatever its kind does in code.
        // A scripted decision has no kind and this is all of it.
        item.Effect?.ApplyDecision(campaign, nation);
        campaign.MarkStrategicChange();
    }

    private static bool MobilisationCanReach(Army army) =>
        !army.CutOff && army.EmbarkedFleetId < 0 && army.LentById < 0 &&
        army.ContractUntilDay < 0 && army.Divisions > 0f && army.SupplyLevel >= 0.22f;

    // Pay only for whole replacements actually admitted. Organisation is a separate
    // benefit of the decision and does not manufacture soldiers for isolated units.
    private static int ReinforceFromReserve(Army army, Nation nation, float available)
    {
        if (army.InBattle || !MobilisationCanReach(army) || army.Strength >= 1f) return 0;
        var complement = army.Divisions * MilitaryBootstrap.DivisionSize;
        var gap = Math.Max(0, army.MaxPersonnel - army.Personnel);
        if (army.SowingLeave > 0) gap = Math.Min(gap, (int)army.ReplacementRoom);
        var request = complement * MathF.Min(0.08f, 1f - army.Strength);
        var sent = (int)MathF.Floor(MathF.Min(available, MathF.Min(gap, request)));
        if (sent <= 0) return 0;
        nation.ManpowerReserve -= sent;
        army.Personnel += sent;
        army.Strength = M.Clamp01(army.Strength + sent / complement);
        nation.ReinforcedLastWeek += sent;
        return sent;
    }
}
