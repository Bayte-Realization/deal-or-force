// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>The same domestic controls in the full workspace and the map dossier.
/// Only the selection is remembered by the view. A confirmation never survives
/// a rebuild, a change of country or a new campaign.</summary>
internal static class SwayResponseView
{
    private sealed class Selection { internal int Actor = -1; }
    private static readonly ConditionalWeakTable<Nation, Selection> Open = new();

    internal static bool Available(Campaign world, Nation home) =>
        ForeignSway.ResponsesOn(world) && ForeignSway.IsCountry(world, home) &&
        home == world.Player && !world.ObserverMode;

    internal static void Add(VBoxContainer card, Campaign world, Nation home, SwayActions actions, SwayStake only = null)
    {
        if (!Available(world, home) || home.SwayStakes is not { Count: > 0 } rows) return;
        var choices = new List<SwayStake>(rows.Count);
        foreach (var row in rows)
            if ((only == null || only == row) && ForeignSway.IsCountry(world, world.NationById(row.Actor)))
                choices.Add(row);
        if (choices.Count == 0) return;
        choices.Sort(static (a, b) => a.Stake != b.Stake ? b.Stake.CompareTo(a.Stake) : a.Actor.CompareTo(b.Actor));
        var selection = Open.GetOrCreateValue(home);
        foreach (var row in choices)
        {
            var power = world.NationById(row.Actor);
            bool expanded = only != null || selection.Actor == power.Id || (selection.Actor == -1 && row == choices[0]);
            var preview = new Preview(world, home, power, row, actions.Submit);
            if (only != null)
            {
                card.AddChild(Note(preview.Caption(true, false), "text.accent"));
                preview.Populate(card, actions.Refresh);
                actions.AddLawButton(card, world, home);
                return;
            }
            var heading = ButtonFor("SwayResponse_" + power.Tag, preview.Caption(expanded),
                DiplomaticBrief.For(world, home, power));
            heading.Alignment = HorizontalAlignment.Left;
            heading.AccessibilityName = preview.Caption(true);
            heading.Pressed += () =>
            {
                selection.Actor = expanded ? -2 : power.Id;
                actions.Refresh?.Invoke();
            };
            card.AddChild(heading);
            if (expanded) preview.Populate(card, actions.Refresh);
        }
    }

    private sealed class Preview(Campaign world, Nation home, Nation power, SwayStake row, Action<ICampaignCommand, bool> submit)
    {
        private readonly Defines _rules = world.Defines;
        private readonly bool _running = row.CounteredUntilDay >= 0;
        private readonly bool _blocked = ForeignSway.Restricted(world, row);

        internal string Caption(bool expanded, bool marker = true)
        {
            var prefix = marker ? (expanded ? "−  " : "+  ") : "";
            var value = expanded ? ShellCountrySwayView.TierName(row.Tier) : Points(row.Stake);
            var heading = $"{prefix}{power.DisplayName}  ·  {value}";
            if (_blocked) heading += "  ·  " + Loc.Get("sway.response.blocked");
            if (_running) heading += "  ·  " + Loc.Get("sway.response.running");
            return heading;
        }

        internal void Populate(VBoxContainer parent, Action refresh)
        {
            var rows = new VBoxContainer { Name = "SwayResponseDetails_" + power.Tag };
            rows.AddThemeConstantOverride("separation", 5);
            parent.AddChild(rows);
            string trend = (row.WeeklyDelta > 0 ? "+" : "") + Points(row.WeeklyDelta);
            var summary = Note(Loc.Format("sway.response.stats", Points(row.Stake), trend, Points(row.Passive))
                + "   ·   " + Loc.Format("sway.response.funds", Points(home.PoliticalPoints)), "text.bright");
            summary.Name = "SwayResponseSummary";
            summary.TooltipText = Ui.Tip(Loc.Get("sway.response.source"));
            summary.MouseFilter = Control.MouseFilterEnum.Pass;
            rows.AddChild(summary);
            var actions = Pair(rows);
            var counter = _running ? SwayAction.EndCounter : SwayAction.Counter;
            var ban = ResponseButton(actions, SwayAction.Restrict, "sway.response.close");
            var toggle = ResponseButton(actions, counter, _running ? "sway.response.end" : "sway.response.counter");
            toggle.Pressed += () => Submit(counter, refresh);
            var terms = ban.Disabled ? ban.TooltipText : Loc.Format("sway.response.period",
                ForeignSway.RestrictionDays(_rules), Points(row.Stake),
                Points(row.Stake * ForeignSway.RestrictionKept(_rules)),
                Fmt.Number(OpinionCatalog.Find("expelled_our_programmes")?.Opinion ?? 0, "+0;-0;0"));
            var decay = toggle.Disabled ? toggle.TooltipText : Loc.Format("sway.response.cost",
                Cost(SwayAction.Counter), ForeignSway.CounterPeriod(_rules),
                Points(ForeignSway.CounterMultiplier(_rules)), Fmt.Number(ForeignSway.ExtraDecay(_rules, row), "0.###"));
            var note = Note(terms, ban.Disabled ? "text.muted" : "text.body_soft");
            note.Name = "SwayTerms_" + power.Tag;
            rows.AddChild(note);
            ConfirmRestriction(rows, actions, ban, note, refresh);
            rows.AddChild(Note(decay, toggle.Disabled ? "text.muted" : "text.body_soft"));
            if (_running)
                rows.AddChild(Note(Loc.Get(row.CounteredUntilDay > world.ElapsedDays
                    ? "sway.response.prepaid" : "sway.response.next"), "state.positive"));
            if (!ban.Disabled) ban.TooltipText = Ui.Tip(terms);
            if (!toggle.Disabled) toggle.TooltipText = Ui.Tip(decay);
        }

