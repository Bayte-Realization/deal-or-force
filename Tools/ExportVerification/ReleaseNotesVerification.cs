// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class MainMenuScene
{
    // --verify-language can select a different language after _Ready.
    internal void RefreshReleaseMenuForCheck() => Relabel(this);
}

public partial class ExportVerification
{
    private async Task VerifyReleaseNotes(MainMenuScene menu)
    {
        CheckInlineFilenames();
        menu.RefreshReleaseMenuForCheck();
        await Wait(.2);
        var button = menu.FindChild("ReleaseNotesOpen", true, false) as Button;
        Check(button is not null && button.Text == Loc.Get("What's new"), "localized release entry");
        if (button is null) return;
        CheckReleaseFooter(menu, button);
        await Capture("release-menu");

        var language = Loc.Language;
        bool russian = language == "russian";
        await PressRelease(button);
        if (!await CheckReleaseText(menu, russian)) return;
        await CheckReleaseScroll(menu);
        await PressRelease(menu.FindChild(russian ? "ReleaseEnglish" : "ReleaseRussian", true, false) as Button);
        if (!await CheckReleaseText(menu, !russian)) return;
        Check(Loc.Language == language, "reading the other document leaves the game language alone");
        await PressRelease(menu.FindChild("ReleaseBack", true, false) as Button);
        CheckReleaseFooter(menu, button);

        await PressRelease(button);
        Check(menu.FindChild("ReleaseNotesVeil", true, false) is Control, "reader reopens for Escape");
        await RankingEscape();
        CheckReleaseFooter(menu, button);
        await PressRelease(button);
        Check(menu.FindChild("ReleaseNotesVeil", true, false) is Control, "reader reopens for system Back");
        GetWindow().EmitSignal(Window.SignalName.GoBackRequested);
        await Wait(.3);
        CheckReleaseFooter(menu, button);
    }

    private async Task PressRelease(Button button)
    {
        bool touch = Platform.PlatformProfile.Current.IsTouchPrimary;
        await PressRosterTarget(button, "release " + button?.Name, touch);
        await Wait(.2);
    }

    private void CheckReleaseFooter(MainMenuScene menu, Button button)
    {
        Check(menu.FindChild("ReleaseNotesVeil", true, false) is null && button.IsVisibleInTree(),
            "reader is absent until requested and removed on close");
        var bounds = button.GetGlobalRect();
        Check(menu.GetGlobalRect().Encloses(bounds), "release control fits");
        foreach (var name in new[] { "MenuCommandColumn", "MenuMusicStrip", "ModFrontendActions", "GameVersion" })
        {
            if (menu.FindChild(name, true, false) is Control adjacent && adjacent.IsVisibleInTree())
                Check(!bounds.Intersects(adjacent.GetGlobalRect()), "release entry clears " + name);
        }
    }

    private void CheckInlineFilenames()
    {
        var sample = ReleaseNotesText.Parse("# Test\n- `world.json`, `history/conflicts`, unmatched `");
        Check(sample.Count == 1 && sample[0].Body == "• world.json, history/conflicts, unmatched `",
            "inline filenames read cleanly without removing unmatched punctuation");
    }

    private async Task<bool> CheckReleaseText(MainMenuScene menu, bool russian)
    {
        var lang = russian ? "RU" : "EN";
        var file = GameDataLoader.FindDataFile("changelogs", $"CHANGELOG_{GameBuildInfo.Version}_{lang}.md");
        var page = menu.FindChild("ReleasePage", true, false) as ScrollContainer;
        Check(file is not null && page is not null && page.IsVisibleInTree(), lang + " release page opened");
        if (file is null || page is null) return false;
        Check(ContainsReleaseText(page, file), lang + " includes all bundled notes in order");
        var links = menu.FindChildren("ReleaseLink*", "Button", true, false).OfType<Button>().ToArray();
        var headings = page.FindChildren("ReleaseHeading*", "Label", true, false).OfType<Label>().ToArray();
        Check(links.Length > 1 && links.Select(b => b.Text).SequenceEqual(headings.Select(l => l.Text)),
            lang + " contents match the document");
        Check(page.ScrollVertical == 0, lang + " starts at the top");
        Check(menu.FindChild("ReleaseBookmark", true, false)?.GetParent() == links.FirstOrDefault(),
            lang + " contents mark the first section");
        await Capture("release-" + lang);
        return links.Length > 1 && links.Length == headings.Length;
    }

    private static bool ContainsReleaseText(Control page, string file)
    {
        string Clean(string line) => line.TrimStart('#', ' ', '-', '•').TrimEnd();
        var expected = File.ReadLines(file).Select(t => Clean(t.Replace("`", ""))).Where(line => line.Length > 0).ToArray();
        var actual = page.FindChildren("Release*", "Label", true, false).OfType<Label>()
            .SelectMany(label => label.Text.Split('\n')).Select(Clean).Where(line => line.Length > 0);
        return expected.Length > 0 && expected.SequenceEqual(actual);
    }

    private async Task CheckReleaseScroll(MainMenuScene menu)
    {
        var page = (ScrollContainer)menu.FindChild("ReleasePage", true, false);
        var centre = page.GetGlobalRect().GetCenter();
        if (Platform.PlatformProfile.Current.IsTouchPrimary) SwipeRelease(centre);
        else
        {
            GetViewport().PushInput(new InputEventMouseMotion { Position = centre }, true);
            foreach (bool down in new[] { true, false })
                GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.WheelDown,
                    Position = centre, Pressed = down, Factor = 1 }, true);
        }
        await Wait(.2);
        Check(page.ScrollVertical > 0, "body scrolls by wheel or swipe");
        var links = menu.FindChildren("ReleaseLink*", "Button", true, false).OfType<Button>().ToArray();
        var last = page.FindChildren("ReleaseHeading*", "Label", true, false).OfType<Label>().Last();
        await CheckReleaseBookmark(menu, page, links);
        await PressRelease(links[^1]);
        Check(page.GetGlobalRect().Intersects(last.GetGlobalRect()), "last archived heading is reachable");
        Check(menu.FindChild("ReleaseBookmark", true, false)?.GetParent() == links[^1], "the bookmark follows the archive");
        await Capture("release-archive");
        await PressRelease(links[0]);
        Check(page.ScrollVertical == 0, "contents return to the first heading");
        Check(menu.FindChild("ReleaseBookmark", true, false)?.GetParent() == links[0], "the bookmark returns with the reader");
    }

    private async Task CheckReleaseBookmark(MainMenuScene menu, ScrollContainer page, Button[] links)
    {
        var headings = page.FindChildren("ReleaseHeading*", "Label", true, false).OfType<Label>().ToArray();
        if (headings.Length < 3 || links.Length != headings.Length) return;
        // A wheel or drag may cross a chapter without pressing a contents button.
        page.ScrollVertical = Mathf.CeilToInt(headings[1].Position.Y);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Check(menu.FindChild("ReleaseBookmark", true, false)?.GetParent() == links[1],
            "scrolling the text updates the highlighted section");
    }

    private void SwipeRelease(Vector2 centre)
    {
        var view = GetViewport();
        view.PushInput(new InputEventScreenTouch { Index = 0, Pressed = true, Position = centre }, true);
        var step = Vector2.Up * 16;
        for (int i = 1; i <= 6; i++)
            view.PushInput(new InputEventScreenDrag { Index = 0, Position = centre + i * step, Relative = step }, true);
        view.PushInput(new InputEventScreenTouch { Index = 0, Pressed = false, Position = centre + 6 * step }, true);
    }
}
