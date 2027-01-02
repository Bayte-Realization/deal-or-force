using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace DealOrForce.Simulation;

/// <summary>
/// A save writes what is not already true of a fresh object.
///
/// Nine tenths of a century-long save was the same nothing written forty thousand times: a
/// relation between Tuvalu and Paraguay carries fifty fields, and between most pairs of
/// countries every one of them is still what a new relation starts with - no pact, no
/// embargo, no grievance, no truce. Written out, that was 55 MB of zeros and empty lists in a
/// 247 MB file.
///
/// So a member is left out when its value is exactly what a newly constructed object of the
/// type holds - not what the CLR default is: a field that starts at -1 is written when it is
/// 0, because nation 0 is Indonesia. Loading populates a fresh object, so a member left out
/// comes back as that same value, and the campaign is the one that was saved, field for
/// field. A member whose fresh value is not fixed (two fresh objects disagree - an id handed
/// out by a counter) is always written, as is anything that is not a plain value or an empty
/// collection.
/// </summary>
internal static class SaveDefaults
{
    private static readonly ConcurrentDictionary<Type, bool> Constructible = new();

    /// <summary>
    /// Members never left out. The history, which the save splices into its own empty field at
    /// the end of the file; and anything that says what an object IS - an id, a tag, a name -
    /// because a hand-edited save is read by a person looking for Indonesia, whose id is 0,
    /// and a row that does not say which country it is cannot be found or edited.
    /// </summary>
    private static bool Pinned(JsonTypeInfo info, JsonPropertyInfo property) =>
        info.Type.Name == "CampaignSave" && property.Name is "History" or "ProvinceState" ||
        // What the save was made with. Left out when it equalled a fresh object's value, it was read
        // back as whatever this build's value is, so every version check passed: a save of the old
        // map loaded onto a recut one with every province id pointing somewhere else.
        property.Name is "FormatVersion" or "GameVersion" or "MapDataVersion" or "ProvinceCount" ||
        property.Name.EndsWith("Id", StringComparison.Ordinal) || property.Name.EndsWith("Tag", StringComparison.Ordinal) ||
        property.Name is "Name" or "A" or "B" or "Kind" or "Day";

    /// <summary>
    /// A pinned member that names somebody else, still saying "nobody".
    ///
    /// The pin is for what an object IS, and it catches by the name's ending - so it also caught
    /// every member that points at another country and starts at -1: a relation's mediator, its
    /// intervening power and that power's target were written, as -1, on each of 244,841
    /// relations of a save 107 years long - 22 MB of a 201 MB file saying "nobody" three times a
    /// pair. A member whose fresh value is negative is not the object's own identity (an id of
    /// one's own is never negative), so while it still holds that value it is left out like any
    /// other unchanged member, and loads back as the same -1.
    /// </summary>
    private static bool Nobody(JsonPropertyInfo property, object fresh) =>
        property.Name.EndsWith("Id", StringComparison.Ordinal) && property.Name.Length > 2 &&
        fresh is int value && value < 0;

    /// <summary>How many members of how many types are left out when unchanged (for the bench).</summary>
    public static int Types, Members;

    /// <summary>DOF_SAVE_KEEP_DEFAULTS=1 writes every member, for comparing the two.</summary>
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("DOF_SAVE_KEEP_DEFAULTS") != "1";

    public static void Modify(JsonTypeInfo info)
    {
        if (!Enabled || info.Kind != JsonTypeInfoKind.Object) return;
        if (info.Type.IsValueType || info.Type.IsAbstract) return;
        if (!TryCreate(info, out var first) || !TryCreate(info, out var second)) return;
        Types++;
        ApplyDefaults(info, new Examples(first, second));
    }

    private readonly record struct Examples(object First, object Second);

    private static void ApplyDefaults(JsonTypeInfo info, Examples examples)
    {
        for (var index = 0; index < info.Properties.Count; index++)
        {
            var property = info.Properties[index];
            if (!TryDefault(property, examples, out var fresh)) continue;
            if (Pinned(info, property) && !Nobody(property, fresh)) continue;
            Members++;
            var sparse = SparseRelationMember(info, property, fresh);
            if (sparse is not null) info.Properties[index] = sparse;
            else OmitDefault(property, fresh);
        }
    }

