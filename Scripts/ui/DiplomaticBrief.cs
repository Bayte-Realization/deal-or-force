// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>Public identity only. Reading a flag must never create a relationship,
/// expose a hidden statistic or replace a normal tap with a separate action.</summary>
internal static class DiplomaticBrief
{
    internal const string Marker = "dof_diplomatic_brief";

    internal static string Name(Nation nation) =>
        string.IsNullOrEmpty(nation.Tag) ? nation.DisplayName : $"{nation.DisplayName} ({nation.Tag})";

    internal static string For(Campaign world, Nation subject, Nation target, string context = "")
    {
        if (target is null) return "";
        var title = Name(target);
        if (subject == null || subject.Id == target.Id || world == null)
            return Text(title, context);
        var pair = CampaignDiplomacy.Peek(world, subject.Id, target.Id);
        var detail = string.IsNullOrWhiteSpace(context)
            ? DiplomaticVocabulary.StanceName(pair?.Stance ?? DiplomaticStance.Neutral)
            : context;
        var opinion = (pair?.Opinion ?? 0f).ToString("+0;-0;0");
        return Text(title, $"{detail} · {Loc.Get("Opinion")}{Loc.Colon}{opinion}");
    }

    internal static string Text(string name, string detail) =>
        Ui.Tip(string.IsNullOrWhiteSpace(detail) ? name : name + "\n" + detail, 43);

    internal static void Flag(Control flag, string tip)
    {
        flag.SetMeta(Marker, true);
        flag.TooltipText = tip;
        flag.AccessibilityName = tip;
        flag.MouseFilter = Control.MouseFilterEnum.Pass;
    }

    internal static void WrapTitle(Label label)
    {
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.ClipText = false;
        label.MaxLinesVisible = -1;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
    }
}
