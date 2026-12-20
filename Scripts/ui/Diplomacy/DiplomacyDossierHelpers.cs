using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Shared Diplomacy Screen &amp; Shell helpers: Influence badge formatting, era pills, lost-homeland
/// counting, and dynamism cards extracted from <see cref="DealOrForceGame"/>.
/// </summary>
internal static class DiplomacyDossierHelpers
{
    public static string EraShellColorToken(GlobalEraRegime era) => era switch
    {
        GlobalEraRegime.RevisionistTide => "shell.state.negative_text",
        GlobalEraRegime.ArmedDetente => "shell.state.info",
        GlobalEraRegime.PostImperialTurbulence => "shell.state.warning_text",
        _ => "shell.state.positive"
    };

    public static string EraDisplayKey(GlobalEraRegime era) => era switch
    {
        GlobalEraRegime.RevisionistTide => "dyn.ui.era.revisionist_tide",
        GlobalEraRegime.ArmedDetente => "dyn.ui.era.armed_detente",
        GlobalEraRegime.PostImperialTurbulence => "dyn.ui.era.post_imperial_turbulence",
        _ => "dyn.ui.era.multipolar_concert"
    };

    public static string EraModalColorToken(GlobalEraRegime era) => era switch
    {
        GlobalEraRegime.RevisionistTide => "state.negative",
        GlobalEraRegime.ArmedDetente => "state.info",
        GlobalEraRegime.PostImperialTurbulence => "state.warning",
        _ => "state.positive"
    };

    public static float InfluenceSortScore(Campaign world, Nation player, Nation nation)
    {
        if (world is null || nation is null || !ForeignSway.Enabled(world)) return 0f;
        var mine = player is null ? 0f : (ForeignSway.StakeOf(nation, player.Id)?.Stake ?? 0f);
        var largest = ForeignSway.Largest(nation)?.Stake ?? 0f;
        return mine * 100f + largest;
    }

    public static bool HasVisibleInfluence(Campaign world, Nation player, Nation nation)
    {
        if (world is null || nation is null || !ForeignSway.Enabled(world) || !ForeignSway.IsCountry(world, nation))
            return false;
        if (player is not null && ForeignSway.StakeOf(nation, player.Id) is { Stake: >= 1f })
            return true;
        var largest = ForeignSway.Largest(nation);
        if (largest is null || largest.Tier < 1) return false;
        return player is null || largest.Actor == player.Id || CampaignIntel.PlayerCanInspect(world, nation.Id);
    }

    public static (string Text, string ColorTok, string Tip) BuildRowInfluenceBadge(Campaign world, Nation player, Nation nation)
    {
        if (world is null || nation is null || !ForeignSway.Enabled(world))
            return ("", "text.caption", "");

        var mine = player is null ? null : ForeignSway.StakeOf(nation, player.Id);
        var largest = ForeignSway.Largest(nation);
        // A sub-threshold stake has no badge, and our own badge takes precedence
        // over another country's presence or weight. Only query intelligence for
        // a competing badge that can actually be displayed.
        var seesLargest = largest is { Tier: >= 1 } && (largest.Tier >= 3 || mine is not { Stake: >= 1f }) &&
            (player is null || largest.Actor == player.Id || CampaignIntel.PlayerCanInspect(world, nation.Id));

        if (seesLargest && largest.Tier >= 3 && world.NationById(largest.Actor) is { } holder)
        {
            var ours = player is not null && holder.Id == player.Id;
            return (Loc.Format("dip.row.sway_sphere_fmt", holder.Tag, Fmt.Number(largest.Stake, "0")),
                ours ? "state.positive" : "state.warning",
                Loc.Format("shell.sway.badge_sphere_fmt", holder.DisplayName));
        }
        if (mine is { Stake: >= 1f })
        {
            var delta = (mine.WeeklyDelta >= 0f ? "+" : "−") + Fmt.Number(MathF.Abs(mine.WeeklyDelta), "0.0");
            return (Loc.Format("dip.row.sway_ours_fmt", Fmt.Number(mine.Stake, "0")),
                mine.Tier >= 2 ? "state.info" : "text.body_soft",
                Loc.Format("shell.sway.yours_fmt", Fmt.Number(mine.Stake, "0"), delta));
        }
        if (seesLargest && largest.Tier >= 1 && world.NationById(largest.Actor) is { } dom)
        {
            return (Loc.Format("dip.row.sway_dom_fmt", dom.Tag, Fmt.Number(largest.Stake, "0")),
                "text.caption",
                $"{dom.DisplayName}: {Fmt.Number(largest.Stake, "0")}");
        }
        return ("", "text.caption", "");
    }

