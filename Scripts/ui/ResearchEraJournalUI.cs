using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Button _researchEraView;
    private ScrollContainer _researchEraScroll;
    private VBoxContainer _researchEraRows;
    private Control _researchBody, _researchFilters;
    private EraReadKey? _eraRead;
    private string _eraLinkRequested;
    private string[] _eraKnown = Array.Empty<string>();

    private readonly record struct EraReadKey(LateModernEra Era, Nation Nation, Simulation.Eras.EraClock Clock, int Week, int Year,
        int Language, int Catalogue, bool Free, int Scale, int Width, string Research);

    private void BuildEraJournal(VBoxContainer rows, Control filters, Control body)
    {
        _researchBody = body;
        _researchFilters = filters;
        _researchEraScroll = new ScrollContainer
        {
            Name = "ResearchEraScroll", Visible = false, FollowFocus = true,
            SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        rows.AddChild(_researchEraScroll);
        _researchEraRows = new VBoxContainer { Name = "ResearchEraEntries", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _researchEraRows.AddThemeConstantOverride("separation", 12);
        _researchEraScroll.AddChild(_researchEraRows);
    }

    private void SetEraJournalVisible(bool show)
    {
        if (_researchEraScroll is null || _researchEraScroll.Visible == show) return;
        _researchEraScroll.Visible = show;
        _researchSearch.Visible = _researchFilters.Visible = _researchBody.Visible = !show;
        StyleButton(_researchEraView, show);
        if (!show)
        {
            _eraRead = null;
            _eraLinkRequested = null;
        }
    }

    private void OpenEraJournal()
    {
        if (_campaign?.HistoricalEra is null) return;
        if (!_researchEraScroll.Visible)
        {
            SetEraJournalVisible(true);
            ClearRuntimeChildren(_researchEraRows);
            _researchEraRows.AddChild(Title("era.log.loading", 14, Ui.Colour("text.body")));
        }
        RefreshEraJournal(open: true);
    }

    private void RefreshEraJournal(bool open = false)
    {
        var scale = Mathf.Clamp(Ui.PixelScale(_researchEraScroll), .65f, 1f);
        var width = Mathf.RoundToInt(_researchEraScroll.Size.X);
        int FontStep(int logical) => Mathf.RoundToInt(logical / scale);
        IReadOnlyList<EraChapterText> chapters;
        string summary;
        bool reset;
        if (_campaign is not { } world || !world.TryEnterRead(open ? 16 : 0, true)) return;
        try
        {
            if (world.HistoricalEra is not { } era ||
                ObserverUiRules.ResolveInspectedNation(world, _selectedNation, preferLanded: true) is not { } nation) return;
            if (_eraLinkRequested is { } id)
            {
                _eraLinkRequested = null;
                // A deferred click may cross a discovery, a change of seat
                // or an availability gate. Never follow a stale suggestion.
                if (_eraRead is { } read && read.Nation == nation && read.Era == era &&
                    read.Catalogue == TechnologyCatalog.Revision && _eraKnown.SequenceEqual(nation.Technologies) &&
                    TechnologyCatalog.Of(id) is { } selected && ResearchWorkspace.CanStart(world, nation, selected))
                {
                    RevealEraProject(selected);
                    return;
                }
                _eraRead = null;
            }
            // The final transition keeps blending after the clock stops recording observations.
            var key = new EraReadKey(era, nation, era.Clock, world.ElapsedDays / 7, world.Date.Year,
                Loc.Revision, TechnologyCatalog.Revision, era.FreeProgression, Mathf.RoundToInt(100 * scale), width, nation.CurrentResearch);
            if (_eraRead == key && _eraKnown.SequenceEqual(nation.Technologies)) return;
            if (!open && InterfaceInteractionGuard.Busy(_researchEraScroll)) return;
            // The expensive survey runs only on entry or when this snapshot changes.
            chapters = era.JournalFor(world, nation);
            summary = EraSets.NameOf(era.Id) + "   ·   " +
                Loc.Get(era.FreeProgression ? "era.log.mode_free" : "era.log.mode_history") + "\n" +
                Loc.Format("era.knowledge_rates", era.GlobalFactor.ToString("0.##", Loc.InterfaceCulture),
                    era.PartnerFactor.ToString("0.##", Loc.InterfaceCulture));
            if (era.NextId.Length == 0) summary += "\n" + Loc.Get("era.log.last");
            reset = _eraRead?.Era != era || _eraRead?.Nation != nation;
            _eraRead = key;
            _eraKnown = nation.Technologies.ToArray();
        }
        finally { world.ExitRead(); }

        // No live relation or nation references are needed during layout.
        SetEraJournalVisible(true);
        _researchSummary.Text = summary;
        _researchProgress.Visible = false;
        StyleButton(_researchGraphView, false);
        StyleButton(_researchCatalogView, false);
        ClearRuntimeChildren(_researchEraRows);
        for (int i = 0; i < chapters.Count; i++)
        {
            var item = chapters[i];
            var plate = new PanelContainer { Name = "EraChapter" + i };
            plate.AddThemeStyleboxOverride("panel", AtlasSurfaceSkin.Section());
            _researchEraRows.AddChild(plate);
            var row = PanelRows(plate, 16, 14, 8);
            var heading = Title(item.Heading, FontStep(19), Ui.Colour("text.accent"));
            heading.Name = "ResearchEraHeading" + i;
            row.AddChild(heading);
            var reason = Title(item.Reason, FontStep(16), Ui.Colour("text.bright"));
            reason.Name = i == 0 ? "ResearchEraReason" : "ResearchEraReason" + i;
            row.AddChild(reason);
            if (item.Timing.Length > 0) row.AddChild(Title(item.Timing, FontStep(14), Ui.Colour("text.body")));
            for (int j = 0; j < item.Evidence.Length; j++)
            {
                // Labels include the status. The rule is only a second cue when scanning a long chapter.
                var tone = item.StatusKeys[j] switch
                {
                    "earned" => "state.positive",
                    "ready" => "state.info",
                    "missing" => "state.warning",
                    _ => "text.caption"
                };
                var line = new HBoxContainer();
                line.AddThemeConstantOverride("separation", 9);
                line.AddChild(new ColorRect
                {
                    Color = Ui.Colour(tone), MouseFilter = MouseFilterEnum.Ignore,
                    CustomMinimumSize = new Vector2(3, 0)
                });
                var text = Title(item.Evidence[j], FontStep(14), Ui.Colour("text.body"));
                text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                line.AddChild(text);
                row.AddChild(line);
            }
            if (item.Country.Length > 0) row.AddChild(Title(item.Country, FontStep(14), Ui.Colour("text.body_soft")));
            if (item.ProjectId.Length == 0) continue;
            var link = ActionButton(item.ProjectLabel, () =>
            {
                // A busy simulation can defer this click until the next normal refresh.
                _eraLinkRequested = item.ProjectId;
                RefreshEraJournal(open: true);
            }, 0, 36);
            link.Name = "ResearchEraProject_" + item.ProjectId.ValidateNodeName();
            link.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
            link.CustomMinimumSize = new Vector2(Mathf.Clamp(width - 64, 200, 440 / scale), 40 / scale);
            link.AddThemeFontSizeOverride("font_size", Ui.Text(Ui.TypeStep(FontStep(14))));
            link.ClipText = true;
            link.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            link.TooltipText = Ui.Tip(item.ProjectLabel);
            row.AddChild(link);
        }
        if (reset) _researchEraScroll.ScrollVertical = 0;
    }

    private void RevealEraProject(TechnologyDefinition technology)
    {
        // The journal only inspects the suggested step. Only the normal
        // Start button issues an order, even when another project is active.
        SetEraJournalVisible(false);
        _researchGraph = _researchPathOnly = false;
        _researchCategory = "";
        _researchFilter = ResearchWorkspace.Filter.All;
        _researchPage = 0;
        _researchSelected = technology.Id;
        _researchSearch.Text = Tr(technology.Name);
        RefreshResearchScreen();
        _researchListScroll.ScrollVertical = 0;
    }
}