        private string Cost(SwayAction action) => Fmt.Number(ForeignSway.ResponsePrice(_rules, action), "0.###");

        private Button ResponseButton(HBoxContainer parent, SwayAction action, string key)
        {
            string reason = ForeignSway.Refusal(world, home.Id, power.Id, action, "");
            string text = action == SwayAction.EndCounter ? Loc.Get(key) : Loc.Format(key, Cost(action));
            var btn = ButtonFor($"Sway{action}_{power.Tag}", text, reason);
            btn.Disabled = reason.Length > 0;
            parent.AddChild(btn);
            return btn;
        }

        private void ConfirmRestriction(VBoxContainer rows, HBoxContainer actions, Button trigger, Label terms, Action refresh)
        {
            if (trigger.Disabled) return;
            var line = Pair(rows);
            line.Visible = false;
            var confirm = ButtonFor("SwayConfirm_" + power.Tag,
                Loc.Format("sway.response.confirm", Cost(SwayAction.Restrict)), terms.Text, primary: true);
            var cancel = ButtonFor("SwayCancel_" + power.Tag, Loc.Get("sway.response.cancel"), "");
            line.AddChild(cancel);
            line.AddChild(confirm);
            trigger.Pressed += () =>
            {
                actions.Visible = false;
                terms.AddThemeColorOverride("font_color", Ui.Colour("state.warning"));
                line.Visible = true;
                Reveal(line);
            };
            cancel.Pressed += () =>
            {
                line.Visible = false;
                terms.AddThemeColorOverride("font_color", Ui.Colour("text.body_soft"));
                actions.Visible = true;
                Reveal(actions);
            };
            confirm.Pressed += () => Submit(SwayAction.Restrict, refresh);
        }

        private void Submit(SwayAction action, Action refresh)
        {
            if (Available(world, home))
            {
                var command = new SwayCommand { IssuerId = home.Id, TargetId = power.Id, Action = action };
                if (submit != null) submit(command, false);
                else ImmediateCampaignCommands.Commit(world, command);
            }
            refresh?.Invoke();
        }
    }

    private static string Points(float value) => Fmt.Number(value, "0.##");

    // Let wrapped text settle first. The quote and the actions stay adjacent
    // even if the opening tap was at the very bottom of a small viewport.
    internal static void Reveal(Control target)
    {
        var tree = target.GetTree();
        _ = AfterLayout();

        async System.Threading.Tasks.Task AfterLayout()
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (!GodotObject.IsInstanceValid(target) || !target.IsVisibleInTree()) return;
            for (var node = target.GetParent(); node != null; node = node.GetParent())
                if (node is ScrollContainer scroll) scroll.EnsureControlVisible(target);
        }
    }

    internal static HBoxContainer Pair(VBoxContainer parent)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        parent.AddChild(row);
        return row;
    }

    internal static Button ButtonFor(string id, string text, string tip, bool primary = false)
    {
        var button = new Button
        {
            Name = id, Text = text, TooltipText = Ui.Tip(tip), FocusMode = Control.FocusModeEnum.None,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, Platform.PlatformProfile.Current?.IsTouchPrimary == true ? 44 : 32)
        };
        DealOrForceGame.StyleButton(button, primary);
        button.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        return button;
    }

    internal static Label Note(string text, string token)
    {
        var note = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
        DiplomaticBrief.WrapTitle(note);
        note.AddThemeColorOverride("font_color", Ui.Colour(token));
        note.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        return note;
    }
}
