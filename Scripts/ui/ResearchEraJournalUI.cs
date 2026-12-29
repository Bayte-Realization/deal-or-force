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
    private (EraReadKey From, EraChapterText Chapter)? _eraLinkRequested;
    private string[] _eraKnown = Array.Empty<string>();

    private readonly record struct EraReadKey(LateModernEra Era, Nation Nation, Simulation.Eras.EraClock Clock, int Week, int Year,
        int Language, int Catalogue, bool Free, int Scale, int Width, string Research, string Government, bool ResearchEnabled);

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

    private readonly record struct EraPage(EraReadKey Key, IReadOnlyList<EraChapterText> Chapters,
        string Summary, bool Reset);

    private readonly record struct EraLayout(float Scale, int Width)
    {
        internal int Step(int logical) => Mathf.RoundToInt(logical / Scale);
    }

    private void RefreshEraJournal(bool open = false)
    {
        var layout = new EraLayout(Mathf.Clamp(Ui.PixelScale(_researchEraScroll), .65f, 1f),
            Mathf.RoundToInt(_researchEraScroll.Size.X));
        if (_campaign is not { } world || !world.TryEnterRead(open ? 16 : 0, true)) return;
        EraPage? page;
        try { page = ReadEraPage(world, open, layout); }
        finally { world.ExitRead(); }
        if (page is { } updated) DrawEraPage(updated, layout);
    }

    private EraPage? ReadEraPage(Campaign world, bool open, EraLayout layout)
    {
        if (world.HistoricalEra is not { } era ||
            ObserverUiRules.ResolveInspectedNation(world, _selectedNation, preferLanded: true) is not { } nation)
            return null;
        bool followingLink = _eraLinkRequested.HasValue;
        if (followingLink && FollowEraLink(world, nation, era)) return null;

        var key = EraKey(world, nation, era, layout);
        // A stale link must refresh its explanation even if normal refreshes are deferred.
        if (!followingLink && KeepEraPage(key, open)) return null;

        var chapters = era.JournalFor(world, nation);
        var summary = EraSummary(era);
        bool reset = _eraRead?.Era != era || _eraRead?.Nation != nation;
        _eraRead = key;
        _eraKnown = nation.Technologies.ToArray();
        return new EraPage(key, chapters, summary, reset);
    }

    // The last transition keeps blending after the final observation.
    private static EraReadKey EraKey(Campaign world, Nation nation, LateModernEra era, EraLayout layout) =>
        new(era, nation, era.Clock, world.ElapsedDays / 7, world.Date.Year,
            Loc.Revision, TechnologyCatalog.Revision, era.FreeProgression, Mathf.RoundToInt(100 * layout.Scale), layout.Width,
            nation.CurrentResearch, nation.Government, world.FeatureEnabled("research"));

    private bool KeepEraPage(EraReadKey key, bool open)
    {
        if (_eraRead == key && _eraKnown.SequenceEqual(key.Nation.Technologies)) return true;
        return !open && InterfaceInteractionGuard.Busy(_researchEraScroll);
    }

    // A deferred click may cross a discovery, a change of seat or an availability gate.
    private bool FollowEraLink(Campaign world, Nation nation, LateModernEra era)
    {
        if (_eraLinkRequested is not { } request) return false;
        _eraLinkRequested = null;
        var read = request.From;
        if (read.Nation != nation || read.Era != era) return false;
        if (read.Clock.Index != era.Clock.Index || read.Catalogue != TechnologyCatalog.Revision) return false;
        if (!_eraKnown.SequenceEqual(nation.Technologies)) return false;
        if (request.Chapter.Recheck(world, nation) is not { } selected) return false;
        RevealEraProject(selected);
        return true;
    }

    private static string EraSummary(LateModernEra era)
    {
        string summary = EraSets.NameOf(era.Id) + "   ·   " +
            Loc.Get(era.FreeProgression ? "era.log.mode_free" : "era.log.mode_history") + "\n" +
            Loc.Format("era.knowledge_rates", era.GlobalFactor.ToString("0.##", Loc.InterfaceCulture),
                era.PartnerFactor.ToString("0.##", Loc.InterfaceCulture));
        if (era.NextId.Length == 0) summary += "\n" + Loc.Get("era.log.last");
        return summary;
    }

    // Layout consumes only the captured page. It never consults the live country.
    private void DrawEraPage(EraPage page, EraLayout layout)
    {
        SetEraJournalVisible(true);
        _researchSummary.Text = page.Summary;
        _researchProgress.Visible = false;
        StyleButton(_researchGraphView, false);
        StyleButton(_researchCatalogView, false);
        ClearRuntimeChildren(_researchEraRows);
        for (int i = 0; i < page.Chapters.Count; i++)
            AddEraChapter(page.Chapters[i], i, page.Key, layout);
        if (page.Reset) _researchEraScroll.ScrollVertical = 0;
    }

    private void AddEraChapter(EraChapterText item, int index, EraReadKey key, EraLayout layout)
    {
        var plate = new PanelContainer { Name = "EraChapter" + index };
        plate.AddThemeStyleboxOverride("panel", AtlasSurfaceSkin.Section());
        _researchEraRows.AddChild(plate);
        var row = PanelRows(plate, 16, 14, 8);
        var heading = Title(item.Heading, layout.Step(19), Ui.Colour("text.accent"));
        heading.Name = "ResearchEraHeading" + index;
        row.AddChild(heading);
        var reason = Title(item.Reason, layout.Step(16), Ui.Colour("text.bright"));
        reason.Name = index == 0 ? "ResearchEraReason" : "ResearchEraReason" + index;
        row.AddChild(reason);
        if (item.Timing.Length > 0) row.AddChild(Title(item.Timing, layout.Step(14), Ui.Colour("text.body")));
        // Keep the local project above the measurements on small screens.
        if (item.Country.Length > 0)
        {
            var country = Title(item.Country, layout.Step(15), Ui.Colour("text.body"));
            country.Name = "ResearchEraCountry" + index;
            row.AddChild(country);
        }
        if (item.ProjectId.Length > 0) AddEraProject(row, item, key, layout);
        for (int j = 0; j < item.Evidence.Length; j++)
            AddEraEvidence(row, item, j, layout);
    }

    private void AddEraEvidence(VBoxContainer row, EraChapterText item, int index, EraLayout layout)
    {
        var tone = item.StatusKeys[index] switch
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
        var text = Title(item.Evidence[index], layout.Step(14), Ui.Colour("text.body"));
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(text);
        row.AddChild(line);
    }

    private void AddEraProject(VBoxContainer row, EraChapterText item, EraReadKey key, EraLayout layout)
    {
        float scale = layout.Scale;
        int fontSize = Ui.Text(Ui.TypeStep(layout.Step(15)));
        var link = ActionButton(item.ProjectLabel, () =>
        {
            // A busy simulation can defer this click until the next normal refresh.
            _eraLinkRequested = (key, item);
            RefreshEraJournal(open: true);
        }, 0, 36);
        link.Name = "ResearchEraProject_" + item.ProjectId.ValidateNodeName();
        link.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        link.AddThemeFontSizeOverride("font_size", fontSize);
        float caption = link.GetThemeFont("font").GetStringSize(item.ProjectLabel, fontSize: fontSize).X;
        float width = Math.Min(Math.Max(200, key.Width - 64), Math.Max(440f / scale, caption + 48f / scale));
        link.CustomMinimumSize = new Vector2(width, 44 / scale);
        link.ClipText = true;
        link.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        link.TooltipText = Ui.Tip(item.ProjectLabel);
        row.AddChild(link);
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
