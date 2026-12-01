using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The film of the map and the card after fast time, in the running game: the window opens and
/// fits, three hundred recorded years become pictures and one animated file in the player's own
/// folder, a film given up leaves nothing, and a year at speed 8 brings the card.
///
/// The record is made up (a world of three hundred years is hours of play): regions change hands
/// on the real map. It is written into the campaign's own record, so the step needs an isolated
/// documents profile and is the last of a run.
/// </summary>
public partial class ExportVerification
{
    private async Task VerifyMapFilm(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments)
        {
            GD.Print("SKIP EXPORT_VERIFY map film: it writes films and alters the map record, so it needs an isolated documents profile");
            return;
        }
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.3);
        var world = game.VerificationWorld;
        game.VerificationBeginObserving();
        await Wait(.4);

        MakeUpRecord(world, 300);
        Check(MapFilmSource.Ready(world) && world.MapTimeline.FrameCount == 300, "a record of three hundred years is in place");

        game.OpenMapFilm();
        await Wait(.3);
        var panel = game.FindChild("MapFilmPanel", true, false) as Control;
        Check(panel is { } && panel.IsVisibleInTree(), "the film's window opens");
        if (panel is null) return;
        var view = panel.GetViewportRect().Size;
        var rect = panel.GetGlobalRect();
        Check(rect.Position.X >= 0 && rect.Position.Y >= 0 && rect.End.X <= view.X + 1 && rect.End.Y <= view.Y + 1,
            $"and fits the screen ({rect.Size.X:0}x{rect.Size.Y:0} in {view.X:0}x{view.Y:0})");
        GD.Print("[film] note: " + (game.FindChild("MapFilmNote", true, false) as Label)?.Text);
        await Capture("map-film-window");

        // A film given up leaves nothing.
        GD.Print("[film] " + game.Call("ConsoleMapFilm", "1080").AsString());
        var exporter = game.MapFilmForVerification;
        Check(exporter is { Running: true }, "the console starts a film");
        if (exporter is null) return;
        while (exporter.Running && exporter.Done < 4) await Wait(.05);
        game.Call("ConsoleMapFilm", "cancel");
        while (exporter.Running) await Wait(.05);
        Check(exporter.State == MapFilmExporter.FilmState.Cancelled && !Directory.Exists(exporter.Folder), "a film given up leaves nothing on the disk");

        foreach (var size in new[] { "720", "1080" })
        {
            // The smaller in English, the larger in Russian: the letters come from the same fonts.
            Loc.Language = size == "720" ? "english" : "russian";
            await Wait(.2);
            var started = Time.GetTicksMsec();
            var managed = GC.GetTotalMemory(true);
            long most = 0;
            game.Call("ConsoleMapFilm", size);
            while (exporter.Running)
            {
                await Wait(.25);
                most = Math.Max(most, GC.GetTotalMemory(false) - managed);
            }
            var spent = Time.GetTicksMsec() - started;
            Check(exporter.State == MapFilmExporter.FilmState.Finished, "a film of three hundred years is made at " + size + " " + exporter.Problem);
            if (exporter.State != MapFilmExporter.FilmState.Finished) return;
            var frames = Directory.GetFiles(exporter.FramesPath, "*.png");
            Check(frames.Length == 301, $"{frames.Length} numbered pictures");
            Check(exporter.Folder.StartsWith(GamePaths.Root, StringComparison.OrdinalIgnoreCase), "in the game's own documents folder: " + exporter.Folder);
            GD.Print($"[film] size={size} ms={spent} managed_peak_mb={most / 1048576} gif_kb={new FileInfo(exporter.AnimationPath).Length / 1024} " +
                     $"frames_kb={frames.Sum(path => new FileInfo(path).Length) / 1024} path={exporter.AnimationPath}");
            using var first = Image.LoadFromFile(frames.OrderBy(path => path, StringComparer.Ordinal).First());
            Check(first.GetHeight() == int.Parse(size), "the picture has the size that was asked for");
            Check(InkOnPlate(first), "the words are written under the map");
        }
        await Wait(.2);
        GD.Print("[film] note: " + (game.FindChild("MapFilmNote", true, false) as Label)?.Text);
        Check((game.FindChild("MapFilmNote", true, false) as Label)?.Text.Contains(exporter.AnimationPath) == true, "the window says where the film went");
        await Capture("map-film-done");
        game.Call("CloseMapFilm");
        await Wait(.2);
        Check(!game.IsMapFilmOpen, "the window closes");

        await VerifyAwayCard(game, world);
    }

    private static bool InkOnPlate(Image picture)
    {
        var bright = 0;
        for (var y = picture.GetHeight() * 3 / 4; y < picture.GetHeight(); y += 2)
            for (var x = 0; x < picture.GetWidth() / 5; x += 2)
                if (picture.GetPixel(x, y).Luminance > 0.6f) bright++;
        return bright > 60;
    }

    private async Task VerifyAwayCard(DealOrForceGame game, Campaign world)
    {
        var own = world.Nations.Where(n => n.Population > 0 && !n.Landless).OrderByDescending(n => n.Gdp).First();
        game.VerificationWatchCountry(own);
        await Wait(.3);
        var card = game.FindChild("ShellAwayCard", true, false) as Control;
        Check(card is { Visible: false }, "the card is not on the screen before its time");
        var from = world.ElapsedDays;
        game.Call("SetSpeed", 8, true);
        var deadline = Time.GetTicksMsec() + 300_000;
        while (Time.GetTicksMsec() < deadline && world.ElapsedDays - from < 380) await Wait(.2);
        var days = world.ElapsedDays - from;
        GD.Print($"[away] days={days} speed=8");
        if (days < 366)
        {
            GD.Print("SKIP EXPORT_VERIFY away card: the world did not run a year in five minutes on this machine");
            game.Call("TogglePause");
            return;
        }
        Check(card is { Visible: false }, "it is not on the screen while the world runs");
        game.Call("TogglePause");
        for (var wait = 0; wait < 40 && card is not { Visible: true }; wait++) await Wait(.1);
        Check(card is { Visible: true }, "a pause after more than a year brings the card");
        if (card is not { Visible: true }) return;
        await Wait(.3);
        foreach (var label in card.FindChildren("*", "Label", true, false).OfType<Label>())
            if (label.Text.Length > 0) GD.Print($"[away] {label.Size.Y:0} | {label.Text}");
        var rect = card.GetGlobalRect();
        var view = card.GetViewportRect().Size;
        GD.Print($"[away] rect={rect.Position.X:0},{rect.Position.Y:0} {rect.Size.X:0}x{rect.Size.Y:0} view={view.X:0}x{view.Y:0}");
        Check(rect.End.Y <= view.Y && rect.End.X <= view.X && rect.Size.Y is > 80 and < 420, "and it fits the screen and stays a card");
        await Capture("away-card");
        // A small screen: the card keeps to the map above the strip.
        var windowSize = GetTree().Root.Size;
        GetTree().Root.Size = new Vector2I(1280, 720);
        await Wait(.6);
        rect = card.GetGlobalRect();
        view = card.GetViewportRect().Size;
        GD.Print($"[away] small rect={rect.Position.X:0},{rect.Position.Y:0} {rect.Size.X:0}x{rect.Size.Y:0} view={view.X:0}x{view.Y:0}");
        if (view.X > 1600) GD.Print("SKIP EXPORT_VERIFY away card on a small screen: a window nobody draws keeps its size");
        else Check(card.Visible && rect.End.Y <= view.Y && rect.End.X <= view.X, "and it fits a small screen");
        await Capture("away-card-small");
        GetTree().Root.Size = windowSize;
        await Wait(.4);
        var close = card.FindChild("ShellAwayCloseButton", true, false) as Button;
        close?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(1.5);
        Check(!card.Visible, "closed, it does not come back");
    }

    /// <summary>Every year some regions go to a country beside them; now and then a country takes another whole.</summary>
    private static void MakeUpRecord(Campaign world, int years)
    {
        var map = world.ProvinceMap;
        var owners = (ushort[])map.ProvinceToNation.Clone();
        var byState = new Dictionary<int, List<int>>();
        for (var province = 1; province <= map.ProvinceCount; province++)
        {
            if (owners[province] == 0 || map.IsWater(province)) continue;
            if (!byState.TryGetValue(map.ProvinceToState[province], out var list)) byState[map.ProvinceToState[province]] = list = new List<int>();
            list.Add(province);
        }
        var states = byState.Values.ToArray();
        world.MapTimeline.Restore(null);
        var year = world.Date.Year;
        world.MapTimeline.Step(owners, map.ProvinceCount, 0, year);
        var random = new Random(1201);
        for (var step = 1; step <= years; step++)
        {
            for (var move = 0; move < 2 + random.Next(4); move++)
            {
                var state = states[random.Next(states.Length)];
                ushort to = 0;
                foreach (var province in state)
                    foreach (var next in map.Neighbors[province])
                        if (owners[next] != 0 && owners[next] != owners[province]) to = owners[next];
                if (to == 0) continue;
                var from = owners[state[0]];
                var whole = random.Next(60) == 0;
                foreach (var province in state) owners[province] = to;
                if (!whole) continue;
                for (var province = 1; province <= map.ProvinceCount; province++)
                    if (owners[province] == from) owners[province] = to;
            }
            world.MapTimeline.Step(owners, map.ProvinceCount, step * 365, year + step);
            if (step % 25 != 0) continue;
            var number = step / 25;
            var picked = world.Nations.Where(n => n.Population > 0).Skip(number * 7).Take(4).ToArray();
            world.Chronicle.CloseChapter(new ChronicleChapter
            {
                Number = number, FromYear = year + step - 25, ToYear = year + step, FromDay = (step - 25) * 365, ToDay = step * 365,
                CountriesBefore = 230, CountriesAfter = 228, WarsBegun = 12, WarsEnded = 9, WarsOpen = 3,
                Risen = picked.Take(2).Select(n => new ChapterCountry { NationId = n.Id, Name = n.Name, LandBefore = 100, LandAfter = 140 + n.Id % 60 }).ToList(),
                Declined = picked.Skip(2).Select(n => new ChapterCountry { NationId = n.Id, Name = n.Name, LandBefore = 200, LandAfter = 120 - n.Id % 60 }).ToList()
            });
        }
    }
}
