// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    internal static DiplomaticRelation ScenarioPair(JsonObject source) =>
        source.Deserialize<DiplomaticRelation>(ScenarioOptions) ?? throw ScenarioSnapshotTerms.Invalid("scenario.pair.stance");
}

public sealed partial class ScenarioMapDraft
{
    public sealed record SavedPair(string First, string Second, bool Exists, ScenarioSnapshotTerms Terms, string Json);

    private static readonly JsonSerializerOptions PairFormat = new() { WriteIndented = true };

    private int SnapshotCountry(string tag)
    {
        foreach (var country in _world["Nations"].AsArray())
            if (string.Equals(country["Tag"].GetValue<string>(), tag, StringComparison.OrdinalIgnoreCase))
                return country["Id"].GetValue<int>();
        throw new InvalidDataException(Loc.Get("scenario.sheet.unknown"));
    }

    private static string PairKey(int a, int b)
    {
        if (a == b || a < 0 || b < 0) throw new InvalidDataException(Loc.Get("Choose two countries."));
        return (((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b)).ToString(CultureInfo.InvariantCulture);
    }

    private int SnapshotDay => _world["ElapsedDays"]?.GetValue<int>() ?? 0;

    public IReadOnlyList<string> StoredPartners(string tag)
    {
        var ids = new HashSet<int>();
        var first = SnapshotCountry(tag);
        if (_world["Relations"] is not JsonObject saved) return Array.Empty<string>();
        foreach (var (key, _) in saved)
        {
            if (!long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var value)) continue;
            var a = (int)(value >> 32);
            var b = (int)value;
            if (a == first) ids.Add(b);
            else if (b == first) ids.Add(a);
        }
        return _world["Nations"].AsArray().Where(n => ids.Contains(n["Id"].GetValue<int>()))
            .Select(n => n["Tag"].GetValue<string>()).Order(StringComparer.Ordinal).ToArray();
    }

    public SavedPair ReadSnapshotPair(string first, string second)
    {
        var a = SnapshotCountry(first);
        var b = SnapshotCountry(second);
        var key = PairKey(a, b);
        var row = _world["Relations"]?[key] as JsonObject;
        var pair = row is null ? new DiplomaticRelation { A = Math.Min(a, b), B = Math.Max(a, b) }
            : SaveSystem.ScenarioPair(row);
        var json = row ?? SaveSystem.BlankScenarioNode(pair);
        return new(first, second, row is not null, ScenarioSnapshotTerms.Of(pair, a, SnapshotDay), json.ToJsonString(PairFormat));
    }

    public void EditSnapshotPair(SavedPair source, ScenarioSnapshotTerms terms) => EditSnapshotPair(source, terms, null);

    internal void EditSnapshotPair(SavedPair source, ScenarioSnapshotTerms terms, TradeEdit trade, MissionEdits missions = null)
    {
        if (terms == source.Terms && trade is null && missions?.First is null && missions?.Second is null) return;
        terms.Validate(source.Terms);
        if (trade is not null) RequireOpenTrade(terms);
        CommitPair(source, (world, pair, first) =>
        {
            var result = ScenarioJsonFields.Object(source.Json);
            if (terms != source.Terms)
            {
                var before = SaveSystem.BlankScenarioNode(pair).AsObject();
                terms.Apply(world, pair, first, source.Terms);
                CopyPairChanges(result, before, SaveSystem.BlankScenarioNode(pair).AsObject());
            }
            if (trade is not null) ApplyTradeEdit(result, pair, first, trade, source.Terms.Trade);
            if (missions is not null) ApplyMissions(world, pair, first, result, missions);
            return result;
        });
    }

