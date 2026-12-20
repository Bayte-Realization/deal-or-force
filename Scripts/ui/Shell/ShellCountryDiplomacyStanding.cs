using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The selected country's diplomatic ties. Page selection belongs to the dossier only.
/// Each page is rebuilt inside the work panel's normal campaign read gate.
/// </summary>
internal static class ShellCountryDiplomacyStanding
{
    internal const int PageSize = 10;
    internal readonly record struct Navigation(Action<Nation> OpenCountry, Action Refresh);

    // Preserve each group's page through daily dossier refreshes without holding on to old saves.
    private static readonly ConditionalWeakTable<Nation, Dictionary<string, int>> Pages = new();

    internal readonly record struct FlagTileSpec(Nation Target, string Detail, string CornerTag, string AccentTok);

    public static void PopulateStandoffs(
        ShellContext ctx, VBoxContainer root, Campaign world, Nation nation, Navigation navigation)
    {
        var standoffs = Escalation.Hottest(world, 25f)
            .Where(r => r.A == nation.Id || r.B == nation.Id)
            .Select(r => (
                Other: world.NationById(r.Other(nation.Id)),
                Stage: (TensionStage)r.TensionStage,
                Tension: (int)MathF.Round(r.Tension)))
            .Where(x => x.Other is not null)
            .Select(x => new FlagTileSpec(
                x.Other,
                Detail: Fmt.Pc($"{Loc.Get(StageLabel(x.Stage))} ({x.Tension}%)"),
                CornerTag: Fmt.Pc($"{x.Tension}%"),
                AccentTok: x.Stage >= TensionStage.Clashes ? "shell.state.negative_text" : "shell.state.warning_text"))
            .ToList();
        if (standoffs.Count > 0)
            AddFlagTileSection(ctx, root, "ShellDipGroup_Standoffs", "icon_shell_warning",
                Loc.Get("shell.dip.standoffs"), "shell.state.warning_text", standoffs, world, nation, navigation);
    }

