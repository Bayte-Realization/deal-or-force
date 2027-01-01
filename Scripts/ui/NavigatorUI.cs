using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// One list of everywhere, opened from the magnifying glass or Ctrl+K.
///
/// The campaign has more than twenty places a decision can be made in - the map, the situation
/// desk, diplomacy, war, laws, research, doctrines, the ledger, the archive - and they are
/// reached from buttons that live on a top bar, a right-hand dossier, three tabs and a context
/// menu. That is fine while a player knows the game and hostile while they do not: the answer to
/// "where do I change the budget" is a hunt, and the answer to "what is in this game at all" is
/// nothing at all.
///
/// This is the index. One keystroke, a searchable list of every destination, the group it
/// belongs to and the sentence that says what it is for. It is also the honest answer to
/// reachability: a screen reachable from here does not depend on a button being visible, a panel
/// being unfolded, or a tab existing in the build that happens to be running.
///
/// Deliberately not a debug tool. It opens the same methods the buttons open, so it cannot do
/// anything a player could not; it can only find them faster.
/// </summary>
public partial class DealOrForceGame
{
    private Control _navigatorLayer;
    private LineEdit _navigatorSearch;
    private VBoxContainer _navigatorRows;
    private Label _navigatorCount;
    private readonly List<Button> _navigatorButtons = new();
    private int _navigatorIndex;
    private ScrollContainer _navigatorScroll;
    private Button _navigatorRegionsOnly, _navigatorPrevious, _navigatorNext;
    private const int NavigatorPageSize = 24;
    private readonly List<NavigatorEntry> _navigatorMatches = new();
    private readonly NavigatorRegions _navigatorRegions = new();
    private int _navigatorPage;
    private bool _navigatorRegionsFirst, _navigatorRetry, _navigatorWaiting;
    private static float NavigatorTouchHeight => MathF.Max(44f, Ui.Metric("atlas.touch", 44));

    /// <summary>What the index is made of: a group, a name, a purpose, and the door it opens.</summary>
    private sealed record NavigatorEntry(string Group, string Name, string Purpose, Action Open,
        string Screen = null, int Region = 0, string Tag = null);

    /// <summary>
    /// Every destination, in the order a campaign is usually run through them.
    ///
    /// The list is written out rather than discovered because a discovered list would be a list
    /// of whatever happened to be visible: the whole point is that this one is complete.
    /// </summary>
    private List<NavigatorEntry> NavigatorEntries() => new()
    {
        new("Campaign", "Situation", "The week read from five chairs: what is urgent, what can wait.", () => OpenScreen("Situation")),
        new("Campaign", "Ledger", "A record of any country in the world, read-only.", OpenLedger),
        new("Campaign", "Wars", "Every war the world is in, its score and its cost.", OpenWarLedger),
        new("Campaign", "Conflicts", "Standoffs, proxy wars, disputes and organisations.", OpenConflictsScreen),
        new("Campaign", "Landless movements", "Stateless movements, sponsors, and armed pressure across the world.", ToggleMovementPanel),

        new("Government", "State affairs", "Budget, taxes, ministries and what needs a signature.", () => OpenScreen("State Affairs")),
        new("Government", "Laws", "What is on the statute book, and what could be.", () => OpenScreen("Laws")),
        new("Government", "Decisions", "Everything waiting on a decision this week.", () => OpenScreen("Decisions")),

        new("Diplomacy", "Diplomacy", "Seventeen acts, from a state visit to a fleet transfer.", OpenDiplomacyScreen),
        new("Diplomacy", "Trade", "What the country buys, sells and cannot make itself.", OpenTradeScreen),

        new("Military", "Army", "Divisions, their orders, their posture and their supply.", () => OpenScreen("Military")),
        new("Military", "Production", "Two pools, and the conversion between them.", OpenProductionScreen),
        new("Military", "Long-range forces", "Guns, aircraft and drones that reach from bases.", () => OpenScreen("Support"), "Support"),
        new("Military", "Recruitment", "Raise, mobilise, commission.", () => OpenRecruitment()),

        new("Science", "Research", "The tree, its cost, and what waits behind each node.", OpenResearchScreen),
        new("Science", "Doctrines", "Four shelves of books that change how armies fight.", OpenDoctrineScreen),

        new("Records", "Economy", "Output, prices and the weekly account.", () => OpenScreen("Economy")),
        new("Records", "Nation dossier", "The country under the cursor, in full.", () => OpenScreen("Nation")),

        new("System", "Settings", "Scale, quality, audio, and where the files live.", ShowSettings),
        new("System", "Save and load", "The campaign archive: as many saves as you care to keep.", ShowSaveLoadInterface),
        new("System", "Handbook", "How the game works, in its own words.", () => OpenHandbook())
    };