    private static bool TryDefault(JsonPropertyInfo property, Examples examples, out object fresh)
    {
        fresh = null;
        if (property.Get is null || !CanRestore(property)) return false;
        try
        {
            fresh = property.Get(examples.First);
            return Plain(fresh) && Same(fresh, property.Get(examples.Second));
        }
        catch { return false; }
    }

    private static bool CanRestore(JsonPropertyInfo property) =>
        property.Set is not null || property.PropertyType.IsAssignableTo(typeof(ICollection));

    private static void OmitDefault(JsonPropertyInfo property, object fresh)
    {
        var previous = property.ShouldSerialize;
        property.ShouldSerialize = (owner, value) =>
            !Same(value, fresh) && (previous is null || previous(owner, value));
    }

    private static JsonPropertyInfo SparseRelationMember(JsonTypeInfo info, JsonPropertyInfo property, object fresh)
    {
        if (info.Type != typeof(DiplomaticRelation)) return null;
        if (PlainGetter(property) is not { } getter) return null;
        if (fresh is int number) return SparseProperty(info, property, getter, number);
        if (fresh is float amount) return SparseProperty(info, property, getter, amount);
        if (fresh is bool flag) return SparseProperty(info, property, getter, flag);
        return null;
    }

    private static MethodInfo PlainGetter(JsonPropertyInfo property) =>
        property.ShouldSerialize is null && property.CustomConverter is null
            ? (property.AttributeProvider as PropertyInfo)?.GetMethod
            : null;

    // ShouldSerialize receives an object, boxing dozens of unchanged numbers per pair.
    // Compare first. A null result means "omit" only in the writer. On input the same
    // required scalar goes to the original setter, including zero where -1 is the default.
    private static JsonPropertyInfo SparseProperty<T>(JsonTypeInfo info, JsonPropertyInfo property,
        MethodInfo getter, T fresh) where T : struct, IEquatable<T>
    {
        if (property.PropertyType != typeof(T)) return null;
        var read = getter.CreateDelegate<Func<DiplomaticRelation, T>>();
        var compact = info.CreateJsonPropertyInfo(typeof(T?), property.Name);
        compact.Get = owner => ChangedValue(read((DiplomaticRelation)owner), fresh);
        compact.ShouldSerialize = static (_, value) => value is not null;
        compact.Set = (owner, value) => property.Set(owner, value ?? throw new JsonException());
        compact.Order = property.Order;
        compact.NumberHandling = property.NumberHandling;
        return compact;
    }

    private static object ChangedValue<T>(T value, T fresh) where T : struct, IEquatable<T> =>
        fresh.Equals(value) ? null : value;

    private static bool TryCreate(JsonTypeInfo info, out object instance)
    {
        instance = null;
        if (Constructible.TryGetValue(info.Type, out var known) && !known) return false;
        try
        {
            instance = info.CreateObject?.Invoke() ?? Activator.CreateInstance(info.Type, nonPublic: true);
            Constructible[info.Type] = instance is not null;
            return instance is not null;
        }
        catch
        {
            Constructible[info.Type] = false;
            return false;
        }
    }

    /// <summary>The values that can be compared for "unchanged": numbers, flags, text, enums,
    /// nothing at all, and empty collections.</summary>
    private static bool Plain(object value) => value switch
    {
        null => true,
        string => true,
        Enum => true,
        ICollection collection => collection.Count == 0,
        _ => value.GetType().IsPrimitive || value is decimal
    };

    private static bool Same(object value, object fresh)
    {
        if (value is null) return fresh is null;
        if (value.GetType() != fresh?.GetType()) return false;
        if (value is ICollection left)
            return left.Count == 0 && ((ICollection)fresh).Count == 0;
        return value.Equals(fresh);
    }
}
