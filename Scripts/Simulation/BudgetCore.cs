using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Whether a budget line brings money in or takes it out.</summary>
public enum BudgetSide
{
    Revenue,
    Expense
}

/// <summary>What a line is charged against.</summary>
public enum BudgetBasis
{
    Output,
    Debt,
    Tariffs,
    TradeBalance
}

/// <summary>
/// Where a country keeps its rate for a line.
///
/// The four with a field of their own are not a special case anybody wanted; they are four
/// names that three sliders, the AI cabinet, four campaign commands, every scripted effect
/// and every save ever written already use. Everything else lives in the dictionary.
/// </summary>
public enum BudgetStore
{
    Policy,
    TaxRate,
    MilitarySpending,
    WelfareSpending,
    EducationSpending
}

/// <summary>
/// One line of a national budget, as data.
///
/// Every line is the same arithmetic:
///
///     amount = basis · rate · yield · (constant + Σ weight·factor)
///
/// `basis` is what the line is charged against - a week of output for almost everything,
/// the outstanding debt for interest, and for tariffs and the trade balance the figure the
/// market already worked out. `rate` is the policy: the number on a slider for the lines a
/// government chooses, and a fixed 1 for the ones it does not get to choose. `yield` is how
/// much of the basis one whole point of rate is worth, and the bracket is what the country
/// is like - a tax on incomes brings in more from a settled country, policing costs more in
/// an unsettled one.
///
/// That one expression covers everything the game shipped with, which is the point: the
/// five expenses and three revenues that used to be eight hard-coded multiplications in the
/// weekly tick are now eight rows in a file, and reproduce the same budget to the last
/// decimal. What a mod adds is a ninth row rather than a fork of the tick.
/// </summary>
public sealed class BudgetLine
{
    public string Id = "";

    /// <summary>What the player is shown. A localisation key, like every other caption.</summary>
    public string Name = "";

    /// <summary>One sentence under the slider. Also a key.</summary>
    public string Description = "";
    public string HistoricalName = "";
    public string HistoricalDescription = "";

    public string NameFor(Campaign campaign) => HistoricalName.Length > 0 && HistoricalFinance.UsesEarlyBudget(campaign)
        ? HistoricalName : Name;
    public string DescriptionFor(Campaign campaign) => HistoricalDescription.Length > 0 && HistoricalFinance.UsesEarlyBudget(campaign)
        ? HistoricalDescription : Description;

    public BudgetSide Side;

    /// <summary>`output`, `debt`, `tariffs` or `trade_balance`.</summary>
    public string Basis = "output";

    /// <summary>
    /// The same two facts as `Basis` and `Id`, decided once when the file is read.
    ///
    /// The weekly tick asks both of these seventeen times for each of two hundred and sixty
    /// countries, and asking them as strings cost forty kilobytes of garbage a simulated
    /// day - `Id.ToLowerInvariant()` alone was four hundred and sixty thousand throwaway
    /// strings over a two-year run. Nothing about the data changed; only when the question
    /// is answered.
    /// </summary>
    public BudgetBasis Charge = BudgetBasis.Output;

    public BudgetStore Store = BudgetStore.Policy;

    public float Yield = 1f;
    /// <summary>
    /// For a line that may be a loss, what one point of rate is worth when it is one; the
    /// ordinary yield when unset. The state does not pay for its country's trade deficit -
    /// importers, remittances and the money that comes in to pay for it do - and charging all
    /// of it to the treasury emptied every importing country's treasury within half a year.
    /// </summary>
    public float LossYield = float.NaN;
    public float CrisisLossYield = float.NaN;
    public float ImportSubsidyOutputShare = float.NaN;
    public float Constant = 1f;
    public int[] Factors = Array.Empty<int>();
    public float[] Weights = Array.Empty<float>();

    public float Default;
    public float Minimum;
    public float Maximum = 1f;

    /// <summary>
    /// The rate at which this line is neither a stimulus nor a burden. Every effect below
    /// is measured from here, so a line whose rate sits at its neutral point changes
    /// nothing about the country and only moves money.
    /// </summary>
    public float Neutral;

    /// <summary>Whether a government sets this, or it simply happens to it.</summary>
    public bool PlayerSet;

    /// <summary>Where a slider appears among the others. Ties break on id.</summary>
    public int Order;

    // Per whole point of (rate - neutral). Annual for growth, weekly for the rest, which
    // is the cadence each of those quantities already moves at.
    public float Growth;
    public float Living;
    public float Literacy;
    public float Radicalism;
    public float Stability;

    /// <summary>
    /// Above this rate the public stops treating the line as ordinary. Zero disables it.
    /// A tax can be raised a long way before anybody minds and then minded a great deal,
    /// and a straight line through the origin cannot say that.
    /// </summary>
    public float ResentedAbove;
    public float ResentedLiving;
    public float ResentedRadicalism;

    internal bool IsDebtInterest;

    /// <summary>A copy to change field by field; its arrays are replaced when it is read, never written into.</summary>
    internal BudgetLine Copy() => (BudgetLine)MemberwiseClone();
}

