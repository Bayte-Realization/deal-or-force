// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Button _assaultPreviewButton;
    private bool PreviewingAssault => StripPointArmed && _pointIntent == PointIntent.Forecast;

    private void PressTouchOrderButton()
    {
        if (PreviewingAssault) CancelArmyPointOrder();
        else _globe?.TouchAdapter?.PressOrderModeButton();
    }

    private void BeginAssaultPreview()
    {
        if (!MayIssueArmyUiOrder() || !CanSetArmyPointTarget()) return;
        CancelArmyPointOrder(includeToolbar: true);
        StartSpecialTarget(PointIntent.Forecast);
    }

    // Consume this pick even when the target is invalid or the simulation is busy.
    // In particular, it can never fall through to a move, fleet or support order.
    private void ShowAssaultPreview(int province)
    {
        bool preview = StripPointArmed && CanSetArmyPointTarget();
        CancelArmyPointOrder();
        if (!preview || !MayIssueArmyUiOrder()) return;
        var world = _campaign;
        bool enter = !world.AccessGate.IsHeldByCurrentThread;
        if (enter && !world.TryEnterRead(24, requestWindowOnMiss: true))
        {
            SetArmyFeedback(Tr("The world is busy finishing a step. Try again in a moment."));
            return;
        }
        BriefingSheet sheet;
        try { sheet = AssaultSheet(world, province); }
        finally { if (enter) world.ExitRead(); }
        if (sheet is null) SetArmyFeedback(Tr("army.preview.no_land"));
        else sheet.Show(_armyTapOrder);
    }

    private BriefingSheet AssaultSheet(Campaign world, int target)
    {
        if (!StripSelectionMatches()) return null;
        var preview = Warfare.PreviewAssault(world, target, _stripRecipients);
        if (preview is null) return null;
        var names = _stripRecipients.ToDictionary(army => army.Id, RosterDisplayName);
        var rows = new List<(string, string)>();
        void Group(string key, IReadOnlyList<AssaultPosition> positions)
        {
            if (positions.Count == 0) return;
            var count = positions.Sum(p => (long)p.Personnel);
            var people = Loc.Format("army.preview.people", count.ToString("N0"));
            var heading = $"{Tr(key)} · {positions.Count} · {people}";
            var members = positions.Select(p => p.AboveBreak ? names[p.ArmyId] :
                $"{names[p.ArmyId]} ({Tr("army.preview.exhausted")})");
            rows.Add((heading, string.Join(" · ", members)));
        }
        Group("army.preview.line", preview.Line);
        Group("army.preview.reserve", preview.Reserve);
        if (preview.ReinforcementMayBeDelayed) rows.Add(("", Tr("army.preview.signal")));
        if (preview.Waiting.Count > 0)
        {
            var heading = $"{Tr("army.preview.waiting")} · {preview.Waiting.Count}";
            var units = string.Join(" · ", preview.Waiting.Select(id => names[id]));
            rows.Add((heading, Tr("army.preview.wait_reason") + "\n" + units));
        }
        var summary = preview.Line.Count == 0 ? Tr("army.preview.none") :
            Loc.Format("army.preview.width", preview.LineWidth.ToString("0.#"),
                preview.WidthLimit.ToString("0.#"), preview.Directions.ToString());
        return new BriefingSheet("AssaultPreview", Tr("army.preview.title"), rows)
            { Summary = summary, Detail = Tr("army.preview.assumes") };
    }
}
