using System;
using System.Collections.Generic;
using System.Text;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The production methods: for every kind of works the country owns, which way it works and the
/// other ways it could.
///
/// One builder for the two places the methods are shown: the Production screen, where a player
/// looks for them, and the bottom of the Economy workspace, where they had been alone. The owner
/// could not find them at all (5 December 2026), and when he did the row read "Out +34% · Jobs
/// −34% · Energy +25%" with nothing saying that was the method already running, a subtitle that
/// called them technology (they need literacy and productivity, not research) and the reason a
/// method was locked only in a tooltip a phone never shows. So each row now says how many works it
/// covers and what runs, a locked method says what it waits for against what the country has, and
/// the goods a method burns and makes are written out, since they are its whole price.
/// </summary>
internal static class ShellEconomyProductionMethods
{
    public static void BuildSection(ShellContext ctx, VBoxContainer leftCol, out VBoxContainer rowsBox)
    {
        var head = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        head.AddThemeConstantOverride("separation", 8);
        var title = new Label { Name = HeadingName, Text = Loc.Get("wave6.ui.pm.heading"), VerticalAlignment = VerticalAlignment.Center };
        title.AddThemeFontOverride("font", ctx.Font("shell.serif_semibold"));
        title.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        title.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        head.AddChild(title);
        leftCol.AddChild(head);

        // What a method is, once, in words: it was the one thing nobody had been told.
        var how = new Label { Name = ExplanationName, Text = Loc.Get("wave6.ui.pm.subtitle"), AutowrapMode = TextServer.AutowrapMode.WordSmart };
        how.AddThemeFontOverride("font", ctx.Font("shell.sans"));
        how.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        how.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
        leftCol.AddChild(how);

        leftCol.AddChild(ShellContext.CreateRuledLine(904, "shell.rule", 1f, 2f));

        rowsBox = new VBoxContainer
        {
            Name = "ShellEconomyProductionMethods",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true
        };
        rowsBox.AddThemeConstantOverride("separation", 6);
        leftCol.AddChild(rowsBox);
    }

    /// <summary>
    /// Fill the rows for a country, rebuilding only when something a row shows has changed: the
    /// production screen refreshes often, and eight rows of buttons are not rebuilt for nothing.
    /// </summary>
    public static void Refresh(
        ShellContext ctx, VBoxContainer rowsBox, Campaign world, Nation nation, Action onSwitched)
    {
        if (rowsBox is null || world is null || nation is null) return;
        // Another country's methods are read, never switched: a press switches the player's own.
        var observing = (ctx.IsObserverMode?.Invoke() ?? world.ObserverMode) || !ReferenceEquals(nation, world.Player);
        var counts = BuildingCounts(world, nation);
        var key = Key(world, nation, counts, observing);
        if (rowsBox.HasMeta(KeyMeta) && rowsBox.GetMeta(KeyMeta).AsString() == key) return;
        rowsBox.SetMeta(KeyMeta, key);
        // The heading and the explanation follow a change of language with the rows (the key holds the language).
        if (rowsBox.GetParent() is { } section)
        {
            if (section.FindChild(HeadingName, true, false) is Label heading) heading.Text = Loc.Get("wave6.ui.pm.heading");
            if (section.FindChild(ExplanationName, true, false) is Label explanation) explanation.Text = Loc.Get("wave6.ui.pm.subtitle");
        }
        foreach (var child in rowsBox.GetChildren())
        {
            rowsBox.RemoveChild(child);
            child.QueueFree();
        }

        var chipNorm = ctx.BorderedBox("shell.well_bottom", "shell.engrave", 1, 2, 8, 3, 8, 3);
        var chipHover = ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 8, 3, 8, 3);
        var chipActive = ctx.BorderedBox("shell.well", "shell.brass_hi", 1, 2, 8, 3, 8, 3);
        var chipDisabled = ctx.BorderedBox("shell.well", "shell.engrave", 1, 2, 8, 3, 8, 3);

