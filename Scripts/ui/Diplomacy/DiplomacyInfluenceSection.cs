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
    internal readonly record struct PlayerSwaySummary(int ProgrammesRun, int SpheresHeld, float Load);

    internal readonly record struct ProgrammeQuote(Campaign World, Nation Player, Nation Host, SwayStake Stake,
        PlayerSwaySummary Summary)
    {
        internal string Price(SwayProgramme p, bool running)
        {
            string price = p.Timed
                ? Loc.Format("shell.sway.price_once_fmt", Fmt.Money(ForeignSway.OneOffMoney(World.Defines, p, Player, Host)),
                    running && Stake != null ? Stake.InvestmentWeeksLeft : p.Weeks)
                : Loc.Format("shell.sway.price_weekly_fmt", Fmt.Money(ForeignSway.WeeklyMoney(World.Defines, p, Player, Host)),
                    Fmt.Number(WeeklyCreditFromSummary(World, p, Summary), "0.##"));
            if (!running) return price;
            return price + " · " + (Stake is { UnpaidWeeks: > 0 } && !p.Timed
                ? Loc.Format("shell.sway.unpaid_fmt", Stake.UnpaidWeeks) : Loc.Get("shell.sway.running"));
        }

        internal void ShowLimits(VBoxContainer rows, SwayProgramme programme)
        {
            float factor = ForeignSway.GrowthFactor(World, Host, programme);
            if (factor == 1f) return;
            var caption = Loc.Format("sway.law.growth", Fmt.Number(factor, "0.###"));
            var note = SwayResponseView.Note(caption, factor > 1f ? "state.positive" : "state.warning");
            note.Name = "SwayGrowth_" + programme.Id;
            rows.AddChild(note);
        }
    }

    private static int _programmesOpenFor = -1;
    private static readonly Dictionary<(int Target, int Kind), string> PartyChoice = new();
    private static readonly string[] SourceKeys =
    {
        "shell.sway.source_trade", "shell.sway.source_mission", "shell.sway.source_organisations",
        "shell.sway.source_overlord", "shell.sway.source_aid", "shell.sway.source_proxy",
        "shell.sway.source_identity", "shell.sway.source_esteem"
    };

    internal static bool UseTouchTargets =>
        DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true || InterfaceScale.CompactCanvas;

    internal static float TouchButtonHeight(float desktopHeight) => UseTouchTargets ? 44f : desktopHeight;

    internal static float WeeklyCreditFromSummary(Campaign world, SwayProgramme p, in PlayerSwaySummary summary)
    {
        if (world is null || p is null || !(p.PoliticalPoints > 0f)) return 0f;
        return p.PoliticalPoints * (1f + MathF.Max(0f, world.Defines.SphereUpkeep) * summary.SpheresHeld);
    }

    /// <summary>
    /// Computes active programmes, spheres held, and capacity load (plus optional outgoing stakes)
    /// in a single scan of <see cref="ForeignSway.Held"/> instead of 3+ separate world scans.
    /// </summary>
    internal static PlayerSwaySummary ComputePlayerSummary(
        Campaign world, int actorId, List<(Nation Target, SwayStake Stake)> outgoing = null)
    {
        outgoing?.Clear();
        if (world is null || actorId < 0) return default;
        var held = ForeignSway.Held(world).Of(actorId);
        if (held is null || held.Count == 0) return default;
        var programmes = 0;
        var spheres = 0;
        var load = 0f;
        var thresholdsOn = ForeignSway.ThresholdsOn(world);
        for (var i = 0; i < held.Count; i++)
        {
            var target = world.NationById(held[i]);
            if (target is null) continue;
            var stake = ForeignSway.StakeOf(target, actorId);
            if (stake is not null)
            {
                if (stake.Programmes != 0)
                    programmes += System.Numerics.BitOperations.PopCount((uint)stake.Programmes);
                if (stake.Tier == 3)
                    spheres++;
                if (outgoing is not null && (stake.Stake >= 1f || stake.Programmes != 0))
                    outgoing.Add((target, stake));
            }
            if (thresholdsOn)
                load += ForeignSway.UpkeepOf(world, target, actorId);
        }
        return new PlayerSwaySummary(programmes, spheres, load);
    }

    public static void Populate(
        VBoxContainer host, Campaign world, Nation player, Nation nation,
        bool isOwn, bool observing, Func<string, int, Color, Label> makeText,
        Func<string, string, Color?, VBoxContainer> makeField, Action onMutated,
        Action fitNewRows = null, bool dedicatedPage = false,
        Func<IEnumerable<Nation>, string, Func<Nation, string>, Control> makeChips = null,
        DealOrForceGame game = null)
    {
        if (host is null || world is null || nation is null) return;
        Action<ICampaignCommand, bool> submit = game == null ? null :
            (command, wake) => game.CommitImmediateCampaignCommand(command, wakeGlobe: wake);
        var actions = new SwayActions(onMutated, game == null ? null : game.OpenDomesticMovement,
            game == null ? null : game.OpenDomesticInfluenceLaw, submit);
        bool responded = isOwn && dedicatedPage && !observing && DomesticInfluenceView.Populate(
            world, nation, title => makeField(title.ToUpper(Loc.Culture), "", Ui.Colour("state.info")), actions);
        if (!ForeignSway.Enabled(world))
        {
            if (!dedicatedPage) return;
            var disabledCard = makeField(Loc.Get("shell.sway.header").ToUpper(Loc.Culture), "", Ui.Colour("text.caption"));
            disabledCard.AddChild(WrappedNote(Loc.Get("dip.influence.disabled"), Ui.Colour("text.muted"), 12));
            return;
        }

        if (isOwn)
        {
            PopulateOwn(world, nation, makeText, makeField, dedicatedPage, makeChips, responded);
            return;
        }

        if (!ForeignSway.IsCountry(world, nation))
        {
            if (!dedicatedPage) return;
            var nonCountry = makeField(Loc.Get("shell.sway.header").ToUpper(Loc.Culture), "", Ui.Colour("text.caption"));
            nonCountry.AddChild(WrappedNote(Loc.Get("dip.influence.movement_empty"), Ui.Colour("text.muted"), 12));
            return;
        }

        var list = nation.SwayStakes;
        var mine = player is null ? null : ForeignSway.StakeOf(nation, player.Id);
        var hasProgrammes = !observing && player is not null && ForeignSway.ProgrammesOn(world);
        if (!dedicatedPage && list is not { Count: > 0 } && mine is null && !hasProgrammes) return;

        var seesAll = observing || CampaignIntel.PlayerCanInspect(world, nation.Id);
        var largest = ForeignSway.Largest(nation);
        var section = makeField(Loc.Get("shell.sway.header").ToUpper(Loc.Culture),
            largest is null ? "" : Fmt.Number(largest.Stake, "0"), Ui.Colour("state.info"));
        if (dedicatedPage && !observing && SwayResponseView.Available(world, player) &&
            ForeignSway.StakeOf(player, nation.Id) is { } incoming)
        {
            section.AddChild(WrappedNote(Loc.Get("sway.response.header"), Ui.Colour("text.accent"), 13));
            SwayResponseView.Add(section, world, player, actions, incoming);
            section.AddChild(WrappedNote(Loc.Format("sway.response.abroad", nation.DisplayName), Ui.Colour("text.accent"), 13));
        }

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
            section.AddChild(WrappedNote(Loc.Get(player is null ? "dip.influence.no_stakes_yet" : "shell.sway.yours_none"), Ui.Colour("text.muted"), 12));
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
            BuildProgrammesAndAsks(section, world, player, nation, mine, onMutated, fitNewRows, dedicatedPage);
    }

    private static void PopulateOwn(
        Campaign world, Nation ownNation, Func<string, int, Color, Label> makeText,
        Func<string, string, Color?, VBoxContainer> makeField, bool dedicatedPage,
        Func<IEnumerable<Nation>, string, Func<Nation, string>, Control> makeChips, bool responded)
    {
        var outgoing = new List<(Nation Target, SwayStake Stake)>();
        var summary = ComputePlayerSummary(world, ownNation.Id, outgoing);
        outgoing.Sort((a, b) =>
        {
            var aProg = a.Stake.Programmes != 0 ? 1 : 0;
            var bProg = b.Stake.Programmes != 0 ? 1 : 0;
            if (aProg != bProg) return bProg.CompareTo(aProg);
            if (a.Stake.Tier != b.Stake.Tier) return b.Stake.Tier.CompareTo(a.Stake.Tier);
            if (a.Stake.Stake != b.Stake.Stake) return b.Stake.Stake.CompareTo(a.Stake.Stake);
            return a.Target.Id.CompareTo(b.Target.Id);
        });

        var places = ForeignSway.Places(ownNation);
        var thresholdsOn = ForeignSway.ThresholdsOn(world);
        var capacity = thresholdsOn ? ForeignSway.Capacity(world, ownNation) : 0f;
        var outAside = thresholdsOn
            ? $"{Fmt.Number(summary.Load, "0.#")} / {Fmt.Number(capacity, "0.#")}"
            : $"{summary.ProgrammesRun}/{places}";
        var outCard = makeField(Loc.Get("dip.influence.outgoing_header").ToUpper(Loc.Culture), outAside, Ui.Colour("state.info"));
        outCard.AddChild(WrappedNote(
            Loc.Format("shell.sway.places_fmt", summary.ProgrammesRun, places, summary.SpheresHeld),
            Ui.Colour("text.body_soft"), 12));
        if (thresholdsOn)
        {
            outCard.AddChild(WrappedNote(
                Loc.Format("shell.sway.capacity_fmt", Fmt.Number(summary.Load, "0.#"), Fmt.Number(capacity, "0.#")),
                Ui.Colour("text.caption"), 11));
        }

        if (outgoing.Count == 0)
        {
            outCard.AddChild(WrappedNote(Loc.Get("dip.influence.outgoing_none"), Ui.Colour("text.muted"), 12));
        }
        else if (makeChips is not null)
        {
            var limit = dedicatedPage ? outgoing.Count : Math.Min(outgoing.Count, 12);
            var targets = new List<Nation>(limit);
            var stakeByTarget = new Dictionary<int, SwayStake>(limit);
            for (var i = 0; i < limit; i++)
            {
                targets.Add(outgoing[i].Target);
                stakeByTarget[outgoing[i].Target.Id] = outgoing[i].Stake;
            }
            string Suffix(Nation t)
            {
                if (!stakeByTarget.TryGetValue(t.Id, out var st)) return "";
                var pts = Fmt.Number(st.Stake, "0");
                var tierPart = st.Tier >= 2 ? " · " + ShellCountrySwayView.TierName(st.Tier) : "";
                var progCnt = st.Programmes == 0 ? 0 : System.Numerics.BitOperations.PopCount((uint)st.Programmes);
                return progCnt > 0
                    ? $" · {pts}{tierPart} ({progCnt})"
                    : $" · {pts}{tierPart}";
            }
            outCard.AddChild(makeChips(targets, Loc.Get("dip.influence.outgoing_none"), Suffix));
        }
        else
        {
            foreach (var (target, stake) in outgoing)
                outCard.AddChild(WrappedNote($"{target.DisplayName} ({target.Tag}) · {Fmt.Number(stake.Stake, "0")}", Ui.Colour("text.body_soft"), 12));
        }

        var stakes = ownNation.SwayStakes;
        if (responded && stakes is { Count: > 0 }) return;
        var foreignCount = stakes?.Count ?? 0;
        var foreignCard = makeField(Loc.Get("shell.sway.foreign_header").ToUpper(Loc.Culture),
            foreignCount.ToString(CultureInfo.InvariantCulture),
            Ui.Colour(foreignCount > 0 ? "state.info" : "text.muted"));
        if (stakes is { Count: > 0 })
        {
            var sorted = new List<SwayStake>(stakes);
            sorted.Sort((a, b) => a.Stake != b.Stake ? b.Stake.CompareTo(a.Stake) : a.Actor.CompareTo(b.Actor));
            foreach (var stake in sorted) AddStakeRow(foreignCard, world, stake, mine: false, makeText);
        }
        else
        {
            foreignCard.AddChild(WrappedNote(Loc.Get("dip.influence.foreign_none"), Ui.Colour("text.muted"), 12));
        }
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
        VBoxContainer section, Campaign world, Nation player, Nation nation, SwayStake mine,
        Action onMutated, Action fitNewRows, bool dedicatedPage)
    {
        var running = mine?.Programmes ?? 0;
        var count = System.Numerics.BitOperations.PopCount((uint)running);
        var open = dedicatedPage || _programmesOpenFor == nation.Id;
        var toggle = StyleActionBtn("DiplomacySwayToggle",
            count > 0 ? Loc.Format("shell.sway.programmes_fmt", count) : Loc.Get("shell.sway.programmes_button"),
            disabled: false, primary: count > 0, tip: Loc.Get("shell.sway.programmes_hint"));
        toggle.CustomMinimumSize = new Vector2(0, TouchButtonHeight(32f));
        section.AddChild(toggle);

        var list = new VBoxContainer { Name = "DiplomacySwayList", Visible = open, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        list.AddThemeConstantOverride("separation", 5);
        section.AddChild(list);

        if (open) PopulateProgrammeRows(list, world, player, nation, mine, onMutated);

        var targetId = nation.Id;
        toggle.Pressed += () =>
        {
            if (list.Visible)
            {
                _programmesOpenFor = -1;
                list.Visible = false;
                return;
            }

            _programmesOpenFor = targetId;
            if (list.GetChildCount() != 0)
            {
                list.Visible = true;
                return;
            }

            // The dossier's read lock ended before this click. On contention let
            // the normal guarded refresh handle the request using the open ID.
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
                PopulateProgrammeRows(list, world, player, nation, ForeignSway.StakeOf(nation, player.Id), onMutated);
            }
            finally { world.ExitRead(); }
            list.Visible = true;
            fitNewRows?.Invoke();
        };
    }

    // Keep party selection, eligibility checks and their UI out of the collapsed
    // path. In particular a dossier visit should not initialise every ask.
    private static void PopulateProgrammeRows(
        VBoxContainer list, Campaign world, Nation player, Nation nation, SwayStake mine, Action onMutated)
    {
        var targetId = nation.Id;
        var running = mine?.Programmes ?? 0;
        var summary = ComputePlayerSummary(world, player.Id);
        var btnH = TouchButtonHeight(30f);
        var partyW = UseTouchTargets ? 44f : 36f;

        var placesLine = WrappedNote(Loc.Format("shell.sway.places_fmt",
            summary.ProgrammesRun, ForeignSway.Places(player),
            summary.SpheresHeld), Ui.Colour("text.caption"), 11);
        list.AddChild(placesLine);

        var quote = new ProgrammeQuote(world, player, nation, mine, summary);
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
            col.AddChild(WrappedNote(quote.Price(p, on), Ui.Colour("text.caption"), 11));
            quote.ShowLimits(col, p);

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
                    nextBtn.CustomMinimumSize = new Vector2(partyW, btnH);
                    nextBtn.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
                    nextBtn.Pressed += () => { _programmesOpenFor = targetId; PartyChoice[key] = nextParty; onMutated?.Invoke(); };
                    row.AddChild(nextBtn);
                }
            }

            var action = on ? SwayAction.Stop : SwayAction.Start;
            var refusal = ForeignSway.Refusal(world, player.Id, targetId, action, p.Id, partyId);
            if (refusal.Length > 0)
                col.AddChild(WrappedNote(refusal, Ui.Colour("state.warning"), 10));
            var btn = StyleActionBtn("DiplomacySwayProg_" + p.Id, Loc.Get(on ? "shell.sway.stop" : "shell.sway.start"),
                disabled: refusal.Length > 0, primary: !on && refusal.Length == 0,
                tip: refusal.Length > 0 ? refusal : ShellCountrySwayView.ProgrammeName(p));
            btn.CustomMinimumSize = new Vector2(92f, btnH);
            btn.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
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
            Fmt.Number(summary.Load, "0.#"),
            Fmt.Number(ForeignSway.Capacity(world, player), "0.#")), Ui.Colour("text.caption"), 11));

        foreach (var ask in InfluenceAsks.All)
        {
            if (ask.AfterBackedCoupDays > 0) continue;
            if (ask.Result != InfluenceAsk.Counterweight && mine is null) continue;
            var status = InfluenceAsks.Check(world, player, nation, ask, out _);
            if (status == InfluenceRefusal.Era) continue;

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
                var price = ShellCountrySwayView.RefusalPrice(ask);
                if (price.Length > 0)
                    col.AddChild(WrappedNote(Loc.Format("shell.sway.refusal_price_fmt", price), Ui.Colour("text.caption"), 10));
            }

            var refusal = status == InfluenceRefusal.None ? "" : InfluenceAsks.Refusal(world, player.Id, targetId, ask.Id);
            if (refusal.Length > 0)
                col.AddChild(WrappedNote(refusal, Ui.Colour("state.warning"), 10));
            var askBtn = StyleActionBtn("DiplomacySwayAsk_" + ask.Id, Loc.Get("shell.sway.ask_button"),
                disabled: refusal.Length > 0, primary: refusal.Length == 0,
                tip: refusal.Length > 0 ? refusal : ShellCountrySwayView.AskName(ask));
            askBtn.CustomMinimumSize = new Vector2(92f, btnH);
            askBtn.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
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
