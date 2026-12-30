using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>Persistent identity and navigation above the scrollable diplomatic document.</summary>
public partial class DealOrForceGame
{
    private string _diplomacyDossierPage = "Overview";
    private ScrollContainer _diplomacyDossierScroll;
    private Control _diplomacyDossierFlag;
    private VBoxContainer _diplomacyLeaderPortraitSlot;
    private Control _diplomacyLeaderBadge;
    private (Nation Country, string Name, string Portrait, string Colour, int Day, int Graphics) _diplomacyLeaderKey;
    private string _diplomacyTabsLanguage;
    private string _diplomacyStyledPage;

    // The sprite catalogue invalidates cached photos after a graphics/mod reload.
    // Keep the subscription static so it never retains an old game or its nodes.
    private static class DossierGraphics
    {
        internal static int Revision;
        static DossierGraphics() => SpriteCatalog.Changed += () => System.Threading.Interlocked.Increment(ref Revision);
    }
    private Label _diplomacyDossierName, _diplomacyDossierIdentity, _diplomacyDossierFigures;
    private HBoxContainer _diplomacyDossierOpinion;
    private readonly Dictionary<string, Button> _diplomacyDossierTabs = new();
    private readonly Dictionary<string, int> _diplomacyDossierOffsets = new();

    private void BuildDiplomacyDossierChrome(VBoxContainer parent)
    {
        var banner = new PanelContainer { Name = "DiplomacyCountryBanner", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        banner.AddThemeStyleboxOverride("panel", WarInsetStyle(14, CompactDiplomacy ? 6 : 12));
        AtlasSurfaceSkin.Attach(banner, AtlasSurfaceSkin.Level.Raised, "war.card");
        parent.AddChild(banner);
        var rows = new VBoxContainer(); rows.AddThemeConstantOverride("separation", 7); banner.AddChild(rows);
        var identity = new HBoxContainer(); identity.AddThemeConstantOverride("separation", 12); rows.AddChild(identity);
        _diplomacyDossierFlag = FlagBadge("", 44);
        _diplomacyDossierFlag.Name = "DiplomacyDossierFlag";
        identity.AddChild(RankedFlag(_diplomacyDossierFlag, "DiplomacyCountryRank", () => _selectedNation,
            inline: CompactDiplomacy && GetViewport().GetVisibleRect().Size.X >= 940));
        _diplomacyLeaderPortraitSlot = new VBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        identity.AddChild(_diplomacyLeaderPortraitSlot);
        var words = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill }; identity.AddChild(words);
        _diplomacyDossierName = Title("", 23, Ui.Colour("text.bright"));
        _diplomacyDossierName.Name = "DiplomacyDossierName";
        DiplomaticBrief.WrapTitle(_diplomacyDossierName);
        words.AddChild(_diplomacyDossierName);
        _diplomacyDossierIdentity = CardLine("", "text.caption"); words.AddChild(_diplomacyDossierIdentity);
        // The figures stand in the words' column beside the flag, under the name: a line of its own
        // under the whole banner made the banner 170 of a phone's 720 canvas pixels before the page
        // began (5 December 2026). They wrap, so the column is as narrow as it needs to be.
        _diplomacyDossierFigures = CardLine("", "text.body_soft"); words.AddChild(_diplomacyDossierFigures);
        // Opinion keeps a line of the banner's whole width: its bar and words do not wrap, and beside the
        // flag and the portrait they made the page wider than a phone. A fixed 160px aside squeezed long
        // names and government descriptions out of the old banner at 720p, especially in Russian.
        _diplomacyDossierOpinion = new HBoxContainer { Name = "DiplomacyOpinionStrip" };
        _diplomacyDossierOpinion.AddThemeConstantOverride("separation", 8); rows.AddChild(_diplomacyDossierOpinion);
        var tabs = new HBoxContainer { Name = "DiplomacyDossierTabs" }; tabs.AddThemeConstantOverride("separation", 4); parent.AddChild(tabs);
        foreach (var page in DiplomacyDossierPages)
        {
            var captured = page;
            var locKey = DiplomacyDossierPageLocKey(page);
            var button = ActionButton(locKey, () => SelectDiplomacyDossierPage(captured), 0, 34);
            button.Name = "DiplomacyPage" + page; button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            // Shares the dossier's width; a word too long for it is cut rather than widening the window.
            button.ClipText = true; button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            button.SetMeta("atlas_tab_button", true);
            button.AddThemeFontSizeOverride("font_size", Ui.Text(12)); button.ClipText = true;
            StyleButton(button, page == _diplomacyDossierPage);
            button.TooltipText = Tr(locKey);
            tabs.AddChild(button); _diplomacyDossierTabs.Add(page, button);
        }
        _diplomacyStyledPage = _diplomacyDossierPage;
        _diplomacyTabsLanguage = Loc.Language;
    }