/// <summary>What a week of budget did, without any of it being written down as prose.</summary>
public readonly struct BudgetOutcome
{
    public BudgetOutcome(float revenue, float taxation, float expenses,
        float growth, float living, float literacy, float radicalism, float stability,
        float incomePenalty = 0f)
    {
        IncomePenalty = incomePenalty;
        Revenue = revenue;
        Taxation = taxation;
        Expenses = expenses;
        Growth = growth;
        Living = living;
        Literacy = literacy;
        Radicalism = radicalism;
        Stability = stability;
    }

    /// <summary>Everything that came in, tariffs and the trade balance included, after any income penalty.</summary>
    public readonly float Revenue;

    /// <summary>What timed income penalties (IncomePenalties) took off the gross revenue this week.</summary>
    public readonly float IncomePenalty;

    /// <summary>Revenue before the penalties: what the budget lines raised.</summary>
    public readonly float GrossRevenue => Revenue + IncomePenalty;

    /// <summary>Only what was actually levied - what a finance minister would call taxation.</summary>
    public readonly float Taxation;

    public readonly float Expenses;
    public readonly float Balance => Revenue - Expenses;

    public readonly float Growth;
    public readonly float Living;
    public readonly float Literacy;
    public readonly float Radicalism;
    public readonly float Stability;
}

/// <summary>
/// The budget the game runs on, read from `common/budget` rather than compiled in.
/// </summary>
public static class BudgetCore
{
    private const int SlotStability = 0;
    private const int SlotLiteracy = 1;
    private const int SlotStandardOfLiving = 2;
    private const int SlotUrbanisation = 3;
    private const int SlotEmployment = 4;
    private const int SlotAtWar = 5;
    private const int SlotShortage = 6;

    /// <summary>
    /// How fast prices are rising. A line weighted against this costs more when they are:
    /// wages, welfare and procurement all do, and saying so is a number in a file rather
    /// than a second arithmetic beside the first.
    /// </summary>
    private const int SlotInflation = 7;

    private const int SlotCount = 8;

    private static readonly List<BudgetLine> Lines = new();
    private static BudgetLine[] LevyLines = Array.Empty<BudgetLine>();

    /// <summary>
    /// The share of a week's output a government may take before anyone minds, and how
    /// hard the base shrinks past it.
    ///
    /// These exist because the taxes were additive and should not have been. Every revenue
    /// line charged its own rate against the whole economy, so switching all six on took
    /// about seventy per cent of output to the treasury and the answer to every budget
    /// problem was another tax. They are levied on the same money, and this is the shape of
    /// that fact: one burden, summed across the lines, and a base that quietly stops being
    /// there as the burden climbs.
    ///
    /// It is also a real decision rather than a cap. Nothing forbids a punitive rate; it
    /// simply stops being worth what it costs, which is the trade-off the lines were
    /// supposed to be about.
    /// </summary>
    private static float TaxTolerance = 0.10f;

    private static float TaxEvasion = 2.4f;

    public static IReadOnlyList<BudgetLine> All => Lines;

    /// <summary>The lines a government actually sets, in the order a panel should show them.</summary>
    public static IEnumerable<BudgetLine> PlayerLines
    {
        get
        {
            foreach (var line in Lines)
                if (line.PlayerSet) yield return line;
        }
    }

    /// <summary>
    /// The taxes and the spending: every line a government sets, less the central bank's key rate.
    ///
    /// The rate is stored on a budget line (`debt_interest`) for old saves and for mods, but it is
    /// the bank's lever, not the treasury's: the central bank card shows it as a rate per annum,
    /// and an independent bank moves it every week. Listed again among the spending sliders it
    /// read "Policy interest rate 91.3%" - a multiplier of a neutral rate nobody was told - and a
    /// player who set it watched the bank put it back. Budget screens, "balance to zero" and the
    /// delegated treasury all work on these lines.
    /// </summary>
    public static IEnumerable<BudgetLine> FiscalLines
    {
        get
        {
            foreach (var line in Lines)
                if (line.PlayerSet && !IsKeyRate(line)) yield return line;
        }
    }

    /// <summary>Whether this line is the central bank's key rate rather than a tax or a spending line.</summary>
    public static bool IsKeyRate(BudgetLine line) =>
        line is not null && string.Equals(line.Id, InflationCore.PolicyLineId, StringComparison.OrdinalIgnoreCase);

    public static BudgetLine Find(string id)
    {
        foreach (var line in Lines)
            if (string.Equals(line.Id, id, StringComparison.OrdinalIgnoreCase)) return line;
        return null;
    }

    static BudgetCore() => ResetCatalog();

    public static void ResetCatalog(List<string> errors = null)
    {
        Lines.Clear();
        foreach (var document in GameDataLoader.DataDocuments("common", "budget"))
            using (document)
                Merge(document.RootElement, errors);
        Sort();
        if (Lines.Count == 0)
            errors?.Add("common/budget describes no lines, so no country can raise or spend anything.");
    }

    public static void Merge(string json, List<string> errors = null)
    {
        using var document = JsonDocument.Parse(json, GameDataLoader.ForgivingJson);
        Merge(document.RootElement, errors);
        Sort();
    }

