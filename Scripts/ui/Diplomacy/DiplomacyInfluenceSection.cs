using System;
using System.Collections.Generic;
using System.Globalization;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Full interactive ForeignSway (Influence &amp; Spheres) block rendered inside the main Diplomacy screen:
/// top stakes with Presence / Weight / Sphere threshold ticks, player's stake &amp; weekly delta,
/// passive sources, active programme toggles with party selector (<see cref="SwayCommand"/>),
/// and influence asks (<see cref="InfluenceAskCommand"/>).
/// Styled in Draft A slate-brass-ivory tokens with zero raw Color literals.
/// </summary>
internal static class DiplomacyInfluenceSection
{
    private static int _programmesOpenFor = -1;
    private static readonly Dictionary<(int Target, int Kind), string> PartyChoice = new();
    private static readonly string[] SourceKeys =
    {
        "shell.sway.source_trade", "shell.sway.source_mission", "shell.sway.source_organisations",
        "shell.sway.source_overlord", "shell.sway.source_aid", "shell.sway.source_proxy",
        "shell.sway.source_identity", "shell.sway.source_esteem"
    };

    public static void Populate(
        VBoxContainer host, Campaign world, Nation player, Nation nation,
        bool isOwn, bool observing, Func<string, int, Color, Label> makeText,
        Func<string, string, Color?, VBoxContainer> makeField, Action onMutated)
    {
        if (host is null || world is null || nation is null || !ForeignSway.Enabled(world)) return;

        if (isOwn)
        {
            if (nation.SwayStakes is not { Count: > 0 } stakes) return;
            var card = makeField(Loc.Get("shell.sway.foreign_header").ToUpper(Loc.Culture),
                stakes.Count.ToString(CultureInfo.InvariantCulture), Ui.Colour("state.info"));
            var sorted = new List<SwayStake>(stakes);
            sorted.Sort((a, b) => a.Stake != b.Stake ? b.Stake.CompareTo(a.Stake) : a.Actor.CompareTo(b.Actor));
            foreach (var stake in sorted) AddStakeRow(card, world, stake, mine: false, makeText);
            return;
        }

        var list = nation.SwayStakes;
        var mine = player is null ? null : ForeignSway.StakeOf(nation, player.Id);
        var hasProgrammes = !observing && player is not null && ForeignSway.ProgrammesOn(world) && ForeignSway.IsCountry(world, nation);
        if (list is not { Count: > 0 } && mine is null && !hasProgrammes) return;

        var seesAll = observing || CampaignIntel.PlayerCanInspect(world, nation.Id);
        var largest = ForeignSway.Largest(nation);
        var section = makeField(Loc.Get("shell.sway.header").ToUpper(Loc.Culture),
            largest is null ? "" : Fmt.Number(largest.Stake, "0"), Ui.Colour("state.info"));

        var shown = new List<SwayStake>(5);
        if (seesAll && list is not null)
        {
            var sorted = new List<SwayStake>(list);
            sorted.Sort((a, b) => a.Stake != b.Stake ? b.Stake.CompareTo(a.Stake) : a.Actor.CompareTo(b.Actor));
            for (var i = 0; i < sorted.Count && shown.Count < 4; i++) shown.Add(sorted[i]);
            if (mine is not null && !shown.Contains(mine)) shown.Add(mine);
        }
        else if (mine is not null)
        {
            shown.Add(mine);
        }

        foreach (var stake in shown) AddStakeRow(section, world, stake, stake == mine, makeText);
        if (shown.Count == 0)
            section.AddChild(makeText(Loc.Get("shell.sway.yours_none"), 12, Ui.Colour("text.muted")));
        if (!seesAll)
            section.AddChild(WrappedNote(Loc.Get("shell.sway.others_hidden"), Ui.Colour("text.caption"), 11));

        if (player is not null && mine is not null)
        {
            var summary = Loc.Format("shell.sway.yours_fmt", Fmt.Number(mine.Stake, "0"),
                (mine.WeeklyDelta >= 0f ? "+" : "−") + Fmt.Number(MathF.Abs(mine.WeeklyDelta), "0.0")) + " · " + ShellCountrySwayView.TierName(mine.Tier);
            var mineLbl = WrappedNote(summary, Ui.Colour("text.bright"), 12);
            mineLbl.MouseFilter = Control.MouseFilterEnum.Stop;
            mineLbl.TooltipText = Ui.Tip(Loc.Get("shell.sway.hint"));
            section.AddChild(mineLbl);

            var reasons = BuildPassiveReasons(world, nation, player);
            if (reasons.Length > 0)
                section.AddChild(WrappedNote(reasons, Ui.Colour("text.caption"), 11));
        }

        if (hasProgrammes)
            BuildProgrammesAndAsks(section, world, player, nation, mine, onMutated);
    }

