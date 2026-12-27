using System;
using System.Collections.Generic;
using System.Globalization;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The "Influence" block of the dossier's Diplomacy tab (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md,
/// II.1 and II.7, steps 9-11). In another country's dossier the three largest stakes as bars
/// marked at the three thresholds (the powers other than you only with a network there that opens
/// the dossier), your own stake, its weekly change and the sources of its passive base, and one
/// button, "Start a programme", that opens the programmes there: each with its price, a running one
/// with "Stop", the others with "Start" or why not (II.7: +1 button at rest); a programme through a
/// party names the party and turns to the next with one more button inside the open list. Both go through
/// <see cref="SwayCommand"/>, the computer's own command. In your own dossier the powers present in
/// your country. Every row is clipped to the card, so the block keeps to a phone's 600 px at any
/// interface size. No raw colour.
/// </summary>
internal static class ShellCountrySwayView
{
    /// <summary>The country whose programmes list is open (-1: none), kept while the dossier is drawn again.</summary>
    private static int _programmesOpenFor = -1;

    /// <summary>The party the player has turned to for a party programme, by country and kind; kept while the dossier is drawn again.</summary>
    private static readonly Dictionary<(int Target, int Kind), string> PartyChoice = new();

    private static readonly string[] SourceKeys =
    {
        "shell.sway.source_trade", "shell.sway.source_mission", "shell.sway.source_organisations",
        "shell.sway.source_overlord", "shell.sway.source_aid", "shell.sway.source_proxy",
        "shell.sway.source_identity", "shell.sway.source_esteem"
    };

    public static void Populate(ShellContext ctx, VBoxContainer root, Campaign world, Nation player, Nation nation, bool isOwn,
        bool observing = false, Action onMutated = null)
    {
        if (world is null || nation is null) return;
        if (isOwn) PopulateOwn(ctx, root, world, nation, observing, onMutated);
        else if (player is not null && ForeignSway.Enabled(world)) PopulateForeign(ctx, root, world, player, nation, observing, onMutated);
    }

