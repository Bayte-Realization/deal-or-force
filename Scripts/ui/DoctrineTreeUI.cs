using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The doctrine tree: every book of war, each drawn as what it is.
///
/// The page used to list every article of every book as a row. A row said what a book contains
/// and nothing about its shape - that the articles of a book are a tree, that the last ones wait
/// on the earlier ones, and that the ones at the end are the reason to have read the others.
/// Here the chosen book is laid out the way the book is: columns by what an article waits for,
/// lines drawn between them, and every price on the card the price is paid on - cost, days, the
/// crash-course price, what the article gives, and the article it waits for, by name.
///
/// It is read with the same hands as the technology graph (TreeViewport): Alt with the wheel
/// zooms, Ctrl with the wheel moves the view.
/// </summary>
public partial class DealOrForceGame
{
    /// <summary>A node of a page that must survive a refresh: a canvas is not a row.</summary>
    private const string KeepOnRefresh = "keep_on_policy_refresh";

    private float DoctrineCardWidth => DoctrineUnits(Ui.Metric("doctrine.card_width_pixels", 380));
    private float DoctrineCardHeight(DoctrineBranch branch) => DoctrineUnits(MathF.Max(Ui.Metric("doctrine.card_height_pixels", 208),
        136 + (branch.Nodes.Count > 0 ? branch.Nodes.Max(node => node.Modifiers.Count) : 0) * 16));
    private const float DoctrineColumnGap = 84;
    private const float DoctrineRowGap = 24;

    private ScrollContainer _doctrineScroll;
    private TechnologyTreeCanvas _doctrineTree;
    private float _doctrineZoom = 1f;
    private Vector2 _doctrineExtent = new(360, 220);
    private string _doctrineBook = "";
    private string _doctrineStructure = "";
    private Control _doctrineViewport;
    private PanelContainer _doctrineWindow;
    private VBoxContainer _armyDoctrineRows;
    private TabContainer _armyCommandTabs;
    private int _armyDoctrineTab = -1;
    private int _armyDoctrineDay = -1;
    private DoctrinePresentationState? _armyDoctrineState;
    private readonly Dictionary<string, Control> _doctrineCards = new(StringComparer.Ordinal);
    // Same lifetime as the corresponding card. Keep direct references instead of
    // rebuilding a dozen node paths per article on the first interaction.
    private sealed class DoctrineArticleView
    {
        public Label State, Title, Price, Badge;
        public PanelContainer Pill;
        public Button Study, Rush, Cancel;
        public readonly List<Label> Effects = new();
        public string Language, StudyCaption, RushCaption;
        public string[] Alternatives;
        public int Revision;
        public WorkspaceAppearance? UnstartedAppearance;
    }
    private readonly Dictionary<string, DoctrineArticleView> _doctrineArticles = new(StringComparer.Ordinal);
    // Buttons capture a book ID. A mod may reuse article IDs in another book.
    private DoctrineBranch _doctrineCardSource;
    private OptionButton _doctrineBookSelect;
    private readonly List<string> _doctrineBookIds = new();

    /// <summary>
    /// Both big trees are told about the wheel before the map is (DealOrForceGame._Input): a
    /// wheel over a graph is a wheel about the graph, and must not also march the camera.
    /// </summary>
    private bool HandleTreeViewportInput(InputEvent inputEvent)
    {
        // The middle button drags a tree, the way every map in the genre does. Checked first because
        // it only ever claims a middle-button event or a motion while one is held.
        if (_researchLayer is { Visible: true } && _researchScroll is not null &&
            TreeViewport.Drag("research", _researchScroll, _researchScroll, inputEvent))
        {
            GetViewport().SetInputAsHandled();
            return true;
        }
        if (_doctrineScroll is not null &&
            TreeViewport.Drag("doctrine", _doctrineScroll, _doctrineScroll, inputEvent))
        {
            GetViewport().SetInputAsHandled();
            return true;
        }
        if (_researchLayer is { Visible: true } && _researchGraph && _researchScroll is not null &&
            _researchViewport is not null && _researchTree is not null &&
            (TreeViewport.Wheel(_researchScroll, _researchScroll, _researchViewport, _researchTree,
                _researchExtent, ref _researchZoom, inputEvent) ||
             TreeViewport.Drag(_researchScroll, _researchScroll, inputEvent)))
        {
            GetViewport().SetInputAsHandled();
            UpdateResearchZoomLabel();
            return true;
        }
        // The book of war is on the wide screen and in the Army panel: what says "this wheel is
        // mine" is the plate itself being on screen, not the host it happens to be mounted in.
        if (_doctrineScroll is { Visible: true } && _doctrineScroll.IsVisibleInTree() && _doctrineViewport is not null &&
            _doctrineTree is not null &&
            (TreeViewport.Wheel(_doctrineScroll, _doctrineScroll, _doctrineViewport, _doctrineTree,
                _doctrineExtent, ref _doctrineZoom, inputEvent) ||
             TreeViewport.Drag(_doctrineScroll, _doctrineScroll, inputEvent)))
        {
            GetViewport().SetInputAsHandled();
            UpdateDoctrineZoomLabel();
            return true;
        }
        return false;
    }