    public static void PopulateWorldStanding(
        ShellContext ctx, VBoxContainer root, Campaign world, Nation nation, Navigation navigation)
    {
        var anyGroup = false;

        // International Organizations / Blocs (strictly bounded compact pills with full tooltip)
        if (world.FeatureEnabled("organizations"))
        {
            var orgs = InternationalOrganizations.Memberships(world, nation.Id).ToList();
            if (orgs.Count > 0)
            {
                anyGroup = true;
                var card = ShellCountryDiplomacyView.MakeSectionCard(ctx, root, "ShellDipGroup_Blocs", "icon_diplomacy",
                    Loc.Get("shell.dip.blocs"), orgs.Count.ToString(CultureInfo.InvariantCulture), "shell.state.info");
                var flow = ShellCountryDiplomacyView.MakeChipFlow(card);
                foreach (var org in orgs)
                {
                    var orgName = InternationalOrganizations.DisplayName(world, org);
                    var charterName = Loc.Get(InternationalOrganizations.Charter(org.CharterId)?.Name ?? "");
                    var tip = $"{orgName}\n{Loc.Format("{0} · {1} members", charterName, org.Members.Count)}";
                    // A generated pact or a mod has no reliable initials. Only use
                    // abbreviations explicitly supplied by the language pack.
                    var caption = string.IsNullOrEmpty(org.GeneratedCountryTag) && !org.Name.Contains('|')
                        ? Loc.GetOr("org.short." + org.Name, orgName) : orgName;
                    flow.AddChild(MakeBoundedOrgPill(ctx, caption, tip,
                        () => ctx.OpenOrganizations?.Invoke()));
                }
            }
        }

        // Overlord & Subjects
        if (nation.IsSubject && world.NationById(nation.OverlordId) is { } overlord)
        {
            anyGroup = true;
            var sType = Loc.Get(SubjectCatalog.Of(nation.SubjectType)?.Name ?? nation.SubjectType);
            AddFlagTileSection(ctx, root, "ShellDipGroup_Overlord", "icon_subject",
                Loc.Get("shell.dip.overlord"), "shell.state.warning_text",
                new List<FlagTileSpec> { new(overlord, sType, "", "shell.state.warning") }, world, nation, navigation);
        }

        var subjects = SubjectSystem.SubjectsOf(world, nation);
        if (subjects.Count > 0)
        {
            anyGroup = true;
            var items = subjects.Select(s => new FlagTileSpec(
                s, Loc.Get(SubjectCatalog.Of(s.SubjectType)?.Name ?? s.SubjectType), "", "shell.brass_hi")).ToList();
            AddFlagTileSection(ctx, root, "ShellDipGroup_Subjects", "icon_subject",
                Loc.Get("shell.dip.subjects"), "shell.brass_hi", items, world, nation, navigation);
        }

        // Allies
        var allies = AllianceSystem.AlliesOf(world, nation);
        if (allies.Count > 0)
        {
            anyGroup = true;
            var items = allies.Select(a => new FlagTileSpec(a, Loc.Get("Allied"), "", "shell.state.positive")).ToList();
            AddFlagTileSection(ctx, root, "ShellDipGroup_Allies", "icon_alliance",
                Loc.Get("shell.dip.allies"), "shell.state.positive", items, world, nation, navigation);
        }

        // Single read-only pass over living nations for pairwise diplomatic ties
        var rivals = new List<FlagTileSpec>();
        var truces = new List<FlagTileSpec>();
        var trades = new List<FlagTileSpec>();
        var naps = new List<FlagTileSpec>();
        var guarGiven = new List<FlagTileSpec>();
        var guarRecv = new List<FlagTileSpec>();
        var accessGiven = new List<FlagTileSpec>();
        var accessRecv = new List<FlagTileSpec>();
        var embImposed = new List<FlagTileSpec>();
        var embUnder = new List<FlagTileSpec>();

        for (var i = 0; i < world.Nations.Count; i++)
        {
            var other = world.Nations[i];
            if (other.Id == nation.Id || other.Population <= 0) continue;
            var tie = CampaignDiplomacy.Peek(world, nation.Id, other.Id);
            if (tie is null) continue;

            if (tie.Stance == DiplomaticStance.Rival)
                rivals.Add(new(other, Loc.Get("Rival"), "", "shell.state.negative"));
            if (tie.TruceUntil > world.ElapsedDays)
            {
                var days = tie.TruceUntil - world.ElapsedDays;
                truces.Add(new(other, Loc.Format("shell.dip.truce_days_fmt", days), Loc.Format("{0} d", days), "shell.paper_muted"));
            }
            if (tie.TradeAgreement)
                trades.Add(new(other, Loc.Get("shell.dip.badge_trade"), "", "shell.state.info"));
            if (tie.NonAggressionPact)
                naps.Add(new(other, Loc.Get("shell.dip.badge_nap"), "", "shell.paper_muted"));
            if (tie.GuaranteedBy(nation.Id))
                guarGiven.Add(new(other, Loc.Get("shell.dip.guarantees_given"), "", "shell.state.positive"));
            if (tie.GuaranteedBy(other.Id))
                guarRecv.Add(new(other, Loc.Get("shell.dip.guarantees_received"), "", "shell.state.info"));
            if (tie.GrantsMilitaryAccess(nation.Id))
                accessGiven.Add(new(other, Loc.Get("shell.dip.access_granted"), "", "shell.paper_muted"));
            if (tie.GrantsMilitaryAccess(other.Id))
                accessRecv.Add(new(other, Loc.Get("shell.dip.access_received"), "", "shell.paper_muted"));
            if (tie.EmbargoBy(nation.Id))
                embImposed.Add(new(other, Loc.Get("shell.dip.embargoes_imposed"), "", "shell.state.warning"));
            if (tie.EmbargoBy(other.Id))
                embUnder.Add(new(other, Loc.Get("shell.dip.embargoes_under"), "", "shell.state.negative"));
        }

        anyGroup |= TryAddFlagSection(ctx, root, "ShellDipGroup_Rivals", "icon_unrest", Loc.Get("shell.dip.rivals"), "shell.state.negative_text", rivals, world, nation, navigation);
        anyGroup |= TryAddFlagSection(ctx, root, "ShellDipGroup_Truces", "icon_treaty", Loc.Get("shell.dip.truces"), "shell.paper_muted", truces, world, nation, navigation);
        anyGroup |= TryAddFlagSection(ctx, root, "ShellDipGroup_Trade", "icon_trade", Loc.Get("shell.dip.trade_pacts"), "shell.state.info", trades, world, nation, navigation);
        anyGroup |= TryAddFlagSection(ctx, root, "ShellDipGroup_Naps", "icon_shell_treaty", Loc.Get("shell.dip.naps"), "shell.paper_muted", naps, world, nation, navigation);
        anyGroup |= TryAddFlagSection(ctx, root, "ShellDipGroup_GuarGiven", "icon_alliance", Loc.Get("shell.dip.guarantees_given"), "shell.state.positive", guarGiven, world, nation, navigation);
        anyGroup |= TryAddFlagSection(ctx, root, "ShellDipGroup_GuarRecv", "icon_alliance", Loc.Get("shell.dip.guarantees_received"), "shell.state.info", guarRecv, world, nation, navigation);
        anyGroup |= TryAddFlagSection(ctx, root, "ShellDipGroup_AccessGiven", "icon_military", Loc.Get("shell.dip.access_granted"), "shell.paper_muted", accessGiven, world, nation, navigation);
        anyGroup |= TryAddFlagSection(ctx, root, "ShellDipGroup_AccessRecv", "icon_military", Loc.Get("shell.dip.access_received"), "shell.paper_muted", accessRecv, world, nation, navigation);
        anyGroup |= TryAddFlagSection(ctx, root, "ShellDipGroup_EmbImposed", "icon_shell_warning", Loc.Get("shell.dip.embargoes_imposed"), "shell.state.warning_text", embImposed, world, nation, navigation);
        anyGroup |= TryAddFlagSection(ctx, root, "ShellDipGroup_EmbUnder", "icon_shell_warning", Loc.Get("shell.dip.embargoes_under"), "shell.state.negative_text", embUnder, world, nation, navigation);

        // Proxy War Sponsorships with a sponsorship level
        var backers = new List<FlagTileSpec>();
        var clients = new List<FlagTileSpec>();
        for (var i = 0; i < world.Sponsorships.Count; i++)
        {
            var s = world.Sponsorships[i];
            if (s.Ended) continue;
            if (s.ClientId == nation.Id && world.NationById(s.SponsorId) is { } sp)
                backers.Add(new(sp, Loc.Format("level {0}", s.Level), $"L{s.Level}", "shell.state.warning"));
            else if (s.SponsorId == nation.Id && world.NationById(s.ClientId) is { } cl)
                clients.Add(new(cl, Loc.Format("level {0}", s.Level), $"L{s.Level}", "shell.brass_hi"));
        }
        anyGroup |= TryAddFlagSection(ctx, root, "ShellDipGroup_Backers", "icon_equipment", Loc.Get("shell.dip.proxy_backers"), "shell.state.warning_text", backers, world, nation, navigation);
        anyGroup |= TryAddFlagSection(ctx, root, "ShellDipGroup_Clients", "icon_equipment", Loc.Get("shell.dip.proxy_clients"), "shell.brass_hi", clients, world, nation, navigation);

        // Territorial claims summary badge
        if (world.ProvinceMap is not null && nation.Movement is null)
        {
            var claimCount = 0;
            for (var i = 0; i < world.States.Count; i++)
            {
                var st = world.States[i];
                if (st.NationMapIndex != nation.MapIndex && st.Population > 0 && !st.Unclaimed &&
                    TerritorialClaims.TitleOf(world, nation, st) != TerritorialTitle.None)
                    claimCount++;
            }
            if (claimCount > 0)
            {
                anyGroup = true;
                ShellCountryDiplomacyView.AddNoticeStrip(ctx, root, "icon_region",
                    Loc.Format("shell.dip.claims_summary_fmt", claimCount), "shell.state.warning_text");
            }
        }

        if (!anyGroup)
            ShellCountryDiplomacyView.AddNoticeStrip(ctx, root, "icon_diplomacy",
                Loc.Get("shell.dip.no_foreign_ties"), "shell.paper_faint");
    }

