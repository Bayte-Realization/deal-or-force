// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioMapDraft
{
    // Both halves are in picker order. Each cut belongs to the country importing the goods.
    internal sealed record ImportTerms(float Cut, string[] Goods);
    internal sealed record TradeEdit(int Years, ImportTerms First, ImportTerms Second);
    internal sealed record SavedTrade(TradeEdit Terms, int SignedDay, int EndsDay, int Today,
        string Supplier, string SupplyGood, float SupplyShare)
    {
        internal int EndFor(int years) => years == Terms.Years ? EndsDay : TradeEnd(SignedDay, years);
    }

    internal SavedTrade ReadSnapshotTrade(SavedPair source)
    {
        var pair = SaveSystem.ScenarioPair(ScenarioJsonFields.Object(source.Json));
        var first = SnapshotCountry(source.First);
        var second = pair.Other(first);
        var trade = pair.TradeAgreement && pair.Trade is not null ? pair.Trade : TradeTerms.Legacy(SnapshotDay);
        if (!pair.TradeAgreement)
        {
            // A new agreement starts with the same catalogue defaults as AgreementSystem.Sign.
            var defaults = TradeTerms.Copy(trade);
            if (TradeTerms.Sanitize(defaults, pair.A, pair.B).Length == 0) trade = defaults;
        }
        ImportTerms Half(int from, int partner) => new(trade.CutOf(from, partner), trade.GoodsOf(from, partner));
        var terms = new TradeEdit(trade.Years, Half(first, second), Half(second, first));
        var supplier = trade.GuarantorId == first ? source.First : trade.GuarantorId == second ? source.Second : "";
        return new(terms, trade.SignedDay, trade.EndsDay, SnapshotDay, supplier, trade.GuaranteeGood, trade.GuaranteeShare);
    }

    private static int TradeEnd(int signed, int years) =>
        years == 0 ? -1 : (int)Math.Min(int.MaxValue, (long)signed + 365L * years);

    private static void RequireOpenTrade(ScenarioSnapshotTerms terms)
    {
        if (!terms.Trade) throw ScenarioSnapshotTerms.Invalid("scenario.pair.trade");
        if (terms.Stance == DiplomaticStance.AtWar) throw new InvalidDataException(Loc.Get("scenario.pair.war"));
        if (terms.First.Embargo || terms.Second.Embargo)
            throw new InvalidDataException(Loc.Get("scenario.pair.trade_conflict"));
    }

    // Sanitize normally rounds cuts and discards unknown goods. An editor must flag
    // those changes before writing the original, otherwise a different deal can load.
    private static void CheckTrade(TradeTerms input, DiplomaticRelation pair, bool changed)
    {
        var clean = TradeTerms.Copy(input);
        var error = TradeTerms.Sanitize(clean, pair.A, pair.B);
        if (error.Length > 0) throw new InvalidDataException(error);
        if (!changed) return;
        // Decimal catalogue steps need the same float tolerance as opening treaties.
        static float Original(float raw, float normalized) =>
            raw is >= 0 and <= 1 && MathF.Abs(raw - normalized) <= .00001f ? raw : normalized;
        clean.CutA = Original(input.CutA, clean.CutA);
        clean.CutB = Original(input.CutB, clean.CutB);
        clean.GuaranteeShare = Original(input.GuaranteeShare, clean.GuaranteeShare);
        if (!TradeTerms.SameTerms(input, clean))
            throw new InvalidDataException(Loc.Format("scenario.pair.trade_limits", Fmt.Percent(TradeTermsCatalog.Spec.CutStep)));
    }

    private void ApplyTradeEdit(JsonObject row, DiplomaticRelation pair, int first, TradeEdit edit, bool existing)
    {
        RequireUniqueFields(row);
        var old = TradeTerms.Copy(pair.Trade) ?? TradeTerms.Legacy(SnapshotDay);
        var next = TradeTerms.Copy(old);
        var second = pair.Other(first);
        next.SetHalf(first, second, edit.First.Cut, edit.First.Goods);
        next.SetHalf(second, first, edit.Second.Cut, edit.Second.Goods);
        next.Years = edit.Years;
        CheckTrade(next, pair, changed: true);
        if (next.Years != old.Years) next.EndsDay = TradeEnd(old.SignedDay, next.Years);
        if (next.SignedDay > SnapshotDay || (next.Years > 0 || next.EndsDay >= 0) && next.EndsDay <= SnapshotDay)
            throw new InvalidDataException(Loc.Get("scenario.pair.trade_expired"));
        if (!existing) next.Preset = "";
        // Revising terms must not re-sign, reset deliveries or rebuild the saved object.
        var key = StoredName(row, "Trade");
        var updated = SaveSystem.BlankScenarioNode(next).AsObject();
        if (row[key] is JsonObject trade)
            CopyPairChanges(trade, SaveSystem.BlankScenarioNode(old).AsObject(), updated);
        else row[key] = updated;
    }

    private static string StoredName(JsonObject row, string key) =>
        row.FirstOrDefault(field => field.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Key ?? key;

    private static void RequireUniqueFields(JsonObject raw)
    {
        if (raw.Select(p => p.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != raw.Count)
            throw ScenarioSnapshotTerms.Invalid("scenario.pair.advanced");
    }

    private static void CopyPairChanges(JsonObject raw, JsonObject before, JsonObject after)
    {
        RequireUniqueFields(raw);
        foreach (var (key, value) in after)
            if (!JsonNode.DeepEquals(value, before[key])) raw[StoredName(raw, key)] = value?.DeepClone();
    }
}