    /// <summary>
    /// The tree plate: a window that scrolls, zooms and pans, held across redraws so the zoom, the
    /// scroll and the book being read survive a day change. One plate, two hosts - the Army tab in
    /// miniature and the book of war at full width (DoctrineScreenUI).
    /// </summary>
    private void DoctrineTreeWindow(Control rows)
    {
        if (_doctrineWindow?.GetParent() == rows && _doctrineScroll?.GetParent() == _doctrineWindow) return;
        if (_doctrineWindow is null)
        {
            _doctrineWindow = new PanelContainer
            {
                Name = "DoctrineTreeWindow",
                CustomMinimumSize = new Vector2(0, 470),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill,
                // The cards are children of a Control, and a Control's children are drawn AND hit
                // tested outside its rectangle: without this the plate's cards quietly covered the
                // toolbar and the header, so every button above the tree ate the click meant for
                // it - measured, not guessed (the probe found a card's Body under the close button).
                ClipContents = true
            };
            _doctrineWindow.AddThemeStyleboxOverride("panel", WarInsetStyle(10, 8));
            AtlasSurfaceSkin.Attach(_doctrineWindow, AtlasSurfaceSkin.Level.Inset, "surface.inset");
            _doctrineWindow.SetMeta(KeepOnRefresh, true);
        }
        if (_doctrineWindow.GetParent() is { } plate) plate.RemoveChild(_doctrineWindow);
        rows.AddChild(_doctrineWindow);
        if (_doctrineScroll is null)
        {
            _doctrineScroll = new ScrollContainer
            {
                Name = "DoctrineTreeScroll",
                FollowFocus = true,
                SizeFlagsVertical = SizeFlags.ExpandFill
            };
            // The scaled node is a child of a plain Control, never of the ScrollContainer itself:
            // a container rewrites its children's transform on every layout pass.
            _doctrineViewport = new Control { Name = "DoctrineTreeViewport", MouseFilter = MouseFilterEnum.Pass };
            _doctrineScroll.AddChild(_doctrineViewport);
            _doctrineTree = new TechnologyTreeCanvas { Name = "DoctrineGraph", MouseFilter = MouseFilterEnum.Pass };
            _doctrineViewport.AddChild(_doctrineTree);
        }
        if (_doctrineScroll.GetParent() is { } holder) holder.RemoveChild(_doctrineScroll);
        _doctrineWindow.AddChild(_doctrineScroll);
    }

    // Prepare the likely book without opening a shelf in the simulation. The
    // actual country and eligibility are resolved on open, even on a paused day.
    private IEnumerable<int> PrepareDoctrineCards()
    {
        if (_doctrineCentre is null || _doctrineWindow is not null ||
            !_campaign.FeatureEnabled("tactical_doctrines")) yield break;
        var book = TacticalDoctrineCatalog.Find(_doctrineBook)
            ?? TacticalDoctrineCatalog.Find(_campaign.Player?.TacticalDoctrine?.Branch)
            ?? TacticalDoctrineCatalog.All.FirstOrDefault();
        if (book is null || book.Nodes.Count is 0 or > 24) yield break;
        // Fast world creation can interrupt the earlier catalogue pass.
        foreach (var step in PrepareDoctrineCatalogue()) yield return step;

        DoctrineTreeToolbar(_doctrineCentre);
        DoctrineTreeWindow(_doctrineCentre);
        _doctrineCardSource = book;
        yield return 0;
        var slice = System.Diagnostics.Stopwatch.StartNew();
        foreach (var article in book.Nodes)
        {
            FitDoctrineTypography(AddDoctrineCard(book, article));
            if (slice.Elapsed.TotalMilliseconds < 3) continue;
            yield return 0;
            slice.Restart();
        }
    }

