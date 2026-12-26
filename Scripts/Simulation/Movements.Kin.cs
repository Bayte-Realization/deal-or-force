using System;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public static partial class Movements
{
    // KinStatecraft.FoundProxy records these locally, including in old campaigns.
    // The movement has neither a catalogue row nor a breakaway government. A
    // sponsor may leave at any time and is never part of the public identity.
    internal static bool HasKinOrigin(Nation nation, string id)
    {
        if (nation is not { MapIndex: >= FirstMapIndex, Tag.Length: 3, FoundedCultures.Count: > 0 } ||
            id is not { Length: 3 } || nation.Iso != nation.Tag ||
            string.IsNullOrWhiteSpace(nation.FoundNameId) || string.IsNullOrWhiteSpace(nation.FoundNameForm) ||
            nation.FoundNameKind is not ("culture" or "culture_adj" or "land" or "region" or
                "tag" or "free_tag" or "formable" or "direction")) return false;
        for (var i = 0; i < id.Length; ++i)
            if (id[i] != char.ToLowerInvariant(nation.Tag[i])) return false;
        foreach (var people in nation.FoundedCultures)
            if (MatchesKinTag(nation.Tag, people)) return true;
        return false;
    }

    private static bool MatchesKinTag(string tag, string culture)
    {
        if (string.IsNullOrWhiteSpace(culture)) return false;
        // The first three letters, or an initial and a number when that name
        // was in use. No reservation or global mapping of that temporary tag.
        Span<char> letters = stackalloc char[3];
        int count = 0;
        foreach (char c in culture)
            if (char.IsLetter(c))
            {
                letters[count++] = char.ToUpperInvariant(c);
                if (count == 3) break;
            }
        return count >= 2 && tag[0] == letters[0] &&
               (count == 3 && tag.AsSpan().SequenceEqual(letters) ||
                char.IsAsciiDigit(tag[1]) && char.IsAsciiDigit(tag[2]) && (tag[1] != '0' || tag[2] != '0'));
    }

    internal static bool HasKinRecord(Nation nation) =>
        nation?.Movement is { Exile: false, Homeland.Count: 1, Peoples.Count: > 0 } state &&
        !string.IsNullOrWhiteSpace(state.Homeland[0]) && HasKinOrigin(nation, state.Id) &&
        SameStringList(nation.FoundedCultures, state.Peoples);

    private static readonly ConditionalWeakTable<MovementState, MovementDefinition> LocalDefinitions = new();

    private static MovementDefinition LocalDefinition(Nation nation)
    {
        if (!HasKinRecord(nation)) return null;
        var state = nation.Movement;
        if (LocalDefinitions.TryGetValue(state, out var cached) &&
            cached.Id == state.Id && cached.Tag == nation.Tag && cached.Name == nation.Name &&
            cached.Colour == nation.Color && cached.Government == nation.Government && cached.Ideology == nation.Ideology &&
            SameStringList(cached.Homeland, state.Homeland) && SameStringList(cached.Peoples, state.Peoples))
            return cached;
        // Supply only the charter. The existing funding, recognition, support,
        // political reach and territorial checks still read the live state.
        var definition = new MovementDefinition
        {
            Id = state.Id, Tag = nation.Tag, Name = nation.Name, Colour = nation.Color,
            Headquarters = state.Homeland[0], Government = nation.Government, Ideology = nation.Ideology,
            StartActive = false, CanEmerge = false
        };
        definition.Peoples.AddRange(state.Peoples);
        definition.Homeland.AddRange(state.Homeland);
        LocalDefinitions.AddOrUpdate(state, definition);
        return definition;
    }
}