        var shown = 0;
        foreach (var kind in Enum.GetValues<BuildingKind>())
        {
            var methods = ProductionMethods.ForBuilding(kind);
            // A kind of works the country has none of has nothing to switch.
            if (methods.Count <= 1 || counts.GetValueOrDefault(kind) <= 0) continue;
            shown++;

            var buildingId = BuildingCatalog.IdOf(kind);
            var buildingName = Loc.Get(BuildingCatalog.Get(kind).Name);
            var active = ProductionMethods.ActiveFor(nation, kind) ?? methods[0];

            var card = new PanelContainer
            {
                Name = "ShellEcoPmRow_" + buildingId,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                ClipContents = true
            };
            card.AddThemeStyleboxOverride("panel", ctx.BorderedBox("shell.well_bottom", "shell.engrave", 1, 2, 8, 6, 8, 6));
            rowsBox.AddChild(card);

            var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
            col.AddThemeConstantOverride("separation", 5);
            card.AddChild(col);

            var top = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
            top.AddThemeConstantOverride("separation", 8);
            col.AddChild(top);

            var bLbl = new Label
            {
                Text = Loc.Format("wave6.ui.pm.row_fmt", buildingName, counts[kind]),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            };
            bLbl.AddThemeFontOverride("font", ctx.Font("shell.serif_semibold"));
            bLbl.AddThemeFontSizeOverride("font_size", Ui.Text(12));
            bLbl.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
            top.AddChild(bLbl);

            // The running method by name, then what it does: the numbers used to stand alone.
            var deltaLbl = new Label
            {
                Text = Loc.Format("wave6.ui.pm.running_fmt", Loc.Get(active.Name), FormatMethodDeltas(active)),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            deltaLbl.AddThemeFontOverride("font", PresentationFonts.Tabular());
            deltaLbl.AddThemeFontSizeOverride("font_size", Ui.Text(11));
            deltaLbl.AddThemeColorOverride("font_color", Ui.Colour(active.IsDefault ? "shell.paper_muted" : "shell.state.positive"));
            top.AddChild(deltaLbl);

            var btnFlow = new HFlowContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                ClipContents = true
            };
            btnFlow.AddThemeConstantOverride("h_separation", 6);
            btnFlow.AddThemeConstantOverride("v_separation", 4);
            col.AddChild(btnFlow);

            var locked = new List<string>();
            for (var i = 0; i < methods.Count; i++)
            {
                var method = methods[i];
                var isCurrent = string.Equals(active.Id, method.Id, StringComparison.OrdinalIgnoreCase);
                var canUse = ProductionMethods.CanUse(world, nation, method, out var refusal);
                if (!canUse && refusal.Length > 0) locked.Add(Loc.Get(method.Name) + DealOrForce.Simulation.Loc.Colon + refusal);
                var tip = Loc.Get(method.Name) + "\n" +
                          (string.IsNullOrEmpty(method.Description) ? "" : Loc.Get(method.Description) + "\n") +
                          FormatMethodDeltas(method) + Goods(method);
                if (!canUse && refusal.Length > 0) tip += "\n" + refusal;
                else if (observing) tip += "\n" + Loc.Get("shell.obs.readonly_banner");

                var btn = new Button
                {
                    Name = "ShellEcoPmBtn_" + method.Id,
                    Text = Loc.Get(method.Name),
                    CustomMinimumSize = new Vector2(0, 26),
                    Disabled = isCurrent || observing || !canUse,
                    MouseDefaultCursorShape = (isCurrent || observing || !canUse)
                        ? Control.CursorShape.Arrow
                        : Control.CursorShape.PointingHand,
                    FocusMode = Control.FocusModeEnum.None,
                    TooltipText = Ui.Tip(tip)
                };
                btn.AddThemeFontOverride("font", ctx.Font("shell.sans"));
                btn.AddThemeFontSizeOverride("font_size", Ui.Text(11));
                btn.AddThemeStyleboxOverride("normal", isCurrent ? chipActive : chipNorm);
                btn.AddThemeStyleboxOverride("hover", isCurrent ? chipActive : chipHover);
                btn.AddThemeStyleboxOverride("pressed", chipActive);
                btn.AddThemeStyleboxOverride("disabled", isCurrent ? chipActive : chipDisabled);
                btn.AddThemeColorOverride("font_color", Ui.Colour(isCurrent ? "shell.brass_hi" : "shell.paper_muted"));
                btn.AddThemeColorOverride("font_hover_color", Ui.Colour("shell.paper"));
                btn.AddThemeColorOverride("font_disabled_color", Ui.Colour(isCurrent ? "shell.brass_hi" : "shell.paper_faint"));

                var capturedBuildingId = buildingId;
                var capturedMethodId = method.Id;
                btn.Pressed += () =>
                {
                    // The world passed in, not the kit's: a window built without the shell has a kit
                    // with no world of its own.
                    if (ObserverUiRules.IsObserving(world, ctx.IsObserverMode?.Invoke() ?? false)) return;
                    if (world.Player is not { } player) return;
                    ctx.PlayCue?.Invoke("ui_select");
                    world.Commands.Enqueue(new SetProductionMethodCommand
                    {
                        IssuerId = player.Id,
                        BuildingId = capturedBuildingId,
                        MethodId = capturedMethodId
                    });
                    world.Commands.ApplyAll(world);
                    rowsBox.RemoveMeta(KeyMeta);
                    onSwitched?.Invoke();
                };
                btnFlow.AddChild(btn);
            }

            // What the running method burns and makes, and what a locked one waits for - written,
            // because a phone has no tooltips.
            var notes = (Goods(active).Trim() + (locked.Count > 0 ? "\n" + string.Join("\n", locked) : "")).Trim();
            if (notes.Length > 0)
            {
                var note = new Label { Text = notes, AutowrapMode = TextServer.AutowrapMode.WordSmart };
                note.AddThemeFontOverride("font", ctx.Font("shell.sans"));
                note.AddThemeFontSizeOverride("font_size", Ui.Text(10));
                note.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
                col.AddChild(note);
            }
        }

