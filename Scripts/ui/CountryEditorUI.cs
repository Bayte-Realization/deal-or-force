using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    /// <summary>
    /// One screen for a whole country: what it is called in every language the game has, its
    /// colour, capital, politics, leaders, peoples, money, flag and land - saved as the ordinary
    /// data files a mod ships (see <see cref="CountryEditorDocument"/>), into the Editor
    /// workspace mod and never into the base game.
    ///
    /// Opened on the country being looked at; the tag field at the top switches to another, and
    /// a tag the world has never seen starts a fresh document for a country a mod will add.
    /// </summary>
    private void OpenCountryEditor(string tag, Action back = null, CountryPage page = CountryPage.Identity, bool focus = true)
    {
        if (_networkConnected || _isLoading || _campaign is null) return;
        tag = (tag ?? _campaign.Player?.Tag ?? "").Trim().ToUpperInvariant();
        var rows = AuthorWindow("Country editor", back, back is null ? "Close" : "Back",
            () => OpenCountryEditor(tag, back, page, false), countryDock: true);
        var nation = _campaign.NationByTag(tag);
        var (hint, status) = BeginCountryMap(nation, focus);
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var height = touch ? 44 : 36;
        var tool = CountryTool.Country;
        var badge = new HBoxContainer { Name = "CountryMapTitle" };
        badge.AddThemeConstantOverride("separation", 10);
        rows.AddChild(badge);
        if (nation is not null) badge.AddChild(FlagBadge(nation.Tag, 36));
        var countryName = Title(nation?.DisplayName ?? tag, 21, Ui.Colour("text.body"));
        countryName.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        countryName.AutowrapMode = TextServer.AutowrapMode.Off;
        countryName.ClipText = true;
        countryName.TooltipText = countryName.Text;
        badge.AddChild(countryName);
        var center = ActionButton("Capital", () => CenterCountry(nation), 108, height);
        center.Disabled = nation is null || !CapitalCore.HasSeat(_campaign, nation);
        center.Name = "CountryCenter";
        badge.AddChild(center);

        var saved = CountryEditorDocument.Read(AuthorRoot, tag);
        var document = nation is not null ? CountryEditorDocument.FromNation(nation, Loc.Languages) : new CountryEditorDocument { Tag = tag, Colour = "#888888" };
        if (nation is not null)
        {
            var statePerson = Rulers.HeadOfState(_campaign, nation);
            var govPerson = Rulers.HeadOfGovernment(_campaign, nation);
            if (document.HeadOfState.Length == 0) document.HeadOfState = statePerson.Name;
            if (Rulers.HasDualExecutive(nation) && document.HeadOfGovernment.Length == 0) document.HeadOfGovernment = govPerson.Name;
            document.HeadOfStatePortrait = statePerson.PortraitId;
            document.HeadOfGovernmentPortrait = govPerson.PortraitId;
        }
        // What this editor saved before wins over the running world, which may not have the mod
        // enabled yet: reopening the editor shows the author's own last word.
        if (saved is not null) Overlay(document, saved);
        foreach (var language in Loc.Languages)
            if (!document.Names.ContainsKey(language)) document.Names[language] = (nation?.Name ?? tag, "");

        var tabs = new HBoxContainer { Name = "CountryTabs" };
        rows.AddChild(tabs);
        Button pickCapital = null, pickReceiver = null;
        var sections = new Dictionary<CountryPage, (Button Tab, ScrollContainer Scroll)>();
        VBoxContainer Section(CountryPage id, string caption)
        {
            var tab = ActionButton(caption, () => SwitchPage(id), 60, height);
            tab.Name = "CountryTab" + id;
            tab.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            tab.ClipText = true;
            tab.TooltipText = tab.Text;
            tabs.AddChild(tab);
            var scroll = new ScrollContainer
            {
                Name = "CountryPage" + id, SizeFlagsVertical = SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                FollowFocus = true, ScrollDeadzone = touch ? 9 : 0
            };
            rows.AddChild(scroll);
            var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            column.AddThemeConstantOverride("separation", 7);
            scroll.AddChild(column);
            sections.Add(id, (tab, scroll));
            return column;
        }
        var left = Section(CountryPage.Identity, "Identity");
        var right = Section(CountryPage.Politics, "Politics");
        var regions = Section(CountryPage.Regions, "Regions");

        HBoxContainer Row(VBoxContainer column, string caption)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 8);
            var label = Title(caption, 13, Ui.Colour("text.muted"));
            label.CustomMinimumSize = new Vector2(142, 0);
            label.SetMeta("readability_label_width_pixels", 142f);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            row.AddChild(label);
            column.AddChild(row);
            return row;
        }
        LineEdit Field(VBoxContainer column, string caption, string value, float width = 0)
        {
            var edit = new LineEdit { Text = value ?? "", SizeFlagsHorizontal = width > 0 ? SizeFlags.ShrinkBegin : SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(width, height) };
            Ui.FocusInputIfDesktop(edit);
            Row(column, caption).AddChild(edit);
            edit.TextChanged += _ => _authorDirty = true;
            return edit;
        }

        // ---- Identity ----
        var tagRow = Row(left, "Tag");
        var tagEdit = new LineEdit { Name = "CountryTag", Text = tag, MaxLength = 8,
            CustomMinimumSize = new Vector2(88, height), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        tagEdit.TextChanged += _ => _authorDirty = true;
        tagRow.AddChild(tagEdit);
        tagRow.AddChild(ActionButton("Open", () => ConfirmAuthorExit(() => OpenCountryEditor(tagEdit.Text, back)), 90, height));
        if (nation is null)
            left.AddChild(Title("This is a new country. Saving adds it to your mod: it appears in every new campaign with the regions you give it below.", 12, Ui.Colour("text.caption")));

        var names = new Dictionary<string, (LineEdit Name, LineEdit Adjective)>();
        var languages = new OptionButton { Name = "CountryNameLanguage", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, height), FitToLongestItem = false };
        Row(left, "Language").AddChild(languages);
        var translations = new List<VBoxContainer>();
        foreach (var language in document.Names.Keys.OrderBy(l => l == Loc.Language ? "" : l, StringComparer.Ordinal))
        {
            var (name, adjective) = document.Names[language];
            languages.AddItem(Loc.DisplayName(language));
            var pair = new VBoxContainer { Visible = translations.Count == 0 };
            left.AddChild(pair);
            translations.Add(pair);
            names[language] = (Field(pair, "Name", name), Field(pair, "Adjective", adjective));
        }
        languages.ItemSelected += index =>
        {
            for (var i = 0; i < translations.Count; i++) translations[i].Visible = i == index;
        };

        var colourRow = Row(left, "Map colour");
        var colourPicker = new ColorPickerButton { CustomMinimumSize = new Vector2(64, height), EditAlpha = false, Color = Color.FromHtml(FlagDesign.Normalise(document.Colour) ?? "#888888") };
        var colourHex = new LineEdit { Text = FlagDesign.Normalise(document.Colour) ?? "#888888", MaxLength = 7, CustomMinimumSize = new Vector2(110, height) };
        colourRow.AddChild(colourPicker);
        colourRow.AddChild(colourHex);
        colourPicker.ColorChanged += c => { colourHex.Text = "#" + c.ToHtml(false).ToLowerInvariant(); _authorDirty = true; };
        colourHex.TextChanged += text => { if (FlagDesign.Normalise(text) is { } hex) colourPicker.Color = Color.FromHtml(hex); _authorDirty = true; };

        var capital = Field(left, "Capital", document.CapitalName);
        var latitude = Field(left, "Capital latitude", document.CapitalLatitude?.ToString(CultureInfo.InvariantCulture) ?? "", 140);
        latitude.PlaceholderText = Tr("unchanged");
        var longitude = Field(left, "Capital longitude", document.CapitalLongitude?.ToString(CultureInfo.InvariantCulture) ?? "", 140);
        longitude.PlaceholderText = Tr("unchanged");
        pickCapital = ActionButton(Loc.Get("editor.map.capital"), () => SetTool(
            tool == CountryTool.Capital ? CountryTool.Country : CountryTool.Capital), 0, height);
        pickCapital.Name = "CountryPickCapital";
        left.AddChild(pickCapital);

        // ---- Politics ----
        OptionButton Choice(string caption, IEnumerable<(string Id, string Name)> options, string current)
        {
            var box = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill, FitToLongestItem = false, CustomMinimumSize = new Vector2(0, height) };
            box.AddItem(Tr("(unchanged)"));
            box.SetItemMetadata(0, "");
            foreach (var (id, name) in options)
            {
                box.AddItem(Tr(name.Length > 0 ? name : id));
                box.SetItemMetadata(box.ItemCount - 1, id);
                if (id == current) box.Selected = box.ItemCount - 1;
            }
            box.ItemSelected += _ => _authorDirty = true;
            Row(right, caption).AddChild(box);
            return box;
        }
        var government = Choice("Government", GovernmentCatalog.All.Select(g => (g.Id, g.Name)), document.Government);
        var ideology = Choice("Ideology", IdeologyCatalog.All.Select(i => (i.Id, i.Name)), document.Ideology);
        var headOfState = Field(right, "Head of state", document.HeadOfState);
        var headOfGovernment = Field(right, "Head of government", document.HeadOfGovernment);
        OptionButton PortraitChoice(string caption, string current, LineEdit personName, bool isState)
        {
            var ids = SpriteCatalog.Names.Where(id =>
                SpriteCatalog.TextureOf(id).Replace('\\', '/').Contains("/leaders/", StringComparison.OrdinalIgnoreCase) ||
                id.Contains("portrait", StringComparison.OrdinalIgnoreCase)).Append(current)
                .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            var chooser = Choice(caption, ids.Select(id => (id, id)), current);
            chooser.Name = isState ? "CountryStatePortrait" : "CountryGovernmentPortrait";
            chooser.SetItemText(0, Tr("Automatic")); chooser.FitToLongestItem = false;
            chooser.TooltipText = Ui.Tip(Tr("Choose a portrait from enabled mods. Put PNG/JPEG/WebP images in gfx/leaders; their file names become choices after reloading the mod."));
            var preview = new TextureRect { Name = chooser.Name + "Preview", CustomMinimumSize = new Vector2(40, 48),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered };
            Row(right, "Portrait preview").AddChild(preview);
            void RefreshPreview()
            {
                var person = nation is null ? new LeaderProfile(personName.Text, "", 45, 1979, "", "", 0, isState)
                    : isState ? Rulers.HeadOfState(_campaign, nation) : Rulers.HeadOfGovernment(_campaign, nation);
                preview.Texture = LeaderPortraitTexture(person with { Name = personName.Text, PortraitId = chooser.GetSelectedMetadata().AsString() }, nation?.Color ?? "#888888");
            }
            chooser.ItemSelected += _ => RefreshPreview(); personName.TextChanged += _ => RefreshPreview();
            RefreshPreview(); return chooser;
        }
        var statePortrait = PortraitChoice("Head of state portrait", document.HeadOfStatePortrait, headOfState, true);
        var governmentPortrait = PortraitChoice("Head of government portrait", document.HeadOfGovernmentPortrait, headOfGovernment, false);
        var cultures = Field(right, "Primary cultures", string.Join(", ", document.PrimaryCultures));
        cultures.TooltipText = Ui.Tip(Tr("Culture ids from common/cultures, separated by commas."));
        var treasury = Field(right, "Starting treasury (billions)", document.Treasury?.ToString("0.###", CultureInfo.InvariantCulture) ?? "", 160);
        treasury.AddThemeFontOverride("font", PresentationFonts.Tabular());
        var prestige = Field(right, Loc.Get("country_editor.starting_prestige"), document.Prestige?.ToString("0.#", CultureInfo.InvariantCulture) ?? "", 160);
        prestige.Name = "CountryStartingPrestige";
        prestige.PlaceholderText = Tr("unchanged");
        prestige.TooltipText = Ui.Tip(Loc.Get("country_editor.starting_prestige_tip"));
        prestige.AddThemeFontOverride("font", PresentationFonts.Tabular());
        var stability = Field(right, Loc.Get("country_editor.starting_stability"), document.Stability?.ToString("0.###", CultureInfo.InvariantCulture) ?? "", 160);
        stability.Name = "CountryStartingStability";
        stability.PlaceholderText = Tr("unchanged");
        stability.TooltipText = Ui.Tip(Loc.Get("country_editor.starting_stability_tip"));
        stability.AddThemeFontOverride("font", PresentationFonts.Tabular());
        var warSupport = Field(right, Loc.Get("country_editor.starting_war_support"), document.WarSupport?.ToString("0.###", CultureInfo.InvariantCulture) ?? "", 160);
        warSupport.Name = "CountryStartingWarSupport";
        warSupport.PlaceholderText = Tr("unchanged");
        warSupport.TooltipText = Ui.Tip(Loc.Get("country_editor.starting_war_support_tip"));
        warSupport.AddThemeFontOverride("font", PresentationFonts.Tabular());

        var flagRow = Row(left, "Flag");
        var editFlag = ActionButton("Edit flag…", () => OpenFlagEditorWindow(tagEdit.Text), 166, height);
        editFlag.Name = "CountryEditFlag";
        flagRow.AddChild(editFlag);

        // ---- Regions ----
        var states = _campaign.States.OrderBy(s => s.Name, StringComparer.CurrentCulture).ToList();
        var owned = nation is null ? new HashSet<int>() : states.Where(s => s.NationMapIndex == nation.MapIndex).Select(s => s.MapIndex).ToHashSet();
        var map = _campaign.ProvinceMap;
        var chosen = new HashSet<int>(owned);
        var previousTransfers = new Dictionary<int, string>();
        if (saved is not null && map is not null)
            foreach (var (province, owner) in saved.Ownership)
            {
                if (province <= 0 || province > map.ProvinceCount) continue;
                var state = map.ProvinceToState[province];
                if (owner == tag) chosen.Add(state);
                else { chosen.Remove(state); previousTransfers[state] = owner; }
            }
        var releaseTo = Field(regions, "Untick hands regions to", "", 114);
        releaseTo.Name = "CountryRecipient";
        releaseTo.PlaceholderText = "TAG";
        pickReceiver = ActionButton(Loc.Get("editor.map.recipient"), () => SetTool(
            tool == CountryTool.Recipient ? CountryTool.Region : CountryTool.Recipient), 0, height);
        pickReceiver.Name = "CountryPickRecipient";
        regions.AddChild(pickReceiver);
        var addRegion = new OptionButton { Name = "CountryAddRegion", FitToLongestItem = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, height) };
        addRegion.AddItem(Tr("Add a region…"));
        addRegion.SetItemMetadata(0, -1);
        // Opening a country no longer builds a popup containing the entire world.
        addRegion.GetPopup().AboutToPopup += () =>
        {
            if (addRegion.ItemCount > 1) return;
            foreach (var state in states)
            {
                if (owned.Contains(state.MapIndex)) continue;
                var holder = _campaign.NationByMapIndex(state.NationMapIndex);
                addRegion.AddItem(state.Name + (holder is null ? "" : " — " + holder.DisplayName));
                addRegion.SetItemMetadata(addRegion.ItemCount - 1, state.MapIndex);
            }
        };
        var regionCount = Title("", 13, Ui.Colour("text.accent"));
        regionCount.Name = "CountryRegionCount";
        var regionList = new VBoxContainer { Name = "CountryRegionList" };
        addRegion.ItemSelected += index =>
        {
            var state = addRegion.GetItemMetadata((int)index).AsInt32();
            addRegion.Selected = 0;
            if (state > 0) ChangeRegion(state, true);
        };
        regions.AddChild(addRegion);
        regions.AddChild(regionCount);
        regions.AddChild(regionList);
        regions.AddChild(Title("Ticked regions belong to this country on the bookmark. Untick one to hand it to the country named below; add others by name.", 12, Ui.Colour("text.caption")));

        string Recipient(int state) => releaseTo.Text.Trim().Length > 0
            ? releaseTo.Text.Trim().ToUpperInvariant() : previousTransfers.GetValueOrDefault(state, "");

        void Preview()
        {
            regionCount.Text = Tr("Regions") + "  ·  " + chosen.Count;
            if (map is null || chosen.SetEquals(owned)) { _globe.ClearPeacePreview(); return; }
            var changes = new Dictionary<int, int>();
            foreach (var state in chosen)
                if (!owned.Contains(state) && nation is not null) changes[state] = nation.MapIndex;
            foreach (var state in owned)
                if (!chosen.Contains(state) && _campaign.NationByTag(Recipient(state)) is { } receiver)
                    changes[state] = receiver.MapIndex;
            var preview = new Dictionary<int, int>();
            for (var p = 1; p <= map.ProvinceCount; p++)
                if (changes.TryGetValue(map.ProvinceToState[p], out var owner)) preview[p] = owner;
            _globe.SetPeacePreview(preview);
        }
        void ShowRegions()
        {
            foreach (var child in regionList.GetChildren()) { regionList.RemoveChild(child); child.QueueFree(); }
            foreach (var state in states)
            {
                var index = state.MapIndex;
                if (!owned.Contains(index) && !chosen.Contains(index)) continue;
                var box = new CheckBox { Text = state.Name + (owned.Contains(index) ? "" : "  (+)"),
                    ButtonPressed = chosen.Contains(index), CustomMinimumSize = new Vector2(0, height), ClipText = true };
                box.Toggled += on => ChangeRegion(index, on);
                regionList.AddChild(box);
            }
        }
        void ChangeRegion(int index, bool add)
        {
            if (!(add ? chosen.Add(index) : chosen.Remove(index))) return;
            _authorDirty = true;
            ShowRegions();
            Preview();
            var state = states.First(s => s.MapIndex == index);
            status.Text = (add ? "+ " : "− ") + state.Name;
            if (!add && owned.Contains(index))
                status.Text += _campaign.NationByTag(Recipient(index)) is { } target
                    ? " → " + target.DisplayName : "\n" + Tr("Name the country that receives the unticked regions.");
            status.Show();
        }
        releaseTo.TextChanged += _ => Preview();

        void SetTool(CountryTool next)
        {
            tool = next;
            hint.Text = Loc.Get(next switch
            {
                CountryTool.Region => "editor.map.toggle",
                CountryTool.Recipient => "editor.map.receive_hint",
                CountryTool.Capital => "editor.map.capital_hint",
                _ => "editor.map.country"
            });
            StyleButton(pickCapital, next == CountryTool.Capital);
            StyleButton(pickReceiver, next == CountryTool.Recipient);
        }
        void SwitchPage(CountryPage next)
        {
            page = next;
            foreach (var (id, section) in sections)
            {
                section.Scroll.Visible = id == next;
                StyleButton(section.Tab, id == next);
            }
            SetTool(next == CountryPage.Regions ? CountryTool.Region : CountryTool.Country);
        }
        _cancelCountryPick = () =>
        {
            if (tool is not (CountryTool.Capital or CountryTool.Recipient)) return false;
            SwitchPage(page);
            return true;
        };
        _countryMapPick = pick =>
        {
            if (pick.Nation is null) return;
            switch (tool)
            {
                case CountryTool.Country:
                    if (pick.Nation.Tag != tag)
                        ConfirmAuthorExit(() => OpenCountryEditor(pick.Nation.Tag, back, page, false));
                    break;
                case CountryTool.Region:
                    if (pick.State is { } region) ChangeRegion(region.MapIndex, !chosen.Contains(region.MapIndex));
                    break;
                case CountryTool.Recipient:
                    if (pick.Nation.Tag == tag) return;
                    releaseTo.Text = pick.Nation.Tag;
                    _authorDirty = true;
                    Preview();
                    status.Text = Tr("Untick hands regions to") + " · " + pick.Nation.DisplayName;
                    status.Show();
                    SwitchPage(page);
                    break;
                case CountryTool.Capital:
                    latitude.Text = pick.Latitude.ToString("0.#####", CultureInfo.InvariantCulture);
                    longitude.Text = pick.Longitude.ToString("0.#####", CultureInfo.InvariantCulture);
                    _authorDirty = true;
                    status.Text = Tr("Capital") + " · " + latitude.Text + ", " + longitude.Text;
                    status.Show();
                    SwitchPage(page);
                    break;
            }
        };
        SwitchPage(page);
        ShowRegions();
        Preview();
        var actions = new HBoxContainer { Name = "CountryActions" };
        rows.AddChild(actions);
        var save = ActionButton("Save country to my mod", () =>
        {
            status.Show();
            try
            {
                var edited = new CountryEditorDocument { Tag = tagEdit.Text.Trim().ToUpperInvariant() };
                foreach (var (language, (name, adjective)) in names) edited.Names[language] = (name.Text, adjective.Text);
                edited.Colour = colourHex.Text.Trim();
                edited.CapitalName = capital.Text.Trim();
                edited.CapitalLatitude = Optional(latitude.Text, "Capital latitude");
                edited.CapitalLongitude = Optional(longitude.Text, "Capital longitude");
                edited.Government = government.GetSelectedMetadata().AsString();
                edited.Ideology = ideology.GetSelectedMetadata().AsString();
                edited.HeadOfState = headOfState.Text;
                edited.HeadOfGovernment = headOfGovernment.Text;
                edited.HasPortraitSettings = true;
                edited.HeadOfStatePortrait = statePortrait.GetSelectedMetadata().AsString();
                edited.HeadOfGovernmentPortrait = governmentPortrait.GetSelectedMetadata().AsString();
                edited.PrimaryCultures = cultures.Text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim()).ToList();
                edited.Treasury = Optional(treasury.Text, "Starting treasury");
                edited.Prestige = Optional(prestige.Text, Loc.Get("country_editor.starting_prestige"));
                edited.Stability = Optional(stability.Text, Loc.Get("country_editor.starting_stability"));
                edited.WarSupport = Optional(warSupport.Text, Loc.Get("country_editor.starting_war_support"));
                var transfers = new Dictionary<int, string>();
                foreach (var state in owned)
                {
                    if (chosen.Contains(state)) continue;
                    var recipient = Recipient(state);
                    if (recipient == edited.Tag || _campaign.NationByTag(recipient) is null)
                        throw new InvalidDataException(Tr("Name the country that receives the unticked regions."));
                    transfers[state] = recipient;
                }
                if (map is not null)
                    for (var province = 1; province <= map.ProvinceCount; province++)
                    {
                        var state = map.ProvinceToState[province];
                        if (chosen.Contains(state) && !owned.Contains(state)) edited.Ownership.Add((province, edited.Tag));
                        else if (transfers.TryGetValue(state, out var owner)) edited.Ownership.Add((province, owner));
                    }
                // Province numbers are this map's; region ids are every map's. A new country carries its regions
                // by id, so it stands on all three formats, and the province table is written for this map.
                edited.MapId = string.IsNullOrWhiteSpace(_campaign.MapId) ? Simulation.MapCatalog.ActiveMapId : _campaign.MapId;
                edited.Regions = nation is null
                    ? _campaign.States.Where(s => chosen.Contains(s.MapIndex)).Select(s => s.Id).Where(id => id.Length > 0).ToList()
                    : new List<string>();
                var written = edited.Write(AuthorRoot);
                ContentWorkbench.EnsureMod(AuthorRoot);
                _authorDirty = false;
                status.Text = Simulation.Loc.Format("Saved {0} files to your mod. Enable it and start a new campaign to use the changes.", written.Count);
                // Drawn on one map format, carried to the others (ProvinceCrosswalk): say so, it is not obvious.
                var tables = written.Count(path => path.Replace('\\', '/').Contains("/history/provinces/", StringComparison.Ordinal));
                if (tables > 1) status.Text += " " + Simulation.Loc.Format("Its provinces are written for all {0} map formats.", tables);
                status.TooltipText = Ui.Tip(string.Join("\n", written));
            }
            catch (Exception e) { status.Text = e.Message; }
        }, 184, 44, true);
        save.Name = "CountrySave";
        save.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        save.SizeFlagsStretchRatio = 1.33f;
        save.ClipText = true;
        save.TooltipText = save.Text;
        actions.AddChild(save);
        var folder = ActionButton("Open mod folder", () => { ContentWorkbench.EnsureMod(AuthorRoot); OS.ShellOpen(AuthorRoot); }, 130, 44);
        folder.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        folder.ClipText = true;
        folder.TooltipText = folder.Text;
        actions.AddChild(folder);
        _authorDirty = false;

        static float? Optional(string text, string what)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value)) return value;
            throw new InvalidDataException(Tr(what) + ": " + Tr("not a number."));
        }
    }

    /// <summary>The values a saved document states, laid over the live country's.</summary>
    private static void Overlay(CountryEditorDocument into, CountryEditorDocument saved)
    {
        if (saved.Colour.Length > 0) into.Colour = saved.Colour;
        if (saved.CapitalName.Length > 0) into.CapitalName = saved.CapitalName;
        into.CapitalLatitude = saved.CapitalLatitude ?? into.CapitalLatitude;
        into.CapitalLongitude = saved.CapitalLongitude ?? into.CapitalLongitude;
        if (saved.Government.Length > 0) into.Government = saved.Government;
        if (saved.Ideology.Length > 0) into.Ideology = saved.Ideology;
        if (saved.HeadOfState.Length > 0) into.HeadOfState = saved.HeadOfState;
        if (saved.HeadOfGovernment.Length > 0) into.HeadOfGovernment = saved.HeadOfGovernment;
        if (saved.HasPortraitSettings)
        {
            into.HasPortraitSettings = true;
            into.HeadOfStatePortrait = saved.HeadOfStatePortrait;
            into.HeadOfGovernmentPortrait = saved.HeadOfGovernmentPortrait;
        }
        if (saved.PrimaryCultures.Count > 0) into.PrimaryCultures = saved.PrimaryCultures;
        into.Treasury = saved.Treasury ?? into.Treasury;
        into.Prestige = saved.Prestige ?? into.Prestige;
        into.Stability = saved.Stability ?? into.Stability;
        into.WarSupport = saved.WarSupport ?? into.WarSupport;
        foreach (var (language, value) in saved.Names) into.Names[language] = value;
    }
}
