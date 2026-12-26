// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

internal sealed partial class NativeNationalModifiers
{
    internal static bool EnablePrograms { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_GOVERNMENT_PROGRAMS")?.ToLowerInvariant() switch
        {
            "1" or "true" => true,
            "0" or "false" => false,
            _ => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64
        };

    [Flags]
    private enum Active : uint { Laws = 1, Agenda = 2 }

    [StructLayout(LayoutKind.Sequential)]
    private struct Government
    {
        public ulong Changed;
        public Active Flags;
        public int End;
    }

    private readonly nint _v2;
    private readonly Programs _programs;
    internal bool UsesPrograms => _programs != null;

    // Unmodified categories use the same baseline in every country. States
    // with an explicit replacement send one recipe per changed category.
    private sealed class Programs
    {
        internal readonly int Empty;
        internal readonly Dictionary<string, int> Categories = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, int> Laws = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, int> Agendas = new(StringComparer.Ordinal);
        internal readonly Dictionary<RulerTraitDefinition, int> Traits = new();
        internal readonly Portfolio[] Ministries;
        internal readonly int[] Defaults;
        internal readonly bool Supported;
        private readonly IReadOnlyList<PoliticalPolicy> _categories;
        private readonly List<(Dictionary<string, float> Source, bool Empty)> _policies = new();

        internal Programs(int empty, Func<PoliticalPolicy, int> lawRecipe,
            Func<IReadOnlyDictionary<string, float>, int> liveRecipe)
        {
            Empty = empty;
            int Policy(PoliticalPolicy policy)
            {
                if (policy.Modifiers is not Dictionary<string, float> fields) return -1;
                _policies.Add((fields, fields.Count == 0));
                return fields.Count == 0 ? empty : lawRecipe(policy);
            }
            foreach (var law in PoliticalPolicyCatalog.AllLaws) Laws[law.Id] = Policy(law);
            foreach (var agenda in PoliticalPolicyCatalog.AllAgendas) Agendas[agenda.Id] = Policy(agenda);
            _categories = PoliticalPolicyCatalog.NationalCategories;
            Defaults = new int[_categories.Count];
            Supported = true;
            for (int i = 0; i < _categories.Count; i++)
            {
                var policy = _categories[i];
                if (policy.Scope != "nation" || !Categories.TryAdd(policy.SlotKey, i)) Supported = false;
                var baseline = PoliticalPolicyCatalog.Baseline(policy);
                int recipe = baseline is null ? empty : Laws[baseline.Id];
                if (recipe < 0) Supported = false;
                Defaults[i] = recipe < 0 ? empty : recipe;
            }
            foreach (var trait in Rulers.AllTraits)
                Traits[trait] = trait.Modifiers.Count == 0 ? empty : liveRecipe(trait.Modifiers);
            var portfolios = Rulers.AllPortfolios;
            Ministries = new Portfolio[portfolios.Count];
            for (int i = 0; i < portfolios.Count; i++)
                Ministries[i] = new Portfolio(portfolios[i], empty, liveRecipe);
        }

        // Laws use the ordinary compiled catalogue. Ruler and minister terms
        // are live dictionaries, including edits that keep the same length.
        internal bool Current(NativeNationalModifiers table)
        {
            if (!ReferenceEquals(_categories, PoliticalPolicyCatalog.NationalCategories)) return false;
            if (!Supported) return true;
            for (int i = 0; i < _categories.Count; i++)
                if (Categories.GetValueOrDefault(_categories[i].SlotKey, -1) != i) return false;
            foreach (var (source, empty) in _policies)
                if (empty != (source.Count == 0)) return false;
            var traits = Rulers.AllTraits;
            if (traits.Count != Traits.Count) return false;
            for (int i = 0; i < traits.Count; i++)
            {
                var trait = traits[i];
                if (!Traits.TryGetValue(trait, out int recipe) || !table.Matches(trait.Modifiers, recipe))
                    return false;
            }
            var portfolios = Rulers.AllPortfolios;
            if (portfolios.Count != Ministries.Length) return false;
            for (int i = 0; i < portfolios.Count; i++)
                if (!Ministries[i].Current(portfolios[i], table)) return false;
            return true;
        }
    }

    private sealed class Portfolio
    {
        internal readonly string Id;
        internal readonly Dictionary<string, int> Options;

        internal Portfolio(CabinetPortfolioDefinition portfolio, int empty,
            Func<IReadOnlyDictionary<string, float>, int> register)
        {
            Id = portfolio.Id;
            Options = new Dictionary<string, int>(portfolio.OptionsById.Count, portfolio.OptionsById.Comparer);
            foreach (var (key, option) in portfolio.OptionsById)
                Options[key] = option.Modifiers.Count == 0 ? empty : register(option.Modifiers);
        }

        internal bool Current(CabinetPortfolioDefinition portfolio, NativeNationalModifiers table)
        {
            if (Id != portfolio.Id || Options.Count != portfolio.OptionsById.Count) return false;
            foreach (var (key, option) in portfolio.OptionsById)
                if (!Options.TryGetValue(key, out int recipe) || !table.Matches(option.Modifiers, recipe))
                    return false;
            return true;
        }
    }

    private bool Matches(Dictionary<string, float> dictionary, int id)
    {
        if (id < 0) return true; // An unsupported recipe is always read by the managed collector.
        int next = _offsets[id];
        if (dictionary.Count != _offsets[id + 1] - next) return false;
        foreach (var (key, value) in dictionary)
        {
            var term = _recipes[next++];
            if (term.Slot != NationalModifiers.SlotIndex(key) ||
                BitConverter.SingleToUInt32Bits(term.Value) != BitConverter.SingleToUInt32Bits(value)) return false;
        }
        return true;
    }
}
