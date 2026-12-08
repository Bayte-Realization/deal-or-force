using System;
using System.Collections.Generic;
using System.Globalization;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The "Influence" block of the dossier's Diplomacy tab (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md,
/// II.1 and II.7, step 9): read only. In another country's dossier the three largest stakes as bars
/// marked at the three thresholds (the powers other than you only with a network there that opens
/// the dossier), your own stake, its weekly change and the sources of its passive base. In your own
/// dossier the powers present in your country. No button; every row is clipped to the card, so the
/// block keeps to a phone's 600 px at any interface size. Zero simulation mutations; no raw colour.
/// </summary>
internal static class ShellCountrySwayView
{
    private static readonly string[] SourceKeys =
    {
        "shell.sway.source_trade", "shell.sway.source_mission", "shell.sway.source_organisations",
        "shell.sway.source_overlord", "shell.sway.source_aid", "shell.sway.source_proxy",
        "shell.sway.source_identity", "shell.sway.source_esteem"
    };

    public static void Populate(ShellContext ctx, VBoxContainer root, Campaign world, Nation player, Nation nation, bool isOwn)
    {
        if (world is null || nation is null || !ForeignSway.Enabled(world)) return;
        if (isOwn) PopulateOwn(ctx, root, world, nation);
        else if (player is not null) PopulateForeign(ctx, root, world, player, nation);
    }