    private static readonly string[] DiplomacyDossierPages =
    {
        "Overview", "Government", "Relations", "Influence", "Comparison"
    };

    private static string DiplomacyDossierPageLocKey(string page) =>
        page == "Influence" ? "dip.page.influence" : page;

    private void SelectDiplomacyDossierPage(string page)
    {
        if (!_diplomacyDossierTabs.ContainsKey(page)) return;
        if (CompactDiplomacy && _diplomacyMobilePane != DiplomacyMobilePane.Dossier)
            SelectDiplomacyMobilePane(DiplomacyMobilePane.Dossier);
        if (_diplomacyDossierPage == page) return;
        _diplomacyDossierOffsets[_diplomacyDossierPage] = _diplomacyDossierScroll.ScrollVertical;
        _diplomacyDossierPage = page;
        // The dossier page is part of the detail key. No country row changed.
        RefreshDiplomacyScreen();
        _diplomacyDossierScroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical,
            _diplomacyDossierOffsets.GetValueOrDefault(page));
    }

    private void RefreshDossierPortrait(Nation nation, OfficeReadout office)
    {
        if (_diplomacyLeaderPortraitSlot is null) return;
        _diplomacyLeaderPortraitSlot.Visible = office.Personal;
        if (!office.Personal) return;
        var ruler = office.Holder;
        // HasRealLeaderPortrait can probe the Android filesystem and imported
        // resources. Keep the node across tabs. The fallback seal includes a
        // GDP rank, so update it on the next day even with the same ruler.
        var key = (nation, ruler.Name, ruler.PortraitId, nation.Color, _campaign.ElapsedDays, DossierGraphics.Revision);
        if (_diplomacyLeaderKey != key || !IsInstanceValid(_diplomacyLeaderBadge))
        {
            ClearRuntimeChildren(_diplomacyLeaderPortraitSlot);
            _diplomacyLeaderBadge = BuildDiplomacyLeaderBadge(nation, ruler, 48, 58);
            _diplomacyLeaderPortraitSlot.AddChild(_diplomacyLeaderBadge);
            _diplomacyLeaderKey = key;
        }
        _diplomacyLeaderBadge.TooltipText = Ui.Tip($"{Tr(ruler.Title)}{DealOrForce.Simulation.Loc.Colon}{ruler.DisplayName} ({Simulation.Loc.Format("{0} yrs", ruler.Age)})\n{Tr("Trait")}: {Tr(ruler.TraitName)}");
    }

    private void RefreshDiplomacyDossierChrome(Nation nation, bool canSee)
    {
        SetFlag(_diplomacyDossierFlag, nation.Tag, 44); TintBlankFlag(_diplomacyDossierFlag, nation);
        DiplomaticBrief.Flag(_diplomacyDossierFlag, DiplomaticBrief.For(_campaign, _campaign.Player, nation));
        // Reuse a current ranking from the simulation before asking the UI to
        // calculate the country list synchronously on the first opening.
        if (_campaign.RenderSnapshot is { Version: > 0 } snapshot && snapshot.ElapsedHours == _campaign.ElapsedHours &&
            (!ReferenceEquals(_countryRankingCampaign, _campaign) || _countryRankingSnapshot.Count == 0))
            TryAdoptLockFreeRankingSnapshot(_campaign);
        RefreshCountryRankBadges();
        var ruler = Rulers.HeadOfState(_campaign, nation);
        var office = new OfficeReadout(_campaign, nation, ruler);
        RefreshDossierPortrait(nation, office);
        _diplomacyDossierName.Text = nation.DisplayName;
        _diplomacyDossierIdentity.Text = Loc.Format("{0} · {1} · {2} · {3}: {4}", nation.Tag,
            Tr(PoliticsCore.GovernmentOf(nation).Name), Tr(PoliticsCore.IdeologyOf(nation).Name),
            office.Title, office.Name);
        _diplomacyDossierFigures.Text = canSee
            ? Loc.Format("{0} people · GDP {1} · stability {2}", Fmt.People(nation.Population), Fmt.Money(nation.Gdp), Fmt.Percent(nation.Stability))
            : Tr("What they have is not known to us.");
        if (_diplomacyStyledPage != _diplomacyDossierPage)
        {
            StyleButton(_diplomacyDossierTabs[_diplomacyStyledPage], false);
            StyleButton(_diplomacyDossierTabs[_diplomacyDossierPage], true);
            _diplomacyStyledPage = _diplomacyDossierPage;
        }
        if (_diplomacyTabsLanguage == Loc.Language) return;
        _diplomacyTabsLanguage = Loc.Language;
        foreach (var (page, button) in _diplomacyDossierTabs)
        {
            var label = Tr(DiplomacyDossierPageLocKey(page));
            button.Text = label; button.TooltipText = label;
        }
    }
}