        if (shown == 0)
        {
            var empty = new Label { Text = Loc.Get("wave6.ui.pm.none"), AutowrapMode = TextServer.AutowrapMode.WordSmart };
            empty.AddThemeFontOverride("font", ctx.Font("shell.sans"));
            empty.AddThemeFontSizeOverride("font_size", Ui.Text(11));
            empty.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
            rowsBox.AddChild(empty);
        }
    }

    private const string KeyMeta = "pm_refresh_key";
    private const string HeadingName = "ProductionMethodsHeading";
    private const string ExplanationName = "ProductionMethodsExplanation";

    private static Dictionary<BuildingKind, int> BuildingCounts(Campaign world, Nation nation)
    {
        var counts = new Dictionary<BuildingKind, int>();
        foreach (var state in world.StatesOf(nation))
            foreach (var (kind, count) in state.Buildings)
                if (count > 0) counts[kind] = counts.GetValueOrDefault(kind) + count;
        return counts;
    }

    /// <summary>Everything a row shows, as one string: when it is the same, nothing is rebuilt.</summary>
    private static string Key(Campaign world, Nation nation, Dictionary<BuildingKind, int> counts, bool observing)
    {
        var key = new StringBuilder();
        key.Append(nation.Id).Append('|').Append(observing).Append('|').Append(Loc.Language)
            .Append('|').Append((int)(nation.Literacy * 100f)).Append('|').Append((int)(nation.Productivity * 100f));
        foreach (var (kind, count) in counts) key.Append('|').Append((int)kind).Append(':').Append(count);
        if (nation.ActiveProductionMethods is { } active)
            foreach (var (building, method) in active) key.Append('|').Append(building).Append('=').Append(method);
        // The displayed reason can change even when no building count or
        // method selection did. Include the missing technology, date or era.
        if (Availability.CountOf(Availability.ProductionMethods) > 0)
        {
            foreach (var method in ProductionMethods.All)
            {
                if (counts.GetValueOrDefault(method.Building) <= 0 ||
                    Availability.RuleOf(Availability.ProductionMethods, method.Id) is not { } rule) continue;
                var verdict = Availability.Verdict(world, nation, rule, out var detail);
                key.Append('|').Append(method.Id).Append(':').Append((int)verdict).Append(':').Append(detail);
            }
        }
        return key.ToString();
    }

    /// <summary>The goods a method burns and makes per building, as a line or two; empty for none.</summary>
    private static string Goods(ProductionMethodDefinition method)
    {
        static string List((Commodity Good, float Amount)[] items) =>
            string.Join(", ", Array.ConvertAll(items, item =>
                Loc.Get(CommodityCatalog.Get(item.Good).Name) + " " + item.Amount.ToString("0.##", Loc.Culture)));
        var text = new StringBuilder();
        if (method.ExtraInputs.Length > 0) text.Append('\n').Append(Loc.Format("wave6.ui.pm.uses_fmt", List(method.ExtraInputs)));
        if (method.BonusOutputs.Length > 0) text.Append('\n').Append(Loc.Format("wave6.ui.pm.makes_fmt", List(method.BonusOutputs)));
        return text.ToString();
    }

    internal static string FormatMethodDeltas(ProductionMethodDefinition method)
    {
        if (method is null) return "";
        var parts = new List<string>(3);
        if (MathF.Abs(method.OutputMultiplier - 1f) >= 0.005f)
            parts.Add(Loc.Format("wave6.ui.pm.delta_output_fmt", FormatPctDelta(method.OutputMultiplier)));
        if (MathF.Abs(method.JobsMultiplier - 1f) >= 0.005f)
            parts.Add(Loc.Format("wave6.ui.pm.delta_jobs_fmt", FormatPctDelta(method.JobsMultiplier)));
        if (MathF.Abs(method.EnergyMultiplier - 1f) >= 0.005f)
            parts.Add(Loc.Format("wave6.ui.pm.delta_energy_fmt", FormatPctDelta(method.EnergyMultiplier)));
        return parts.Count > 0 ? string.Join(" · ", parts) : Loc.Get("wave6.ui.pm.baseline");
    }

    private static string FormatPctDelta(float mul)
    {
        var pct = (int)MathF.Round((mul - 1f) * 100f);
        return pct >= 0 ? Fmt.Pc($"+{pct}%") : Fmt.Pc($"{pct}%");
    }
}