    private Control AddDoctrineCard(DoctrineBranch branch, DoctrineNode article)
    {
        var card = DoctrineNodeCard(branch, article);
        _doctrineTree.AddChild(card);
        _doctrineCards.Add(article.Id, card);
        return card;
    }

    /// <summary>Choosing a book is choosing which tree is on the table, so the view starts again.</summary>
    private void SelectDoctrineBook(string id)
    {
        _doctrineBook = id;
        _doctrineStructure = ""; ResetDoctrineAbandonConfirm();
        ResetDoctrineZoom();
        if (_doctrineScroll is not null)
        {
            _doctrineScroll.ScrollHorizontal = 0;
            _doctrineScroll.ScrollVertical = 0;
        }
        RedrawDoctrinePage();
    }

    /// <summary>
    /// Lays the book out and builds its cards. Called only when the book or its shape changes: a
    /// tree rebuilt every day would lose the zoom, the scroll and the card being read.
    /// </summary>
    private void RebuildDoctrineTree(DoctrineBranch branch)
    {
        var cardSize = new Vector2(DoctrineCardWidth, DoctrineCardHeight(branch));
        var structure = branch.Id + "|" + TacticalDoctrineCatalog.Revision + "|" + Loc.Language + "|" +
            cardSize.X + "x" + cardSize.Y + "|" +
            string.Join(',', branch.Nodes.Select(node => node.Id));
        var sameBook = ReferenceEquals(_doctrineCardSource, branch);
        if (sameBook && structure == _doctrineStructure && _doctrineCards.Count == branch.Nodes.Count) return;
        _doctrineCardSource = branch;
        _doctrineStructure = structure;
        foreach (var (id, card) in _doctrineCards.ToArray())
        {
            if (sameBook && branch.Find(id) is not null) continue;
            _doctrineFitted.Remove(card);
            _doctrineArticles.Remove(id);
            card.GetParent()?.RemoveChild(card);
            card.QueueFree();
            _doctrineCards.Remove(id);
        }

        var layout = DoctrineLayout(branch);
        var extent = new Vector2(360, 220);
        foreach (var node in branch.Nodes)
        {
            if (!_doctrineCards.TryGetValue(node.Id, out var card))
                card = AddDoctrineCard(branch, node);
            var (column, row) = layout[node.Id];
            var position = new Vector2(20 + column * (cardSize.X + DoctrineColumnGap),
                20 + row * (cardSize.Y + DoctrineRowGap));
            card.Position = position;
            card.CustomMinimumSize = cardSize;
            card.Size = cardSize;
            card.SetDeferred(Control.PropertyName.Size, cardSize);
            extent.X = Math.Max(extent.X, position.X + cardSize.X + 24);
            extent.Y = Math.Max(extent.Y, position.Y + cardSize.Y + 24);
        }

        _doctrineExtent = extent;
        _doctrineTree.PivotOffset = Vector2.Zero;
        _doctrineTree.Scale = Vector2.One * _doctrineZoom;
        _doctrineViewport.CustomMinimumSize = extent * _doctrineZoom;
    }

    // Geometry belongs to the book, but a link's colour belongs to the inspected country.
    private void RefreshDoctrineLinks(Nation n, DoctrineBranch branch, Vector2 cardSize)
    {
        _doctrineTree.Edges.Clear();
        foreach (var node in branch.Nodes)
            foreach (var need in node.Requires)
                if (_doctrineCards.TryGetValue(need, out var from) &&
                    _doctrineCards.TryGetValue(node.Id, out var to))
                    _doctrineTree.Edges.Add((from.Position + new Vector2(cardSize.X, cardSize.Y / 2f),
                        to.Position + new Vector2(0f, cardSize.Y / 2f),
                        Ui.Colour(n is not null && TacticalDoctrines.Known(n, branch, node.Id) ? "state.positive"
                            : node.Excludes.Count > 0 ? "state.warning" : "text.muted")));
        _doctrineTree.QueueRedraw();
    }

