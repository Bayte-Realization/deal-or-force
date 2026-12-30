using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

/// <summary>
/// What a country's technologies, its national spirits, its form of government, its ideology
/// and its cabinet's focus add up to, key by key - the numbers a Paradox game calls modifiers:
/// "Construction speed: +15 %", "Division attack: +5 %".
///
/// There was one source of them, research, read in six places. A national spirit could only
/// nudge a quantity a little every week (`effects`, the drifts), a government only drift its
/// stability, so nothing in the game could say "while the war economy lasts, factories are
/// built faster" - and a mod had nowhere to say it either. Now every one of those sources may
/// carry a `modifiers` block written in the keys below, and the simulation reads the sum
/// wherever the thing it modifies is worked out.
///
/// A key is a share: 0.10 is ten per cent more of whatever the key names, -0.10 ten per cent
/// less. The weekly keys are the exception - they are points a week, the way the governments'
/// own drifts already are. The keys themselves are fixed, because each is a question the
/// simulation has to be written to ask; what is open is who carries them and how much.
/// </summary>
public static class NationalModifiers
{
    /// <summary>One key: its id, what a tooltip calls it, what it does, and which way is good.</summary>
    public sealed record Key(string Id, string Name, string Help, bool HigherIsBetter = true, bool Weekly = false);

    public static readonly IReadOnlyList<Key> Keys = new Key[]
    {
        // The economy.
        new("output", "Output", "What the country's farms, mines and factories produce."),
        new("research_speed", "Research speed", "Research points a week."),
        new("construction_speed", "Construction speed", "How fast a building goes up: its build time is divided by one plus this."),
        new("construction_cost", "Construction cost", "What a building costs to put up.", HigherIsBetter: false),
        new("tax_efficiency", "Tax efficiency", "How much of what the taxes ask for actually arrives."),
        new("trade_reach", "Trade reach", "How far the country's goods travel, in the same shares as ports and railways add."),
        new("reconstruction_speed", "Reconstruction speed", "How fast regions the war has wrecked are rebuilt."),
        new("credit_capacity", "Credit capacity", "Sustainable sovereign borrowing capacity."),
        new("borrowing_cost", "Borrowing cost", "Sovereign risk premium, not the central bank policy rate.", HigherIsBetter: false),
        new("movement_activity", "Civic mobilisation", "How readily regional grievances organise into civic movements."),
        new("assimilation", "Assimilation", "How fast the country's minorities adopt the culture around them: its own, where its people live."),
        new("settlement", "Settlement", "Settlers of the country's own people sent into its regions where they are few."),
        // The army.
        new("army_attack", "Division attack", "The fire a division puts down in an attack."),
        new("army_defense", "Division defence", "The fire a division puts down holding ground."),
        new("army_speed", "Division speed", "How fast a division marches."),
        new("supply", "Supply", "Supply throughput along the country's lines."),
        new("organisation_recovery", "Organisation recovery", "How fast a division out of battle gets its organisation back."),
        new("entrenchment_speed", "Entrenchment speed", "How fast a division standing still digs in."),
        new("reinforcement_rate", "Reinforcement rate", "Replacements a day: men and equipment sent to divisions under strength."),
        new("recruitment_speed", "Training speed", "How fast new divisions are trained: the training time is divided by one plus this."),
        new("recruitment_cost", "Training cost", "What a new division costs to raise.", HigherIsBetter: false),
        new("support_losses", "Long-range losses", "Strength long-range formations lose over a defended front.", HigherIsBetter: false),
        new("support_recovery", "Long-range recovery", "How fast worn long-range formations are brought back to strength."),
        new("militia_readiness", "Militia readiness", "How quickly a threatened region raises its own militia."),
        new("deterrence", "Deterrence", "The standing of a power no neighbour attacks directly: a war between two holders is priced out of the arithmetic."),
        // The navy.
        new("naval_speed", "Fleet speed", "How fast a fleet sails."),
        new("shipbuilding_speed", "Shipbuilding speed", "How fast the yards lay down and finish hulls."),
        // The country, a little every week.
        new("stability_weekly", "Stability a week", "Added to stability every week, in points.", Weekly: true),
        new("war_support_weekly", "War support a week", "Added to war support every week, in points.", Weekly: true),
        new("radicalism_weekly", "Radicalism a week", "Added to radicalism in every region every week, in points.", HigherIsBetter: false, Weekly: true),
        new("living_weekly", "Standard of living a week", "Added to the standard of living in every region every week, in points.", Weekly: true),
        new(OverstretchPoints, "Imperial overstretch (pp)", "Adjusts current imperial overstretch in percentage points.", HigherIsBetter: false),
    };