    private static void AddStakeRow(VBoxContainer card, Campaign world, SwayStake stake, bool mine, Func<string, int, Color, Label> makeText)
    {
        var actor = world.NationById(stake.Actor);
        if (actor is null) return;
        var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        row.AddThemeConstantOverride("separation", 8);
        card.AddChild(row);

        var nameText = stake.Tier > 0
            ? $"{actor.DisplayName} ({actor.Tag}) · {ShellCountrySwayView.TierName(stake.Tier)}"
            : $"{actor.DisplayName} ({actor.Tag})";
        var nameLbl = makeText(nameText, 12, Ui.Colour(mine ? "text.bright" : "text.body_soft"));
        nameLbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        nameLbl.ClipText = true;
        nameLbl.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        row.AddChild(nameLbl);

        row.AddChild(MakeThresholdBar(world.Defines, stake.Stake, mine));

        var pts = makeText(Fmt.Number(stake.Stake, "0"), 12, Ui.Colour(mine ? "state.info" : "text.muted"));
        pts.AddThemeFontOverride("font", PresentationFonts.Tabular());
        pts.CustomMinimumSize = new Vector2(36, 0);
        pts.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(pts);
    }

    private static Control MakeThresholdBar(Defines d, float stake, bool mine)
    {
        var bar = new Control
        {
            CustomMinimumSize = new Vector2(96, 10),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        var share = Math.Clamp(stake / 100f, 0f, 1f);
        var marks = new[] { d.SwayPresenceAt / 100f, d.SwayWeightAt / 100f, d.SwaySphereAt / 100f };
        bar.Draw += () =>
        {
            var sz = bar.Size;
            if (sz.X <= 4f) return;
            bar.DrawRect(new Rect2(0, 0, sz.X, sz.Y), Ui.Colour("shell.well"));
            if (share > 0.002f)
                bar.DrawRect(new Rect2(0, 0, sz.X * share, sz.Y), Ui.Colour(mine ? "shell.state.info" : "shell.paper_muted", 0.85f));
            foreach (var mark in marks)
            {
                var x = sz.X * Math.Clamp(mark, 0f, 1f);
                bar.DrawLine(new Vector2(x, 0), new Vector2(x, sz.Y), Ui.Colour("shell.engrave"), 1.2f);
            }
            bar.DrawRect(new Rect2(0, 0, sz.X, sz.Y), Ui.Colour("shell.engrave"), filled: false, width: 1f);
        };
        return bar;
    }

    private static void BuildProgrammesAndAsks(
        VBoxContainer section, Campaign world, Nation player, Nation nation, SwayStake mine, Action onMutated)
    {
        var running = mine?.Programmes ?? 0;
        var count = System.Numerics.BitOperations.PopCount((uint)running);
        var open = _programmesOpenFor == nation.Id;
        var toggle = StyleActionBtn("DiplomacySwayToggle",
            count > 0 ? Loc.Format("shell.sway.programmes_fmt", count) : Loc.Get("shell.sway.programmes_button"),
            disabled: false, primary: count > 0, tip: Loc.Get("shell.sway.programmes_hint"));
        section.AddChild(toggle);

        var list = new VBoxContainer { Name = "DiplomacySwayList", Visible = open, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        list.AddThemeConstantOverride("separation", 5);
        section.AddChild(list);

        var targetId = nation.Id;
        toggle.Pressed += () =>
        {
            list.Visible = !list.Visible;
            _programmesOpenFor = list.Visible ? targetId : -1;
        };

        var placesLine = WrappedNote(Loc.Format("shell.sway.places_fmt",
            ForeignSway.ProgrammesRun(world, player.Id), ForeignSway.Places(player),
            ForeignSway.SpheresHeld(world, player.Id)), Ui.Colour("text.caption"), 11);
        list.AddChild(placesLine);

        var d = world.Defines;
        foreach (var p in ForeignSwayCatalog.Programmes)
        {
            var on = (running & p.Bit) != 0;
            var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
            row.AddThemeConstantOverride("separation", 6);
            list.AddChild(row);

            var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
            col.AddThemeConstantOverride("separation", 1);
            row.AddChild(col);

            col.AddChild(WrappedNote(ShellCountrySwayView.ProgrammeName(p), Ui.Colour(on ? "state.info" : "text.body"), 12));
            var priceTxt = p.Timed
                ? Loc.Format("shell.sway.price_once_fmt", Fmt.Money(ForeignSway.OneOffMoney(d, p, player, nation)),
                    on && mine is not null ? mine.InvestmentWeeksLeft : p.Weeks)
                : Loc.Format("shell.sway.price_weekly_fmt", Fmt.Money(ForeignSway.WeeklyMoney(d, p, player, nation)),
                    Fmt.Number(ForeignSway.WeeklyCredit(world, p, player.Id), "0.##"));
            if (on)
                priceTxt += mine is { UnpaidWeeks: > 0 } && !p.Timed
                    ? " · " + Loc.Format("shell.sway.unpaid_fmt", mine.UnpaidWeeks)
                    : " · " + Loc.Get("shell.sway.running");
            col.AddChild(WrappedNote(priceTxt, Ui.Colour("text.caption"), 11));

            var partyId = "";
            if (p.BacksParty)
            {
                var party = on && mine is not null ? ForeignSway.FindParty(nation, mine.BackedPartyId) : null;
                var eligible = new List<Party>();
                if (party is null)
                {
                    ForeignSway.PartiesFor(world, player, nation, p, eligible);
                    if (PartyChoice.TryGetValue((targetId, p.Index), out var chosen))
                        party = eligible.Find(x => x.Id == chosen);
                    party ??= ForeignSway.ChooseParty(world, player, nation, p, out _) ?? (eligible.Count > 0 ? eligible[0] : null);
                }
                partyId = party?.Id ?? "";
                col.AddChild(WrappedNote(party is null
                    ? Loc.Get("shell.sway.party_none")
                    : Loc.Format("shell.sway.party_fmt", Loc.Get(party.NameKey), Fmt.Percent(party.Support)),
                    Ui.Colour("text.muted"), 11));

                if (!on && eligible.Count > 1)
                {
                    var idx = party is null ? -1 : eligible.IndexOf(party);
                    var nextParty = eligible[(idx + 1) % eligible.Count].Id;
                    var key = (targetId, p.Index);
                    var nextBtn = StyleActionBtn("DiplomacySwayParty_" + p.Id, Loc.Get("shell.sway.party_next"),
                        disabled: false, primary: false, tip: Loc.Get("shell.sway.party_next_hint"));
                    nextBtn.CustomMinimumSize = new Vector2(36, 28);
                    nextBtn.Pressed += () => { _programmesOpenFor = targetId; PartyChoice[key] = nextParty; onMutated?.Invoke(); };
                    row.AddChild(nextBtn);
                }
            }

            var action = on ? SwayAction.Stop : SwayAction.Start;
            var refusal = ForeignSway.Refusal(world, player.Id, targetId, action, p.Id, partyId);
            var btn = StyleActionBtn("DiplomacySwayProg_" + p.Id, Loc.Get(on ? "shell.sway.stop" : "shell.sway.start"),
                disabled: refusal.Length > 0, primary: !on && refusal.Length == 0,
                tip: refusal.Length > 0 ? refusal : ShellCountrySwayView.ProgrammeName(p));
            btn.CustomMinimumSize = new Vector2(92, 28);
            var progId = p.Id;
            var capturedParty = partyId;
            btn.Pressed += () =>
            {
                _programmesOpenFor = targetId;
                world.Commands.Enqueue(new SwayCommand { IssuerId = player.Id, TargetId = targetId, Action = action, Programme = progId, Party = capturedParty });
                world.Commands.ApplyAll(world);
                onMutated?.Invoke();
            };
            row.AddChild(btn);
        }

        if (!ForeignSway.ThresholdsOn(world) || InfluenceAsks.All.Count == 0) return;
        list.AddChild(WrappedNote(Loc.Get("shell.sway.asks_header"), Ui.Colour("text.accent"), 12));
        list.AddChild(WrappedNote(Loc.Format("shell.sway.capacity_fmt",
            Fmt.Number(ForeignSway.Load(world, player.Id), "0.#"),
            Fmt.Number(ForeignSway.Capacity(world, player), "0.#")), Ui.Colour("text.caption"), 11));

        foreach (var ask in InfluenceAsks.All)
        {
            if (ask.AfterBackedCoupDays > 0) continue;
            if (ask.Result != InfluenceAsk.Counterweight && ForeignSway.StakeOf(nation, player.Id) is null) continue;
            if (InfluenceAsks.Check(world, player, nation, ask, out _) == InfluenceRefusal.Era) continue;

            var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
            row.AddThemeConstantOverride("separation", 6);
            list.AddChild(row);

            var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
            col.AddThemeConstantOverride("separation", 1);
            row.AddChild(col);
            col.AddChild(WrappedNote(ShellCountrySwayView.AskName(ask), Ui.Colour("text.body"), 12));

            if (ask.Result != InfluenceAsk.Counterweight)
            {
                var readiness = InfluenceAsks.Readiness(world, nation, player, ask);
                col.AddChild(WrappedNote(Loc.Format("shell.sway.readiness_fmt",
                    Fmt.Number(readiness, "0.00"), Fmt.Number(ask.MinReadiness, "0.00")),
                    Ui.Colour(readiness >= ask.MinReadiness ? "state.positive" : "text.caption"), 11));
            }

            var refusal = InfluenceAsks.Refusal(world, player.Id, targetId, ask.Id);
            var askBtn = StyleActionBtn("DiplomacySwayAsk_" + ask.Id, Loc.Get("shell.sway.ask_button"),
                disabled: refusal.Length > 0, primary: refusal.Length == 0,
                tip: refusal.Length > 0 ? refusal : ShellCountrySwayView.AskName(ask));
            askBtn.CustomMinimumSize = new Vector2(92, 28);
            var askId = ask.Id;
            askBtn.Pressed += () =>
            {
                _programmesOpenFor = targetId;
                world.Commands.Enqueue(new InfluenceAskCommand { IssuerId = player.Id, TargetId = targetId, Ask = askId });
                world.Commands.ApplyAll(world);
                onMutated?.Invoke();
            };
            row.AddChild(askBtn);
        }
    }

    private static string BuildPassiveReasons(Campaign world, Nation nation, Nation player)
    {
        var parts = new float[ForeignSway.SourceCount];
        var passive = ForeignSway.PassiveParts(world, nation, player, parts);
        if (passive <= 0f) return Loc.Get("shell.sway.no_sources");
        var items = new List<string>(ForeignSway.SourceCount + 1);
        for (var i = 0; i < parts.Length; i++)
            if (parts[i] >= 0.05f) items.Add($"{Loc.Get(SourceKeys[i])} +{Fmt.Number(parts[i], "0.#")}");
        return Loc.Format("shell.sway.passive_fmt", Fmt.Number(passive, "0")) + ": " + string.Join(" · ", items);
    }

    private static Label WrappedNote(string text, Color color, int size)
    {
        var lbl = new Label
        {
            Text = text,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        lbl.AddThemeFontSizeOverride("font_size", Ui.Text(Ui.TypeStep(size)));
        lbl.AddThemeColorOverride("font_color", color);
        return lbl;
    }

    private static Button StyleActionBtn(string name, string text, bool disabled, bool primary, string tip)
    {
        var btn = new Button
        {
            Name = name,
            Text = text,
            Disabled = disabled,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseDefaultCursorShape = disabled ? Control.CursorShape.Arrow : Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None,
            TooltipText = string.IsNullOrEmpty(tip) ? "" : Ui.Tip(tip)
        };
        DealOrForceGame.StyleButton(btn, primary);
        return btn;
    }
}