    public static void AddShellOverviewDynamismPills(
        ShellContext ctx, VBoxContainer dipStrip, Campaign world, Nation nation, bool isOwn)
    {
        var flow = ShellCountryDiplomacyView.MakeChipFlow(dipStrip);
        var era = GeopoliticalCycle.CurrentEraRegime(world);
        var eraName = Loc.Get(EraDisplayKey(era));
        void AddPill(string text, string tok, string tip)
        {
            var pill = ShellCountryDiplomacyView.MakeStatusPill(ctx, text, tok);
            pill.TooltipText = Ui.Tip(tip);
            flow.AddChild(pill);
        }
        AddPill($"{Loc.Get("dyn.ui.global_era_label")}{Loc.Colon}{eraName}", EraShellColorToken(era),
            Loc.Format("dyn.ui.era_tip_fmt", eraName));
        if (isOwn || world.Player is not { } player || player.Id == nation.Id) return;

        var rel = CampaignDiplomacy.Peek(world, player.Id, nation.Id);
        if (rel is not null && rel.TruceUntil > world.ElapsedDays)
        {
            var rem = rel.TruceUntil - world.ElapsedDays;
            AddPill(Loc.Format("dyn.ui.truce_active_fmt", rem), "shell.state.info",
                Loc.Format("dyn.ui.truce_tip_fmt", rem, rel.TruceUntil));
        }
        var ourLost = CountLostHomeland(world, player, nation, out var ourLostNames);
        if (ourLost > 0)
            AddPill(Loc.Format("dyn.ui.revanchism_badge_ours_fmt", ourLost), "shell.state.warning_text",
                Loc.Format(Plural.Key("dyn.ui.revanchism_tip_ours_fmt", ourLost), ourLost, ourLostNames));
        var theirLost = CountLostHomeland(world, nation, player, out var theirLostNames);
        if (theirLost > 0)
            AddPill(Loc.Format("dyn.ui.revanchism_badge_theirs_fmt", theirLost), "shell.state.negative_text",
                Loc.Format(Plural.Key("dyn.ui.revanchism_tip_theirs_fmt", theirLost), theirLost, theirLostNames));
    }

    public static void AppendShellDiplomacyDynamismCard(
        ShellContext ctx, VBoxContainer bodyRows, Campaign world, Nation nation, bool isOwn)
    {
        if (bodyRows.FindChild("ShellDipContent", true, false) is not VBoxContainer dipContent) return;
        var era = GeopoliticalCycle.CurrentEraRegime(world);
        var eraName = Loc.Get(EraDisplayKey(era));
        var eraTip = Loc.Format("dyn.ui.era_tip_fmt", eraName);
        var eraColor = EraShellColorToken(era);
        var separateEra = Ui.Text(12) > 12 || ctx.IsTouchMode?.Invoke() == true;
        var card = ShellCountryDossierView.MakeSectionCard(ctx, dipContent, "ShellDipDynamismCard", "icon_world",
            Loc.Get("dyn.ui.global_era_label"), separateEra ? null : eraName, eraColor);
        if (card.GetParent<Control>() is { } panel)
            panel.TooltipText = Ui.Tip(eraTip);
        if (separateEra) AddNote(eraName, eraColor, eraTip);
        if (isOwn || world.Player is not { } player || player.Id == nation.Id) return;

        void AddNote(string text, string tok, string tip)
        {
            var lbl = ShellCountryDossierView.MakeLabel(ctx, text, "shell.sans", 11, tok);
            lbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            lbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            lbl.MouseFilter = Control.MouseFilterEnum.Pass;
            lbl.TooltipText = Ui.Tip(tip);
            card.AddChild(lbl);
        }
        var rel = CampaignDiplomacy.Peek(world, player.Id, nation.Id);
        if (rel is not null && rel.TruceUntil > world.ElapsedDays)
        {
            var rem = rel.TruceUntil - world.ElapsedDays;
            AddNote($"{Loc.Get("dyn.ui.truce_row_label")}{Loc.Colon}{Loc.Format("dyn.ui.truce_days_remaining_fmt", rem)}",
                "shell.state.info", Loc.Format("dyn.ui.truce_tip_fmt", rem, rel.TruceUntil));
        }
        var ourLost = CountLostHomeland(world, player, nation, out var ourNames);
        if (ourLost > 0)
            AddNote(Loc.Format(Plural.Key("dyn.ui.revanchism_we_claim_fmt", ourLost), ourLost, ourNames),
                "shell.state.warning_text", Loc.Format(Plural.Key("dyn.ui.revanchism_tip_ours_fmt", ourLost), ourLost, ourNames));
        var theirLost = CountLostHomeland(world, nation, player, out var theirNames);
        if (theirLost > 0)
            AddNote(Loc.Format(Plural.Key("dyn.ui.revanchism_they_claim_fmt", theirLost), theirLost, theirNames),
                "shell.state.negative_text", Loc.Format(Plural.Key("dyn.ui.revanchism_tip_theirs_fmt", theirLost), theirLost, theirNames));
    }

