// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private void ShowAllianceImpact(AllianceImpact impact)
    {
        var box = _allianceProposalImpact;
        foreach (var child in box.GetChildren()) { box.RemoveChild(child); child.QueueFree(); }
        box.Visible = impact is { Pairs.Count: > 0 };
        if (!box.Visible) return;

        string Country(int id) => _campaign.NationById(id)?.DisplayName ?? Loc.Get("Unknown");
        SectionRule(box, "IF BOTH SIGN");
        if (impact.Clashes.Count == 0)
            box.AddChild(WrappedUltimatumText("No conflicting public alliances found.", 14));
        foreach (var clash in impact.Clashes)
        {
            string template = clash.Resolved
                ? "{1} and {2} would cease to be rivals. Their common ally {0} would face one fewer conflict."
                : clash.AtWar ? "{1} and {2} are at war. Both would count on {0} for support."
                : "{1} and {2} are rivals. Both would count on {0} for support.";
            var label = WrappedUltimatumText(Loc.Format(template, Country(clash.Ally), Country(clash.First), Country(clash.Second)), 15);
            label.Name = $"AllianceClash_{clash.Ally}_{clash.First}_{clash.Second}";
            label.LabelSettings.FontColor = Ui.Colour(clash.Resolved ? "state.positive" : "state.warning");
            box.AddChild(label);
        }
        if (!impact.Dynamic)
        {
            box.AddChild(WrappedUltimatumText("Automatic alliance reviews are disabled.", 14));
            return;
        }

        box.AddChild(WrappedUltimatumText("Alliance cohesion after one review under current conditions", 15));
        foreach (var row in impact.Pairs)
        {
            var label = WrappedUltimatumText(AllianceImpactLine(row, Country(row.A), Country(row.B)), 14);
            label.Name = $"AllianceImpactPair_{row.A}_{row.B}";
            box.AddChild(label);
        }
    }

    private static string AllianceImpactLine(AllianceEstimate row, string first, string second)
    {
        if (!row.Current.HasValue)
            return Loc.Format("{0} and {1} keep their cohesion private.", first, second);
        if (!row.WithOffer.HasValue)
            return Loc.Format("{0} – {1} · Programme payments can change the next review. Cohesion target {2:P1}.",
                first, second, row.Target);
        return row.Proposed
            ? Loc.Format("{0} – {1} · {2:P1} at signing → {3:P1} after review. Long-term target {4:P1}.",
                first, second, row.Current, row.WithOffer, row.Target)
            : Loc.Format("{0} – {1} · {2:P1} with the new alliance, {3:P1} without it. Long-term target {4:P1}.",
                first, second, row.WithOffer, row.WithoutOffer, row.Target);
    }
}