    private static void PopulateForeign(ShellContext ctx, VBoxContainer root, Campaign world, Nation player, Nation nation)
    {
        var stakes = nation.SwayStakes;
        var mine = ForeignSway.StakeOf(nation, player.Id);
        if (stakes is not { Count: > 0 } && mine is null) return;
        var seesAll = CampaignIntel.PlayerCanInspect(world, nation.Id);
        var largest = ForeignSway.Largest(nation);
        var card = ShellCountryDiplomacyView.MakeSectionCard(ctx, root, "ShellDipSwayCard", "icon_world",
            Loc.Get("shell.sway.header"), largest is null ? null : Points(largest.Stake), "shell.state.info");

        // The three largest, the player's own always among the rows it can see.
        var rows = new List<SwayStake>(3);
        if (seesAll && stakes is not null)
        {
            var sorted = new List<SwayStake>(stakes);
            sorted.Sort((a, b) => a.Stake != b.Stake ? b.Stake.CompareTo(a.Stake) : a.Actor.CompareTo(b.Actor));
            for (var i = 0; i < sorted.Count && rows.Count < 3; i++) rows.Add(sorted[i]);
            if (mine is not null && !rows.Contains(mine)) rows[^1] = mine;
        }
        else if (mine is not null) rows.Add(mine);
        foreach (var stake in rows) AddStakeRow(ctx, card, world, stake, stake == mine);
        if (!seesAll)
            card.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx, Loc.Get("shell.sway.others_hidden"), "shell.sans", 10, "shell.paper_faint", clip: true));

        if (mine is null)
        {
            card.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx, Loc.Get("shell.sway.yours_none"), "shell.sans", 11, "shell.paper_muted", clip: true));
            return;
        }
        var line = ShellCountryDiplomacyView.MakeLabel(ctx,
            Loc.Format("shell.sway.yours_fmt", Points(mine.Stake), Weekly(mine.WeeklyDelta)) + " · " + TierName(mine.Tier),
            "shell.sans", 11, "shell.paper", clip: true);
        line.MouseFilter = Control.MouseFilterEnum.Stop;
        line.TooltipText = Ui.Tip(Loc.Get("shell.sway.hint"));
        card.AddChild(line);
        var reasons = Reasons(world, nation, player);
        if (reasons.Length > 0)
        {
            var why = ShellCountryDiplomacyView.MakeLabel(ctx, reasons, "shell.sans", 10, "shell.paper_faint");
            why.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            why.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            card.AddChild(why);
        }
    }

    private static void PopulateOwn(ShellContext ctx, VBoxContainer root, Campaign world, Nation nation)
    {
        if (nation.SwayStakes is not { Count: > 0 } stakes) return;
        var card = ShellCountryDiplomacyView.MakeSectionCard(ctx, root, "ShellDipSwayOwnCard", "icon_world",
            Loc.Get("shell.sway.foreign_header"), stakes.Count.ToString(CultureInfo.InvariantCulture), "shell.state.info");
        var sorted = new List<SwayStake>(stakes);
        sorted.Sort((a, b) => a.Stake != b.Stake ? b.Stake.CompareTo(a.Stake) : a.Actor.CompareTo(b.Actor));
        foreach (var stake in sorted) AddStakeRow(ctx, card, world, stake, false);
    }

    /// <summary>One power: its flag, its name and threshold, a bar marked at the three thresholds, the points.</summary>
    private static void AddStakeRow(ShellContext ctx, VBoxContainer card, Campaign world, SwayStake stake, bool mine)
    {
        var actor = world.NationById(stake.Actor);
        if (actor is null) return;
        var row = new HBoxContainer { ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 5);
        card.AddChild(row);
        if (ctx.FlagTexture(actor.Tag) is { } flag)
            row.AddChild(new TextureRect
            {
                Material = FlagClothPresentation.Material,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                CustomMinimumSize = new Vector2(20, 13),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                Texture = flag,
                MouseFilter = Control.MouseFilterEnum.Ignore
            });
        var name = stake.Tier > 0 ? $"{actor.DisplayName} · {TierName(stake.Tier)}" : actor.DisplayName;
        row.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx, name, "shell.sans", 11, mine ? "shell.paper" : "shell.paper_muted",
            clip: true, expand: true));
        row.AddChild(MakeStakeBar(world.Defines, stake.Stake, mine));
        var value = ShellCountryDiplomacyView.MakeLabel(ctx, Points(stake.Stake), "shell.sans", 11,
            mine ? "shell.state.info" : "shell.paper_muted", tabular: true);
        value.CustomMinimumSize = new Vector2(30, 0);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(value);
    }

    /// <summary>A stake from 0 to 100, with ticks where presence, weight and sphere begin.</summary>
    private static Control MakeStakeBar(Defines d, float stake, bool mine)
    {
        var bar = new Control
        {
            CustomMinimumSize = new Vector2(56, 8),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        var share = Math.Clamp(stake / 100f, 0f, 1f);
        var marks = new[] { d.SwayPresenceAt / 100f, d.SwayWeightAt / 100f, d.SwaySphereAt / 100f };
        bar.Draw += () =>
        {
            var size = bar.Size;
            if (size.X <= 4f) return;
            bar.DrawRect(new Rect2(0, 0, size.X, size.Y), Ui.Colour("shell.plate_bottom"));
            if (share > 0.002f)
                bar.DrawRect(new Rect2(0, 0, size.X * share, size.Y), Ui.Colour(mine ? "shell.state.info" : "shell.paper_muted", 0.85f));
            foreach (var mark in marks)
            {
                var x = size.X * Math.Clamp(mark, 0f, 1f);
                bar.DrawLine(new Vector2(x, 0), new Vector2(x, size.Y), Ui.Colour("shell.engrave"), 1f);
            }
            bar.DrawRect(new Rect2(0, 0, size.X, size.Y), Ui.Colour("shell.engrave"), filled: false, width: 1f);
        };
        return bar;
    }

    /// <summary>The sources of the player's passive base there, as the review counts them: "Trade agreement +6 · Shared organisations +2".</summary>
    private static string Reasons(Campaign world, Nation nation, Nation player)
    {
        var parts = new float[ForeignSway.SourceCount];
        var passive = ForeignSway.PassiveParts(world, nation, player, parts);
        if (passive <= 0f) return Loc.Get("shell.sway.no_sources");
        var items = new List<string>(ForeignSway.SourceCount + 1);
        for (var i = 0; i < parts.Length; i++)
            if (parts[i] >= 0.05f) items.Add($"{Loc.Get(SourceKeys[i])} +{Fmt.Number(parts[i], "0.#")}");
        return Loc.Format("shell.sway.passive_fmt", Points(passive)) + ": " + string.Join(" · ", items);
    }

    internal static string TierName(byte tier) => tier switch
    {
        3 => Loc.Get("shell.sway.tier_sphere"),
        2 => Loc.Get("shell.sway.tier_weight"),
        1 => Loc.Get("shell.sway.tier_presence"),
        _ => Loc.Get("shell.sway.tier_none")
    };

    private static string Points(float stake) => Fmt.Number(stake, "0");

    private static string Weekly(float delta) =>
        (delta >= 0f ? "+" : "−") + Fmt.Number(MathF.Abs(delta), "0.0");

    /// <summary>
    /// The badges beside the envoy's in the bilateral card (II.1): "Sphere: X" where a power holds
    /// this country's sphere, "Weight" where the player holds weight there. Nothing with sway off.
    /// </summary>
    internal static void AddBadges(Campaign world, Nation player, Nation nation, List<(string Text, string ColorTok)> badges)
    {
        if (!ForeignSway.Enabled(world) || nation is null) return;
        if (ForeignSway.Largest(nation) is { Tier: 3 } sphere && world.NationById(sphere.Actor) is { } holder &&
            (sphere.Actor == player.Id || CampaignIntel.PlayerCanInspect(world, nation.Id)))
            badges.Add((Loc.Format("shell.sway.badge_sphere_fmt", holder.DisplayName),
                sphere.Actor == player.Id ? "shell.state.positive" : "shell.state.warning_text"));
        if (ForeignSway.StakeOf(nation, player.Id) is { Tier: >= 2 })
            badges.Add((Loc.Get("shell.sway.badge_weight"), "shell.state.info"));
    }
}
