using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Manages filtering (All, Allies, Rivals, At War, Neighbours, Influence / Spheres),
/// influence-weighted sorting, and row layout fitting for <see cref="DealOrForceGame"/>'s Diplomacy list.
/// </summary>
internal static class DiplomacyListController
{
    public static bool ShouldShowNation(Campaign world, Nation player, Nation nation, DiplomacyFilter filter, HashSet<int> neighbours)
    {
        if (world is null || nation is null) return false;
        if (player is not null && nation.Id == player.Id) return false;
        if (CountryMerges.IsLegacyEntry(world, nation)) return false;
        if (filter == DiplomacyFilter.All) return true;
        if (filter == DiplomacyFilter.Influence)
            return DiplomacyDossierHelpers.HasVisibleInfluence(world, player, nation);

        if (player is null)
        {
            return filter switch
            {
                DiplomacyFilter.Allies => AllianceSystem.AlliesOf(world, nation).Count > 0,
                DiplomacyFilter.Rivals or DiplomacyFilter.AtWar => IsAnyWar(world, nation.Id),
                DiplomacyFilter.Neighbours => neighbours is not null && neighbours.Contains(nation.MapIndex),
                _ => true
            };
        }

        var relation = CampaignDiplomacy.Peek(world, player.Id, nation.Id);
        return filter switch
        {
            DiplomacyFilter.Allies => relation is { Stance: DiplomaticStance.Allied } ||
                                      AllianceSystem.AlliesOf(world, nation).Contains(player),
            DiplomacyFilter.Rivals => relation is { Stance: DiplomaticStance.Rival or DiplomaticStance.AtWar },
            DiplomacyFilter.AtWar => CampaignDiplomacy.AtWar(world, player.Id, nation.Id),
            DiplomacyFilter.Neighbours => neighbours is not null && neighbours.Contains(nation.MapIndex),
            _ => true
        };
    }

    private static bool IsAnyWar(Campaign world, int nationId)
    {
        var open = Warfare.OpenWars(world);
        for (var i = 0; i < open.Count; i++)
            if (!open[i].Ended && open[i].Involves(nationId)) return true;
        return false;
    }

    public static float ReserveWrappedLabelLines(Label label)
    {
        var lines = label.Size.X < 40f ? 1 : Math.Max(1, label.GetLineCount());
        if (label.MaxLinesVisible > 0) lines = Math.Min(lines, label.MaxLinesVisible);
        var height = Mathf.Ceil(Math.Max(14f, label.GetLineHeight()) * lines +
            label.GetThemeConstant("line_spacing") * (lines - 1) + 2);
        if (MathF.Abs(label.CustomMinimumSize.Y - height) > .5f)
            label.CustomMinimumSize = new Vector2(label.CustomMinimumSize.X, height);
        return height;
    }

    public static void FitDiplomacyName(DiplomacyRow row)
    {
        if (row?.Name is null || row.Identity is null || row.Select is null) return;
        // A newly recycled or off-screen button can report a cached zero/narrow column
        // width. Skip TextServer shaping until the label has a usable width (>= 40 px).
        if (row.Name.Size.X < 40f)
        {
            if (row.Select.CustomMinimumSize.Y < 44f)
                row.Select.CustomMinimumSize = new Vector2(0, 44f);
            return;
        }

        var widthBucket = (int)MathF.Round(row.Name.Size.X / 4f);
        var stanceVisible = row.Stance?.GetParent() is Control { Visible: true };
        var fontKey = (row.Name.GetThemeFontSize("font_size") << 16) ^
                      (row.Identity.GetThemeFontSize("font_size") << 8) ^
                      (stanceVisible && row.Stance is not null ? row.Stance.GetThemeFontSize("font_size") : 0);
        var nameText = row.Name.Text ?? "";
        var identityText = row.Identity.Text ?? "";
        var stanceText = stanceVisible ? (row.Stance?.Text ?? "") : "";

        if (row.LastFitWidthBucket == widthBucket &&
            row.LastFitFontKey == fontKey &&
            row.LastFitStanceVisible == stanceVisible &&
            string.Equals(row.LastFitName, nameText, StringComparison.Ordinal) &&
            string.Equals(row.LastFitIdentity, identityText, StringComparison.Ordinal) &&
            string.Equals(row.LastFitStance, stanceText, StringComparison.Ordinal))
        {
            return;
        }

        row.LastFitWidthBucket = widthBucket;
        row.LastFitFontKey = fontKey;
        row.LastFitStanceVisible = stanceVisible;
        row.LastFitName = nameText;
        row.LastFitIdentity = identityText;
        row.LastFitStance = stanceText;

        var column = (Control)row.Identity.GetParent();
        var name = ReserveWrappedLabelLines(row.Name);
        var identity = ReserveWrappedLabelLines(row.Identity);
        var relationship = stanceVisible && row.Stance is not null
            ? Math.Max(ReserveWrappedLabelLines(row.Stance), row.Opinion.GetCombinedMinimumSize().Y) : 0f;
        var height = column is HBoxContainer
            ? Math.Max(Math.Max(name, identity), relationship)
            : name + identity + relationship;
        if (column.Size.X >= 40f) height = Math.Max(height, column.Size.Y);
        var targetHeight = Math.Max(44f, height + 8f);
        if (MathF.Abs(row.Select.CustomMinimumSize.Y - targetHeight) > .5f)
            row.Select.CustomMinimumSize = new Vector2(0, targetHeight);
    }

    public static string VerificationProblems(IReadOnlyList<DiplomacyRow> rows)
    {
        var shown = new List<DiplomacyRow>(12);
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Select.Visible && r.Nation is not null && r.Select.IsVisibleInTree())
            {
                shown.Add(r);
                if (shown.Count >= 12) break;
            }
        }
        if (shown.Count < 2) return $"{shown.Count} row(s) on the list";
        var problems = new List<string>();
        foreach (var row in shown)
        {
            var rowRect = row.Select.GetGlobalRect();
            var flagRect = row.Flag.GetGlobalRect();
            var centre = flagRect.GetCenter();
            if (!rowRect.HasPoint(centre))
                problems.Add($"{row.Nation.Tag}: flag at y={centre.Y:0} outside its row y={rowRect.Position.Y:0}..{rowRect.End.Y:0}");
        }
        return string.Join("; ", problems);
    }
}