    internal const string OverstretchPoints = "imperial_overstretch_points";
    private static readonly FrozenDictionary<string, Key> ById =
        Keys.ToFrozenDictionary(key => key.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, int> SlotById = BuildSlotMap();

    private static FrozenDictionary<string, int> BuildSlotMap()
    {
        var map = new Dictionary<string, int>(Keys.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Keys.Count; i++) map[Keys[i].Id] = i;
        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    internal static int SlotIndex(string id) => SlotById.TryGetValue(id, out var idx) ? idx : -1;

    internal static readonly int SlotOutput = SlotIndex("output");
    internal static readonly int SlotTaxEfficiency = SlotIndex("tax_efficiency");
    internal static readonly int SlotTradeReach = SlotIndex("trade_reach");
    internal static readonly int SlotReconstructionSpeed = SlotIndex("reconstruction_speed");
    internal static readonly int SlotAssimilation = SlotIndex("assimilation");
    internal static readonly int SlotSettlement = SlotIndex("settlement");
    internal static readonly int SlotNavalSpeed = SlotIndex("naval_speed");
    internal static readonly int SlotStabilityWeekly = SlotIndex("stability_weekly");
    internal static readonly int SlotWarSupportWeekly = SlotIndex("war_support_weekly");
    internal static readonly int SlotRadicalismWeekly = SlotIndex("radicalism_weekly");
    internal static readonly int SlotLivingWeekly = SlotIndex("living_weekly");
    internal static readonly int SlotOverstretch = SlotIndex(OverstretchPoints);

    private sealed class CompiledDictionary
    {
        public readonly (int Slot, float Value)[] Slotted;
        public readonly (string Key, float Value)[] Custom;

        public CompiledDictionary((int Slot, float Value)[] slotted, (string Key, float Value)[] custom)
        {
            Slotted = slotted;
            Custom = custom;
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyDictionary<string, float>, CompiledDictionary> CompiledCache = new();
    [ThreadStatic] private static Dictionary<string, float> _dynamicScratch;

    private static CompiledDictionary CompileDictionary(IReadOnlyDictionary<string, float> source)
    {
        var slotted = new List<(int Slot, float Value)>(source.Count);
        List<(string Key, float Value)> custom = null;
        if (source is Dictionary<string, float> concrete)
        {
            foreach (var (k, v) in concrete)
            {
                if (SlotById.TryGetValue(k, out var slot)) slotted.Add((slot, v));
                else (custom ??= new()).Add((k, v));
            }
        }
        else
        {
            foreach (var (k, v) in source)
            {
                if (SlotById.TryGetValue(k, out var slot)) slotted.Add((slot, v));
                else (custom ??= new()).Add((k, v));
            }
        }
        return new CompiledDictionary(slotted.ToArray(), custom is null ? Array.Empty<(string, float)>() : custom.ToArray());
    }

    public static bool Knows(string id) => id is not null && ById.ContainsKey(id);

    public static Key Of(string id) => id is not null && ById.TryGetValue(id, out var key) ? key : null;

    /// <summary>What every source adds to this key for this country.</summary>
    public static float Of(Nation nation, string key)
    {
        if (nation is null) return 0f;
        if (SlotById.TryGetValue(key, out var slot)) return OfSlot(nation, slot);
        var totals = nation.ModifierTotals;
        if (totals is null || System.Threading.Volatile.Read(ref nation.ModifierTotalsDirty))
        {
            // The fill keeps-and-refills the country's own swap dictionary under the lock so
            // parallel workers never read a table halfway through copying, without allocating
            // fresh dictionaries after warmup.
            lock (nation.ModifierGate)
                totals = EnsureBuiltLocked(nation);
        }
        return totals.TryGetValue(key, out var value) ? value : 0f;
    }

    internal static float OfSlot(Nation nation, int slot)
    {
        if (nation is null || (uint)slot >= (uint)Keys.Count) return 0f;
        var slots = nation.ModifierSlots;
        if (slots is null || nation.ModifierTotals is null || System.Threading.Volatile.Read(ref nation.ModifierTotalsDirty))
        {
            lock (nation.ModifierGate)
            {
                EnsureBuiltLocked(nation);
                slots = nation.ModifierSlots;
            }
        }
        return slots is not null && (uint)slot < (uint)slots.Length ? slots[slot] : 0f;
    }

    internal static float FactorSlot(Nation nation, int slot) => MathF.Max(0.1f, 1f + OfSlot(nation, slot));

    private static Dictionary<string, float> EnsureBuiltLocked(Nation nation)
    {
        if (nation.ModifierTotals is not null && nation.ModifierSlots is not null &&
            !System.Threading.Volatile.Read(ref nation.ModifierTotalsDirty))
            return nation.ModifierTotals;
        var next = nation._modifierSwap ?? new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var nextSlots = nation._modifierSlotSwap ?? new float[Keys.Count];
        Fill(next, nextSlots, nation);
        nation._modifierSlotSwap = nation.ModifierSlots;
        nation.ModifierSlots = nextSlots;
        nation._modifierSwap = nation.ModifierTotals;
        nation.ModifierTotals = next;
        unchecked { nation.ModifierTotalsVersion++; }
        System.Threading.Volatile.Write(ref nation.ModifierTotalsDirty, false);
        return next;
    }

    /// <summary>One plus <see cref="Of(Nation,string)"/>, never below a tenth: a multiplier.</summary>
    public static float Factor(Nation nation, string key) => MathF.Max(0.1f, 1f + Of(nation, key));

    /// <summary>Work the sums out again the next time they are asked for: a source changed.</summary>
    public static void Invalidate(Nation nation)
    {
        if (nation is not null) System.Threading.Volatile.Write(ref nation.ModifierTotalsDirty, true);
    }

    /// <summary>Every source of one country's modifiers, with what each adds - for a tooltip.</summary>
    public static IEnumerable<(string Source, IReadOnlyDictionary<string, float> Modifiers)> Sources(Nation nation) =>
        Sources(nation, null);

    public static IEnumerable<(string Source, IReadOnlyDictionary<string, float> Modifiers)> Sources(Nation nation, Campaign campaign)
    {
        if (nation is null) yield break;
        foreach (var source in NationalCourses.Sources(nation)) yield return source;
        foreach (var source in UnionCohesion.Sources(nation)) yield return source;
        foreach (var source in DemographicCycle.Sources(nation)) yield return source;
        foreach (var source in TacticalDoctrines.Sources(nation)) yield return source;
        foreach (var source in StrategicDoctrines.Sources(nation)) yield return source;
        foreach (var source in ParliamentaryPolitics.Sources(nation)) yield return source;
        foreach (var source in PoliticalPolicies.Sources(nation)) yield return source;
        foreach (var source in Rulers.Sources(nation, campaign)) yield return source;
        foreach (var source in GrandProjects.Sources(nation)) yield return source;
        foreach (var id in nation.Technologies)
            if (TechnologyCatalog.Of(id) is { } technology && technology.Effects.Count > 0)
                yield return (technology.Name, technology.Effects);
        foreach (var active in nation.Modifiers)
            if (ModifierCatalog.Get(active.Id) is { Modifiers.Count: > 0 } spirit)
                yield return (spirit.Name, spirit.Modifiers);
        if (GovernmentCatalog.Of(nation.Government) is { Modifiers.Count: > 0 } government)
            yield return (government.Name, government.Modifiers);
        if (IdeologyCatalog.Of(nation.Ideology) is { Modifiers.Count: > 0 } ideology)
            yield return (ideology.Name, ideology.Modifiers);
        if (GovernmentFocusCatalog.Of(nation.GovernmentFocus) is { Modifiers.Count: > 0 } focus)
            yield return (focus.Name, focus.Modifiers);
    }

    internal static void Build(Nation nation, NativeNationalModifiers recipes = null)
    {
        var totals = nation.ModifierTotals ??= new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var slots = nation.ModifierSlots ??= new float[Keys.Count];
        Fill(totals, slots, nation, recipes: recipes);
        Publish(nation);
    }

    internal static void Pack(Nation nation, NativeNationalModifiers.Worker worker)
    {
        var totals = nation.ModifierTotals ??= new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        Fill(totals, null, nation, worker);
    }

    // Both paths use the same compiled law terms. A nonstandard key keeps
    // the law in the managed collector and the script-visible dictionary.
    internal static bool TryPolicyTerms(PoliticalPolicy policy, out ReadOnlySpan<(int Slot, float Value)> terms)
    {
        var law = CompiledCache.GetValue(policy.Modifiers, static source => CompileDictionary(source));
        terms = law.Slotted;
        return law.Custom.Length == 0;
    }

    internal static void Publish(Nation nation)
    {
        unchecked { nation.ModifierTotalsVersion++; }
        System.Threading.Volatile.Write(ref nation.ModifierTotalsDirty, false);
    }

    // One selector for the daily native pass, the managed fallback and a lazy
    // refresh after a command. No script-visible key is folded into another key.
    private readonly struct Collector(Dictionary<string, float> custom, float[] slots, NativeNationalModifiers.Worker worker)
    {
        private void Add(int slot, float value)
        {
            if (worker is null) slots[slot] += value;
            else worker.Add(slot, value);
        }

        internal void Live(Dictionary<string, float> values)
        {
            if (values is null || values.Count == 0) return;
            foreach (var (key, value) in values)
            {
                if (SlotById.TryGetValue(key, out var slot)) Add(slot, value);
                else CollectionsMarshal.GetValueRefOrAddDefault(custom, key, out _) += value;
            }
        }

        internal void Drain(Dictionary<string, float> scratch)
        {
            if (scratch.Count == 0) return;
            Live(scratch);
            scratch.Clear();
        }

        internal void Compiled(IReadOnlyDictionary<string, float> modifiers)
        {
            if (modifiers is null || modifiers.Count == 0) return;
            var compiled = CompiledCache.GetValue(modifiers, static m => CompileDictionary(m));
            foreach (var (slot, value) in compiled.Slotted) Add(slot, value);
            foreach (var (key, value) in compiled.Custom)
                CollectionsMarshal.GetValueRefOrAddDefault(custom, key, out _) += value;
        }
    }

    private static void Fill(Dictionary<string, float> totals, float[] slots, Nation nation,
        NativeNationalModifiers.Worker worker = null, NativeNationalModifiers recipes = null)
    {
        totals.Clear();
        if (worker is null) Array.Clear(slots);
        var sink = new Collector(totals, slots, worker);
        var scratch = _dynamicScratch ??= new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        scratch.Clear();

        NationalCourses.AddTo(scratch, nation);
        if (worker is null)
        {
            UnionCohesion.AddTo(scratch, nation);
            DemographicCycle.AddTo(scratch, nation);
            TacticalDoctrines.AddTo(scratch, nation);
        }
        sink.Drain(scratch);
        worker?.CourseDone();
        if (StrategicDoctrines.Of(nation) is { } stratDoc) sink.Compiled(stratDoc.Modifiers);
        if (worker is null)
        {
            ParliamentaryPolitics.AddTo(scratch, nation);
            sink.Drain(scratch);
        }
        else worker.StrategyDone();
        if (worker is not { UsesPrograms: true }) AddGovernment(nation, sink, scratch);
        if (worker is null)
        {
            // A lazy refresh can follow a script edit during a yield. Only
            // the uninterrupted daily sum can use its verified recipe table.
            if (recipes is null || !recipes.TryAddTechnologies(nation, slots))
                foreach (var id in nation.Technologies)
                    if (TechnologyCatalog.Of(id) is { } technology) sink.Live(technology.Effects);
        }
        else worker.CabinetDone();
        foreach (var active in nation.Modifiers)
            if (ModifierCatalog.Get(active.Id) is { } spirit) sink.Compiled(spirit.Modifiers);
        // The three government dictionaries are public and script-editable.
        if (GovernmentCatalog.Of(nation.Government) is { } government) sink.Live(government.Modifiers);
        if (IdeologyCatalog.Of(nation.Ideology) is { } ideology) sink.Live(ideology.Modifiers);
        if (GovernmentFocusCatalog.Of(nation.GovernmentFocus) is { } focus) sink.Live(focus.Modifiers);
    }

    private static void AddGovernment(Nation nation, Collector sink, Dictionary<string, float> scratch)
    {
        if (nation.LawsActive)
        {
            var categories = PoliticalPolicyCatalog.NationalCategories;
            for (int i = 0; i < categories.Count; i++)
                if (PoliticalPolicies.Effective(nation, categories[i]) is { } law) sink.Compiled(law.Modifiers);
        }
        if (nation.AgendasActive && nation.Agenda is { Completed: false } agenda &&
            PoliticalPolicyCatalog.Find(agenda.Id, true) is { } definition) sink.Compiled(definition.Modifiers);
        Rulers.AddTo(scratch, nation);
        GrandProjects.AddTo(scratch, nation);
        sink.Drain(scratch);
    }

    /// <summary>
    /// Once a day: the sums are worked out afresh - research finishes, a spirit runs out, a
    /// government falls - and the weekly keys are paid, a seventh of a week at a time.
    /// </summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>The same daily modifier sum, yielded between batches of countries.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(NationalModifiers))) yield break;
        foreach (var _ in PoliticalPolicies.TickStages(campaign)) yield return 0;
        using (SimProfiler.Measure("  mod:parliament")) ParliamentaryPolitics.Tick(campaign);
        if (Campaign.StageOverdue()) yield return 0;
        // The sums first, every living country's side by side, then the weekly keys paid in the
        // order of the list on this thread (DeterministicParallel). Splitting the old loop in two
        // changes nothing it read: a country's sum is read off its own laws, books, cabinet,
        // spirits and people, and what the second half writes - stability, war support, the
        // regions' radicalism and living - is in none of them. So the sum a country gets here is
        // the sum it got when its neighbour's payment had already landed, to the bit.
        //
        // Build writes only the country's own table (and the course's own cache inside it), and
        // the modifier tables are already filled from worker threads by every parallel region that
        // asks Of() first; the one piece of shared lazy loading behind them, the rulers' book, is
        // opened here on this thread before anyone else can race to it.
        Rulers.Found(campaign);
        var living = campaign.ActiveNations;
        using (SimProfiler.Measure("  mod:nations"))
        {
            var table = NativeNationalModifiers.PrepareDaily(living.Count);
            if (living.Count >= 32 && DeterministicParallel.Enabled(campaign))
                DeterministicParallel.ForRange(campaign, 0, living.Count, (from, to) =>
                {
                    NativeNationalModifiers.BuildRange(table, living, from, to);
                }, minItems: 16);
            else
                NativeNationalModifiers.BuildRange(table, living, 0, living.Count);
        }
        if (Campaign.StageOverdue()) yield return 0;
        var ticked = 0;
        for (var index = 0; index < living.Count; index++)
        {
            if (++ticked % 96 == 0 && Campaign.StageOverdue()) yield return 0;
            var nation = living[index];
            var stability = OfSlot(nation, SlotStabilityWeekly);
            var support = OfSlot(nation, SlotWarSupportWeekly);
            var radicalism = OfSlot(nation, SlotRadicalismWeekly);
            var livingWeekly = OfSlot(nation, SlotLivingWeekly);
            if (stability != 0f) nation.Stability = M.Clamp(nation.Stability + stability / 7f, EstateCouncil.Floor(campaign), 0.98f);
            var priorSupport = nation.WarSupport;
            if (support != 0f) nation.WarSupport = M.Clamp01(nation.WarSupport + support / 7f);
            if (campaign.IsHumanControlled(nation)) WarSupportReview.RecordDay(nation, priorSupport, support / 7f);
            if (radicalism == 0f && livingWeekly == 0f) continue;
            var states = campaign.StatesOf(nation);
            for (var si = 0; si < states.Length; si++)
            {
                var state = states[si];
                if (radicalism != 0f) state.Radicalism = M.Clamp01(state.Radicalism + radicalism / 7f);
                if (livingWeekly != 0f) state.StandardOfLiving = M.Clamp01(state.StandardOfLiving + livingWeekly / 7f);
            }
        }
    }

    /// <summary>
    /// A `modifiers` block from a file: every key checked against the list, so a typo is an
    /// error with the list beside it rather than a bonus that silently never applies.
    /// </summary>
    public static Dictionary<string, float> Read(JsonElement element, string context, List<string> errors)
    {
        var read = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors?.Add($"{context}: `modifiers` must be an object of key: share.");
            return read;
        }
        foreach (var entry in element.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (!Knows(entry.Name))
            {
                errors?.Add($"{context}: `{entry.Name}` is not a modifier. The keys are: {string.Join(", ", Keys.Select(key => key.Id))}.");
                continue;
            }
            if (entry.Value.ValueKind != JsonValueKind.Number || !entry.Value.TryGetSingle(out var value) || !float.IsFinite(value))
            {
                errors?.Add($"{context}: `{entry.Name}` must be a number.");
                continue;
            }
            read[Of(entry.Name).Id] = value;
        }
        return read;
    }

    /// <summary>
    /// The lines a tooltip shows for a block of modifiers, in the shape events and decisions use:
    /// "Construction speed: +15%", "Stability a week: +0.1". Good ones and bad ones read the
    /// same; which is which is the caller's colour to choose, and <see cref="IsGood"/> says.
    /// </summary>
    public static IReadOnlyList<string> Lines(IReadOnlyDictionary<string, float> modifiers)
    {
        var lines = new List<string>();
        if (modifiers is null) return lines;
        var culture = CultureInfo.CurrentCulture;
        foreach (var key in Keys)
        {
            if (!modifiers.TryGetValue(key.Id, out var value) || value == 0f) continue;
            var text = key.Weekly || key.Id == OverstretchPoints
                ? (value * 100f).ToString("+0.##;-0.##", culture)
                : (value * 100f).ToString("+0.#;-0.#", culture) + "%";
            lines.Add(Loc.Format("{0}: {1}", Loc.Get(key.Name), text));
        }
        return lines;
    }

    /// <summary>The same lines under a heading, ready to go under a tooltip's prose. Empty when there are none.</summary>
    public static string Block(IReadOnlyDictionary<string, float> modifiers)
    {
        var lines = Lines(modifiers);
        return lines.Count == 0 ? "" : Loc.Get("Modifiers:") + "\n" + string.Join("\n", lines.Select(line => "  " + line));
    }

    /// <summary>Whether a value of this key is good for the country that has it.</summary>
    public static bool IsGood(string key, float value) =>
        Of(key) is { } known && (known.HigherIsBetter ? value > 0f : value < 0f);
}

public sealed partial class Nation
{
    /// <summary>Script-defined keys. Standard keys are read directly from ModifierSlots.
    /// The table and slot array are published together and are not saved.</summary>
    internal Dictionary<string, float> ModifierTotals;
    internal Dictionary<string, float> _modifierSwap;
    internal float[] ModifierSlots;
    internal float[] _modifierSlotSwap;
    internal int[] ModifierTechnologyIds;
    internal bool ModifierTotalsDirty;

    /// <summary>
    /// Counts the fills of <see cref="ModifierTotals"/>, both the daily one in place and the
    /// aside one that swaps the two tables. The two tables alternate, so the table's identity
    /// alone does not say its contents are the ones somebody read; identity and this number
    /// together do. For a reader that keeps a sum it looked up (the march loop keeps two) and
    /// must know when to look again. Not saved.
    /// </summary>
    internal int ModifierTotalsVersion;

    /// <summary>
    /// Serialises the aside build a parallel region can reach first. The fill keeps-and-refills
    /// the country's own modifier dictionaries as it goes, so two builders at once would clear
    /// a table the other is halfway through copying; one builder a country, everyone else reads
    /// the published table. Not saved.
    /// </summary>
    internal readonly object ModifierGate = new();
}
