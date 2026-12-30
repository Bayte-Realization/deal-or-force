using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    public readonly record struct Country(string Tag, string Name);
    public readonly record struct Figures(float? Treasury, float? TaxRate, int? Personnel, float? PublicDebt)
    {
        // Sparse input only. Omitted lines stay as written, null removes the local override.
        public IReadOnlyDictionary<string, float?> RevenueEdits { get; init; }
    }
    public IReadOnlyList<Country> Countries => _countries ??= Roster().OrderBy(c => c.Tag, StringComparer.Ordinal).ToArray();
    private Country[] _countries;
    private readonly List<string> _orderedStock = new();
    private const string FiguresFile = "zz_workshop.json";
    private readonly Dictionary<string, (string Text, JsonObject Data)> _parsed = new(StringComparer.Ordinal);

    private ScenarioWorldBuilder.RosterRow[] _rosterRows;
    private ScenarioWorldBuilder.RosterRow[] RosterRows()
    {
        if (string.IsNullOrWhiteSpace(_source.Roster)) return null;
        if (_rosterRows is not null) return _rosterRows;
        var file = ScenarioHistorySource.PathIn(_tableRoot, _source.Roster);
        return _rosterRows = ScenarioWorldBuilder.ReadRoster(File.ReadAllText(file), Path.GetFileName(file), null).ToArray();
    }

    private IEnumerable<Country> Roster() =>
        RosterRows()?.Select(row => new Country(row.Tag, row.Name)) ?? MapRoster();

    internal static IEnumerable<Country> MapRoster()
    {
        var merged = CountryMerges.GroundByMapIndex();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in WorldMapTables.CountryRows)
        {
            var fields = row.Split('|');
            if (fields.Length < 10 || !int.TryParse(fields[0], out var index) || merged.ContainsKey(index)) continue;
            var tag = ScenarioCatalog.CountryTag(fields);
            if (seen.Add(tag)) yield return new Country(tag, fields[2]);
        }
    }

    private string Tag(string input)
    {
        var country = Countries.FirstOrDefault(c => string.Equals(c.Tag, input?.Trim(), StringComparison.OrdinalIgnoreCase));
        return country.Tag ?? throw new InvalidDataException(Loc.Get("scenario.sheet.unknown"));
    }

    private JsonObject ReadDocument(string path)
    {
        var text = Text(path);
        if (_parsed.TryGetValue(path, out var saved) && ReferenceEquals(text, saved.Text)) return saved.Data;
        try
        {
            var data = ScenarioJsonFields.Object(StructuredData.ToJson(path, text));
            _parsed[path] = (text, data);
            return data;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or ArgumentException)
        {
            throw new InvalidDataException(Loc.Format("scenario.sheet.repair_fmt", path), ex);
        }
    }

    private IEnumerable<string> OrderedFiles(string category)
    {
        var prefix = "history/" + category + "/";
        var stock = _orderedStock.Where(p => p.StartsWith(prefix, StringComparison.Ordinal));
        var added = _documents.Keys.Where(p => p.StartsWith(prefix, StringComparison.Ordinal) && !_orderedStock.Contains(p));
        return stock.Concat(added.Order(StringComparer.OrdinalIgnoreCase));
    }

    private static float? Number(JsonNode item) =>
        item is JsonValue value && value.TryGetValue<float>(out var number) && float.IsFinite(number) ? number : null;

    // Both NationByTag and the personnel table ignore case. Replay every
    // matching row in file order, including partial overrides in handmade mods.
    private IEnumerable<JsonNode> CountryRows(string category, string tag)
    {
        foreach (var path in OrderedFiles(category))
        foreach (var (key, value) in ReadDocument(path))
            if (string.Equals(key, tag, StringComparison.OrdinalIgnoreCase)) yield return value;
    }

    public Figures CountryFigures(string input)
    {
        var tag = Tag(input);
        float? treasury = null, tax = null, debt = null;
        int? personnel = null;
        foreach (var record in CountryRows("countries", tag).OfType<JsonObject>())
        {
            treasury = Number(record["treasury"]) ?? treasury;
            tax = Number(record["tax_rate"]) ?? tax;
            debt = Number(record["public_debt"]) ?? debt;
        }
        foreach (var row in CountryRows("units", tag))
            if (Number(row) is { } troops)
                personnel = (int)troops;
        return new(treasury, tax, personnel, debt);
    }

    public void EditCountry(string input, Figures changes, bool makePlayer = false)
    {
        var tag = Tag(input);
        ValidateFigures(changes);
        var previous = CountryFigures(tag);
        var edits = new Dictionary<string, string>(StringComparer.Ordinal);
        var fields = ChangedCountryFields(changes, previous);
        if (fields.Count > 0 || changes.RevenueEdits is { Count: > 0 })
            EditFigures("countries", edits, text => EditCountryRow(text, tag, fields, changes.RevenueEdits));
        if (changes.Personnel is { } troops && troops != previous.Personnel)
            EditFigures("units", edits, text => ScenarioJsonFields.Set(text,
                new JsonObject { [FigureKey(text, "units", tag)] = troops }));
        // A bad second file cannot leave a half-applied change or move the player.
        AcceptFigures(edits);
        if (makePlayer) PlayerCountry = tag;
    }

    private static JsonObject ChangedCountryFields(Figures changes, Figures previous)
    {
        var fields = new JsonObject();
        if (changes.Treasury is { } cash && cash != previous.Treasury) fields["treasury"] = cash;
        if (changes.TaxRate is { } tax && tax != previous.TaxRate) fields["tax_rate"] = tax;
        if (changes.PublicDebt is { } debt && debt != previous.PublicDebt) fields["public_debt"] = debt;
        return fields;
    }

    private string FigureKey(string text, string category, string tag)
    {
        var table = ScenarioJsonFields.Object(text);
        try
        {
            var key = ExistingKey(table, tag);
            if (table.TryGetPropertyValue(key, out var value) &&
                (category == "units" ? Number(value) is null : value is not JsonObject))
                throw new InvalidDataException(Loc.Get("scenario.source.invalid_object"));
            return key;
        }
        catch (InvalidDataException error)
        {
            var path = ScenarioHistorySource.Relative(Id, category + "/" + FiguresFile);
            throw new InvalidDataException(Loc.Format("scenario.sheet.repair_fmt", path + " · " + tag), error);
        }
    }

    private static void ValidateFigures(Figures changes)
    {
        if (changes.Treasury is { } cash && !float.IsFinite(cash))
            throw new InvalidDataException(Loc.Get("scenario.sheet.bad_treasury"));
        if (changes.PublicDebt is { } debt && (!float.IsFinite(debt) || debt < 0))
            throw new InvalidDataException(Loc.Get("scenario.sheet.bad_debt"));
        if (changes.TaxRate is { } tax && (!float.IsFinite(tax) || tax is < .05f or > .55f))
            throw new InvalidDataException(Loc.Get("scenario.sheet.bad_tax"));
        if (changes.Personnel < 0) throw new InvalidDataException(Loc.Get("scenario.sheet.bad_army"));
    }

    private void EditFigures(string category, Dictionary<string, string> changes, Func<string, string> edit)
    {
        var path = ScenarioHistorySource.Relative(Id, category + "/" + FiguresFile);
        var target = _documents.Keys.FirstOrDefault(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) ?? path;
        foreach (var other in OrderedFiles(category))
        {
            if (other == target || _templates.ContainsKey(other)) continue;
            var duplicate = SameStem(other, target);
            if (!duplicate && StringComparer.OrdinalIgnoreCase.Compare(other, target) <= 0) continue;
            if (!duplicate && category == "states" && OnlyResourceDeposits(other)) continue;
            throw new InvalidDataException(Loc.Format("scenario.sheet.later_file_fmt", other));
        }
        var original = _documents.GetValueOrDefault(target, "{\n}\n");
        changes[target] = edit(original);
    }

    private bool OnlyResourceDeposits(string path) => ReadDocument(path).All(pair =>
        pair.Value is JsonObject { Count: 1 } row && row["resources"] is JsonObject);

    private static bool SameStem(string a, string b) =>
        string.Equals(Path.GetFileNameWithoutExtension(a), Path.GetFileNameWithoutExtension(b), StringComparison.OrdinalIgnoreCase);
}
