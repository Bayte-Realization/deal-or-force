// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>Foreign stakes and local followings use different scales and
/// different commands. Keep them within reach even if one of them is empty.</summary>
internal static class DomesticInfluenceView
{
    private sealed class Tab { internal bool Local; }
    private static readonly ConditionalWeakTable<Nation, Tab> Selected = new();

    internal static bool Populate(Campaign world, Nation home, Func<string, VBoxContainer> makeCard,
        Action refresh, Action<int> openMovement, Action<ICampaignCommand, bool> submit)
    {
        if (home != world.Player || world.ObserverMode || !ForeignSway.IsCountry(world, home)) return false;
        int powers = SwayResponseView.Available(world, home) ? home.SwayStakes?.Count ?? 0 : 0;
        var groups = openMovement == null ? null : MovementDealings.LocalGroups(world, home);
        bool hasLocal = groups is { Count: > 0 };
        if (powers == 0 && !hasLocal) return false;

        var card = makeCard(Loc.Get("sway.response.header"));
        if (!hasLocal)
            SwayResponseView.Add(card, world, home, refresh, submit);
        else if (powers == 0)
            AddLocal(card, groups, openMovement);
        else
            AddPages(card, world, home, groups, refresh, openMovement, submit);
        return powers > 0;
    }

    private static void AddPages(VBoxContainer card, Campaign world, Nation home,
        List<MovementDealings.DomesticFollowing> groups, Action refresh, Action<int> openMovement,
        Action<ICampaignCommand, bool> submit)
    {
        var selected = Selected.GetOrCreateValue(home);
        var tabs = SwayResponseView.Pair(card);
        void Page(string key, int count, bool local)
        {
            var tab = SwayResponseView.ButtonFor(local ? "DomesticMovements" : "DomesticPowers",
                Loc.Format(key, count), Loc.Get("sway.response.source"), selected.Local == local);
            tab.Pressed += () =>
            {
                if (selected.Local == local) return;
                selected.Local = local;
                refresh?.Invoke();
            };
            tabs.AddChild(tab);
        }
        Page("sway.response.powers", home.SwayStakes.Count, false);
        Page("sway.response.groups", groups.Count, true);
        if (selected.Local) AddLocal(card, groups, openMovement);
        else SwayResponseView.Add(card, world, home, refresh, submit);
    }

    private static void AddLocal(VBoxContainer card, List<MovementDealings.DomesticFollowing> groups,
        Action<int> openMovement)
    {
        card.AddChild(SwayResponseView.Note(Loc.Get("sway.response.following"), "text.body_soft"));
        foreach (var group in groups)
        {
            var name = DiplomaticBrief.Name(group.Group);
            var share = Loc.Format("sway.response.residents", group.Region.DisplayName, Fmt.Percent(group.Residents));
            var button = SwayResponseView.ButtonFor("DomesticMovement_" + group.Group.Tag,
                $"{name}   ·   {share}   ›", LocalDetails(group));
            button.Alignment = HorizontalAlignment.Left;
            int id = group.Group.Id;
            button.Pressed += () => openMovement(id);
            card.AddChild(button);
        }
    }

    internal static string LocalDetails(MovementDealings.DomesticFollowing entry) =>
        Loc.Format("sway.response.audience", entry.Region.DisplayName, Fmt.Percent(entry.Residents),
            Fmt.Percent(entry.Audience), entry.Regions);
}