    /// <summary>
    /// Add lines from one file, or change the ones already there. Later wins by id, field by
    /// field: a mod that only wants income tax to yield less writes `"income_tax": {"yield": 0.2}`
    /// and keeps its slider, its neutral rate, its effects and its resentment. A `scale` or
    /// `effects` block it does write replaces that block whole, since half of a sum is not one.
    /// </summary>
    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var group in root.EnumerateObject())
        {
            if (string.Equals(group.Name, "taxation", StringComparison.OrdinalIgnoreCase))
            {
                ReadTaxation(group.Value, errors);
                continue;
            }
            var side = group.Name.ToLowerInvariant() switch
            {
                "revenues" or "revenue" => BudgetSide.Revenue,
                "expenses" or "expense" => BudgetSide.Expense,
                _ => (BudgetSide?)null
            };
            if (side is null || group.Value.ValueKind != JsonValueKind.Object) continue;
            foreach (var entry in group.Value.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                // Read over a copy, not the line itself: a line the file gets wrong is refused
                // whole and the one already loaded stays as it was.
                var line = Read(entry.Name, side.Value, entry.Value, errors, Find(entry.Name.Trim()));
                if (line is null) continue;
                Lines.RemoveAll(existing => string.Equals(existing.Id, line.Id, StringComparison.OrdinalIgnoreCase));
                Lines.Add(line);
            }
        }
    }

    private static void ReadTaxation(JsonElement element, List<string> errors)
    {
        if (element.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in element.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            switch (entry.Name.ToLowerInvariant())
            {
                case "tolerated": TaxTolerance = MathF.Max(0f, Number(entry.Value, TaxTolerance)); break;
                case "evasion": TaxEvasion = MathF.Max(0f, Number(entry.Value, TaxEvasion)); break;
                default:
                    errors?.Add($"budget: `taxation.{entry.Name}` is not a field. Use tolerated or evasion.");
                    break;
            }
        }
    }

    /// <summary>Read a file and say what is wrong with it, keeping nothing.</summary>
    public static void Validate(JsonElement root, List<string> problems)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var group in root.EnumerateObject())
        {
            var side = group.Name.ToLowerInvariant() switch
            {
                "revenues" or "revenue" => BudgetSide.Revenue,
                "expenses" or "expense" => BudgetSide.Expense,
                _ => (BudgetSide?)null
            };
            if (side is null)
            {
                problems?.Add($"budget: `{group.Name}` is neither `revenues` nor `expenses`.");
                continue;
            }
            if (group.Value.ValueKind != JsonValueKind.Object) continue;
            foreach (var entry in group.Value.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.Object)
                    Read(entry.Name, side.Value, entry.Value, problems);
        }
    }

    /// <summary>
    /// Read one line and say what is wrong with it, keeping nothing.
    ///
    /// For whatever is holding a single line rather than a whole file - the bench walking
    /// a mod template, for one. Which side it claims to be on makes no difference to
    /// whether it is well formed, so the caller does not have to know.
    /// </summary>
    public static void ValidateLine(string id, JsonElement element, List<string> problems) =>
        Read(id, BudgetSide.Revenue, element, problems);

    private static void Sort()
    {
        Lines.Sort((left, right) =>
        {
            if (left.Side != right.Side) return left.Side.CompareTo(right.Side);
            if (left.Order != right.Order) return left.Order.CompareTo(right.Order);
            return string.CompareOrdinal(left.Id, right.Id);
        });
        var levies = new List<BudgetLine>();
        for (var i = 0; i < Lines.Count; i++)
        {
            var line = Lines[i];
            line.IsDebtInterest = line.Id == "debt_interest";
            if (IsLevy(line)) levies.Add(line);
        }
        LevyLines = levies.ToArray();
    }

    /// <param name="existing">The line already loaded under this id, if any: the result starts as a copy of it.</param>
    private static BudgetLine Read(string id, BudgetSide side, JsonElement element, List<string> errors,
        BudgetLine existing = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            errors?.Add("budget: a line with no id.");
            return null;
        }

        var line = existing?.Copy() ?? new BudgetLine { Id = id.Trim(), Name = id.Trim() };
        // A mod replacing a caption or explanation owns it in all eras unless
        // the same document also supplies a separate historical translation.
        if (existing != null && element.TryGetProperty("name", out _)) line.HistoricalName = "";
        if (existing != null && element.TryGetProperty("description", out _)) line.HistoricalDescription = "";
        line.Side = side;
        var factors = new List<int>(line.Factors);
        var weights = new List<float>(line.Weights);

        foreach (var field in element.EnumerateObject())
        {
            // A row documents itself with `//name` keys, the way the rest of the data does.
            if (field.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            switch (field.Name.ToLowerInvariant())
            {
                case "name" when field.Value.ValueKind == JsonValueKind.String:
                    line.Name = field.Value.GetString() ?? line.Name;
                    break;
                case "description" when field.Value.ValueKind == JsonValueKind.String:
                    line.Description = field.Value.GetString() ?? "";
                    break;
                case "historical_name" when field.Value.ValueKind == JsonValueKind.String:
                    line.HistoricalName = field.Value.GetString() ?? "";
                    break;
                case "historical_description" when field.Value.ValueKind == JsonValueKind.String:
                    line.HistoricalDescription = field.Value.GetString() ?? "";
                    break;
                case "basis" when field.Value.ValueKind == JsonValueKind.String:
                    line.Basis = (field.Value.GetString() ?? "output").Trim().ToLowerInvariant();
                    break;
                case "yield":
                    line.Yield = Number(field.Value, line.Yield);
                    break;
                case "import_subsidy_output_share":
                    line.ImportSubsidyOutputShare = Number(field.Value, float.NaN);
                    break;
                case "crisis_loss_yield":
                    line.CrisisLossYield = Number(field.Value, float.NaN);
                    break;
                case "loss_yield":
                    line.LossYield = Number(field.Value, line.Yield);
                    break;
                case "order":
                    line.Order = (int)Number(field.Value, line.Order);
                    break;
                case "scale" when field.Value.ValueKind == JsonValueKind.Object:
                    // The bracket is one sum: a factor kept from the line underneath would be
                    // weighted into a formula its author never wrote.
                    factors.Clear();
                    weights.Clear();
                    line.Constant = 1f;
                    ReadScale(id, field.Value, line, factors, weights, errors);
                    break;
                case "rate" when field.Value.ValueKind == JsonValueKind.Object:
                    ReadRate(field.Value, line);
                    break;
                case "effects" when field.Value.ValueKind == JsonValueKind.Object:
                    // Likewise the effects: writing only `growth` means the line does nothing else.
                    line.Growth = line.Living = line.Literacy = line.Radicalism = line.Stability = 0f;
                    ReadEffects(id, field.Value, line, errors);
                    break;
                case "resented_above" when field.Value.ValueKind == JsonValueKind.Object:
                    ReadResentment(field.Value, line);
                    break;
                default:
                    errors?.Add($"budget line `{id}`: `{field.Name}` is not a field a line has.");
                    break;
            }
        }

        switch (line.Basis)
        {
            case "output": line.Charge = BudgetBasis.Output; break;
            case "debt": line.Charge = BudgetBasis.Debt; break;
            case "tariffs": line.Charge = BudgetBasis.Tariffs; break;
            case "trade_balance": line.Charge = BudgetBasis.TradeBalance; break;
            default:
                errors?.Add($"budget line `{id}`: `{line.Basis}` is not a basis. " +
                            "Use output, debt, tariffs or trade_balance.");
                return null;
        }
        line.Store = line.Id.ToLowerInvariant() switch
        {
            "income_tax" => BudgetStore.TaxRate,
            "armed_forces" => BudgetStore.MilitarySpending,
            "welfare" => BudgetStore.WelfareSpending,
            "education" => BudgetStore.EducationSpending,
            _ => BudgetStore.Policy
        };
        if (line.Maximum < line.Minimum)
        {
            errors?.Add($"budget line `{id}`: maximum {line.Maximum} is below minimum {line.Minimum}.");
            return null;
        }

        line.Factors = factors.ToArray();
        line.Weights = weights.ToArray();
        line.Default = Math.Clamp(line.Default, line.Minimum, line.Maximum);
        return line;
    }

    private static void ReadScale(string id, JsonElement element, BudgetLine line,
        List<int> factors, List<float> weights, List<string> errors)
    {
        foreach (var entry in element.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            var name = entry.Name.ToLowerInvariant();
            if (name == "constant")
            {
                line.Constant = Number(entry.Value, line.Constant);
                continue;
            }
            var slot = SlotOf(name);
            if (slot < 0)
            {
                errors?.Add($"budget line `{id}`: `{entry.Name}` is not a factor. Use one of " +
                            "stability, literacy, standard_of_living, urbanisation, employment, " +
                            "at_war, shortage, inflation - or constant.");
                continue;
            }
            factors.Add(slot);
            weights.Add(Number(entry.Value, 0f));
        }
    }

    private static void ReadRate(JsonElement element, BudgetLine line)
    {
        foreach (var entry in element.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            switch (entry.Name.ToLowerInvariant())
            {
                case "default": line.Default = Number(entry.Value, line.Default); break;
                case "minimum" or "min": line.Minimum = Number(entry.Value, line.Minimum); break;
                case "maximum" or "max": line.Maximum = Number(entry.Value, line.Maximum); break;
                case "neutral": line.Neutral = Number(entry.Value, line.Neutral); break;
                case "player":
                    line.PlayerSet = entry.Value.ValueKind == JsonValueKind.True;
                    break;
            }
        }
    }

    private static void ReadEffects(string id, JsonElement element, BudgetLine line, List<string> errors)
    {
        foreach (var entry in element.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            switch (entry.Name.ToLowerInvariant())
            {
                case "growth": line.Growth = Number(entry.Value, 0f); break;
                case "living": line.Living = Number(entry.Value, 0f); break;
                case "literacy": line.Literacy = Number(entry.Value, 0f); break;
                case "radicalism": line.Radicalism = Number(entry.Value, 0f); break;
                case "stability": line.Stability = Number(entry.Value, 0f); break;
                default:
                    errors?.Add($"budget line `{id}`: `{entry.Name}` is not an effect. Use " +
                                "growth, living, literacy, radicalism or stability.");
                    break;
            }
        }
    }

    private static void ReadResentment(JsonElement element, BudgetLine line)
    {
        foreach (var entry in element.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            switch (entry.Name.ToLowerInvariant())
            {
                case "threshold": line.ResentedAbove = Number(entry.Value, 0f); break;
                case "living": line.ResentedLiving = Number(entry.Value, 0f); break;
                case "radicalism": line.ResentedRadicalism = Number(entry.Value, 0f); break;
            }
        }
    }

    private static int SlotOf(string name) => name switch
    {
        "stability" => SlotStability,
        "literacy" => SlotLiteracy,
        "standard_of_living" => SlotStandardOfLiving,
        "urbanisation" or "urbanization" => SlotUrbanisation,
        "employment" => SlotEmployment,
        "at_war" => SlotAtWar,
        "shortage" => SlotShortage,
        "inflation" => SlotInflation,
        _ => -1
    };

    private static float Number(JsonElement element, float fallback) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetSingle(out var value) ? value : fallback;

    /// <summary>
    /// What one country sets one line to.
    ///
    /// Four of these have a field of their own on the nation rather than a row in the
    /// dictionary, and that is deliberate rather than left over: three sliders, the AI's
    /// cabinet, every scripted effect and four campaign commands all name `TaxRate`,
    /// `MilitarySpending`, `WelfareSpending` and `EducationSpending` directly, and a save
    /// written before any of this existed has them at the top level. A line a mod adds has
    /// no such history and lives in the dictionary, where it costs nothing.
    /// </summary>
    public static float RateOf(Nation nation, BudgetLine line)
    {
        if (nation is null || line is null) return 0f;
        if (!line.PlayerSet) return 1f;
        return line.Store switch
        {
            BudgetStore.TaxRate => nation.TaxRate,
            BudgetStore.MilitarySpending => nation.MilitarySpending,
            BudgetStore.WelfareSpending => nation.WelfareSpending,
            BudgetStore.EducationSpending => nation.EducationSpending,
            _ => nation.PolicyRates.TryGetValue(line.Id, out var rate) ? rate : line.Default
        };
    }

    /// <summary>A hash of every rate the player sets, to tell whether any moved since the weekly pass. No allocation.</summary>
    public static int RatesSignature(Nation nation)
    {
        if (nation is null) return 0;
        var hash = 17;
        for (var i = 0; i < Lines.Count; i++)
        {
            var line = Lines[i];
            if (!line.PlayerSet) continue;
            hash = unchecked(hash * 31 + BitConverter.SingleToInt32Bits(RateOf(nation, line)));
        }
        return hash;
    }

    public static void SetRate(Nation nation, BudgetLine line, float value)
    {
        if (nation is null || line is null || !line.PlayerSet) return;
        value = Math.Clamp(value, line.Minimum, line.Maximum);
        switch (line.Store)
        {
            case BudgetStore.TaxRate: nation.TaxRate = value; return;
            case BudgetStore.MilitarySpending: nation.MilitarySpending = value; return;
            case BudgetStore.WelfareSpending: nation.WelfareSpending = value; return;
            case BudgetStore.EducationSpending: nation.EducationSpending = value; return;
            default: nation.PolicyRates[line.Id] = value; return;
        }
    }

    private static void FillSlots(Nation nation, bool atWar, Span<float> slots)
    {
        slots[SlotStability] = nation.Stability;
        slots[SlotLiteracy] = nation.Literacy;
        slots[SlotStandardOfLiving] = nation.StandardOfLiving;
        slots[SlotUrbanisation] = nation.Urbanisation > 0f ? nation.Urbanisation : 0.55f;
        slots[SlotEmployment] = nation.EmployedShare;
        slots[SlotAtWar] = atWar ? 1f : 0f;
        slots[SlotShortage] = nation.ShortageIndex;
        slots[SlotInflation] = nation.Inflation;
    }

    private static float YieldOf(Nation nation, BudgetLine line, float weeklyOutput) =>
        EffectiveYield(nation, line, BasisOf(nation, line, weeklyOutput), weeklyOutput);

    // The trade balance is national. The public budget bears only import
    // subsidies. Distressed importers can curtail these, at a cost to households.
    // Mods without an explicit crisis term and all export surpluses are unchanged.
    internal static float EffectiveYield(Nation nation, BudgetLine line, float basis, float weeklyOutput)
    {
        if (!(basis < 0f) || float.IsNaN(line.LossYield)) return line.Yield;
        var yield = line.LossYield;
        if (line.Charge != BudgetBasis.TradeBalance) return yield;
        if (float.IsFinite(line.CrisisLossYield) && nation.DebtMechanicActive &&
            (nation.DebtCondition >= DebtCondition.Default || nation.PaymentArrears > 0f || nation.DebtArrears > 0f))
            yield = MathF.Min(yield, MathF.Max(0f, line.CrisisLossYield));
        // Even a small importer can have a net import bill larger than its
        // domestic value added. Limit the subsidised base before mod multipliers.
        if (float.IsFinite(line.ImportSubsidyOutputShare) && weeklyOutput >= 0f)
            yield = MathF.Min(yield, MathF.Max(0f, line.ImportSubsidyOutputShare) * weeklyOutput / -basis);
        return yield;
    }

    private static float BasisOf(Nation nation, BudgetLine line, float weeklyOutput) => line.Charge switch
    {
        BudgetBasis.Debt => SovereignFinance.Outstanding(nation),
        BudgetBasis.Tariffs => nation.WeeklyTariffIncome,
        BudgetBasis.TradeBalance => nation.WeeklyTradeBalance,
        _ => weeklyOutput
    };

    private static float BasisOfCached(Nation nation, BudgetLine line, float weeklyOutput, ref float debtOutstanding)
    {
        switch (line.Charge)
        {
            case BudgetBasis.Debt:
                if (float.IsNaN(debtOutstanding)) debtOutstanding = SovereignFinance.Outstanding(nation);
                return debtOutstanding;
            case BudgetBasis.Tariffs:
                return nation.WeeklyTariffIncome;
            case BudgetBasis.TradeBalance:
                return nation.WeeklyTradeBalance;
            default:
                return weeklyOutput;
        }
    }

    /// <summary>What one line is worth to one country this week.</summary>
    public static float Amount(Nation nation, BudgetLine line, float weeklyOutput, bool atWar)
    {
        if (nation is null || line is null) return 0f;
        Span<float> slots = stackalloc float[SlotCount];
        FillSlots(nation, atWar, slots);
        return AmountFromSlots(nation, line, weeklyOutput, ComplianceCore(nation, weeklyOutput, slots), slots);
    }

    private static float ScaleOf(BudgetLine line, ReadOnlySpan<float> slots)
    {
        var scale = line.Constant;
        for (var index = 0; index < line.Factors.Length; index++)
            scale += line.Weights[index] * slots[line.Factors[index]];
        return scale;
    }

    /// <summary>A line the government levies on its own economy, as opposed to one it is paid.</summary>
    private static bool IsLevy(BudgetLine line) =>
        line.Side == BudgetSide.Revenue && line.Charge == BudgetBasis.Output;

    private static float RateOf(Nation nation, BudgetLine line, Dictionary<BudgetLine, float> proposal) =>
        proposal is not null && proposal.TryGetValue(line, out var rate) ? rate : RateOf(nation, line);

    private static float ComplianceCore(Nation nation, float weeklyOutput, ReadOnlySpan<float> slots,
        BudgetLine overridden = null, float overriddenRate = 0f, Dictionary<BudgetLine, float> proposal = null)
    {
        if (nation is null || weeklyOutput <= 0f || TaxEvasion <= 0f) return 1f;
        var burden = 0f;
        var levies = LevyLines;
        for (var i = 0; i < levies.Length; i++)
        {
            var line = levies[i];
            var rate = ReferenceEquals(line, overridden) ? overriddenRate : RateOf(nation, line, proposal);
            burden += rate * line.Yield * ScaleOf(line, slots);
        }
        return EconomyRulesHook.TaxCompliance(true, burden, TaxEvasion, TaxTolerance);
    }

    /// <summary>The same question a panel asks, with the slots filled for it.</summary>
    public static float ComplianceAt(Nation nation, float weeklyOutput, bool atWar,
        BudgetLine overridden = null, float overriddenRate = 0f)
    {
        if (nation is null) return 1f;
        Span<float> slots = stackalloc float[SlotCount];
        FillSlots(nation, atWar, slots);
        return ComplianceCore(nation, weeklyOutput, slots, overridden, overriddenRate);
    }

    /// <summary>
    /// What a line would be worth at a rate the country has not set.
    ///
    /// For the panels, which have to say what moving a slider would do before it is moved.
    /// It goes through the same expression the weekly tick uses rather than a second copy
    /// of it: two copies of a formula are two formulas, and the second one is right until
    /// somebody edits the first, after which the panel quietly lies about the finances.
    /// </summary>
    public static float AmountAtRate(Nation nation, BudgetLine line, float weeklyOutput,
        bool atWar, float rate)
    {
        if (nation is null || line is null) return 0f;
        Span<float> slots = stackalloc float[SlotCount];
        FillSlots(nation, atWar, slots);
        var isLevy = IsLevy(line);
        var compliance = isLevy ? ComplianceCore(nation, weeklyOutput, slots, line, rate) : 1f;
        var taxEfficiency = isLevy ? NationalModifiers.FactorSlot(nation, NationalModifiers.SlotTaxEfficiency) : 1f;
        return EconomyRulesHook.EvaluateBudgetLineAmount(
            BasisOf(nation, line, weeklyOutput), rate, YieldOf(nation, line, weeklyOutput), ScaleOf(line, slots),
            nation.DebtMechanicActive && (line.IsDebtInterest || line.Id == "debt_interest"), nation.PublicDebt, nation.DebtSpreadAnnual,
            isLevy, compliance, taxEfficiency, line.Charge == BudgetBasis.TradeBalance);
    }

    private static float AmountFromSlots(Nation nation, BudgetLine line, float weeklyOutput,
        float compliance, ReadOnlySpan<float> slots)
    {
        var isLevy = IsLevy(line);
        var taxEfficiency = isLevy ? NationalModifiers.FactorSlot(nation, NationalModifiers.SlotTaxEfficiency) : 1f;
        // A trade balance is allowed to be a loss; nothing else is allowed to be negative,
        // because a tax that pays money out because the country is miserable is a bug
        // wearing a formula's clothes.
        return EconomyRulesHook.EvaluateBudgetLineAmount(
            BasisOf(nation, line, weeklyOutput), RateOf(nation, line), YieldOf(nation, line, weeklyOutput), ScaleOf(line, slots),
            nation.DebtMechanicActive && (line.IsDebtInterest || line.Id == "debt_interest"), nation.PublicDebt, nation.DebtSpreadAnnual,
            isLevy, compliance, taxEfficiency, line.Charge == BudgetBasis.TradeBalance);
    }

    /// <summary>
    /// One country's week: what it raised, what it spent, and what all of that is doing to
    /// the country beyond the money.
    /// </summary>
    public static BudgetOutcome Evaluate(Nation nation, float weeklyOutput, bool atWar) =>
        Evaluate(nation, weeklyOutput, atWar, null, out _);

    /// <summary>
    /// The same week, with each line's signed amount written into <paramref name="perLine"/>
    /// (index = position in <see cref="All"/>; revenue positive, expenses negative) for the
    /// ledger. The array is the caller's and is not cleared: the ledger adds a week into it.
    /// </summary>
    public static BudgetOutcome Evaluate(Nation nation, float weeklyOutput, bool atWar, float[] perLine) =>
        Evaluate(nation, weeklyOutput, atWar, perLine, out _);

    /// <summary>
    /// Weekly budget pass that also outputs the summed debt-charged expense total so
    /// <see cref="EconomySystem"/> does not need a second pass over <see cref="Lines"/>.
    /// </summary>
    public static BudgetOutcome Evaluate(Nation nation, float weeklyOutput, bool atWar, float[] perLine, out float debtInterest) =>
        Evaluate(nation, weeklyOutput, atWar, perLine, out debtInterest, null);

    internal static float ProjectBalance(Nation nation, float weeklyOutput, bool atWar, Dictionary<BudgetLine, float> proposal) =>
        Evaluate(nation, weeklyOutput, atWar, null, out _, proposal).Balance;

    private static BudgetOutcome Evaluate(Nation nation, float weeklyOutput, bool atWar, float[] perLine,
        out float debtInterest, Dictionary<BudgetLine, float> proposal)
    {
        debtInterest = 0f;
        if (nation is null) return default;
        Span<float> slots = stackalloc float[SlotCount];
        FillSlots(nation, atWar, slots);
        // Once for the whole budget: every levy is charged against the same week's output,
        // so what the country is willing to hand over is one number, not six.
        var compliance = ComplianceCore(nation, weeklyOutput, slots, proposal: proposal);

        float revenue = 0f, taxation = 0f, expenses = 0f;
        float growth = 0f, living = 0f, literacy = 0f, radicalism = 0f, stability = 0f;
        var record = perLine is not null && perLine.Length >= Lines.Count;
        var taxEfficiency = float.NaN;
        var debtOutstanding = float.NaN;

        for (var lineIndex = 0; lineIndex < Lines.Count; lineIndex++)
        {
            var line = Lines[lineIndex];
            var isLevy = IsLevy(line);
            if (isLevy && float.IsNaN(taxEfficiency))
                taxEfficiency = NationalModifiers.FactorSlot(nation, NationalModifiers.SlotTaxEfficiency);
            var basis = BasisOfCached(nation, line, weeklyOutput, ref debtOutstanding);
            var yield = EffectiveYield(nation, line, basis, weeklyOutput);
            var rate = RateOf(nation, line, proposal);
            var amount = EconomyRulesHook.EvaluateBudgetLineAmount(
                basis, rate, yield, ScaleOf(line, slots),
                nation.DebtMechanicActive && (line.IsDebtInterest || line.Id == "debt_interest"),
                nation.PublicDebt, nation.DebtSpreadAnnual,
                isLevy, compliance, isLevy ? taxEfficiency : 1f, line.Charge == BudgetBasis.TradeBalance);

            if (line.Charge == BudgetBasis.TradeBalance && basis < 0f && yield < line.LossYield && weeklyOutput > 0f)
            {
                var shifted = -basis * (line.LossYield - yield) * rate * ScaleOf(line, slots);
                living -= .001f * Math.Clamp(shifted / weeklyOutput, 0f, 1f);
            }
            if (record) perLine[lineIndex] += line.Side == BudgetSide.Expense ? -amount : amount;
            if (line.Side == BudgetSide.Revenue)
            {
                revenue += amount;
                if (line.Charge is BudgetBasis.Output or BudgetBasis.Debt) taxation += amount;
            }
            else
            {
                expenses += amount;
                if (line.Charge == BudgetBasis.Debt) debtInterest += amount;
            }

            if (!line.PlayerSet) continue;
            var above = rate - line.Neutral;
            growth += above * line.Growth;
            living += above * line.Living;
            literacy += above * line.Literacy;
            radicalism += above * line.Radicalism;
            stability += above * line.Stability;

            if (line.ResentedAbove <= 0f) continue;
            var resented = MathF.Max(0f, rate - line.ResentedAbove);
            if (resented <= 0f) continue;
            living += resented * line.ResentedLiving;
            radicalism += resented * line.ResentedRadicalism;
        }

        // The one place a timed income penalty (IncomePenalties) touches money: a share of the
        // gross revenue, never of the expenses, and never below nothing.
        var penalty = IncomePenalties.Share(nation) * MathF.Max(0f, revenue);
        revenue -= penalty;

        return new BudgetOutcome(revenue, taxation, expenses,
            growth, living, literacy, radicalism, stability, penalty);
    }

    /// <summary>
    /// Write the week out line by line, for the one country somebody is looking at.
    ///
    /// Only ever called for a human's country. Composing seventeen labels for two hundred
    /// and sixty cabinets nobody is reading was, when the budget had eight lines, fifty
    /// thousand sentences a simulated year written for an empty room.
    /// </summary>
    public static void Itemise(Nation nation, float weeklyOutput, bool atWar, Campaign campaign = null)
    {
        if (nation is null) return;
        Span<float> slots = stackalloc float[SlotCount];
        FillSlots(nation, atWar, slots);
        var compliance = ComplianceCore(nation, weeklyOutput, slots);
        nation.Budget.Begin(Loc.Get("Weekly balance"), "money");
        var revenue = 0f;
        foreach (var line in Lines)
        {
            var amount = AmountFromSlots(nation, line, weeklyOutput, compliance, slots);
            var sign = line.Side == BudgetSide.Expense ? -1f : 1f;
            if (line.Side == BudgetSide.Revenue) revenue += amount;
            nation.Budget.Add(Label(nation, line, campaign), sign * amount);
        }
        var penalty = IncomePenalties.Share(nation) * MathF.Max(0f, revenue);
        if (penalty > 0f) nation.Budget.Add(Loc.Get("Income penalties"), -penalty);
    }

    /// <summary>
    /// What a line is called on the screen, with its rate in it when it has one a
    /// government chose. Both halves come out of the localisation table, so translating
    /// the budget is translating rows rather than editing the tick.
    /// </summary>
    public static string Label(Nation nation, BudgetLine line, Campaign campaign = null)
    {
        var name = Loc.Get(line.NameFor(campaign));
        if (line.IsDebtInterest && HistoricalFinance.UsesEarlyBudget(campaign)) return name;
        if (!line.PlayerSet) return name;
        return Loc.Format("{0} at {1}", name, RateOf(nation, line).ToString("P0",
            System.Globalization.CultureInfo.CurrentCulture));
    }

    internal static BudgetBreakdown ComputeBreakdown(Nation nation, float weeklyOutput, bool atWar, BudgetReading reading)
    {
        if (nation is null) return default;
        Span<float> slots = stackalloc float[SlotCount];
        FillSlots(nation, atWar, slots);
        var compliance = ComplianceCore(nation, weeklyOutput, slots);

        float taxes = 0f, tariffs = 0f, tradeSoe = 0f;
        float military = 0f, admin = 0f, policing = 0f, welfare = 0f, education = 0f, healthcare = 0f, debtService = 0f, foreignAidOther = 0f;
        var taxEfficiency = float.NaN;
        var debtOutstanding = float.NaN;

        for (var i = 0; i < Lines.Count; i++)
        {
            var line = Lines[i];
            var isLevy = IsLevy(line);
            if (isLevy && float.IsNaN(taxEfficiency))
                taxEfficiency = NationalModifiers.FactorSlot(nation, NationalModifiers.SlotTaxEfficiency);
            var basis = BasisOfCached(nation, line, weeklyOutput, ref debtOutstanding);
            var yield = EffectiveYield(nation, line, basis, weeklyOutput);
            var rate = RateOf(nation, line);
            var amount = EconomyRulesHook.EvaluateBudgetLineAmount(
                basis, rate, yield, ScaleOf(line, slots),
                nation.DebtMechanicActive && (line.IsDebtInterest || line.Id == "debt_interest"),
                nation.PublicDebt, nation.DebtSpreadAnnual,
                isLevy, compliance, isLevy ? taxEfficiency : 1f, line.Charge == BudgetBasis.TradeBalance);

            if (line.Side == BudgetSide.Revenue)
            {
                if (line.Charge == BudgetBasis.Tariffs || string.Equals(line.Id, "tariffs", StringComparison.OrdinalIgnoreCase))
                    tariffs += amount;
                else if (line.Charge == BudgetBasis.TradeBalance ||
                         string.Equals(line.Id, "trade", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(line.Id, "state_enterprise", StringComparison.OrdinalIgnoreCase))
                    tradeSoe += amount;
                else
                    taxes += amount;
            }
            else
            {
                if (line.Charge == BudgetBasis.Debt || line.IsDebtInterest ||
                    string.Equals(line.Id, "debt_interest", StringComparison.OrdinalIgnoreCase))
                    debtService += amount;
                else switch (line.Id)
                {
                    case "armed_forces": military += amount; break;
                    case "administration": admin += amount; break;
                    case "policing": policing += amount; break;
                    case "welfare": welfare += amount; break;
                    case "education": education += amount; break;
                    case "health_care": healthcare += amount; break;
                    default: foreignAidOther += amount; break;
                }
            }
        }

        var rawExp = military + admin + policing + welfare + education + healthcare + debtService + foreignAidOther;
        if (reading.Expenses >= 0f && rawExp > 1e-6f && MathF.Abs(reading.Expenses - rawExp) > 1e-6f)
        {
            var expScale = reading.Expenses / rawExp;
            military *= expScale;
            admin *= expScale;
            policing *= expScale;
            welfare *= expScale;
            education *= expScale;
            healthcare *= expScale;
            debtService *= expScale;
            foreignAidOther *= expScale;
        }
        else if (rawExp <= 1e-6f && reading.Expenses > 0f)
        {
            foreignAidOther += reading.Expenses;
        }
        var totalExpenses = military + admin + policing + welfare + education + healthcare + debtService + foreignAidOther;

        // Reconcile revenue lines to settled Balance + TotalExpenses (absorbing IncomePenalty & macro contraction smoothly).
        var targetRevenue = reading.Balance + totalExpenses;
        var rawRevenue = taxes + tariffs + tradeSoe;
        var revDelta = targetRevenue - rawRevenue;
        if (MathF.Abs(revDelta) > 1e-6f)
        {
            var posTax = MathF.Max(0f, taxes);
            var posTariffs = MathF.Max(0f, tariffs);
            var posTrade = MathF.Max(0f, tradeSoe);
            var posSum = posTax + posTariffs + posTrade;
            if (posSum > 1e-6f && posSum + revDelta >= 0f)
            {
                var scalePos = (posSum + revDelta) / posSum;
                if (taxes > 0f) taxes *= scalePos;
                if (tariffs > 0f) tariffs *= scalePos;
                if (tradeSoe > 0f) tradeSoe *= scalePos;
            }
            else
            {
                taxes += revDelta;
            }
        }
        var totalRevenue = taxes + tariffs + tradeSoe;
        var netBalance = totalRevenue - totalExpenses;

        return new BudgetBreakdown(
            Taxes: taxes,
            Tariffs: tariffs,
            TradeSoe: tradeSoe,
            TotalRevenue: totalRevenue,
            Military: military,
            Admin: admin,
            Policing: policing,
            Welfare: welfare,
            Education: education,
            Healthcare: healthcare,
            DebtService: debtService,
            ForeignAidOther: foreignAidOther,
            TotalExpenses: totalExpenses,
            NetBalance: netBalance);
    }
}