    public static int CountLostHomeland(Campaign world, Nation claimant, Nation holder, out string sampleNames)
    {
        sampleNames = "";
        if (world is null || claimant is null || holder is null || claimant.Id == holder.Id ||
            holder.Population <= 0 || holder.AnswersTo(claimant.Id) || claimant.AnswersTo(holder.Id))
            return 0;

        var states = world.StatesOf(holder);
        ScenarioState top0 = null, top1 = null, top2 = null;
        var count = 0;
        for (var i = 0; i < states.Length; i++)
        {
            var s = states[i];
            if (s is null || s.Population <= 0 || s.NationMapIndex == claimant.MapIndex) continue;
            if (TerritorialClaims.TitleOf(world, claimant, s) != TerritorialTitle.Homeland) continue;
            count++;
            if (top0 is null || s.Population > top0.Population || (s.Population == top0.Population && s.MapIndex < top0.MapIndex))
            { top2 = top1; top1 = top0; top0 = s; }
            else if (top1 is null || s.Population > top1.Population || (s.Population == top1.Population && s.MapIndex < top1.MapIndex))
            { top2 = top1; top1 = s; }
            else if (top2 is null || s.Population > top2.Population || (s.Population == top2.Population && s.MapIndex < top2.MapIndex))
            { top2 = s; }
        }
        if (count == 0) return 0;

        var joined = top0!.DisplayName;
        if (top1 is not null) joined += ", " + top1.DisplayName;
        if (top2 is not null) joined += ", " + top2.DisplayName;
        sampleNames = count > 3
            ? Loc.Format("dyn.ui.revanchism_region_more_fmt", joined, count - 3)
            : joined;
        return count;
    }

    public static void AddDiplomacyDynamismField(
        Campaign world, Nation player, Nation nation, DiplomaticRelation relation, int truceDaysRemaining,
        Func<string, string, Color?, VBoxContainer> field, Func<string, int, Color, Label> text, Func<Label, Label> giving)
    {
        var ourLost = CountLostHomeland(world, player, nation, out var ourNames);
        var theirLost = CountLostHomeland(world, nation, player, out var theirNames);
        if (truceDaysRemaining <= 0 && ourLost == 0 && theirLost == 0) return;

        var aside = truceDaysRemaining > 0 ? Loc.Format("dyn.ui.truce_active_fmt", truceDaysRemaining) : "";
        var box = field(Loc.Get("dyn.ui.revanchism_title"), aside, Ui.Colour("state.info"));
        if (truceDaysRemaining > 0)
            box.AddChild(giving(text(Loc.Format("dyn.ui.truce_tip_fmt", truceDaysRemaining, relation.TruceUntil), 12, Ui.Colour("state.info"))));
        if (ourLost > 0)
        {
            var ourLbl = giving(text(Loc.Format(Plural.Key("dyn.ui.revanchism_we_claim_fmt", ourLost), ourLost, ourNames), 12, Ui.Colour("state.warning")));
            ourLbl.MouseFilter = Control.MouseFilterEnum.Pass;
            ourLbl.TooltipText = Ui.Tip(Loc.Format(Plural.Key("dyn.ui.revanchism_tip_ours_fmt", ourLost), ourLost, ourNames));
            box.AddChild(ourLbl);
        }
        if (theirLost > 0)
        {
            var theirLbl = giving(text(Loc.Format(Plural.Key("dyn.ui.revanchism_they_claim_fmt", theirLost), theirLost, theirNames), 12, Ui.Colour("state.negative")));
            theirLbl.MouseFilter = Control.MouseFilterEnum.Pass;
            theirLbl.TooltipText = Ui.Tip(Loc.Format(Plural.Key("dyn.ui.revanchism_tip_theirs_fmt", theirLost), theirLost, theirNames));
            box.AddChild(theirLbl);
        }
    }