    public void EditSnapshotPair(SavedPair source, string json)
    {
        var raw = ScenarioJsonFields.Object(json);
        var prior = ScenarioJsonFields.Object(source.Json);
        if (JsonNode.DeepEquals(raw, prior)) return;
        foreach (var (key, _) in prior)
            if (!raw.ContainsKey(key)) throw ScenarioSnapshotTerms.Invalid(key);
        foreach (var key in new[] { "A", "B", "Dormant" })
            if (!JsonNode.DeepEquals(raw[key], prior[key])) throw ScenarioSnapshotTerms.Invalid(key);
        RequireUniqueFields(raw);
        var savedTrade = raw[StoredName(raw, "Trade")];
        var tradeChanged = !JsonNode.DeepEquals(savedTrade, prior[StoredName(prior, "Trade")]);
        if (tradeChanged && savedTrade is JsonObject trade) RequireUniqueFields(trade);
        var edited = SaveSystem.ScenarioPair(raw);
        ValidateSavedFields(edited, tradeChanged);
        CommitPair(source, (world, original, first) =>
        {
            var terms = ScenarioSnapshotTerms.Of(edited, first, SnapshotDay);
            terms.Validate(source.Terms);
            if (tradeChanged && terms.Trade) RequireOpenTrade(terms);
            if (edited.A != original.A || edited.B != original.B || edited.Dormant != original.Dormant)
                throw ScenarioSnapshotTerms.Invalid("scenario.pair.stance");
            ScenarioSnapshotTerms.Reprice(world, edited, terms.Opinion != source.Terms.Opinion ? terms.Opinion : null);
            raw["Opinion"] = edited.Opinion;
            if (terms.Opinion != source.Terms.Opinion) raw["Reasons"] = SaveSystem.BlankScenarioNode(edited.Reasons);
            return raw;
        });
    }

    private static void ValidateSavedFields(DiplomaticRelation edited, bool tradeChanged)
    {
        if (edited.Reasons.Any(r => r is null || string.IsNullOrEmpty(r.Id) || !float.IsFinite(r.Scale) || r.Scale < 0 || r.Stacks < 1))
            throw ScenarioSnapshotTerms.Invalid("Reasons");
        if (edited.LoanOutstanding < 0 || !float.IsFinite(edited.LoanOutstanding) ||
            edited.LoanOutstanding > 0 && edited.LoanLender != edited.A && edited.LoanLender != edited.B)
            throw ScenarioSnapshotTerms.Invalid("LoanOutstanding");
        if (edited.Schedule is { } schedule && (!schedule.Valid() || edited.LoanOutstanding <= 0 ||
            edited.LoanOutstanding > schedule.PriceCeiling + .000001f))
            throw ScenarioSnapshotTerms.Invalid("Schedule");
        if (edited.LoanWeekly < 0 || !float.IsFinite(edited.LoanWeekly) || edited.LoanMissedWeeks < 0)
            throw ScenarioSnapshotTerms.Invalid("LoanWeekly");
        if (edited.TradeAgreement != (edited.Trade is not null)) throw ScenarioSnapshotTerms.Invalid("scenario.pair.trade");
        if (edited.Trade is not null) CheckTrade(edited.Trade, edited, tradeChanged);
    }

    private void CommitPair(SavedPair source, Func<Campaign, DiplomaticRelation, int, JsonObject> change)
    {
        if (NeutralStart) throw new InvalidDataException(Loc.Get("scenario.pair.neutral"));
        if (ReadSnapshotPair(source.First, source.Second) != source) throw new InvalidDataException(Loc.Get("scenario.pair.stale"));
        var first = SnapshotCountry(source.First);
        var second = SnapshotCountry(source.Second);
        var key = PairKey(first, second);
        // Replay against a detached campaign. In particular Opinion needs the
        // actual politics, reputation and claims of the edited world.
        var world = PreviewWorld();
        var pair = CampaignDiplomacy.Peek(world, first, second) ?? CampaignDiplomacy.Get(world, first, second);
        var before = _world["Relations"]?[key];
        var after = change(world, pair, first);
        if (JsonNode.DeepEquals(before, after)) return;
        CheckMissions(world, before as JsonObject, after);
        PutRelation(key, after);
        RecordChange("Relations", before, after, key: key);
    }

    private void PutRelation(string key, JsonNode row)
    {
        var records = (_world["Relations"] ??= new JsonObject()).AsObject();
        if (row is null) records.Remove(key);
        else records[key] = row.DeepClone();
    }
}