    private void BuildNavigator()
    {
        _navigatorLayer = FullLayer("Navigator");
        _navigatorLayer.Visible = false;
        _navigatorLayer.MouseFilter = MouseFilterEnum.Stop;
        AddChild(_navigatorLayer);

        var veil = new ColorRect
        {
            Color = Ui.Colour("surface.overlay", 0.82f),
            MouseFilter = MouseFilterEnum.Stop
        };
        veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _navigatorLayer.AddChild(veil);

        var panel = TexturedPanel(_navigatorLayer, PanelSurface.Modal);
        panel.Name = "NavigatorPanel";
        Ui.Place(panel, "modal.navigator");
        var rows = PanelRows(panel, 22, 16, 10);

        var close = ActionButton("×", CloseNavigator, 36, 32);
        close.Name = "NavigatorClose";
        close.TooltipText = Ui.Tip(Tr("Close the index (Esc)."));
        ScreenHeader(rows, "Where to", "navigator.region.guide",
            false, close);

        var touch = Platform.PlatformProfile.Current.IsTouchPrimary;
        var fieldHeight = touch ? NavigatorTouchHeight : 36f;
        BuildNavigatorSearch(rows, fieldHeight);

        var scroll = new ScrollContainer
        {
            Name = "NavigatorScroll",
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            ClipContents = true
        };
        _navigatorScroll = scroll;
        rows.AddChild(scroll);
        _navigatorRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _navigatorRows.AddThemeConstantOverride("separation", 2);
        scroll.AddChild(_navigatorRows);
        BuildNavigatorPaging(rows, fieldHeight, touch);
    }