    private static bool TryAddFlagSection(
        ShellContext ctx, VBoxContainer root, string cardName, string iconName, string title, string accentTok,
        List<FlagTileSpec> items, Campaign world, Nation subject, Navigation navigation)
    {
        if (items.Count == 0) return false;
        AddFlagTileSection(ctx, root, cardName, iconName, title, accentTok, items, world, subject, navigation);
        return true;
    }

    private static void AddFlagTileSection(
        ShellContext ctx, VBoxContainer root, string cardName, string iconName, string title, string accentTok,
        List<FlagTileSpec> items, Campaign world, Nation subject, Navigation navigation)
    {
        var count = items.Count;
        int page = 0;
        HBoxContainer pager = null;
        if (count > PageSize)
        {
            var pages = Pages.GetOrCreateValue(subject);
            var last = (count - 1) / PageSize;
            page = Math.Clamp(pages.GetValueOrDefault(cardName), 0, last);
            pages[cardName] = page;
            pager = new HBoxContainer { Name = "ShellDipPager" };
            pager.AddThemeConstantOverride("separation", 4);
            pager.AddChild(PageButton(ctx, false, page == 0, () => Go(page - 1)));
            var range = $"{page * PageSize + 1}–{Math.Min((page + 1) * PageSize, count)} / {count}";
            var label = ShellCountryDiplomacyView.MakeLabel(ctx, range, "shell.sans", 12, "shell.paper", tabular: true);
            label.Name = "ShellDipRange";
            pager.AddChild(label);
            pager.AddChild(PageButton(ctx, true, page == last, () => Go(page + 1)));

            void Go(int next)
            {
                if (next < 0 || next > last || next == page) return;
                pages[cardName] = next;
                ctx.PlayCue?.Invoke("ui_select");
                navigation.Refresh?.Invoke();
            }
        }
        else if (Pages.TryGetValue(subject, out var oldPages))
            oldPages.Remove(cardName);

        var card = ShellCountryDiplomacyView.MakeSectionCard(ctx, root, cardName, iconName, title,
            count.ToString(CultureInfo.InvariantCulture), accentTok, pager);
        var flow = ShellCountryDiplomacyView.MakeChipFlow(card);
        var end = Math.Min((page + 1) * PageSize, count);
        var touch = ShellCountryDiplomacyView.IsTouch(ctx);
        for (var i = page * PageSize; i < end; i++)
            flow.AddChild(BuildFlagTile(ctx, items[i], world, subject, navigation.OpenCountry, touch, count <= 2));
    }