    private static void PopulateForeign(ShellContext ctx, VBoxContainer root, Campaign world, Nation player, Nation nation,
        bool observing, Action onMutated)
    {
        var stakes = nation.SwayStakes;
        var mine = ForeignSway.StakeOf(nation, player.Id);
        var programmes = !observing && ForeignSway.ProgrammesOn(world) && ForeignSway.IsCountry(world, nation);
        if (programmes && SwayResponseView.Available(world, player) &&
            ForeignSway.StakeOf(player, nation.Id) is { } incoming)
        {
            var home = ShellCountryDiplomacyView.MakeSectionCard(ctx, root, "ShellDipResponse", "icon_world",
                Loc.Get("sway.response.header"), null, "shell.state.info");
            SwayResponseView.Add(home, world, player, onMutated, ctx.CommitImmediateCommand, incoming);
        }
        if (stakes is not { Count: > 0 } && mine is null && !programmes) return;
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
            card.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx, Loc.Get("shell.sway.yours_none"), "shell.sans", 11, "shell.paper_muted", clip: true));
        else
        {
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
        if (programmes) AddProgrammes(ctx, card, world, player, nation, mine, onMutated);
    }

    /// <summary>
    /// "Start a programme" (II.1, II.7): one button at rest; it opens the kinds of programme there,
    /// your places in use, each kind's price and what it does, and its own Start or Stop with the
    /// reason it cannot be done. Both run <see cref="SwayCommand"/> through the campaign's queue.
    /// </summary>
    private static void AddProgrammes(ShellContext ctx, VBoxContainer card, Campaign world, Nation player, Nation nation,
        SwayStake mine, Action onMutated)
    {
        var running = mine?.Programmes ?? 0;
        var count = System.Numerics.BitOperations.PopCount((uint)running);
        var toggle = MakeButton(ctx, "ShellSwayProgrammes",
            count > 0 ? Loc.Format("shell.sway.programmes_fmt", count) : Loc.Get("shell.sway.programmes_button"),
            disabled: false, Loc.Get("shell.sway.programmes_hint"));
        card.AddChild(toggle);
        var open = _programmesOpenFor == nation.Id;
        var list = new VBoxContainer
        {
            Name = "ShellSwayProgrammeList", Visible = open, ClipContents = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        list.AddThemeConstantOverride("separation", 4);
        card.AddChild(list);
        if (open) PopulateProgrammeRows(ctx, list, world, player, nation, mine, onMutated);

        var target = nation.Id;
        toggle.Pressed += () =>
        {
            ctx.PlayCue?.Invoke("ui_select");
            if (list.Visible)
            {
                list.Visible = false;
                _programmesOpenFor = -1;
                return;
            }
            _programmesOpenFor = target;
            if (list.GetChildCount() == 0)
            {
                if (!world.TryEnterRead(0, true))
                {
                    onMutated?.Invoke();
                    return;
                }
                try
                {
                    if (!ReferenceEquals(world.Player, player) || world.ObserverMode ||
                        !ForeignSway.ProgrammesOn(world) || !ForeignSway.IsCountry(world, nation))
                    {
                        _programmesOpenFor = -1;
                        return;
                    }
                    PopulateProgrammeRows(ctx, list, world, player, nation, ForeignSway.StakeOf(nation, player.Id), onMutated);
                }
                finally { world.ExitRead(); }
            }
            list.Visible = true;
        };
    }

    private static void PopulateProgrammeRows(ShellContext ctx, VBoxContainer list, Campaign world, Nation player, Nation nation,
        SwayStake mine, Action onMutated)
    {
        var running = mine?.Programmes ?? 0;
        var target = nation.Id;
        var d = world.Defines;
        var summary = DiplomacyInfluenceSection.ComputePlayerSummary(world, player.Id);
        var btnH = DiplomacyInfluenceSection.TouchButtonHeight(30f);
        var partyW = DiplomacyInfluenceSection.UseTouchTargets ? 44f : 32f;
        list.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx,
            Loc.Format("shell.sway.places_fmt", summary.ProgrammesRun, ForeignSway.Places(player),
                summary.SpheresHeld),
            "shell.sans", 10, "shell.paper_faint", clip: true));
        foreach (var p in ForeignSwayCatalog.Programmes)
        {
            var on = (running & p.Bit) != 0;
            var row = new HBoxContainer { ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            row.AddThemeConstantOverride("separation", 6);
            list.AddChild(row);
            var text = new VBoxContainer { ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            text.AddThemeConstantOverride("separation", 0);
            row.AddChild(text);
            var name = ShellCountryDiplomacyView.MakeLabel(ctx, ProgrammeName(p), "shell.sans", 11,
                on ? "shell.state.info" : "shell.paper", clip: true, expand: true);
            name.MouseFilter = Control.MouseFilterEnum.Stop;
            name.TooltipText = Ui.Tip(ProgrammeHint(p));
            text.AddChild(name);
            text.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx, PriceLine(world, d, p, player, nation, mine, on, summary),
                "shell.sans", 10, "shell.paper_faint", clip: true, expand: true));

            // A programme through a party (step 11): the party it backs, or would - the one you turned
            // to, else the one the computer would choose in your place - and a turn to the next one.
            var partyId = "";
            Button next = null;
            if (p.BacksParty)
            {
                var party = on && mine is not null ? ForeignSway.FindParty(nation, mine.BackedPartyId) : null;
                var eligible = new List<Party>();
                if (party is null)
                {
                    ForeignSway.PartiesFor(world, player, nation, p, eligible);
                    if (PartyChoice.TryGetValue((target, p.Index), out var chosen))
                        party = eligible.Find(x => x.Id == chosen);
                    party ??= ForeignSway.ChooseParty(world, player, nation, p, out _) ?? (eligible.Count > 0 ? eligible[0] : null);
                }
                partyId = party?.Id ?? "";
                text.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx,
                    party is null ? Loc.Get("shell.sway.party_none") : Loc.Format("shell.sway.party_fmt", Loc.Get(party.NameKey), Fmt.Percent(party.Support)),
                    "shell.sans", 10, "shell.paper_muted", clip: true, expand: true));
                if (!on && eligible.Count > 1)
                {
                    next = MakeButton(ctx, "ShellSwayParty_" + p.Id, Loc.Get("shell.sway.party_next"), disabled: false,
                        Loc.Get("shell.sway.party_next_hint"));
                    next.CustomMinimumSize = new Vector2(partyW, btnH);
                    next.SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd;
                    next.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
                    var at = party is null ? -1 : eligible.IndexOf(party);
                    var following = eligible[(at + 1) % eligible.Count].Id;
                    var key = (target, p.Index);
                    next.Pressed += () =>
                    {
                        ctx.PlayCue?.Invoke("ui_select");
                        _programmesOpenFor = target;
                        PartyChoice[key] = following;
                        onMutated?.Invoke();
                    };
                }
            }

            var action = on ? SwayAction.Stop : SwayAction.Start;
            var refusal = ForeignSway.Refusal(world, player.Id, target, action, p.Id, partyId);
            if (refusal.Length > 0)
            {
                var why = ShellCountryDiplomacyView.MakeLabel(ctx, refusal, "shell.sans", 10, "shell.state.warning_text");
                why.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                why.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                text.AddChild(why);
            }
            var button = MakeButton(ctx, "ShellSwayProgramme_" + p.Id,
                Loc.Get(on ? "shell.sway.stop" : "shell.sway.start"), refusal.Length > 0,
                refusal.Length > 0 ? refusal : ProgrammeHint(p));
            button.CustomMinimumSize = new Vector2(84f, btnH);
            button.SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd;
            button.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
            var id = p.Id;
            button.Pressed += () =>
            {
                ctx.PlayCue?.Invoke("ui_select");
                _programmesOpenFor = target;
                world.Commands.Enqueue(new SwayCommand { IssuerId = player.Id, TargetId = target, Action = action, Programme = id, Party = partyId });
                world.Commands.ApplyAll(world);
                onMutated?.Invoke();
            };
            if (next is not null) row.AddChild(next);
            row.AddChild(button);
        }
        AddAsks(ctx, list, world, player, nation, mine, summary, btnH, onMutated);
    }

    /// <summary>
    /// The asks of influence (step 12, II.12) inside the same open list, so the dossier keeps one button at
    /// rest: your capacity, then each ask with their readiness against its bar, what a refusal would cost
    /// them, and "Ask" or why not. Through <see cref="InfluenceAskCommand"/>, the computer's own command.
    /// </summary>
    private static void AddAsks(ShellContext ctx, VBoxContainer list, Campaign world, Nation player, Nation nation,
        SwayStake mine, in DiplomacyInfluenceSection.PlayerSwaySummary summary, float btnH, Action onMutated)
    {
        if (!ForeignSway.ThresholdsOn(world) || InfluenceAsks.All.Count == 0) return;
        list.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx, Loc.Get("shell.sway.asks_header"), "shell.sans", 11, "shell.paper", clip: true));
        list.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx,
            Loc.Format("shell.sway.capacity_fmt", Fmt.Number(summary.Load, "0.#"),
                Fmt.Number(ForeignSway.Capacity(world, player), "0.#")),
            "shell.sans", 10, "shell.paper_faint", clip: true));
        if (mine is not null && (mine.DebtLeverage > 0f || mine.MilLeverage))
            list.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx,
                mine.MilLeverage && mine.DebtLeverage <= 0f ? Loc.Get("shell.sway.leverage_arms")
                    : Loc.Format("shell.sway.leverage_fmt", Fmt.Percent(mine.DebtLeverage)) + (mine.MilLeverage ? " · " + Loc.Get("shell.sway.leverage_arms") : ""),
                "shell.sans", 10, "shell.paper_faint", clip: true));
        var target = nation.Id;
        foreach (var ask in InfluenceAsks.All)
        {
            if (ask.AfterBackedCoupDays > 0) continue;
            // An ask far out of reach (another era, no stake at all) is left out, so the list stays short.
            if (ask.Result != InfluenceAsk.Counterweight && mine is null) continue;
            var status = InfluenceAsks.Check(world, player, nation, ask, out _);
            if (status == InfluenceRefusal.Era) continue;
            var refusal = status == InfluenceRefusal.None ? "" : InfluenceAsks.Refusal(world, player.Id, target, ask.Id);
            var row = new HBoxContainer { ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            row.AddThemeConstantOverride("separation", 6);
            list.AddChild(row);
            var text = new VBoxContainer { ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            text.AddThemeConstantOverride("separation", 0);
            row.AddChild(text);
            text.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx, AskName(ask), "shell.sans", 11, "shell.paper", clip: true, expand: true));
            if (ask.Result != InfluenceAsk.Counterweight)
            {
                var readiness = InfluenceAsks.Readiness(world, nation, player, ask);
                text.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx,
                    Loc.Format("shell.sway.readiness_fmt", Fmt.Number(readiness, "0.00"), Fmt.Number(ask.MinReadiness, "0.00")),
                    "shell.sans", 10, readiness >= ask.MinReadiness ? "shell.state.positive" : "shell.paper_faint", clip: true, expand: true));
                var price = RefusalPrice(ask);
                if (price.Length > 0)
                    text.AddChild(ShellCountryDiplomacyView.MakeLabel(ctx, Loc.Format("shell.sway.refusal_price_fmt", price),
                        "shell.sans", 10, "shell.paper_faint", clip: true, expand: true));
            }
            if (refusal.Length > 0)
            {
                var why = ShellCountryDiplomacyView.MakeLabel(ctx, refusal, "shell.sans", 10, "shell.state.warning_text");
                why.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                why.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                text.AddChild(why);
            }
            var button = MakeButton(ctx, "ShellSwayAsk_" + ask.Id, Loc.Get("shell.sway.ask_button"), refusal.Length > 0,
                refusal.Length > 0 ? refusal : AskName(ask));
            button.CustomMinimumSize = new Vector2(84f, btnH);
            button.SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd;
            button.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
            var id = ask.Id;
            button.Pressed += () =>
            {
                ctx.PlayCue?.Invoke("ui_select");
                _programmesOpenFor = target;
                world.Commands.Enqueue(new InfluenceAskCommand { IssuerId = player.Id, TargetId = target, Ask = id });
                world.Commands.ApplyAll(world);
                onMutated?.Invoke();
            };
            row.AddChild(button);
        }
    }

    /// <summary>The ask's name in the player's language, the data's English name when not translated.</summary>
    internal static string AskName(InfluenceAsk ask)
    {
        var key = "influence.ask." + ask.Id;
        var text = Loc.Get(key);
        return text == key ? ask.Name : text;
    }

    /// <summary>What a refusal costs the country asked, from the asker's side: "you call your loans · your influence falls by 20".</summary>
    internal static string RefusalPrice(InfluenceAsk ask)
    {
        var parts = new List<string>(4);
        if (ask.CallDebt) parts.Add(Loc.Get("shell.sway.price_call_debt"));
        if (ask.SponsoredCoup) parts.Add(Loc.Get("shell.sway.price_coup"));
        if (ask.DiscountCb) parts.Add(Loc.Get("shell.sway.price_cb"));
        if (ask.RefusalStakeLoss > 0f) parts.Add(Loc.Format("shell.sway.price_stake_fmt", Fmt.Number(ask.RefusalStakeLoss, "0")));
        return string.Join(" · ", parts);
    }

    /// <summary>The kind's name in the player's language, the data's English name when not translated.</summary>
    internal static string ProgrammeName(SwayProgramme p)
    {
        var key = "shell.sway.programme_" + p.Id;
        var text = Loc.Get(key);
        return text == key ? p.Name : text;
    }

    private static string ProgrammeHint(SwayProgramme p)
    {
        var key = "shell.sway.programme_hint_" + p.Id;
        var text = Loc.Get(key);
        return text == key ? ProgrammeName(p) : text;
    }

    /// <summary>"0.02 bn and 0.05 credit a week" or "1.2 bn once, 8 weeks left"; a running one says it is running or unpaid.</summary>
    private static string PriceLine(Campaign world, Defines d, SwayProgramme p, Nation player, Nation nation, SwayStake mine, bool on,
        in DiplomacyInfluenceSection.PlayerSwaySummary summary)
    {
        string price;
        if (p.Timed)
            price = Loc.Format("shell.sway.price_once_fmt", Fmt.Money(ForeignSway.OneOffMoney(d, p, player, nation)),
                on && mine is not null ? mine.InvestmentWeeksLeft : p.Weeks);
        else
            price = Loc.Format("shell.sway.price_weekly_fmt", Fmt.Money(ForeignSway.WeeklyMoney(d, p, player, nation)),
                Fmt.Number(DiplomacyInfluenceSection.WeeklyCreditFromSummary(world, p, summary), "0.##"));
        if (!on) return price;
        return mine is { UnpaidWeeks: > 0 } && !p.Timed
            ? price + " · " + Loc.Format("shell.sway.unpaid_fmt", mine.UnpaidWeeks)
            : price + " · " + Loc.Get("shell.sway.running");
    }

    private static Button MakeButton(ShellContext ctx, string name, string text, bool disabled, string tip)
    {
        var button = new Button
        {
            Name = name, Text = text, Disabled = disabled, ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            CustomMinimumSize = new Vector2(0, DiplomacyInfluenceSection.TouchButtonHeight(30f)),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            FocusMode = Control.FocusModeEnum.None,
            MouseDefaultCursorShape = disabled ? Control.CursorShape.Arrow : Control.CursorShape.PointingHand,
            TooltipText = string.IsNullOrEmpty(tip) ? "" : Ui.Tip(tip)
        };
        button.AddThemeStyleboxOverride("normal", ctx.BorderedBox("shell.plate_top", "shell.engrave", 1, 2, 6, 3, 6, 3));
        button.AddThemeStyleboxOverride("hover", ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 6, 3, 6, 3));
        button.AddThemeStyleboxOverride("disabled", ctx.BorderedBox("shell.well_bottom", "shell.rule", 1, 2, 6, 3, 6, 3));
        button.AddThemeStyleboxOverride("pressed", ctx.PressedWellStyle(padX: 6, padY: 3));
        button.AddThemeFontOverride("font", ctx.Font("shell.sans"));
        button.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        button.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        button.AddThemeColorOverride("font_disabled_color", Ui.Colour("shell.paper_ghost"));
        return button;
    }

    private static void PopulateOwn(ShellContext ctx, VBoxContainer root, Campaign world, Nation nation,
        bool observing, Action onMutated)
    {
        if (!observing && DomesticInfluenceView.Populate(world, nation,
            title => ShellCountryDiplomacyView.MakeSectionCard(ctx, root, "ShellDipSwayOwnCard", "icon_world",
                title, null, "shell.state.info"), onMutated, ctx.OpenDomesticMovement, ctx.CommitImmediateCommand)) return;
        if (!ForeignSway.Enabled(world) || nation.SwayStakes is not { Count: > 0 } stakes) return;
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
