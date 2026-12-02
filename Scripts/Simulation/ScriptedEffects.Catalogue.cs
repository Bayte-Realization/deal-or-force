#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class ScriptedEffects
{
    /// <summary>One writable field as <see cref="ScriptVocabulary"/> lists it: its key, bounds and help.</summary>
    public readonly record struct FieldInfo(string Key, float Min, float Max, string Help);

    /// <summary>Every writable field, in key order: the same table the parser checks keys against.</summary>
    public static IEnumerable<FieldInfo> FieldCatalogue =>
        Fields.Values.OrderBy(entry => entry.Name, StringComparer.Ordinal)
            .Select(entry => new FieldInfo(entry.Name, entry.Min, entry.Max, entry.Help));

    /// <summary>The field's name on screen, as the event window prints it.</summary>
    public static string LabelOf(string key) => CompactFieldLabel(key);

    /// <summary>Whether the field is a share of one, so that 0.03 reads as three percentage points.</summary>
    public static bool IsShare(string key) =>
        Fractions.Contains(key) || key.StartsWith("social.", StringComparison.Ordinal) || key.StartsWith("reputation.", StringComparison.Ordinal);
}
