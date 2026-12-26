// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

internal sealed partial class NativeFormableReview
{
    // A mod may deliberately give a culture, country and religion the same
    // spelling. Keep their selectors in different namespaces in the OR list.
    private enum Kind { Country, Culture, Family, Faith, CanonicalFaith }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Symbol(string text)
    {
        if (text is null) return 0;
        ref int value = ref CollectionsMarshal.GetValueRefOrAddDefault(_symbols, text, out bool exists);
        if (!exists) value = _symbols.Count;
        return value;
    }

    private void Add(List<int> destination, string id, Kind kind)
    {
        if (id is not null) destination.Add((Symbol(id) << 3) | (int)kind);
    }

    private void AddFaith(List<int> destination, string id)
    {
        Add(destination, id, Kind.Faith);
        Add(destination, StateIdentity.CanonicalFaith(id), Kind.CanonicalFaith);
    }

    private int Restrictions(string[] list)
    {
        // A missing government or ideology never matches a null selector
        // under FormableNations.ContainsIgnoreCase.
        foreach (var id in list) _selectors.Add(id is null ? -1 : Symbol(id));
        return _selectors.Count;
    }

    private bool PackProjects(FormableNation[] catalogue)
    {
        if (_accepted.Length < catalogue.Length) _accepted = new int[catalogue.Length + 16];
        _projects.EnsureCapacity(catalogue.Length);
        foreach (var definition in catalogue)
        {
            if (definition is not
                {
                    Id: not null, AliasOf: not null, Supersedes: not null,
                    RequiredIdeology: not null, RequiredGovernment: not null,
                    EligibleTags: not null, EligibleCultures: not null,
                    EligibleCultureGroups: not null, EligibleReligions: not null
                }) return false;
            bool restoration = !string.IsNullOrEmpty(definition.Restores);
            var project = new Project
            {
                Id = definition.AiFoundation && definition.AliasOf.Length == 0 ? _projects.Count + 1 : 0,
                Restores = restoration ? Symbol(definition.Restores) : 0,
                Stability = definition.MinimumStability,
                CostShare = definition.CostShare,
                SupersedesEnd = Restrictions(definition.Supersedes),
                IdeologyEnd = Restrictions(definition.RequiredIdeology),
                GovernmentEnd = Restrictions(definition.RequiredGovernment)
            };
            if (restoration)
            {
                var people = DemographyCatalog.PrimaryCultures(definition.Restores);
                for (int i = 0; i < people.Count; i++) Add(_selectors, people[i], Kind.Culture);
            }
            else PackIdentity(definition);
            project.IdentityEnd = _selectors.Count;
            _projects.Add(project);
        }
        return true;
    }

    private void PackIdentity(FormableNation definition)
    {
        foreach (var tag in definition.EligibleTags) Add(_selectors, tag, Kind.Country);
        foreach (var culture in definition.EligibleCultures) Add(_selectors, culture, Kind.Culture);
        foreach (var family in definition.EligibleCultureGroups) Add(_selectors, family, Kind.Family);
        foreach (var faith in definition.EligibleReligions) AddFaith(_selectors, faith);
        _needsFamilies |= definition.EligibleCultureGroups.Length != 0;
        _needsFaiths |= definition.EligibleReligions.Length != 0;
    }

    private Cabinet PackCabinet(Campaign campaign, Nation nation, FormableNation[] catalogue, float cash)
    {
        _facts.Clear();
        // A restored HashSet or a mod can choose a different comparer.
        // Pass exact catalogue positions for the few nonempty histories.
        if (nation.FormedNationHistory.Count != 0)
            for (int i = 0; i < catalogue.Length; i++)
                if (nation.FormedNationHistory.Contains(catalogue[i].Id)) _facts.Add(i + 1);
        int historyEnd = _facts.Count;
        Add(_facts, nation.Tag, Kind.Country);
        if (DemographyCatalog.PrimarySet(nation.Tag) is HashSet<string> primary)
            foreach (var culture in primary) Add(_facts, culture, Kind.Culture);
        if (_needsFamilies || _needsFaiths)
        {
            var people = DemographyCatalog.PrimaryCultures(nation.Tag);
            for (int i = 0; i < people.Count; i++) PackHeritage(people[i]);
        }
        foreach (var culture in nation.FoundedCultures)
        {
            Add(_facts, culture, Kind.Culture);
            PackHeritage(culture);
        }
        _holdings.Clear();
        if (campaign.ProvinceMap is not null && (!string.IsNullOrEmpty(nation.FoundedInRevolt) ||
            nation.Movement is { Landless: false } || nation.SecededFromId >= 0))
            PackHoldings(campaign, nation, catalogue);

        return new Cabinet
        {
            Tag = Symbol(nation.Tag),
            Predecessor = string.IsNullOrEmpty(nation.FormedNationId) ? 0 : Symbol(nation.FormedNationId),
            Ideology = Symbol(nation.Ideology),
            Government = Symbol(nation.Government),
            ProjectCount = _projects.Count, SelectorCount = _selectors.Count, RegionCount = _regions.Count,
            HistoryEnd = historyEnd, FactCount = _facts.Count, HoldingCount = _holdings.Count,
            Stability = nation.Stability, Gdp = nation.Gdp, Treasury = nation.Treasury, Discretionary = cash,
            PriceFloor = FormableNations.MinimumFoundingCost, GroundShare = campaign.Defines.RestorationGroundShare
        };
    }

    private void PackHeritage(string culture)
    {
        if (_needsFamilies) Add(_facts, DemographyCatalog.Culture(culture)?.Group, Kind.Family);
        if (!_needsFaiths) return;
        var faiths = DemographyCatalog.FaithOf(culture);
        if (faiths.Count > 0 && faiths[0].Share >= .5f && faiths[0].Religion is { } religion)
            AddFaith(_facts, religion);
    }

    private void PackHoldings(Campaign campaign, Nation nation, FormableNation[] catalogue)
    {
        foreach (var state in campaign.StatesOf(nation))
            _holdings.Add(new Holding { Map = state.MapIndex, Parent = state.ParentMapIndex, Population = state.Population });
        if (_hasGround || _holdings.Count == 0) return;
        // Project authored provinces only if a breakaway could actually
        // claim them. Adjacent duplicates have no effect on membership.
        var regions = campaign.ProvinceMap.ProvinceToState;
        var projects = CollectionsMarshal.AsSpan(_projects);
        for (int i = 0; i < projects.Length; i++)
        {
            if (projects[i].Restores != 0)
            {
                int previous = -1;
                foreach (int p in FormableRestorations.Authored(campaign, catalogue[i].Restores))
                {
                    if (p <= 0 || p >= regions.Length || previous == regions[p]) continue;
                    _regions.Add(regions[p]);
                    previous = regions[p];
                }
            }
            projects[i].RegionsEnd = _regions.Count;
        }
        _hasGround = true;
    }
}