    private static Button PageButton(ShellContext ctx, bool next, bool disabled, Action changePage)
    {
        var label = Loc.Get(next ? "Next page" : "Previous page");
        var width = ShellCountryDiplomacyView.IsTouch(ctx) ? 44f : 32f;
        var button = new Button
        {
            Name = next ? "ShellDipNext" : "ShellDipPrevious",
            Text = next ? "›" : "‹",
            AccessibilityName = label,
            TooltipText = Ui.Tip(label),
            CustomMinimumSize = new Vector2(width, width),
            FocusMode = Control.FocusModeEnum.None,
            MouseDefaultCursorShape = disabled ? Control.CursorShape.Arrow : Control.CursorShape.PointingHand,
            Disabled = disabled
        };
        StyleButton(ctx, button, "shell.brass_hi");
        button.AddThemeFontSizeOverride("font_size", Ui.Text(18));
        button.AddThemeColorOverride("font_disabled_color", Ui.Colour("shell.paper_faint"));
        button.Pressed += changePage;
        return button;
    }

    // A visible country name for small groups, a tag for dense ones. Put the auxiliary value
    // alongside the caption so neither a truce nor an alert badge obscures the flag.
    private static Button BuildFlagTile(
        ShellContext ctx, FlagTileSpec spec, Campaign world, Nation subject, Action<Nation> openCountry,
        bool touch, bool showName)
    {
        var target = spec.Target;
        var op = (int)MathF.Round(CampaignDiplomacy.Peek(world, subject.Id, target.Id)?.Opinion ?? 0f);
        var tip = $"{target.DisplayName} ({target.Tag})\n" +
                  (string.IsNullOrEmpty(spec.Detail) ? "" : $"{spec.Detail} · ") +
                  $"{Loc.Get("Opinion")}{Loc.Colon}{op:+0;-0;0}\n{Loc.Get("shell.dip.flag_tile_tip")}";
        var code = string.IsNullOrWhiteSpace(target.Tag) ? target.DisplayName : target.Tag;
        var text = showName && !string.IsNullOrWhiteSpace(target.DisplayName) ? target.DisplayName : code;
        var flag = ctx.FlagTexture(target.Tag);
        var fontSize = touch ? 13 : 12;
        var flagWidth = touch ? 30 : 25;
        var inset = flag is null ? 5 : flagWidth + 9;
        var hasDetail = !string.IsNullOrEmpty(spec.CornerTag);
        var font = ctx.Font("shell.sans", tabular: true);
        var extra = hasDetail ? Math.Clamp(MathF.Ceiling(font.GetStringSize(
            spec.CornerTag, HorizontalAlignment.Left, -1, Ui.Text(fontSize)).X) + 6f, 40f, 80f) : 0f;
        var codeWidth = Math.Clamp(MathF.Ceiling(font.GetStringSize(
            code, HorizontalAlignment.Left, -1, Ui.Text(fontSize)).X) + 2f, touch ? 38f : 32f, 88f);
        var width = showName ? 176f : flagWidth + 13f + codeWidth + extra;
        var height = MathF.Max(touch ? 44f : 32f, Ui.Text(fontSize) + 12f);
        var tile = new Button
        {
            Name = "ShellDipFlag_" + target.Tag,
            AccessibilityName = $"{target.DisplayName} · {spec.Detail}",
            CustomMinimumSize = new Vector2(width, height),
            ClipContents = true,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None,
            TooltipText = Ui.Tip(tip)
        };
        StyleButton(ctx, tile, spec.AccentTok);
        tile.Pressed += () => { ctx.PlayCue?.Invoke("ui_select"); openCountry?.Invoke(target); };

        if (flag is not null)
        {
            var flagHeight = touch ? 21f : 18f;
            var image = new TextureRect
            {
                Name = "FlagImg", Material = FlagClothPresentation.Material,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                Texture = flag, AnchorTop = 0.5f, AnchorBottom = 0.5f,
                OffsetLeft = 5f, OffsetRight = flagWidth + 5f,
                OffsetTop = -flagHeight / 2f, OffsetBottom = flagHeight / 2f,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            tile.AddChild(image);
        }

        var caption = ShellCountryDiplomacyView.MakeLabel(ctx, text, "shell.sans", fontSize, "shell.paper", clip: true, tabular: true);
        caption.Name = "ShellDipCountry";
        caption.MouseFilter = Control.MouseFilterEnum.Ignore;
        caption.HorizontalAlignment = showName ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        tile.AddChild(caption);
        caption.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        caption.OffsetLeft = inset;
        caption.OffsetRight = -4f - extra;

        if (hasDetail)
        {
            var value = ShellCountryDiplomacyView.MakeLabel(ctx, spec.CornerTag, "shell.sans", fontSize,
                spec.AccentTok, clip: true, tabular: true);
            value.Name = "ShellDipDetail";
            value.MouseFilter = Control.MouseFilterEnum.Ignore;
            value.HorizontalAlignment = HorizontalAlignment.Right;
            tile.AddChild(value);
            value.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            value.AnchorLeft = 1;
            value.OffsetLeft = -extra - 2f;
            value.OffsetRight = -6f;
        }
        return tile;
    }

    private static void StyleButton(ShellContext ctx, Button button, string hover)
    {
        var well = ctx.BorderedBox("shell.well_bottom", "shell.engrave", 1, 3, 0, 0, 0, 0);
        button.AddThemeStyleboxOverride("normal", well);
        button.AddThemeStyleboxOverride("disabled", well);
        button.AddThemeStyleboxOverride("hover", ctx.BorderedBox("shell.plate_hover", hover, 1, 3, 0, 0, 0, 0));
        button.AddThemeStyleboxOverride("pressed", ctx.PressedWellStyle());
        button.AddThemeFontOverride("font", ctx.Font("shell.sans"));
        button.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        button.AddThemeColorOverride("font_hover_color", Ui.Colour("shell.brass_hi"));
    }

    private static Button MakeBoundedOrgPill(ShellContext ctx, string text, string tip, Action onClick)
    {
        var touch = ShellCountryDiplomacyView.IsTouch(ctx);
        var size = Ui.Text(touch ? 14 : 13);
        var width = MathF.Ceiling(ctx.Font("shell.sans").GetStringSize(text, HorizontalAlignment.Left, -1, size).X);
        var btn = new Button
        {
            Name = "ShellDipOrganization",
            Text = text,
            AccessibilityName = tip,
            CustomMinimumSize = new Vector2(Math.Clamp(width + 20f, 54f, 252f), MathF.Max(touch ? 44f : 32f, size + 12f)),
            ClipText = true, ClipContents = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None,
            TooltipText = Ui.Tip(tip)
        };
        StyleButton(ctx, btn, "shell.state.info");
        btn.AddThemeFontSizeOverride("font_size", size);
        btn.Pressed += () => { ctx.PlayCue?.Invoke("ui_select"); onClick?.Invoke(); };
        return btn;
    }

    private static string StageLabel(TensionStage stage) => stage switch
    {
        TensionStage.Friction => "Friction",
        TensionStage.Crisis => "Crisis",
        TensionStage.Clashes => "Clashes",
        TensionStage.War => "At war",
        _ => "Calm"
    };
}