    public static void PopulatePacts(
        Campaign world, Nation player, Nation nation, DiplomaticRelation relation, bool observing,
        VBoxContainer pactRows, Func<string, int, Color, Label> makeTitle,
        Func<Label, float, Label> fixLabel, Func<string, Action, float, float, bool, string, Button> makeActionBtn,
        Func<string, int, Label> makeWrapped, Func<IEnumerable<Nation>, string, Control> makeChips, Action forceRefresh)
    {
        void Pact(string caption, string value, string colourToken = "text.bright")
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 6);
            pactRows.AddChild(row);
            var label = makeTitle(caption, 13, Ui.Colour("text.body_soft"));
            fixLabel(label, 150);
            row.AddChild(label);
            var figure = makeTitle(value, 13, Ui.Colour(colourToken));
            figure.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            figure.ClipText = true;
            figure.AutowrapMode = TextServer.AutowrapMode.Off;
            row.AddChild(figure);
        }

        var rivalLine = AllyRivalShift.Line(world, relation);
        if (rivalLine.Length > 0)
        {
            var rivalNote = makeWrapped(rivalLine, 13);
            rivalNote.Name = "AllyRivalReason";
            pactRows.AddChild(rivalNote);
        }
        if (relation.TruceUntil > world.ElapsedDays)
        {
            var rem = relation.TruceUntil - world.ElapsedDays;
            Pact(Loc.Get("dyn.ui.truce_row_label"), Loc.Format("dyn.ui.truce_days_remaining_fmt", rem), "state.info");
        }

        var allies = AllianceSystem.AlliesOf(world, nation);
        if (relation.Stance == DiplomaticStance.Allied)
        {
            Pact(Loc.Get("Alliance"), Loc.Get("signed with you"), "state.positive");
            var strained = relation.AllianceCohesion < world.Defines.AllianceRuptureCohesion;
            Pact(Loc.Get("Alliance cohesion"), $"{relation.AllianceCohesion:P0} · " +
                Loc.Get(strained ? "At risk" : "Holding together"), strained ? "state.warning" : "state.positive");
            var why = new Breakdown();
            AllianceMaintenance.Target(world, relation, why);
            var meter = new ProgressBar { MinValue = 0, MaxValue = 100, Value = relation.AllianceCohesion * 100, ShowPercentage = false,
                CustomMinimumSize = new Vector2(0, 12), MouseFilter = Control.MouseFilterEnum.Stop };
            meter.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = Ui.Colour("surface.inset") });
            meter.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = Ui.Colour(strained ? "state.warning" : "state.positive") });
            meter.TooltipText = Ui.Tip(string.Join("\n", why.Entries.Select(e => $"{Loc.Get(e.Source)}{Loc.Colon}{e.Value:+0%;-0%;0%}")));
            pactRows.AddChild(meter);

            var council = new PanelContainer { Name = "AllianceCouncil" };
            council.AddThemeStyleboxOverride("panel", new StyleBoxFlat {
                BgColor = Ui.Colour("surface.inset"), BorderColor = Ui.Colour("text.accent"),
                BorderWidthLeft = 2, ContentMarginLeft = 10, ContentMarginRight = 10, ContentMarginTop = 8, ContentMarginBottom = 8 });
            pactRows.AddChild(council);
            var agenda = new VBoxContainer(); agenda.AddThemeConstantOverride("separation", 6);
            council.AddChild(agenda);
            agenda.AddChild(makeTitle(Loc.Get("Alliance council"), 15, Ui.Colour("text.accent")));
            var explanation = makeTitle(Loc.Get("Trust grows with every commitment kept."), 12, Ui.Colour("text.body_soft"));
            explanation.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            agenda.AddChild(explanation);
            var ceiling = makeTitle(Loc.Format("Sustainable trust: {0:P0}", AllianceMaintenance.Target(world, relation)), 12, Ui.Colour("text.body_soft"));
            ceiling.TooltipText = meter.TooltipText;
            agenda.AddChild(ceiling);
            if (AlliancePrograms.Active(relation))
            {
                var programme = AllianceProgramCatalog.Find(relation.AllianceProgram);
                var sponsor = world.NationById(relation.AllianceProgramSponsor);
                var progress = Math.Clamp(world.ElapsedDays - relation.AllianceProgramStarted, 0, relation.AllianceProgramDuration);
                agenda.AddChild(makeTitle(Loc.Get(programme?.Name ?? relation.AllianceProgram), 13, Ui.Colour("text.accent")));
                var terms = makeTitle(Loc.Format("Sponsor: {0} · {1}/{2} days · {3} per week",
                    sponsor?.DisplayName ?? "—", progress, relation.AllianceProgramDuration, Fmt.Money(relation.AllianceProgramWeeklyCost)), 12, Ui.Colour("text.body_soft"));
                terms.AutowrapMode = TextServer.AutowrapMode.WordSmart; agenda.AddChild(terms);
                agenda.AddChild(new ProgressBar { MinValue = 0, MaxValue = Math.Max(1, relation.AllianceProgramDuration),
                    Value = progress, ShowPercentage = false, CustomMinimumSize = new Vector2(0, 8) });
                if (!observing && sponsor?.Id == player.Id)
                {
                    var cancel = makeActionBtn(Loc.Get("End contribution"), () =>
                    {
                        world.Commands.Enqueue(new ReaffirmAllianceCommand { IssuerId = player.Id, TargetId = nation.Id, Cancel = true });
                        world.Commands.ApplyAll(world); forceRefresh();
                    }, 0, 32, false, "res://game/gfx/interface/icons/icon_plan_erase.png");
                    cancel.TooltipText = Ui.Tip(Loc.Get("Ending an unfulfilled promise costs trust. Past payments are not refunded."));
                    agenda.AddChild(cancel);
                }
            }
            else if (!observing) foreach (var programme in AllianceProgramCatalog.All)
            {
                var button = makeActionBtn(Loc.Get(programme.Name), () =>
                {
                    world.Commands.Enqueue(new ReaffirmAllianceCommand { IssuerId = player.Id, TargetId = nation.Id, ProgramId = programme.Id });
                    world.Commands.ApplyAll(world); forceRefresh();
                }, 0, 34, false, "res://game/gfx/interface/icons/icon_alliance_commitment.png");
                button.Disabled = !AlliancePrograms.CanStart(world, player, nation, programme.Id, out var refusal);
                button.TooltipText = Ui.Tip(button.Disabled ? Loc.Get(refusal) : Loc.Format(
                    "{0} days · {1} per week · up to {2:P0} earned trust. First payment now; trust arrives weekly. Only your treasury pays.",
                    programme.DurationDays, Fmt.Money(AlliancePrograms.Cost(player, programme)), programme.TrustBudget));
                agenda.AddChild(button);
            }
        }
        if (AllianceSystem.OfferedTo(world, nation) is { } offered && offered.Id == player.Id)
            Pact(Loc.Get("Alliance"), Loc.Get("they have offered; answer it here"), "state.info");
        if (AgreementSystem.OfferedBy(world, player, nation.Id, out var pendingKind))
            Pact(pendingKind == AgreementKind.TradeAgreement ? Loc.Get("Trade agreement") : Loc.Get("Non-aggression pact"),
                Loc.Get("they have offered; answer it here, or decline it in the diplomatic inbox"), "state.info");
        if (relation.GuaranteeRequestedBy == nation.Id && Guarantee.Pending(world, relation))
            Pact(Loc.Get("Guarantee"), Loc.Get("they have asked you to stand behind them"), "state.warning");
        if (relation.NonAggressionPact)
            Pact(Loc.Get("Non-aggression pact"), Loc.Get("signed with you"));
        if (relation.GuaranteedBy(player.Id))
            Pact(Loc.Get("Guarantee"), Loc.Get("you have promised to fight for them"), "state.info");
        if (relation.GuaranteedBy(nation.Id))
            Pact(Loc.Get("Guaranteed by them"), Loc.Get("they have promised to fight for you"), "state.positive");
        if (relation.EmbargoBy(player.Id))
            Pact(Loc.Get("Embargo"), Loc.Get("yours: nothing of theirs crosses your border"), "state.warning");
        if (relation.EmbargoBy(nation.Id))
            Pact(Loc.Get("Embargo"), Loc.Get("theirs: nothing of yours crosses theirs"), "state.warning");

        void Members(string caption, IEnumerable<Nation> members)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 6);
            pactRows.AddChild(row);
            var label = makeTitle(caption, 13, Ui.Colour("text.body_soft"));
            fixLabel(label, 150);
            label.SizeFlagsVertical = Control.SizeFlags.ShrinkBegin;
            row.AddChild(label);
            row.AddChild(makeChips(members, ""));
        }
        if (allies.Count > 0) Members(Loc.Get("Allied to"), allies);
        if (nation.AnswersTo(player.Id)) Pact(Loc.Get("Answers to"), Loc.Get("you") + " · " + nation.SubjectType);
        var subjects = SubjectSystem.SubjectsOf(world, nation);
        if (subjects.Count > 0) Members(Loc.Get("Subjects"), subjects);
        var through = player.TradePartners.GetValueOrDefault(nation.Id);
        if (through > 0.0001f)
            Pact(Loc.Get("Trade through them"), Loc.Format("{0} a week · {1:P0} of all your trade",
                Fmt.Money(through), player.TradeDependenceOn(nation.Id)));
    }
}
