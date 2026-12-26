using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private void OpenOneReform()
    {
        try { _ = new ReformPanel(this, OneReformDraft.Starter()); }
        catch (OneReformProblem problem) { _studioStatusLabel.Text = problem.Message; }
    }

    private sealed partial class ReformPanel
    {
        private readonly DealOrForceGame _game;
        private readonly OneReformDraft _starter;
        private readonly bool _touch = Platform.PlatformProfile.Current.IsTouchPrimary;
        private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
        private readonly VBoxContainer _rows;
        private int Height => _touch ? 46 : 36;
        private LineEdit _id, _search, _english, _russian;
        private OptionButton _country, _grant, _ai;
        private Label _title, _fund, _status;
        private Button _check, _create, _open;

        private static string Text(string key) => Loc.Get("studio.reform." + key);
        private static string Sample(string key) => Text("sample." + key);

        internal ReformPanel(DealOrForceGame game, OneReformDraft starter)
        {
            _game = game;
            _starter = starter;
            var back = game._studioDoc?.Category ?? ModStudioCategory.Event;
            _rows = game.AuthorWindow(Text("title"), () => game.OpenModContentStudio(back), "Back", packageBar: false);
            _rows.AddThemeConstantOverride("separation", 6);
            _rows.AddChild(Title(Text("headline"), 16, Ui.Colour("text.body_soft")));
            var scroll = new ScrollContainer
            {
                Name = "ReformBody", SizeFlagsVertical = SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            _rows.AddChild(scroll);
            var pair = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            pair.AddThemeConstantOverride("separation", 18);
            scroll.AddChild(pair);
            Settings(Column(pair));
            pair.AddChild(new VSeparator());
            Preview(Column(pair));
            Footer();
            BindInputs();
            Refresh();
        }

        private static VBoxContainer Column(Container parent)
        {
            var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            column.AddThemeConstantOverride("separation", 6);
            parent.AddChild(column);
            return column;
        }

        private LineEdit Input(Container parent, string name, string value, int limit)
        {
            var field = new LineEdit
            {
                Name = "Reform" + name, MaxLength = limit, Text = value,
                SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, Height)
            };
            parent.AddChild(field);
            return field;
        }

        private OptionButton Menu(Container parent, string name)
        {
            var menu = new OptionButton
            {
                Name = "Reform" + name, ClipText = true, FitToLongestItem = false,
                SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, Height)
            };
            menu.GetPopup().AddThemeFontSizeOverride("font_size", _touch ? 18 : 15);
            parent.AddChild(menu);
            return menu;
        }

        private static void Caption(Container parent, string key) =>
            parent.AddChild(Title(Text(key), 15, Ui.Colour("text.caption")));

        private void Settings(Container column)
        {
            Caption(column, "id");
            _id = Input(column, "Id", _starter.Id, 64);
            Caption(column, "country");
            var row = new HBoxContainer();
            column.AddChild(row);
            _search = Input(row, "Search", "", 48);
            _search.PlaceholderText = Loc.Get("scenario.sheet.filter");
            _search.ClearButtonEnabled = true;
            _country = Menu(row, "Country");
            _country.SizeFlagsStretchRatio = 1.7f;
            FillCountries();
            Caption(column, "en");
            _english = Input(column, "English", _starter.English, 90);
            Caption(column, "ru");
            _russian = Input(column, "Russian", _starter.Russian, 90);
            Caption(column, "grant");
            _grant = Menu(column, "Grant");
            for (var amount = 1; amount <= 3; amount++) _grant.AddItem(amount + "%");
            _grant.Select(_starter.Grant - 1);
        }

        private void Preview(Container column)
        {
            _title = Title("", 21, Ui.Colour("text.accent"));
            _title.Name = "ReformTitle";
            column.AddChild(_title);
            column.AddChild(Title(Sample("description"), 16, Ui.Colour("text.body_soft")));
            column.AddChild(new HSeparator());
            column.AddChild(Title(Sample("fund"), 17, Ui.Colour("text.accent")));
            _fund = Title("", 15, Ui.Colour("text.body_soft"));
            _fund.Name = "ReformFull";
            column.AddChild(_fund);
            column.AddChild(Title(Sample("pilot"), 17, Ui.Colour("text.accent")));
            column.AddChild(Title(Sample("pilot_result"), 15, Ui.Colour("text.body_soft")));
            column.AddChild(new HSeparator());
            Caption(column, "ai");
            _ai = Menu(column, "Ai");
            _ai.AddItem(Sample("fund"));
            _ai.AddItem(Sample("pilot"));
            _ai.Select(_starter.AiOption);
        }

        private void Footer()
        {
            var help = new ScrollContainer
            {
                Name = "ReformReport", CustomMinimumSize = new Vector2(0, _touch ? 76 : 68),
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            _rows.AddChild(help);
            _status = Title("", 15, Ui.Colour("text.caption"));
            _status.Name = "ReformStatus";
            _status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            help.AddChild(_status);
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 10);
            _rows.AddChild(row);
            _check = Button(row, "Check", "check", () => Run(false));
            _create = Button(row, "Create", "save", () => Run(true), true);
            _open = Button(row, "Open", "open", OpenSaved, true);
            _open.Visible = false;
        }

        private Button Button(Container row, string name, string key, Action action, bool primary = false)
        {
            var button = _game.ActionButton(Text(key), action, 0, Height, primary);
            button.Name = "Reform" + name;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.ClipText = true;
            row.AddChild(button);
            return button;
        }
    }
}