    private void BuildNavigatorSearch(VBoxContainer rows, float fieldHeight)
    {
        var searchRow = new HBoxContainer();
        searchRow.AddThemeConstantOverride("separation", Ui.Gap(8));
        rows.AddChild(searchRow);
        _navigatorSearch = new LineEdit
        {
            Name = "NavigatorSearch",
            PlaceholderText = Tr("navigator.region.placeholder"),
            ClearButtonEnabled = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, fieldHeight)
        };
        _navigatorSearch.TextChanged += _ => FillNavigator();
        _navigatorSearch.TextSubmitted += _ => ActivateNavigator();
        searchRow.AddChild(_navigatorSearch);
        var filter = ActionButton("navigator.region.only", () =>
        {
            FillNavigator();
            Ui.FocusInputIfDesktop(_navigatorSearch);
        }, 0, fieldHeight);
        filter.Name = "NavigatorRegionsOnly";
        filter.ToggleMode = true;
        _navigatorRegionsOnly = filter;
        searchRow.AddChild(filter);
        _navigatorCount = Title("", (int)Ui.Metric("ui.font.caption", 11), Ui.Colour("text.faint"));
        _navigatorCount.Name = "NavigatorCount";
        _navigatorCount.AddThemeFontOverride("font", Ui.NumberFont);
        searchRow.AddChild(_navigatorCount);
    }

    private void BuildNavigatorPaging(VBoxContainer rows, float fieldHeight, bool touch)
    {
        var paging = new HBoxContainer { Name = "NavigatorPaging" };
        paging.AddThemeConstantOverride("separation", Ui.Gap(8));
        rows.AddChild(paging);
        var hint = Title(touch ? "navigator.region.touch" : "↑ ↓ choose · Enter open · Esc close",
            (int)Ui.Metric("ui.font.caption", 11), Ui.Colour("text.faint"));
        hint.Name = "NavigatorHint";
        hint.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        hint.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        paging.AddChild(hint);
        _navigatorPrevious = ActionButton("navigator.region.previous", () => TurnNavigatorPage(-1), 0, fieldHeight);
        _navigatorPrevious.Name = "NavigatorPrevious";
        paging.AddChild(_navigatorPrevious);
        _navigatorNext = ActionButton("navigator.region.next", () => TurnNavigatorPage(1), 0, fieldHeight);
        _navigatorNext.Name = "NavigatorNext";
        paging.AddChild(_navigatorNext);
    }

    private void ToggleNavigator()
    {
        if (_navigatorLayer is null) BuildNavigator();
        if (_navigatorLayer!.Visible) { CloseNavigator(); return; }
        OpenNavigator();
    }

    private void OpenNavigator()
    {
        if (_navigatorLayer is null) BuildNavigator();
        _navigatorRegionsOnly.SetPressedNoSignal(false);
        _navigatorSearch.PlaceholderText = Tr("navigator.region.placeholder");
        _navigatorSearch.Text = "";
        FillNavigator();
        _navigatorLayer!.Visible = true;
        _navigatorLayer.MoveToFront();
        Ui.FocusInputIfDesktop(_navigatorSearch);
    }

    private void CloseNavigator()
    {
        if (_navigatorLayer is null) return;
        _navigatorLayer.Visible = false;
        _navigatorWaiting = false;
        _navigatorMatches.Clear();
        _navigatorRegions.Clear();
        ClearNavigatorPage();
    }

    /// <summary>
    /// Rebuild the list for the current search. A few letters narrow twenty entries to one, and
    /// the count on the right says how many are left: a list that silently hides its own
    /// contents is a list that hides the thing being looked for.
    /// </summary>
    private void FillNavigator()
    {
        var world = _campaign;
        var needle = _navigatorSearch.Text.Trim();
        _navigatorWaiting = false;
        _navigatorMatches.Clear();
        _navigatorRegions.Clear();
        bool read = world != null && !world.AccessGate.IsHeldByCurrentThread;
        if (read && !world.TryEnterRead(8, requestWindowOnMiss: true))
        {
            WaitForNavigator();
            return;
        }
        try { CollectNavigator(world, needle); }
        finally { if (read) world.ExitRead(); }
        DrawNavigator(0);
    }

    // Only while the runner is writing. Keep typing responsive and never allow
    // Enter to invoke a stale row for a different query.
    private void WaitForNavigator()
    {
        ClearNavigatorPage();
        _navigatorWaiting = true;
        _navigatorCount.Text = "…";
        _navigatorPrevious.Visible = _navigatorNext.Visible = false;
        if (_navigatorRetry) return;
        _navigatorRetry = true;
        GetTree().Connect(SceneTree.SignalName.ProcessFrame, Callable.From(RetryNavigator), (uint)ConnectFlags.OneShot);
    }

    private void RetryNavigator()
    {
        _navigatorRetry = false;
        if (_navigatorWaiting && _navigatorLayer is { Visible: true }) FillNavigator();
    }

    private void CollectNavigator(Campaign world, string needle)
    {
        var only = _navigatorRegionsOnly.ButtonPressed;
        if (!only) _navigatorMatches.AddRange(NavigatorEntries().Where(entry => NavigatorMatches(entry, needle)));
        if (world == null) return;
        if (!only && needle.Length == 0) return;

        var lettering = HistoricalMapLettering.ForMenu(world);
        if (!only && needle.Length >= 2)
        {
            _navigatorMatches.AddRange(NavigatorCountries(needle));
            _navigatorMatches.AddRange(NavigatorCities(needle, lettering));
        }
        _navigatorRegions.Find(world, lettering, needle);
        _navigatorRegionsFirst = _navigatorRegions.ExactFirst && !HasExactDestination(needle);
    }

    private bool HasExactDestination(string needle) => _navigatorMatches.Any(entry =>
        string.Equals(entry.Tag, needle, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(entry.Name, needle, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Tr(entry.Name), needle, StringComparison.OrdinalIgnoreCase));

    private bool NavigatorMatches(NavigatorEntry entry, string needle)
    {
        if (entry.Screen != null && !NavigationDestinationEnabled(entry.Screen)) return false;
        return needle.Length == 0 || Includes(entry.Name) || Includes(entry.Group) || Includes(entry.Purpose);

        bool Includes(string key) => key.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            Tr(key).Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The map's places, for a search of two letters or more: countries by name or tag, which
    /// frame their capital and select them, and cities, which frame the city. "Where is Kyiv"
    /// had no answer anywhere in the game but a hunt across the map.
    /// </summary>
    private IEnumerable<NavigatorEntry> NavigatorCountries(string needle)
    {
        var countries = 0;
        var search = new CountryNameSearch(needle, _campaign);
        foreach (var nation in _campaign.Nations
                     .Where(n => n.Population > 0 && _campaign.StatesOf(n).Length > 0)
                     .Where(n => search.Matches(n, exactTag: true))
                     .OrderByDescending(n => string.Equals(n.Tag, needle, StringComparison.OrdinalIgnoreCase))
                     .ThenByDescending(n => n.DisplayName.StartsWith(needle, StringComparison.OrdinalIgnoreCase))
                     .ThenBy(n => n.DisplayName, StringComparer.CurrentCulture))
        {
            if (++countries > 12) break;
            var captured = nation;
            yield return new NavigatorEntry("Countries", nation.DisplayName,
                Loc.Format("{0} · capital {1}", nation.Tag, NavigatorCapital(captured)),
                () => FocusNation(captured), Tag: captured.Tag);
        }
    }

    private IEnumerable<NavigatorEntry> NavigatorCities(string needle, HistoricalMapLettering names)
    {
        foreach (var (city, name) in CityCatalog.All
                     .Select((c, i) => (City: c, Alias: names?.Caption(i)))
                     .Where(x => x.City.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                                 x.Alias?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true)
                     .Select(x => (x.City, Name: x.Alias ?? x.City.DisplayName))
                     .OrderByDescending(x => x.Name.StartsWith(needle, StringComparison.OrdinalIgnoreCase))
                     .ThenBy(x => x.Name, StringComparer.CurrentCulture).Take(12))
        {
            var captured = city;
            // Whose it is now: the holder of the ground under it, and the region it stands in.
            var province = Simulation.CityCatalog.ProvinceUnder(_campaign.ProvinceMap, city.Latitude, city.Longitude);
            var holder = province > 0 && province < _campaign.ProvinceController.Length
                ? _campaign.NationByMapIndex(_campaign.ProvinceController[province]) : null;
            var region = province > 0 ? _campaign.StateByMapIndex(_campaign.ProvinceMap.ProvinceToState[province]) : null;
            var country = string.Join(" · ", new[] { NavigatorRegions.Caption(_campaign, region, names), holder?.DisplayName }.Where(t => !string.IsNullOrEmpty(t)));
            yield return new NavigatorEntry("Cities", name, country,
                () => _globe?.FocusOn(captured.Latitude, captured.Longitude, 7f));
        }
    }

    /// <summary>A country's capital as the map letters it: the city's name, in the reader's language.</summary>
    private string NavigatorCapital(Nation nation)
    {
        var capital = CapitalCore.HasSeat(_campaign, nation) ? CountryNames.Capital(nation, _campaign) : CountryNames.Capital(nation);
        return string.IsNullOrWhiteSpace(capital) ? "—" : capital;
    }

    /// <summary>Frame a country's capital and select it, as a click on it would.</summary>
    private void FocusNation(Nation nation)
    {
        if (_campaign is null || _globe is null) return;
        if (nation is null) return;
        if (CapitalCore.HasSeat(_campaign, nation))
            _globe.FocusOn(CapitalCore.EffectiveLatitude(_campaign, nation), CapitalCore.EffectiveLongitude(_campaign, nation), 11f);
        _selectedNation = nation;
        Refresh();
    }

    /// <summary>Home: the player's own capital, framed close enough to read the front.</summary>
    private void FocusOwnCapital()
    {
        if (_campaign?.Player is not { } player || _globe is null) return;
        if (!CapitalCore.HasSeat(_campaign, player)) return;
        _globe.FocusOn(CapitalCore.EffectiveLatitude(_campaign, player), CapitalCore.EffectiveLongitude(_campaign, player), 11f);
    }

    /// <summary>Open the thing the row stands for, and get out of the way.</summary>
    private void Choose(NavigatorEntry entry)
    {
        CloseNavigator();
        try { entry.Open(); }
        catch (Exception exception)
        {
            DiagnosticLogs.Write("errors", $"NAVIGATOR_OPEN_FAILED {entry.Name} {exception.Message}");
        }
    }
}
