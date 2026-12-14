using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public sealed partial class Campaign
{
    /// <summary>
    /// Data-oriented unified schema metadata and optional editor overrides.
    /// Empty by default so unmodified 2024 worlds serialize cleanly and retain identical fingerprints.
    /// </summary>
    public readonly SchemaEditorRegistry EditorSchema = new();
}

public enum SchemaCategory : byte
{
    Countries = 0,
    States = 1,
    Eras = 2,
    Characters = 3,
    Resources = 4,
    Defines = 5,
    Scripting = 6,
}

public enum SchemaFieldType : byte
{
    Float = 0,
    Int32 = 1,
    Bool = 2,
    StringId = 3,
    TagRef = 4,
    ColorHex = 5,
    EnumValue = 6,
}

public readonly record struct SchemaFieldDescriptor(
    SchemaCategory Category,
    string Key,
    string Label,
    SchemaFieldType FieldType,
    float MinValue,
    float MaxValue,
    float DefaultValue);

public sealed class SchemaOverrideRecord
{
    public SchemaCategory Category { get; set; }
    public string TargetId { get; set; } = "";
    public string FieldKey { get; set; } = "";
    public string RawValue { get; set; } = "";
}

/// <summary>
/// Central schema descriptor metadata and zero-overhead override container for the unified editor.
/// </summary>
public sealed class SchemaEditorRegistry
{
    private static readonly SchemaFieldDescriptor[] BuiltInDescriptors =
    {
        new(SchemaCategory.Countries, "tag", "ISO / Tag", SchemaFieldType.StringId, 0, 0, 0),
        new(SchemaCategory.Countries, "gdp", "Starting GDP (B)", SchemaFieldType.Float, 0.01f, 200000f, 100f),
        new(SchemaCategory.Countries, "stability", "Stability", SchemaFieldType.Float, 0f, 1f, 0.62f),
        new(SchemaCategory.Countries, "map_colour", "Map Colour", SchemaFieldType.ColorHex, 0, 0, 0),
        new(SchemaCategory.States, "population", "State Population", SchemaFieldType.Int32, 0, 2000000000f, 100000f),
        new(SchemaCategory.States, "literacy", "Literacy", SchemaFieldType.Float, 0f, 1f, 0.70f),
        new(SchemaCategory.States, "urbanization", "Urbanization", SchemaFieldType.Float, 0f, 1f, 0.50f),
        new(SchemaCategory.Eras, "anchor_year", "Era Anchor Year", SchemaFieldType.Float, 1619f, 2024f, 2024f),
        new(SchemaCategory.Eras, "annex_infamy_mult", "Annex Infamy Multiplier", SchemaFieldType.Float, 0f, 4f, 1.6f),
        new(SchemaCategory.Eras, "trade_dist_friction", "Trade Distance Friction", SchemaFieldType.Float, 0.1f, 5f, 0.65f),
        new(SchemaCategory.Characters, "role", "Role Slot", SchemaFieldType.EnumValue, 0f, 5f, 0f),
        new(SchemaCategory.Characters, "skill_level", "Skill Level", SchemaFieldType.Int32, 0f, 10f, 1f),
        new(SchemaCategory.Resources, "base_price", "Base Price", SchemaFieldType.Float, 0.1f, 1000f, 10f),
        new(SchemaCategory.Defines, "combat_fortune", "Combat Fortune", SchemaFieldType.Float, 0f, 1f, 0.18f),
        new(SchemaCategory.Scripting, "trigger_scope", "Trigger Scope", SchemaFieldType.EnumValue, 0f, 8f, 0f),
    };

    private List<SchemaOverrideRecord> _overrides;

    public static ReadOnlySpan<SchemaFieldDescriptor> Descriptors => BuiltInDescriptors;

    public int OverrideCount => _overrides?.Count ?? 0;

    public bool TryFindDescriptor(SchemaCategory category, string key, out SchemaFieldDescriptor descriptor)
    {
        for (var i = 0; i < BuiltInDescriptors.Length; i++)
        {
            if (BuiltInDescriptors[i].Category == category &&
                string.Equals(BuiltInDescriptors[i].Key, key, StringComparison.Ordinal))
            {
                descriptor = BuiltInDescriptors[i];
                return true;
            }
        }
        descriptor = default;
        return false;
    }

    public bool ValidateNumericBounds(SchemaCategory category, string key, float value)
    {
        if (!float.IsFinite(value)) return false;
        if (!TryFindDescriptor(category, key, out var d)) return true;
        if (d.FieldType is SchemaFieldType.Float or SchemaFieldType.Int32 or SchemaFieldType.EnumValue)
            return value >= d.MinValue && value <= d.MaxValue;
        return true;
    }

    public void SetOverride(SchemaCategory category, string targetId, string fieldKey, string rawValue)
    {
        if (string.IsNullOrWhiteSpace(targetId) || string.IsNullOrWhiteSpace(fieldKey)) return;
        _overrides ??= new List<SchemaOverrideRecord>(8);
        for (var i = 0; i < _overrides.Count; i++)
        {
            var cur = _overrides[i];
            if (cur.Category == category &&
                string.Equals(cur.TargetId, targetId, StringComparison.Ordinal) &&
                string.Equals(cur.FieldKey, fieldKey, StringComparison.Ordinal))
            {
                cur.RawValue = rawValue ?? "";
                return;
            }
        }
        _overrides.Add(new SchemaOverrideRecord
        {
            Category = category,
            TargetId = targetId,
            FieldKey = fieldKey,
            RawValue = rawValue ?? "",
        });
    }

    public void Clear() => _overrides?.Clear();

    public List<SchemaOverrideRecord> ExportForSave()
    {
        if (_overrides is null || _overrides.Count == 0) return null;
        var list = new List<SchemaOverrideRecord>(_overrides.Count);
        for (var i = 0; i < _overrides.Count; i++)
        {
            var src = _overrides[i];
            list.Add(new SchemaOverrideRecord
            {
                Category = src.Category,
                TargetId = src.TargetId,
                FieldKey = src.FieldKey,
                RawValue = src.RawValue,
            });
        }
        return list;
    }

    public void RestoreFromSave(List<SchemaOverrideRecord> records)
    {
        if (records is null || records.Count == 0)
        {
            Clear();
            return;
        }
        _overrides ??= new List<SchemaOverrideRecord>(records.Count);
        _overrides.Clear();
        for (var i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r is null || string.IsNullOrWhiteSpace(r.TargetId) || string.IsNullOrWhiteSpace(r.FieldKey)) continue;
            _overrides.Add(new SchemaOverrideRecord
            {
                Category = r.Category,
                TargetId = r.TargetId,
                FieldKey = r.FieldKey,
                RawValue = r.RawValue ?? "",
            });
        }
    }

    public void WriteFingerprint(ref ulong hash)
    {
        if (_overrides is null || _overrides.Count == 0) return;
        MixInt(ref hash, "schema_ov".Length);
        MixInt(ref hash, _overrides.Count);
        for (var i = 0; i < _overrides.Count; i++)
        {
            var o = _overrides[i];
            MixInt(ref hash, (int)o.Category);
            MixStr(ref hash, o.TargetId);
            MixStr(ref hash, o.FieldKey);
            MixStr(ref hash, o.RawValue);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MixInt(ref ulong h, int v)
    {
        h ^= unchecked((ulong)(uint)v);
        h *= 1099511628211UL;
    }

    private static void MixStr(ref ulong h, string s)
    {
        var str = s ?? "";
        MixInt(ref h, str.Length);
        for (var i = 0; i < str.Length; i++) MixInt(ref h, str[i]);
    }
}