    /// <summary>Column by how deep a prerequisite chain runs, row by order within the column.</summary>
    private static Dictionary<string, (int Column, int Row)> DoctrineLayout(DoctrineBranch branch)
    {
        var depth = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var pass = 0; pass < branch.Nodes.Count; pass++)
        {
            var added = false;
            foreach (var node in branch.Nodes)
            {
                if (depth.ContainsKey(node.Id) || !node.Requires.All(depth.ContainsKey)) continue;
                depth[node.Id] = node.Requires.Count == 0 ? 0 : node.Requires.Max(id => depth[id]) + 1;
                added = true;
            }
            if (!added) break;
        }
        var rows = new Dictionary<int, int>();
        var layout = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        foreach (var node in branch.Nodes)
        {
            var column = depth.GetValueOrDefault(node.Id);
            var row = rows.GetValueOrDefault(column);
            rows[column] = row + 1;
            layout[node.Id] = (column, row);
        }
        return layout;
    }

    /// <summary>
    /// What the cards say today: which article is in force, which is being learned and how long
    /// is left, what stands in the way of the rest, and the two prices. Every line comes from the
    /// same refusal the command and the AI go through (TacticalDoctrines.Refusal), so a card
    /// cannot promise something pressing its own button will refuse.
    /// </summary>
    private void RefreshDoctrineTree(Nation n, DoctrineBranch branch)
    {
        var cardSize = new Vector2(DoctrineCardWidth, DoctrineCardHeight(branch));
        RefreshDoctrineLinks(n, branch, cardSize);
        // The covered frame has no issuer. It can paint an untouched book without
        // asking the simulation to initialise any country's doctrine shelves.
        var appearance = CurrentWorkspaceAppearance;
        var track = n is null ? null : TacticalDoctrines.TrackFor(n, branch);
        var inForce = track is not null && string.Equals(track.Branch, branch.Id, StringComparison.Ordinal);
        var left = Math.Max(0, track?.LearningDoneDay ?? -1) - _campaign.ElapsedDays;
        foreach (var node in branch.Nodes)
        {
            if (!_doctrineCards.TryGetValue(node.Id, out var card)) continue;
            var view = _doctrineArticles[node.Id];
            if (view.Language != Loc.Language || view.Revision != TacticalDoctrineCatalog.Revision)
                BindDoctrineArticle(view, card, branch, node);
            var known = inForce && track.Known.Contains(node.Id);
            // The first patient article starts the book only when its study finishes.
            // Its pending branch still has to show Learning immediately, not Not started.
            var learning = string.Equals(track?.LearningBranch, branch.Id, StringComparison.Ordinal) &&
                string.Equals(track?.LearningNode, node.Id, StringComparison.Ordinal);
            // Empty shelves are common on day one. Reuse just the artwork and
            // status. Affordability and permissions always belong to the live nation.
            var unstarted = !inForce && !learning && (track?.Branch.Length ?? 0) == 0;
            if (n is not null && unstarted && view.UnstartedAppearance == appearance)
            {
                RefreshDoctrineCardButtons(view, n, branch, node, false, false);
                FitDoctrineTypography(card);
                continue;
            }
            view.UnstartedAppearance = unstarted ? appearance : null;
            var missing = inForce ? node.Requires.Where(need => !track.Known.Contains(need))
                .Select(need => Tr(branch.Find(need)?.Name ?? need)).ToArray() : Array.Empty<string>();
            var blocked = inForce ? missing.Length != 0 : node.Requires.Count != 0;
            var alternative = view.Alternatives;
            var excluded = inForce ? node.Excludes.FirstOrDefault(track.Known.Contains) : null;
            var state = view.State;
            if (state is not null)
            {
                state.Text = known ? Loc.Get("in force")
                    : learning ? Loc.Format("being learned · {0} days left", left)
                    : excluded is not null ? Loc.Get("locked by chosen subdoctrine")
                    : !inForce ? ((track?.Branch.Length ?? 0) > 0
                        ? Loc.Get("another book is in force")
                        : Loc.Get("not started"))
                    : missing.Length > 0 ? Loc.Format("waits on {0}", string.Join(", ", missing))
                    : alternative.Length > 0 ? Loc.Get("choose one subdoctrine") : Loc.Get("ready to study");
                state.TooltipText = excluded is not null
                    ? Ui.Tip(Loc.Format("This subdoctrine excludes {0}.", Tr(branch.Find(excluded).Name)))
                    : alternative.Length > 0
                        ? Ui.Tip(Loc.Format("Alternative to: {0}", string.Join(", ", alternative))) : "";
                state.AddThemeColorOverride("font_color", Ui.Colour(known ? "state.positive"
                    : learning ? "text.accent" : excluded is not null || blocked ? "state.warning" : "text.caption"));
            }

            if (node.Excludes.Count > 0)
            {
                var subPill = view.Pill;
                var subLbl = view.Badge;
                var subTok = known ? "state.positive" : excluded is not null ? "surface.line_faint" : "state.warning";
                var subTextTok = known ? "state.positive" : excluded is not null ? "text.muted" : "state.warning";
                if (subPill is not null)
                {
                    subPill.AddThemeStyleboxOverride("panel", Ui.ChromeBox(subTok, excluded is not null ? 0.12f : 0.22f, subTok, 0.85f, cornerRadius: 3, borderWidth: 1, padX: 5, padY: 0));
                    subPill.TooltipText = Ui.Tip(Loc.Format("doctrine.ui.sub_doctrine_tip_fmt", string.Join(", ", alternative)));
                }
                if (subLbl is not null)
                {
                    subLbl.Text = known ? Loc.Get("doctrine.ui.sub_chosen")
                        : excluded is not null ? Loc.Get("doctrine.ui.sub_locked")
                        : Loc.Get("doctrine.ui.sub_doctrine_pill");
                    subLbl.AddThemeColorOverride("font_color", Ui.Colour(subTextTok));
                }
                if (card is PanelContainer panelCard)
                {
                    panelCard.AddThemeStyleboxOverride("panel", Ui.ChromeBox(
                        "surface.inset", excluded is not null ? 0.65f : 1f,
                        subTok, excluded is not null ? 0.65f : 0.90f,
                        cornerRadius: 4, borderWidth: 1, padX: 12, padY: 10,
                        leftBorderWidth: excluded is not null ? 3 : 4));
                }
            }
            else if (card is PanelContainer mainCard)
            {
                var borderTok = known ? "state.positive" : learning ? "text.accent" : "surface.line_faint";
                mainCard.AddThemeStyleboxOverride("panel", Ui.ChromeBox(
                    "surface.inset", 1f, borderTok, known || learning ? 0.88f : 0.72f,
                    cornerRadius: 4, borderWidth: 1, padX: 12, padY: 10,
                    leftBorderWidth: known || learning ? 3 : 1));
            }

            view.Title.AddThemeColorOverride("font_color",
                Ui.Colour(known ? "state.positive" : learning ? "text.accent" : excluded is not null ? "text.body_soft" : "text.bright"));
            if (n is null)
                view.Study.Disabled = view.Rush.Disabled = true;
            else
                RefreshDoctrineCardButtons(view, n, branch, node, known, learning);
            FitDoctrineTypography(card);
            card.CustomMinimumSize = cardSize;
            card.Size = cardSize;
        }
    }

    /// <summary>
    /// One of the two ways to start an article, told what the simulation would answer. An article
    /// already in force says so instead of offering itself again.
    /// </summary>
    private void DoctrineButton(Button button, Nation n, DoctrineBranch branch, DoctrineNode node,
        bool rush, bool known, bool learning, string label)
    {
        var observing = ObserverUiRules.IsObserving(_campaign, _observerMode);
        button.Text = known ? Loc.Get("in force") : learning ? Loc.Get("learning") : label;
        var refusal = observing ? Tr("obs.ui.action.readonly") : TacticalDoctrines.Refusal(_campaign, n, branch.Id, node.Id, rush);
        button.Disabled = observing || known || learning || refusal.Length > 0;
        button.TooltipText = Ui.Tip(refusal.Length > 0 ? refusal
            : rush
                ? Loc.Get("War is when the next article is worth more than the money of waiting.")
                : Loc.Format("The army reads this article for {0} days; it lands by itself once they pass.",
                    node.Days));
        // Empty action captions start with a centred icon. Once we bind a
        // price it must sit beside the icon, even when the action is disabled.
        var primary = !button.Disabled && rush;
        if (button.GetMeta("skin_button_primary", false).AsBool() != primary ||
            (button.Icon is not null && button.IconAlignment != HorizontalAlignment.Left))
            StyleButton(button, primary);
    }

    /// <summary>
    /// One article as a card: what it is called, what it gives, what it waits for, what it costs,
    /// and the two doors. Everything a player needs to decide stands on the card, because a tree
    /// read from tooltips is a tree read one node at a time.
    /// </summary>
    private Control DoctrineNodeCard(DoctrineBranch branch, DoctrineNode node)
    {
        var view = new DoctrineArticleView();
        var card = new PanelContainer { Name = "DoctrineNode_" + node.Id };
        card.AddThemeStyleboxOverride("panel", WarInsetStyle(12, 10));
        AtlasSurfaceSkin.Attach(card, AtlasSurfaceSkin.Level.Inset, "surface.inset");
        var body = new VBoxContainer { Name = "Body" };
        body.AddThemeConstantOverride("separation", 4);
        card.AddChild(body);

        var headerRow = new HBoxContainer { Name = "HeaderRow_" + node.Id };
        headerRow.AddThemeConstantOverride("separation", 6);
        body.AddChild(headerRow);

        var state = Fixed(Title("", 12, Ui.Colour("text.caption")));
        state.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        state.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        state.Name = "State_" + node.Id;
        headerRow.AddChild(state);

        if (node.Excludes.Count > 0)
        {
            var pill = new PanelContainer
            {
                Name = "SubDoctrinePill_" + node.Id,
                SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                ClipContents = true
            };
            pill.AddThemeStyleboxOverride("panel", Ui.ChromeBox("state.warning", 0.22f, "state.warning", 0.85f, cornerRadius: 3, borderWidth: 1, padX: 5, padY: 0));
            var pillLbl = Title(Loc.Get("doctrine.ui.sub_doctrine_pill"), 11, Ui.Colour("state.warning"));
            pillLbl.Name = "SubDoctrineLabel_" + node.Id;
            pillLbl.AutowrapMode = TextServer.AutowrapMode.Off;
            pill.AddChild(pillLbl);
            view.Pill = pill;
            view.Badge = pillLbl;
            headerRow.AddChild(pill);
        }

        var title = new Label
        {
            Name = "Title_" + node.Id,
            Text = Tr(node.Name),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming,
            CustomMinimumSize = new Vector2(140, 0),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        title.AddThemeFontSizeOverride("font_size", Ui.Text(16));
        title.AddThemeColorOverride("font_color", Ui.Colour("text.bright"));
        title.SetMeta(LocSourceMeta, node.Name);
        title.SetMeta(LocAppliedMeta, title.Text);
        title.ClipText = false;
        body.AddChild(title);

        // What it gives, written out: the numbers are the whole reason to read a book.
        var effects = new VBoxContainer { Name = "Effects_" + node.Id };
        effects.AddThemeConstantOverride("separation", 1);
        body.AddChild(effects);
        if (node.Modifiers.Count == 0)
        {
            var none = Fixed(Title(Loc.Get("No effects are written for this article."), 12,
                Ui.Colour("text.muted")));
            none.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            effects.AddChild(none);
            view.Effects.Add(none);
        }
        foreach (var (key, value) in node.Modifiers)
        {
            var effectLabel = Fixed(Title(DoctrineEffectText(key, value), 12,
                Ui.Colour(NationalModifiers.IsGood(key, value) ? "state.positive" : "state.warning")));
            effectLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            effects.AddChild(effectLabel);
            view.Effects.Add(effectLabel);
        }

        var price = Fixed(Title("", 12, Ui.Colour("text.body")));
        price.AddThemeFontOverride("font", PresentationFonts.Tabular());
        price.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        price.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        price.ClipText = false;
        price.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        price.Name = "Price_" + node.Id;
        body.AddChild(price);

        var buttons = new HBoxContainer { Name = "Buttons_" + node.Id };
        buttons.AddThemeConstantOverride("separation", 6);
        body.AddChild(buttons);
        var study = ActionButton("", () => StudyArticle(branch.Id, node.Id, false), 0, 28, false,
            "res://game/gfx/interface/icons/icon_research.png");
        study.Name = "StudyArticle_" + node.Id;
        study.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        study.ClipText = true;
        // An expanded icon takes the whole button and the label is what a player needs to read:
        // "Study · 12.00" beside a small mark, not a mark filling the place the words were.
        study.ExpandIcon = false;
        study.IconAlignment = HorizontalAlignment.Left;
        study.AddThemeConstantOverride("icon_max_width", 18);
        buttons.AddChild(study);
        var rush = ActionButton("", () => StudyArticle(branch.Id, node.Id, true), 0, 28, false,
            "res://game/gfx/interface/icons/icon_war.png");
        rush.Name = "RushArticle_" + node.Id;
        rush.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        rush.ClipText = true;
        rush.ExpandIcon = false;
        rush.IconAlignment = HorizontalAlignment.Left;
        rush.AddThemeConstantOverride("icon_max_width", 18);
        buttons.AddChild(rush);
        view.Cancel = AddDoctrineCancelButton(buttons, branch.Id, node.Id);
        view.Study = study; view.Rush = rush;
        view.Title = title; view.State = state; view.Price = price;
        BindDoctrineArticle(view, card, branch, node);
        _doctrineArticles[node.Id] = view;
        return card;
    }

    private static void BindDoctrineArticle(DoctrineArticleView view, Control card, DoctrineBranch branch, DoctrineNode node)
    {
        view.UnstartedAppearance = null;
        if (view.Language is not null)
        {
            view.Title.Text = Tr(node.Name);
            view.Title.SetMeta(LocAppliedMeta, view.Title.Text);
            var index = 0;
            foreach (var (key, value) in node.Modifiers)
                view.Effects[index++].Text = DoctrineEffectText(key, value);
            if (index == 0) view.Effects[0].Text = Loc.Get("No effects are written for this article.");
        }
        view.Alternatives = node.Excludes.Select(id => Tr(branch.Find(id)?.Name ?? id)).ToArray();
        card.TooltipText = Ui.Tip(Tr(node.Description) + (view.Alternatives.Length > 0
            ? "\n\n" + Loc.Format("Alternative to: {0}", string.Join(", ", view.Alternatives)) : ""));
        view.Price.Text = Loc.Format("{0} {1} · {2} days · or {3} at once",
            Fmt.Number(node.Cost), Loc.Get(TacticalDoctrines.ServiceName(branch.Experience)), node.Days, Fmt.Number(node.RushCost));
        view.Study.Text = view.StudyCaption = Loc.Format("Study · {0}", Fmt.Number(node.Cost));
        view.Rush.Text = view.RushCaption = Loc.Format("Rush · {0}", Fmt.Number(node.RushCost));
        view.Language = Loc.Language;
        view.Revision = TacticalDoctrineCatalog.Revision;
    }

    private static string DoctrineEffectText(string key, float value) =>
        Loc.Format("{0} {1} {2}", Tr(NationalModifiers.Of(key)?.Name ?? key),
            value >= 0f ? "+" : "−", Fmt.Percent(Math.Abs(value)));

    /// <summary>One order, through the one door: the command checks the refusal this page showed.</summary>
    private void StudyArticle(string branchId, string nodeId, bool rush)
    {
        // Cards survive country/campaign switches. Resolve the issuer when clicked,
        // not from the country for which this retained control was first constructed.
        if (ObserverUiRules.IsObserving(_campaign, _observerMode) || _campaign?.Player is not { } player) return;
        ApplyDoctrineCommand(new StudyDoctrineCommand
            { IssuerId = player.Id, BranchId = branchId, NodeId = nodeId, Rush = rush });
    }

    /// <summary>
    /// Redraws wherever the book is being read - the Army panel's Doctrines tab. The canvas and
    /// its row of books are held across the redraw (ClearPolicyRows keeps what is marked), so the
    /// tree keeps its zoom, its scroll and the book that was open.
    /// </summary>
    private void RedrawDoctrinePage()
    {
        // The book may be open on the wide screen, in the Army panel, or in neither: whichever is
        // showing is the one that is redrawn.
        if (_doctrineLayer is { Visible: true })
        {
            _doctrineScreenDay = -1;
            RefreshDoctrineScreen();
            return;
        }
        if (_armyDoctrineRows is not null && _armyDoctrineRows.IsInsideTree())
        {
            ClearPolicyRows(_armyDoctrineRows);
            if (ObserverUiRules.ResolveInspectedNation(_campaign, _selectedNation, preferLanded: true) is { } inspected)
                ShowDoctrineWorkspace(inspected, _armyDoctrineRows);
        }
        else
        {
            ShowPolicyOptions();
        }
        RefreshPolicyPreview();
    }

    private void OpenArmyDoctrinePage()
    {
        if (_armyCommandTabs is null || _armyDoctrineTab < 0 ||
            ObserverUiRules.ResolveInspectedNation(_campaign, _selectedNation, preferLanded: true) is null)
            return;
        _sidePanel.Visible = false;
        _openScreen = "Military";
        _armyCommandTabs.CurrentTab = _armyDoctrineTab;
        _armyDoctrineDay = -1;
        SetArmyPanelVisible(true);
        RefreshArmyPanel();
        UpdateScreenButtons();
    }
}
