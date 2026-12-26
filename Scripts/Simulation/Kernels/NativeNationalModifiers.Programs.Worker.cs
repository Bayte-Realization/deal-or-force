// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation.Kernels;

internal sealed partial class NativeNationalModifiers
{
    internal sealed partial class Worker
    {
        private Government[] _government;
        private int[] _choices;
        internal bool UsesPrograms { get; private set; }

        private void SelectPrograms(Programs programs, Nation nation)
        {
            UsesPrograms = false;
            if (programs is null) return;
            _government ??= new Government[BatchSize];
            int first = _selectedCount;
            ref var row = ref _government[_index];
            row = default;
            if (programs.Supported && nation.GrandProjectModifierSlices is not { Count: > 0 } &&
                SelectPolicies(programs, nation, ref row) && SelectMinisters(programs, nation))
                UsesPrograms = true;
            else
            {
                // Script keys or a project slice need the original grouped
                // cabinet contribution. Rewind just this country's choices.
                row = default;
                _selectedCount = first;
            }
            row.End = _selectedCount;
        }

        private bool SelectPolicies(Programs programs, Nation n, ref Government row)
        {
            if (n.LawsActive)
            {
                if (n.Laws.Count > 0 && !Overrides(programs, n.Laws, ref row)) return false;
                row.Flags = Active.Laws;
            }
            if (!n.AgendasActive || n.Agenda is not { Completed: false, Id: { } id } ||
                !programs.Agendas.TryGetValue(id, out int agenda) || agenda == programs.Empty) return true;
            if (agenda < 0) return false;
            Select(agenda);
            row.Flags |= Active.Agenda;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private bool Overrides(Programs programs, Dictionary<string, AdoptedLaw> laws, ref Government row)
        {
            if (laws.Comparer != EqualityComparer<string>.Default && !StringComparer.Ordinal.Equals(laws.Comparer))
                return false;
            var choices = _choices ??= new int[64];
            ulong changed = 0;
            foreach (var (slot, law) in laws)
            {
                // Regional and foreign decisions cannot replace a national default.
                if (!programs.Categories.TryGetValue(slot, out int category)) continue;
                // An old law removed by an overlay suppresses its baseline.
                int recipe = law.Id is null ? programs.Empty : programs.Laws.GetValueOrDefault(law.Id, programs.Empty);
                if (recipe < 0) return false;
                if (recipe == programs.Defaults[category]) continue;
                choices[category] = recipe;
                changed |= 1UL << category;
            }
            row.Changed = changed;
            // Law dictionaries are in adoption order. Apply categories in
            // declaration order, even after a later replacement in the same slot.
            while (changed != 0)
            {
                Select(choices[BitOperations.TrailingZeroCount(changed)]);
                changed &= changed - 1;
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private bool SelectMinisters(Programs programs, Nation nation)
        {
            if (Rulers.StateModifierTrait(nation) is { Modifiers.Count: > 0 } trait)
            {
                if (!programs.Traits.TryGetValue(trait, out int head) || head < 0) return false;
                Select(head);
            }
            if (nation.Cabinet.Count == 0) return true;
            foreach (var portfolio in programs.Ministries)
            {
                if (!nation.Cabinet.TryGetValue(portfolio.Id, out var chosen) || string.IsNullOrEmpty(chosen) ||
                    !portfolio.Options.TryGetValue(chosen, out int recipe) || recipe == programs.Empty) continue;
                if (recipe < 0) return false;
                Select(recipe);
            }
            return true;
        }
    }
}
