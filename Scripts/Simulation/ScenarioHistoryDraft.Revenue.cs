using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    private const string PolicyRates = "policy_rates";
    private string _newCountrySheet;

    // The basic income tax already has a separate field. Other mod lines, expenses
    // and the bank's key rate stay in the source documents.
    private static readonly HashSet<string> RevenueKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "corporate_tax", "value_added_tax", "payroll_levy", "resource_royalties", "state_enterprise"
    };

    private static bool IsRevenue(BudgetLine line) =>
        line is { PlayerSet: true, Side: BudgetSide.Revenue, Store: BudgetStore.Policy }
        && RevenueKeys.Contains(line.Id) && !BudgetCore.IsKeyRate(line);

    public static IEnumerable<BudgetLine> RevenueLines => BudgetCore.FiscalLines.Where(IsRevenue);

    public string RevenueName(BudgetLine line) => Loc.Get(
        line.HistoricalName.Length > 0 && HistoricalFinance.OpensWithEarlyBudget(_source)
            ? line.HistoricalName : line.Name);

    public string RevenueRangeError(BudgetLine line) => Loc.Format("scenario.record.range",
        RevenueName(line), Fmt.Percent(line.Minimum), Fmt.Percent(line.Maximum));

    public static bool ValidRevenueRate(BudgetLine line, float value) =>
        float.IsFinite(value) && value >= line.Minimum && value <= line.Maximum;

    public readonly record struct RevenueRate(float? Inherited, float? Local);

    private string CountrySheet => ScenarioHistorySource.Relative(Id, "countries/" + FiguresFile);

    public IReadOnlyDictionary<string, RevenueRate> CountryRevenue(string input)
    {
        var tag = Tag(input);
        var rates = new Dictionary<string, RevenueRate>(StringComparer.OrdinalIgnoreCase);
        var sheet = CountrySheet;
        foreach (var path in OrderedFiles("countries"))
        {
            var local = StringComparer.OrdinalIgnoreCase.Equals(sheet, path) && !_orderedStock.Contains(path);
            foreach (var (key, node) in ReadDocument(path))
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(key, tag) || node is not JsonObject row) continue;
                // HistoryDataLoader.ReadPolicyRates applies legacy top-level rates last in each row.
                if (row[PolicyRates] is JsonObject nested) ReadRevenue(nested, rates, local);
                ReadRevenue(row, rates, local);
            }
        }
        return rates;
    }

    private static void ReadRevenue(JsonObject row, Dictionary<string, RevenueRate> rates, bool local)
    {
        foreach (var (key, node) in row)
        {
            if (!RevenueKeys.Contains(key) || Number(node) is not { } raw) continue;
            var line = BudgetCore.Find(key);
            if (!IsRevenue(line)) continue;
            var rate = Math.Clamp(raw, line.Minimum, line.Maximum);
            rates[line.Id] = local ? new(rates.GetValueOrDefault(line.Id).Inherited, rate) : new(rate, null);
        }
    }

    private string EditCountryRow(string text, string tag, JsonObject fields, IReadOnlyDictionary<string, float?> rates)
    {
        var sheet = CountrySheet;
        if (_orderedStock.Contains(sheet, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException(Loc.Format("scenario.sheet.later_file_fmt", sheet));
        var key = FigureKey(text, "countries", tag);
        var result = ScenarioJsonFields.EditObject(text, key, body =>
        {
            var next = ScenarioJsonFields.Set(body, fields);
            if (rates is null) return next;
            foreach (var change in rates) next = RevenueChange(change).Apply(next);
            return next;
        });
        return DropEmptyGroup(result, key);
    }

    private RateEdit RevenueChange(KeyValuePair<string, float?> change)
    {
        var (id, value) = change;
        var line = BudgetCore.Find(id);
        if (!IsRevenue(line)) throw new InvalidDataException(Loc.Get("scenario.source.invalid_object"));
        if (value is { } rate && !ValidRevenueRate(line, rate))
            throw new InvalidDataException(RevenueRangeError(line));
        return new(line, value);
    }

    private readonly record struct RateEdit(BudgetLine Line, float? Value)
    {
        internal string Apply(string body)
        {
            var row = ScenarioJsonFields.Object(body);
            var legacy = ExistingKey(row, Line.Id);
            if (Number(row[legacy]) is not null)
            {
                body = SetValue(body);
                if (Value.HasValue) return body;
            }
            if (!Value.HasValue && !row.ContainsKey(PolicyRates)) return body;
            var result = ScenarioJsonFields.EditObject(body, PolicyRates, SetValue);
            return DropEmptyGroup(result, PolicyRates);
        }

        private string SetValue(string text)
        {
            var row = ScenarioJsonFields.Object(text);
            var key = ExistingKey(row, Line.Id);
            if (row.ContainsKey(key) && Number(row[key]) is null)
                throw new InvalidDataException(Loc.Format("scenario.sheet.repair_fmt", key));
            if (Value.HasValue) return ScenarioJsonFields.Set(text, new JsonObject { [key] = Value.Value });
            if (!row.ContainsKey(key)) return text;
            var removed = ScenarioJsonFields.TakeValue(ref text, key);
            if (removed.Contains('/')) throw new InvalidDataException(Loc.Format("scenario.source.commented_fmt", key));
            return text;
        }
    }

    private static string DropEmptyGroup(string text, string key)
    {
        if (ScenarioJsonFields.Object(text)[key] is not JsonObject { Count: 0 }) return text;
        var reduced = text;
        var removed = ScenarioJsonFields.TakeValue(ref reduced, key);
        return removed.Contains('/') ? text : reduced;
    }

    private void AcceptFigures(IReadOnlyDictionary<string, string> edits)
    {
        // Keep a saved file even when empty: the manifest may already require it.
        var sheet = CountrySheet;
        if (edits.ContainsKey(sheet) && !_documents.ContainsKey(sheet)) _newCountrySheet = sheet;
        foreach (var (path, text) in edits)
        {
            if (path == _newCountrySheet && DiscardEmptySheet(text)) _documents.Remove(path);
            else _documents[path] = text;
        }
    }

    private bool DiscardEmptySheet(string text) => !_baseline.ContainsKey(_newCountrySheet) &&
        !text.Contains('/') && ScenarioJsonFields.Object(text).Count == 0;
}
