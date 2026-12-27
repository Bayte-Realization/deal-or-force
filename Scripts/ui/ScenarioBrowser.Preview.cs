using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    internal sealed partial class ScenarioBrowser
    {
        private TextureRect _picture;
        private Label _name, _facts, _description;
        private ScrollContainer _text;
        private (VBoxContainer Box, Label Date, Label Era) _calendar;
        private readonly Dictionary<ScenarioEntry, (string Date, string Era)> _dates = new();
        private int _selection;

        private bool Live => IsInstanceValid(rows) && rows.IsVisibleInTree() && !rows.IsQueuedForDeletion();

        private void CreatePreview(VBoxContainer details)
        {
            var hero = new Control { SizeFlagsVertical = SizeFlags.Fill, CustomMinimumSize = new Vector2(0, compact ? 130 : 215), ClipContents = true };
            details.AddChild(hero);
            _picture = new TextureRect
            {
                Name = "ScenarioPlate",
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                MouseFilter = MouseFilterEnum.Ignore
            };
            _picture.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            hero.AddChild(_picture);
            var shade = new TextureRect
            {
                Texture = new GradientTexture2D
                {
                    Gradient = new Gradient { Offsets = new[] { 0f, 0.52f, 1f }, Colors = new[] { new Color(0, 0, 0, 0), new Color(0, 0, 0, 0.12f), new Color(0, 0, 0, 0.91f) } },
                    FillFrom = new Vector2(0, 0), FillTo = new Vector2(0, 1), Width = 8, Height = 128
                },
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                MouseFilter = MouseFilterEnum.Ignore
            };
            shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            hero.AddChild(shade);
            _calendar = Calendar(hero, true);
            Captions(hero, details);
        }

        private void Captions(Control hero, VBoxContainer details)
        {
            var foot = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
            foot.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 16);
            foot.AddThemeConstantOverride("separation", 2);
            hero.AddChild(foot);
            hero.Name = "ScenarioHero";
            _name = Title("", compact ? 23 : 30, Ui.Colour("text.bright"));
            _name.Name = "ScenarioName";
            _name.AutowrapMode = TextServer.AutowrapMode.Off;
            _name.CustomMinimumSize = new Vector2(0, compact ? 34 : 46);
            _name.ClipText = true;
            _name.AddThemeConstantOverride("outline_size", 3);
            foot.AddChild(_name);
            _facts = Title("", 14, Ui.Colour("text.accent"));
            _facts.AutowrapMode = TextServer.AutowrapMode.Off;
            _facts.ClipText = true;
            foot.AddChild(_facts);

            _text = new ScrollContainer { Name = "ScenarioDescriptionScroll",
                SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
            details.AddChild(_text);
            _description = Title("", 15, Ui.Colour("text.body"));
            _description.Name = "ScenarioDescription";
            MenuChromeTheme.StyleExistingLabel(_description, compact ? 14 : 16, MenuChromeTheme.PaperDim);
            _description.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _description.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _text.AddChild(_description);
        }

        // A dated scenario with no illustration should never inherit a modern skyline or borders.
        // Use the manifest only. An illustration supplied by a mod still takes precedence.
        private (VBoxContainer Box, Label Date, Label Era) Calendar(Control parent, bool large)
        {
            var box = new VBoxContainer { Name = "ScenarioCalendar", MouseFilter = MouseFilterEnum.Ignore,
                Alignment = BoxContainer.AlignmentMode.Center };
            parent.AddChild(box);
            box.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            box.OffsetLeft = 8;
            box.OffsetRight = -8;
            if (large) box.OffsetBottom = compact ? -56 : -80;
            box.AddThemeConstantOverride("separation", compact ? 1 : 4);
            var date = Title("", large ? (compact ? 21 : 30) : (compact ? 16 : 21), MenuChromeTheme.Paper);
            var era = Title("", compact ? 13 : 15, MenuChromeTheme.BrassHi);
            date.Name = "ScenarioDate";
            era.Name = "ScenarioEra";
            foreach (var label in new[] { date, era })
            {
                label.AutowrapMode = TextServer.AutowrapMode.Off;
                label.ClipText = true;
                label.HorizontalAlignment = HorizontalAlignment.Center;
                label.MouseFilter = MouseFilterEnum.Ignore;
            }
            box.AddChild(date);
            box.AddChild(MenuChromeTheme.CreateEngravedRule("DateRule", 0));
            box.AddChild(era);
            return (box, date, era);
        }

        private void ShowDate(ScenarioEntry entry)
        {
            _calendar.Box.Hide();
            if (entry is null || !_dates.TryGetValue(entry, out var stamp)) return;
            _calendar.Date.Text = stamp.Date;
            _calendar.Era.Text = stamp.Era;
            _calendar.Box.Show();
        }

        private async void ShowPlate(ScenarioEntry entry)
        {
            var ticket = ++_selection;
            _picture.Texture = entry is null ? null : _items[entry].Image.Texture;
            if (entry is null || _picture.Texture is null || !HasLocalPlate(entry)) return;
            await rows.ToSignal(rows.GetTree(), SceneTree.SignalName.ProcessFrame);
            if (ticket != _selection || !Live) return;
            var path = ScenarioPlatePath(entry, "preview.jpg");
            if (File.Exists(path) && LoadingScreen.Picture(path) is { } plate) _picture.Texture = plate;
        }

        private async void FillPictures(IReadOnlyList<ScenarioEntry> entries)
        {
            foreach (var entry in entries.OrderByDescending(e => e == _chosen))
            {
                await rows.ToSignal(rows.GetTree(), SceneTree.SignalName.ProcessFrame);
                if (!Live) return;
                var start = default(HistoricalDate);
                var era = "era." + entry.Manifest?.Era;
                var dated = entry.Manifest is { } manifest && manifest.TryResolveStartDate(out start, out _) && Loc.Has(era);
                var picture = LocalThumbnail(entry) ?? ScenarioPicture(entry.Id, allowNightEarth: !dated);
                _items[entry].Image.Texture = picture;
                if (picture is null && dated)
                {
                    var stamp = Calendar(_items[entry].Image, false);
                    var date = new GameDate(start.Year, start.Month, start.Day).Display();
                    var chapter = Loc.Get(era);
                    stamp.Date.Text = phone ? start.Year.ToString(Loc.Culture) : date;
                    stamp.Era.Text = chapter;
                    stamp.Era.Visible = !phone;
                    _dates.Add(entry, (date, chapter));
                }
                if (_chosen != entry) continue;
                ShowPlate(entry);
                ShowDate(entry);
            }
        }
    }
}
